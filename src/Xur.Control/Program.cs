using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using System.Security.Claims;
using System.Text.Json;
using Xur.Control;
using Xur.Control.Components;
using Xur.Domain;

return await Xur.Cli.Commands.Invoke(args, Root, RunCommand);

async Task Root()
{
    var run = Environment.GetEnvironmentVariable("XUR_RUN") ?? "/run/xur";
    bool running=false;
    if(File.Exists(Path.Combine(run,"control.sock")))
        try { using var client=LocalClient.Create(Path.Combine(run,"control.sock"));
            running=(await client.GetAsync("/local/status")).IsSuccessStatusCode; } catch { }
    if(!running) { await StartHost(); return; }
    using var menuClient=LocalClient.Create(Path.Combine(run,"control.sock"));
    var status=await menuClient.GetFromJsonAsync<JsonElement>("/local/status");
    var installer=status.TryGetProperty("installer",out var mode) && mode.GetBoolean();
    var menu=new ConsoleMaintenance(menuClient,installer,local:true);
    while(true)
    {
        if(!installer)Console.WriteLine(await menuClient.GetStringAsync("/local/console-home"));
        Console.Write(LocalConsole.Menu(installer));
        var choice=Console.ReadLine()?.Trim();if(choice is null or "0")return;
        if(!int.TryParse(choice,out var selected) || selected<1 || selected>LocalConsole.RootOptions(installer).Length)continue;
        var key=LocalConsole.RootKey(selected-1,installer);
        if(ConsoleMaintenance.RootView(key) is {} view){await InteractiveMaintenance(menu,view);continue;}
        var action=key switch { '4'=>"hardware", '5'=>"logs", _=>"" };
        if(action.Length>0)await RunCommand(action,false);
    }
}

async Task InteractiveMaintenance(ConsoleMaintenance menu,string view)
{
    await menu.Open(view);
    Task<string?>? read=null;
    string lastFrame="";
    while(!menu.Closed)
    {
        var screen=menu.Screen;
        var frame="\n"+screen.Title+"\n"+screen.Body+"\n"+string.Join('\n',screen.Options.Select((o,i)=>$"{i+1}. {o.Display}"))+"\n0. Back\nSelection: ";
        if(frame!=lastFrame){Console.Write(frame);if(screen.InputValue!=null)Console.Write(screen.Secret?"Password (hidden; Escape cancels): ":"Current: "+screen.InputValue+"\nNew value (blank clears; /cancel goes back): ");lastFrame=frame;}
        read??=Task.Run(()=>screen.Secret?ConsolePassword.Read():Console.ReadLine());
        if(await Task.WhenAny(read,Task.Delay(screen.Id=="wifi-scanning"?250:menu.StartingClient?1000:5000))!=read){if(screen.InputValue==null)await menu.Refresh();continue;}
        var entered=await read;var choice=screen.Secret?entered:entered?.Trim();read=null;lastFrame="";if(choice==null)return;
        if(screen.InputValue!=null){if(choice=="/cancel")await menu.Select('0');else await menu.Submit(choice);continue;}
        if(choice=="0"){await menu.Select('0');continue;}
        if(int.TryParse(choice,out var selected) && selected>=1 && selected<=screen.Options.Length)
        {
            var option=screen.Options[selected-1];
            if(!option.Enabled)continue;
            if(option.Command is {} command)await RunCommand(command,false);
            else await menu.Select(option.Key);
        }
    }
}

async Task RunCommand(string action, bool json)
{
    var run = Environment.GetEnvironmentVariable("XUR_RUN") ?? "/run/xur";
    using var client = LocalClient.Create(Path.Combine(run,"control.sock"));
    if(action=="update-schedule"){await InteractiveMaintenance(new ConsoleMaintenance(client,local:true),"schedule");return;}
    if(action=="updates/skip")
    {
        var status=await client.GetFromJsonAsync<OsUpdateStatus>("/local/updates");
        if(status?.Window==null){Console.WriteLine("No automatic update window is awaiting a decision.");return;}
        using var skipped=await client.PostAsJsonAsync("/local/updates/skip",new OsUpdateAction("skip",WindowId:status.Window.Id));
        Console.WriteLine(await skipped.Content.ReadAsStringAsync());return;
    }
    if(action=="setup"){var status=await client.GetFromJsonAsync<JsonElement>("/local/status");await InteractiveMaintenance(new ConsoleMaintenance(client,status.GetProperty("installer").GetBoolean(),local:true),"setup");return;}
    var result = action is "qr" or "poweroff" or "reboot" or "update-all/start" || (action.StartsWith("updates/",StringComparison.Ordinal) || action.StartsWith("application-updates/",StringComparison.Ordinal))
        ? await client.PostAsync("/local/"+action,null) : await client.GetAsync("/local/"+action);
    Console.WriteLine(await result.Content.ReadAsStringAsync());
}
async Task StartHost()
{
    var appliance = new Appliance();
    _ = appliance.Network(); // Observe hardware/network before identity creation and web host startup.
    var identityDirectory=appliance.StateDirectory;
    using var managerCertificate = appliance.Installer ? null : LocalTls.Load(identityDirectory);
    using var linkCertificate = appliance.Installer ? null : LocalTls.Load(identityDirectory, links:true);
    var linkTransport = linkCertificate == null ? null : new LinkTransport(linkCertificate);
    var linkRegistry = linkTransport == null ? null : new LinkRegistry(identityDirectory, Environment.MachineName, linkTransport);
    var auth = new Bootstrap(signingKey:Bootstrap.LoadSigningKey(identityDirectory),directory:identityDirectory);
    var apiKeys=new ApiKeys(identityDirectory);
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args=Array.Empty<string>(), ContentRootPath=AppContext.BaseDirectory });
    // After the circuit pause, a vanished HTTP/3 peer can leave Kestrel
    // waiting for QUIC acknowledgement. Bound the remaining host shutdown.
    if (!appliance.Installer && builder.Configuration["shutdownTimeoutSeconds"] == null)
        builder.Host.ConfigureHostOptions(options => options.ShutdownTimeout = TimeSpan.FromSeconds(3));
    builder.Logging.ClearProviders();
    var applicationLog = new ApplicationLog("xur-control");
    builder.Logging.AddProvider(applicationLog);
    builder.Services.AddSingleton(applicationLog);
    var diagnosticLogs = new DiagnosticLogs(applicationLog, appliance.Agent);
    builder.Services.AddSingleton(diagnosticLogs);
    applicationLog.Write("Startup", LogLevel.Information, "Web manager starting. Bundle: " + ApplicationIdentity.Id);
    builder.Services.AddSingleton(appliance); builder.Services.AddSingleton(auth);builder.Services.AddSingleton(apiKeys);
    var catalog=new RecipeCatalog(Environment.GetEnvironmentVariable("XUR_CATALOG") ?? "/usr/share/xur/catalog",Path.Combine(appliance.StateDirectory,"catalog-selected"));
    var profileStore=new ProfileStore(appliance.Installer?Path.Combine(appliance.StateDirectory,"profiles"):appliance.StateDirectory);
    // Native HIP compilation may take an hour, followed by engine health checks.
    var runtimeClient=LocalClient.Create(Path.Combine(appliance.RunDirectory,"agent.sock"));runtimeClient.Timeout=TimeSpan.FromMinutes(75);
    // Large QEngine snapshots can take the full six-hour download window,
    // in addition to the image pull and cold-start health checks.
    var downloadClient=Xur.IO.HttpClients.Unix(Path.Combine(appliance.RunDirectory,"agent.sock"),TimeSpan.FromHours(8));
    var gatewayClient=LocalClient.Create(Path.Combine(appliance.RunDirectory,"gateway-admin.sock"));
    var workloadGateway=new LocalWorkloadGateway(gatewayClient);
    var profileManager=new ProfileManager(profileStore,new AgentWorkloadRuntime(runtimeClient,downloadClient),workloadGateway,catalog,async()=>await runtimeClient.GetFromJsonAsync<StationAccount[]>("/station-users") ?? [],
        entry=>applicationLog.Write("ProfileSwitch",LogLevel.Information,JsonSerializer.Serialize(entry,new JsonSerializerOptions(JsonSerializerDefaults.Web))),
        ()=>SeatInventory.Read(appliance));
    builder.Services.AddSingleton(profileManager);builder.Services.AddSingleton(catalog);
    if (linkRegistry != null) builder.Services.AddSingleton(linkRegistry);
    var profileAccess=new ProfileAccessSettings(Path.Combine(appliance.StateDirectory,"profile-access.json"));builder.Services.AddSingleton(profileAccess);
    builder.Services.AddResponseCompression(o=>{o.EnableForHttps=true;});
    builder.Services.AddRazorComponents().AddInteractiveServerComponents();
    builder.Services.AddSingleton<LiveFeed>();
    builder.Services.AddSingleton<LiveSessions>();
    builder.Services.AddScoped<LiveConnection>();
    builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler>(sp=>sp.GetRequiredService<LiveConnection>());
    builder.Services.AddHttpContextAccessor();
    var formKeys=Path.Combine(identityDirectory,"form-keys");
    Directory.CreateDirectory(formKeys);File.SetUnixFileMode(formKeys,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
    builder.Services.AddDataProtection().SetApplicationName("Xur.Control").PersistKeysToFileSystem(new DirectoryInfo(formKeys));
    builder.Services.AddAntiforgery(o => { o.Cookie.Name = "xur.csrf.https"; o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.SecurePolicy=CookieSecurePolicy.Always; });
    Directory.CreateDirectory(appliance.RunDirectory);
    File.SetUnixFileMode(appliance.RunDirectory,UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var socket = Path.Combine(appliance.RunDirectory,"control.sock"); File.Delete(socket);
    var serveSocket = Path.Combine(appliance.RunDirectory,"serve.sock"); File.Delete(serveSocket);
    var unslothSocket=Path.Combine(appliance.RunDirectory,"unsloth.sock");File.Delete(unslothSocket);
    using var tailnetHttp3 = new TailnetHttp3(appliance, applicationLog);
    builder.WebHost.ConfigureKestrel(k => {
        k.AddServerHeader = false;
        if (!appliance.Installer)
        {
            k.ListenAnyIP(appliance.Port);
            var httpsPort = appliance.Port + 363;
            k.ListenAnyIP(httpsPort, listener =>
            {
                // Preserve direct HTTPS over TCP when QUIC is unavailable.
                if (LocalTls.QuicUnavailableReason(httpsPort) is { } reason)
                {
                    listener.Protocols = HttpProtocols.Http1AndHttp2;
                    applicationLog.Write("Startup", LogLevel.Warning, $"QUIC unavailable ({reason}). Serving HTTPS over HTTP/1.1 and HTTP/2.");
                }
                else
                    listener.Protocols = HttpProtocols.Http1AndHttp2AndHttp3;
                linkTransport!.Listen(listener, managerCertificate!);
            });
            tailnetHttp3.Configure(k);
        }
        k.ListenUnixSocket(socket,l=>l.Use(next=>connection=>{connection.Features.Set(new EndpointIdentity("local"));return next(connection);}));
        if(!appliance.Installer)k.ListenUnixSocket(serveSocket,l=>l.Use(next=>connection=>{connection.Features.Set(new EndpointIdentity("serve"));return next(connection);}));
        if(!appliance.Installer)k.ListenUnixSocket(unslothSocket,l=>l.Use(next=>connection=>{connection.Features.Set(new EndpointIdentity("unsloth"));return next(connection);}));
    });
    var httpStore=VictoriaMetrics.Local();
    var httpMetrics=new HttpRequestMetrics("control",httpStore,applicationLog);
    if(!appliance.Installer)builder.Services.AddHostedService(_=>httpMetrics);
    var app = builder.Build();
    var live=app.Services.GetRequiredService<LiveFeed>();
    var gatewayData=LocalClient.Create(Path.Combine(appliance.RunDirectory,"gateway.sock"));gatewayData.Timeout=Timeout.InfiniteTimeSpan;
    var t3Models=linkRegistry==null?null:T3Models.Map(app,appliance,profileManager,gatewayData,gatewayClient,apiKeys,live,linkRegistry);
    if(t3Models!=null)workloadGateway.Changed+=t3Models.Refresh;
    var links = linkRegistry == null ? null : new LinkEndpoints(linkRegistry, appliance.Agent, t3Models);
    links?.UseProtocol(app, () => auth.AccountConfigured);
    var sessions = app.Services.GetRequiredService<LiveSessions>();
    T3CodeEndpoints.MapEndpoints(app,appliance);
    app.MapGet("/api/t3os/status",async Task<IResult>()=>
    {
        if (appliance.Installer) return Results.Conflict();
        var status = await appliance.Agent.GetFromJsonAsync<T3OsStatus>("/t3os/status");
        return Results.Json(status is { Running:true, Enabled:true, Operation:null }
            ? status with { OpenCode=t3Models?.GuestModels } : status);
    });
    if (!appliance.Installer) T3OsScreenEndpoint.Map(app, appliance.Agent);
    app.MapPost("/api/t3os/{action}",async Task<IResult>(string action,HttpContext context)=>{
        if(appliance.Installer)return Results.Conflict();
        if(action is not ("check" or "install" or "update" or "start" or "stop" or "restart" or "pair"))return Results.BadRequest();
        context.Response.Headers.CacheControl="no-store";
        using var response=await appliance.Agent.PostAsJsonAsync("/t3os/"+action,new{},context.RequestAborted);
        return Results.Content(await response.Content.ReadAsStringAsync(context.RequestAborted),"application/json",statusCode:(int)response.StatusCode);
    });
    T3Mcp.Map(app,appliance,apiKeys);
    var unslothServe=new UnslothServe(proxy:"unix:"+unslothSocket);
    using var studioLoginClient=UnslothSession.CreateClient();
    using var studioProxyClient=UnslothProxy.CreateClient();
    var studioSession=new UnslothSession(Path.Combine(identityDirectory,"secrets","unsloth.json"),()=>UnslothEndpoints.BootstrapPassword(appliance),studioLoginClient);
    var studioProxy=new UnslothProxy(studioSession,auth.AuthorizedBrowser,()=>appliance.TailUrl,studioProxyClient);
    UnslothEndpoints.MapEndpoints(app,appliance,unslothServe,studioSession,auth.AuthorizedBrowser);
    app.Use(async(ctx,next)=>{
        var path=ctx.Request.Path;
        if(appliance.Installer&&!path.StartsWithSegments("/local") || path.StartsWithSegments("/install") || path.StartsWithSegments("/api/install") || path=="/api/installer")
        {ctx.Response.StatusCode=404;return;}
        await next();
    });
    var maintenance=new ApplicationMaintenance();
    _=ApplicationIdentity.Id;
    app.Use(async(ctx,next)=> {
        if(!BrowserSecurity.ServeOrigin(ctx)){ctx.Response.StatusCode=400;return;}
        if(!tailnetHttp3.Accept(ctx)){ctx.Response.StatusCode=421;return;}
        if(ctx.Features.Get<EndpointIdentity>()==null&&!ctx.Request.IsHttps)
        {
            var url="https://"+new HostString(ctx.Request.Host.Host,appliance.Port+363)+ctx.Request.PathBase+ctx.Request.Path+ctx.Request.QueryString;
            ctx.Response.Headers.Location=url;
            if(HttpMethods.IsGet(ctx.Request.Method)||HttpMethods.IsHead(ctx.Request.Method))ctx.Response.StatusCode=308;
            else {ctx.Response.StatusCode=426;await ctx.Response.WriteAsJsonAsync(new{error="Use HTTPS for this request.",url});}
            return;
        }
        await next();
    });
    app.UseWebSockets();
    app.Use(async(ctx,next)=>{
        if(ctx.Features.Get<EndpointIdentity>()?.Kind=="unsloth"){await studioProxy.Handle(ctx);return;}
        await next();
    });
    app.UseBrowserErrors(Path.Combine(identityDirectory,"response-spool"));
    app.UseBrowserOrigin();
    app.UseApiKeys(apiKeys,()=>auth.AccountConfigured,async()=>await appliance.Agent.GetFromJsonAsync<T3StorageConfig>("/t3-code/storage")??throw new IOException("T3 permissions unavailable."));
    app.Use(async (ctx,next) => {
        if(ctx.GetEndpoint()?.Metadata.GetMetadata<PublicStaticAsset>()==null)ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "same-origin";
        ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; form-action 'self'; base-uri 'self'";
        if (ctx.GetEndpoint()?.Metadata.GetMetadata<PublicStaticAsset>() != null &&
            ctx.Request.Path.StartsWithSegments("/vendor/moonlight-web"))
        {
            // The decoder worker must have the same isolation policy as its creator.
            ctx.Response.Headers["Cross-Origin-Embedder-Policy"] = "require-corp";
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; frame-ancestors 'none'";
        }
        bool local = ctx.Features.Get<EndpointIdentity>()?.Kind == "local";
        if (ctx.Request.Path.StartsWithSegments("/local"))
        { if (!local) { ctx.Response.StatusCode = 404; return; } await next(); return; }
        var authorization=ctx.Request.Headers.Authorization.ToString();
        bool bearer=ctx.Items["apiKey"] is ApiKeyInfo || authorization.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase) && auth.Authorized(authorization[7..]);
        var cookie=ctx.Request.Cookies["xur.session"];
        var remembered=auth.RememberBrowserSession(cookie);
        var setupSession=auth.CanSetup(cookie) ? cookie : authorization.StartsWith("Bearer ",StringComparison.Ordinal) && auth.CanSetup(authorization[7..]) ? authorization[7..] : null;
        // Only Serve's private socket can supply identity headers. QUIC verifies
        // its own peer with tailscaled, independently of all request headers.
        var authorized = remembered!=null || bearer || auth.AccountConfigured &&
            appliance.ConfirmedAdministrator is { Length: >0 } admin &&
            (ctx.Features.Get<EndpointIdentity>()?.Kind == "serve"
                ? ctx.Request.Headers["Tailscale-User-Login"].ToString() == admin
                : await tailnetHttp3.IsAdministrator(ctx, admin));
        bool setupBearer=setupSession!=null && authorization=="Bearer "+setupSession;
        ctx.Items["setupSession"]=setupSession;
        var circuitRequest = ctx.Request.Path.StartsWithSegments("/_blazor");
        if (authorized) ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,auth.Username ?? "xur")],"bootstrap"));
        var path = ctx.Request.Path.Value ?? "/";
        bool publicPath=ctx.GetEndpoint()?.Metadata.GetMetadata<PublicStaticAsset>()!=null || path is "/login" or "/auth/login" or "/auth/login-token" or "/api/bootstrap" or "/api/auth/login" or "/health" or "/api/status" or "/setup.css" or "/login.js" or "/fonts/IBMPlexSans.ttf" or "/manifest.webmanifest" or "/install-app.js" or "/sw.js" or "/icons/xur-icon.svg" or "/icons/xur-icon-180.png" or "/icons/xur-icon-192.png" or "/icons/xur-icon-512.png";
        bool setupPath=path is "/setup-account" or "/setup-account/logs" or "/auth/setup" or "/api/auth/setup" or "/account-setup.js";
        if(setupSession!=null && path=="/login") { ctx.Response.Redirect("/setup-account");return; }
        if(!authorized && !publicPath && !(setupSession!=null && setupPath))
        {
            if(ctx.Request.Method=="GET" && !circuitRequest && path!="/updates/notice" && !path.StartsWith("/api/") && !path.StartsWith("/robot/api/"))ctx.Response.Redirect(setupSession!=null?"/setup-account":"/login");
            else if(setupSession!=null) { ctx.Response.StatusCode=403;await ctx.Response.WriteAsJsonAsync(new {error="Create your account first",setupRequired=true}); }
            else ctx.Response.StatusCode=401;
            return;
        }
        if(auth.AccountConfigured && setupPath) { if(ctx.Request.Method=="GET")ctx.Response.Redirect("/");else ctx.Response.StatusCode=409;return; }
        if(!appliance.Installer && ctx.Request.Method=="GET" && path.StartsWith("/install/"))
        { ctx.Response.Redirect("/");return; }
        // JSON token exchange cannot be submitted by an HTML form. Browser cookie
        // mutations still require CSRF; API mutations require an explicit bearer.
        if(path is "/api/bootstrap" or "/api/auth/login" or "/api/auth/setup" && ctx.Request.Method=="POST" && !ctx.Request.HasJsonContentType())
        { ctx.Response.StatusCode=415; return; }
        if (circuitRequest && bearer && remembered==null) { ctx.Response.StatusCode=403;return; }
        if (path is "/_blazor/initializers" or "/_blazor/negotiate" && app.Lifetime.ApplicationStopping.IsCancellationRequested)
        { ctx.Response.StatusCode=503;return; }
        // Blazor's pagehide beacon carries the protected circuit ID but cannot set
        // a request header. Require an explicit Origin validated by UseBrowserOrigin
        // for this transport cleanup. Negotiation and other POSTs still require CSRF.
        var disconnect = path=="/_blazor/disconnect" && HttpMethods.IsPost(ctx.Request.Method)
            && ctx.Request.HasFormContentType && !string.IsNullOrWhiteSpace(ctx.Request.Headers.Origin);
        var webSocket = (ctx.Request.Path=="/_blazor" || ctx.GetEndpoint()?.Metadata.GetMetadata<DesktopSocket>()!=null)
            && ctx.WebSockets.IsWebSocketRequest;
        if (!disconnect && !webSocket && ctx.Request.Method is not ("GET" or "HEAD" or "OPTIONS") && path is not ("/api/bootstrap" or "/api/auth/login") && !((bearer || setupBearer && path=="/api/auth/setup") && (path.StartsWith("/api/") || path.StartsWith("/robot/api/") || path.StartsWith("/inference/"))))
        {
            try { await ctx.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(ctx); }
            catch (AntiforgeryValidationException) {
                if(path=="/auth/login"){ctx.Response.Redirect("/login?error=refresh");return;}
                ctx.Response.StatusCode=400;await ctx.Response.WriteAsJsonAsync(new{error="This form expired. Refresh the page and try again."});return;
            }
        }
        // Keep the same principal as the rendered form during CSRF validation.
        // Only the circuit needs a session identifier for cross-tab sign-out.
        if(circuitRequest && remembered!=null && ctx.User.Identity is ClaimsIdentity identity)
            identity.AddClaim(new Claim(LiveSessions.ClaimType,Canonical.Hash(remembered)));
        if(ctx.Request.Method is "GET" or "HEAD" && ctx.GetEndpoint()?.Metadata.GetMetadata<PublicStaticAsset>()==null
            && remembered!=null)
            BrowserSecurity.SetSession(ctx,remembered,persistent:true);
        if(remembered!=null && path=="/login") { ctx.Response.Redirect("/");return; }
        await next();
    });
    app.Use(async(ctx,next)=> {
        var path=ctx.Request.Path.Value ?? "";
        var tracked=!appliance.Installer && !ctx.Request.Path.StartsWithSegments("/_blazor") && (path.StartsWith("/inference/") || ctx.Request.Method!="GET" && !path.Contains("application-updates") && path!="/auth/login");
        if(!tracked || ctx.GetEndpoint()?.Metadata.GetMetadata<DesktopSocket>()!=null){await next();return;}
        if(!maintenance.Enter()){ctx.Response.StatusCode=503;ctx.Response.Headers.RetryAfter="5";await ctx.Response.WriteAsync("Application update in progress. Retry shortly.");return;}
        try{await next();}finally{maintenance.Exit();}
    });
    app.MapGet("/local/application-health",()=>Results.Json(new {id=ApplicationIdentity.Id,active=maintenance.Active,profileBusy=profileManager.UpdateBusy}));
    app.MapConsoleProfiles(appliance,profileManager,profileAccess);
    app.MapThinClients(appliance.Installer,appliance.Agent,profileManager,profileAccess,
        linkRegistry == null ? null : (stop, id) => linkRegistry.Directory(stop, onlyId:id));
    app.MapDiagnosticAccess(appliance);
    app.MapPost("/settings/profile-access",async Task<IResult>(HttpContext context)=> {
        try {var form=await context.Request.ReadFormAsync();profileAccess.Save(form["mode"].ToString());await RefreshConsoleProfile();return Results.Redirect("/settings?profileAccessSaved=true");}
        catch(InvalidOperationException e){return Results.Redirect("/settings?profileAccessError="+Uri.EscapeDataString(e.Message));}
    });
    app.UseProtectedCompression(Path.Combine(identityDirectory,"response-spool"));
    app.MapStaticAssets().WithMetadata(new PublicStaticAsset());
    app.UseAntiforgery();
    if (!appliance.Installer) DesktopViewer.Map(app, appliance.Agent);
    app.MapGet("/api/page-state/tailscale",async()=>{await appliance.RefreshTailscale();return new {version=PagePolling.Tailscale(appliance)};});
    app.MapGet("/api/page-state/models",async()=>new{version=PagePolling.Models(await appliance.Agent.GetFromJsonAsync<ModelScanStatus>("/models"))});
    app.MapApiKeys(apiKeys);
    app.MapPost("/settings/huggingface",async Task<IResult>(HttpContext context)=> {
        var form=await context.Request.ReadFormAsync();
        var response=await appliance.Agent.PostAsJsonAsync("/huggingface",new {token=form["remove"]=="true"?"":form["token"].ToString()});
        return Results.Redirect(response.IsSuccessStatusCode?"/settings?hfSaved=true":"/settings?error=Invalid%20Hugging%20Face%20token.");
    });
    app.MapStationFiles(appliance);
    app.MapJobs(appliance);
    app.MapGet("/settings/backup",Task<IResult>(HttpContext context)=>BackupEndpoints.Download(context,appliance.Installer,appliance.Port,
        ()=>new RecoveryBackup().Create(Path.Combine(appliance.RunDirectory,"backups"),profileManager.BackupConfiguration,context.RequestAborted)));
    app.MapGet("/api/storage/mounts",async()=>{var r=await appliance.Agent.GetAsync("/storage/mounts");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapGet("/api/storage/explore",async(string id,string? path,bool? refresh)=>{var r=await appliance.Agent.GetAsync("/storage/explore?id="+Uri.EscapeDataString(id)+"&path="+Uri.EscapeDataString(path??"")+"&refresh="+(refresh==true?"true":"false"));return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapGet("/api/storage/trim",async()=>{var r=await appliance.Agent.GetAsync("/storage/trim");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/storage/trim",async(HttpContext ctx)=>{
        try {var f=await ctx.Request.ReadFormAsync();using var r=await appliance.Agent.PostAsJsonAsync("/storage/trim",new TrimRequest(f["id"].ToString()));return Results.Redirect(r.IsSuccessStatusCode?"/storage?trimStarted=true":"/storage?trimError=true");}
        catch(HttpRequestException){return Results.Redirect("/storage?trimError=true");}
        catch(TaskCanceledException){return Results.Redirect("/storage?trimError=true");}
    });
    app.MapGet("/api/ntp",async()=> {var r=await appliance.Agent.GetAsync("/ntp");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/settings/ntp",async(HttpContext ctx)=> {
        var form=await ctx.Request.ReadFormAsync();var servers=form["servers"].ToString().Split(new[]{'\r','\n'},StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        var r=await appliance.Agent.PostAsJsonAsync("/ntp",new NtpRequest(form["enabled"]=="true",servers));
        if(r.IsSuccessStatusCode)return Results.Redirect("/settings?ntpSaved=true");
        var error="Could not save NTP settings.";try{error=(await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()??error;}catch{}
        return Results.Redirect("/settings?error="+Uri.EscapeDataString(error));
    });
    app.MapGet("/api/power/status",async()=>Results.Content(await appliance.Agent.GetStringAsync("/power/status"),"application/json"));
    app.MapGet("/api/timezone",async()=> {var r=await appliance.Agent.GetAsync("/timezone");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/api/timezone",async(TimezoneRequest request)=> {var r=await appliance.Agent.PostAsJsonAsync("/timezone",request);return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/settings/timezone/refresh",async()=> {
        var r=await appliance.Agent.PostAsync("/timezone/refresh",null);
        return Results.Redirect(r.IsSuccessStatusCode?"/settings?timezoneSaved=true":"/settings?error="+Uri.EscapeDataString("Timezone lookup failed. The existing timezone is retained; check the internet connection and try again."));
    });
    app.MapPost("/settings/timezone",async(HttpContext ctx)=> {
        var form=await ctx.Request.ReadFormAsync();var r=await appliance.Agent.PostAsJsonAsync("/timezone",new TimezoneRequest(form["zone"].ToString(),form["automatic"]=="true"));
        if(r.IsSuccessStatusCode)return Results.Redirect("/settings?timezoneSaved=true");
        var error="Could not save timezone.";try{error=(await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()??error;}catch{}
        return Results.Redirect("/settings?error="+Uri.EscapeDataString(error));
    });
    app.MapGet("/api/models",async()=>await appliance.Agent.GetFromJsonAsync<ModelScanStatus>("/models"));
    app.MapGet("/api/models/avatars/{publisher}",async Task<IResult>(string publisher,CancellationToken token)=>{
        if(!ModelFolder.ValidPublisher(publisher))return Results.NotFound();
        using var response=await appliance.Agent.GetAsync("/models/avatars/"+publisher,token);
        var type=response.Content.Headers.ContentType?.MediaType;
        if(!response.IsSuccessStatusCode||type is not ("image/png" or "image/jpeg" or "image/webp"))return Results.NotFound();
        return Results.File(await response.Content.ReadAsByteArrayAsync(token),type);
    });
    app.MapPost("/api/models/scan",async()=>Results.StatusCode((int)(await appliance.Agent.PostAsync("/models/scan",null)).StatusCode));
    app.MapPost("/models/scan",async()=>{await appliance.Agent.PostAsync("/models/scan",null);return Results.Redirect("/models");});
    // Hashing an external GGUF can take hours on a slow drive.
    using var modelPreviews=Xur.IO.HttpClients.Unix(Path.Combine(appliance.RunDirectory,"agent.sock"),TimeSpan.FromHours(6));
    app.MapModelStorage(appliance.Agent,modelPreviews);
    app.MapGet("/api/network-usage",async(int? minutes,DateTimeOffset? since,HttpResponse response)=>TelemetryDelta.Filter((await appliance.Agent.GetFromJsonAsync<NetworkUsageSnapshot>("/network-usage?minutes="+Math.Clamp(minutes??15,1,1440)))!,since,response));
    app.MapGet("/api/workstations",async()=>WorkstationView.Build(await profileManager.State(),await appliance.Agent.GetFromJsonAsync<StationStreamStatus[]>("/workstations")??[]));
    app.MapWorkstationPreviews(appliance.Agent);
    app.MapGet("/api/workstations/{id}/display",async(string id)=> {var r=await appliance.Agent.GetAsync("/workstations/"+Uri.EscapeDataString(id)+"/display");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/api/workstations/{id}/display",async(string id,StationDisplayRequest request)=> {var r=await appliance.Agent.PostAsJsonAsync("/workstations/"+Uri.EscapeDataString(id)+"/display",request);return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/workstations/display",async(HttpContext ctx)=> {
        var f=await ctx.Request.ReadFormAsync();
        if(!int.TryParse(f["width"],out var width)||!int.TryParse(f["height"],out var height)||!int.TryParse(f["fps"],out var fps))return Results.BadRequest();
        var r=await appliance.Agent.PostAsJsonAsync("/workstations/"+Uri.EscapeDataString(f["id"].ToString())+"/display",new StationDisplayRequest(width,height,fps));
        if(r.IsSuccessStatusCode)return Results.Redirect("/workstations?displaySaved=true");
        var error="Could not resize the virtual display.";try{error=(await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()??error;}catch{}
        return Results.Redirect("/workstations?error="+Uri.EscapeDataString(error));
    });
    app.MapGet("/api/workstations/{id}/graphics",async(string id)=> {var r=await appliance.Agent.GetAsync("/workstations/"+Uri.EscapeDataString(id)+"/graphics");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapGet("/api/workstations/{id}/pairings",async(HttpContext ctx,string id)=>{
        if(!ctx.Request.IsHttps&&ctx.Features.Get<EndpointIdentity>()?.Kind!="serve")return Results.Json(new{error="Use HTTPS to pair a client."},statusCode:403);
        var r=await appliance.Agent.GetAsync("/workstations/"+Uri.EscapeDataString(id)+"/pairings");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);
    });
    app.MapPost("/api/workstations/{id}/pair",async(HttpContext ctx,string id,StationPairRequest request)=>{
        if(!ctx.Request.IsHttps&&ctx.Features.Get<EndpointIdentity>()?.Kind!="serve")return Results.Json(new{error="Use HTTPS to pair a client."},statusCode:403);
        var r=await appliance.Agent.PostAsJsonAsync("/workstations/"+Uri.EscapeDataString(id)+"/pair",request);return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);
    });
    app.MapPost("/workstations/stream",async(HttpContext ctx)=>{
        var form=await ctx.Request.ReadFormAsync();var r=await appliance.Agent.PostAsync("/workstations/"+Uri.EscapeDataString(form["id"].ToString())+"/stream",null);
        var error=r.IsSuccessStatusCode?null:(await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();return Results.Redirect("/workstations"+(error==null?"":"?error="+Uri.EscapeDataString(error)));
    });
    app.MapPost("/api/workstations/{id}/stream",async(string id)=>{
        using var r=await appliance.Agent.PostAsync("/workstations/"+Uri.EscapeDataString(id)+"/stream",null);
        return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);
    });
    app.MapPost("/api/workstations/{id}/stream/restart",async(string id)=>{var r=await appliance.Agent.PostAsync("/workstations/"+Uri.EscapeDataString(id)+"/stream/restart",null);return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapGet("/api/workstations/{id}/launcher",async Task<IResult>(HttpContext ctx,string id,string platform)=>{
        var stations=WorkstationView.Build(await profileManager.State(),[]);
        if(!stations.Any(s=>s.Workload.Id==id))return Results.NotFound();
        try{var streams=await appliance.Agent.GetFromJsonAsync<StationStreamStatus[]>("/workstations")??[];var file=StationLauncher.Create(ctx.Request.Host.Host,platform,streams.SingleOrDefault(s=>s.Id==id)?.Port??47989);return Results.File(System.Text.Encoding.UTF8.GetBytes(file.Text),"application/octet-stream",file.Name);}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}
    });
    app.MapGet("/api/gpu-power",async()=>{var r=await appliance.Agent.GetAsync("/gpu-power");return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);});
    app.MapPost("/api/gpu-power",async(GpuPowerRequest request)=> {
        var r=await appliance.Agent.PostAsJsonAsync("/gpu-power",request);
        return Results.Content(await r.Content.ReadAsStringAsync(),"application/json",statusCode:(int)r.StatusCode);
    });
    app.MapPost("/gpus/power/save",async(HttpContext ctx)=> {
        var f=await ctx.Request.ReadFormAsync();double? watts=null;
        if(f["reset"]!="true") {
            if(!double.TryParse(f["watts"],System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value)||!double.IsFinite(value))return Results.Redirect("/gpus/power?error=Enter+a+valid+power+limit.");
            watts=value;
        }
        var r=await appliance.Agent.PostAsJsonAsync("/gpu-power",new GpuPowerRequest(f["pci"].ToString(),f["identity"].ToString(),watts,f["sameType"]=="true"));
        if(r.IsSuccessStatusCode)return Results.Redirect("/gpus/power?saved=true");
        var message="Could not change the power limit.";
        try{message=JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString()??message;}catch{}
        return Results.Redirect("/gpus/power?error="+Uri.EscapeDataString(message));
    });
    app.MapGet("/health",()=>Results.Json(new { status = "ok" }));
    app.MapGet("/api/status",()=>Results.Json(new { mode = appliance.Installer ? "Installer" : "Installed", bootId=appliance.BootId }));
    app.MapPost("/api/bootstrap",(ApiBootstrapRequest request)=> {
        var result=auth.Login("xur",request.Token ?? "");
        return result.Session is { } session ? Results.Json(new { accessToken=session, tokenType="Bearer", expiresIn=28800, setupRequired=true })
            : Results.Json(new { error=result.Status==503 ? "Setup is starting" : result.Status==429 ? "Wait 30 seconds before retrying" : "Invalid token" },statusCode:result.Status);
    });
    void SetSession(HttpContext ctx,string session)=>BrowserSecurity.SetSession(ctx,session,persistent:auth.AccountConfigured);
    app.MapGet("/auth/login-token",(HttpContext ctx,IAntiforgery antiforgery)=> {
        var tokens=antiforgery.GetAndStoreTokens(ctx);
        return Results.Json(new {requestToken=tokens.RequestToken,fieldName=tokens.FormFieldName,signedIn=ctx.User.Identity?.IsAuthenticated==true});
    });
    app.MapPost("/auth/login",async (HttpContext ctx) => {
        var form=await ctx.Request.ReadFormAsync();
        var result=auth.AccountConfigured ? auth.PasswordLogin(form["username"].ToString(),form["password"].ToString(),persistent:true) : auth.Login("xur",form["code"].ToString());
        var json=ctx.Request.Headers.Accept.ToString().Contains("application/json",StringComparison.OrdinalIgnoreCase);
        if(result.Session==null)return json
            ? Results.Json(new {error=result.Status==429?"Too many attempts. Wait 30 seconds.":auth.AccountConfigured?"Invalid username or password.":"Invalid access code."},statusCode:result.Status)
            : Results.Redirect("/login?error="+(result.Status==429?"limited":"invalid"));
        SetSession(ctx,result.Session);
        var redirectTo=auth.AccountConfigured?"/":"/setup-account";
        return json ? Results.Json(new {signedIn=true,redirectTo}) : Results.Redirect(redirectTo);
    });
    app.MapPost("/auth/setup",async(HttpContext ctx)=> {
        var form=await ctx.Request.ReadFormAsync();
        var result=auth.CreateAccount(ctx.Items["setupSession"] as string,form["username"].ToString(),form["password"].ToString(),persistent:true);
        if(result.Session==null)return Results.Redirect("/setup-account?error="+Uri.EscapeDataString(result.Error ?? "Could not create account."));
        SetSession(ctx,result.Session);CompleteAccountSetup();return Results.Redirect("/");
    });
    app.MapPost("/api/auth/setup",(HttpContext ctx,ApiAccountRequest request)=> {
        var result=auth.CreateAccount(ctx.Items["setupSession"] as string,request.Username ?? "",request.Password ?? "");
        if(result.Session==null)return Results.Json(new {error=result.Error},statusCode:result.Status);
        CompleteAccountSetup();return Results.Json(new {accessToken=result.Session,tokenType="Bearer",expiresIn=28800,setupRequired=false});
    });
    void CompleteAccountSetup()=>AccountSetupCompletion.Run(identityDirectory,LocalConsole.Refresh,
        (message,error)=>app.Logger.LogWarning(error,"{Message}",message));
    app.MapPost("/api/auth/login",(ApiAccountRequest request)=> {
        var result=auth.PasswordLogin(request.Username ?? "",request.Password ?? "");
        return result.Session is { } session ? Results.Json(new {accessToken=session,tokenType="Bearer",expiresIn=28800,setupRequired=false})
            : Results.Json(new {error=result.Status==429?"Wait 30 seconds before retrying":"Invalid username or password"},statusCode:result.Status);
    });
    app.MapPost("/auth/logout",(HttpContext ctx)=> {
        var cookie=ctx.Request.Cookies["xur.session"];
        studioProxy.Revoke(cookie);
        ctx.Response.Cookies.Delete("xur.session",new CookieOptions {Path="/"});
        if(cookie!=null)ctx.Response.OnCompleted(()=>{sessions.End(cookie);return Task.CompletedTask;});
        return Results.Redirect("/login");
    });
    app.MapGet("/api/diagnostics/display",async()=> {
        System.Text.Json.Nodes.JsonObject report;
        try {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            report=System.Text.Json.Nodes.JsonNode.Parse(await appliance.Agent.GetStringAsync("/diagnostics/display",timeout.Token)) as System.Text.Json.Nodes.JsonObject ?? throw new JsonException("Invalid display diagnostic response");
        }
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException) {
            report=new() { ["summary"]="Display information is unavailable. Application logs are included.", ["inventory"]=new System.Text.Json.Nodes.JsonArray(), ["displayError"]=Redaction.Logs(e.Message) };
        }
        report["controlBundle"]=ApplicationIdentity.Id;
        report["mode"]=appliance.Installer?"Installer":"Installed";
        report["applicationLogs"]=await diagnosticLogs.Read();
        return Results.Json(report);
    });
    app.MapGet("/api/system",async()=>await appliance.Agent.GetFromJsonAsync<SystemSnapshot>("/system"));
    app.MapPost("/runtime/action",async(HttpContext ctx)=> {
        if(appliance.Installer)return Results.Conflict();
        var form=await ctx.Request.ReadFormAsync();
        var result=await appliance.Agent.PostAsJsonAsync("/runtime/action",new ServiceAction(form["name"].ToString(),form["action"].ToString()));
        return result.IsSuccessStatusCode ? Results.Redirect("/") : Results.Content(await result.Content.ReadAsStringAsync(),"application/json",statusCode:(int)result.StatusCode);
    });
    app.MapGet("/api/disks",async()=> await appliance.Agent.GetFromJsonAsync<Inventory>("/disks"));
    app.MapGet("/api/logs",async()=> Results.Text(await diagnosticLogs.Read()));
    app.MapGet("/setup-account/logs",async()=> Results.File(System.Text.Encoding.UTF8.GetBytes(await diagnosticLogs.Read()),"text/plain; charset=utf-8","xur-setup-logs.txt"));
    app.MapPost("/tailscale/start",async (HttpContext ctx)=> {
        if(!auth.AuthorizedBrowser(ctx.Request.Cookies["xur.session"])) return Results.StatusCode(403);
        await appliance.StartWebLogin(); return Results.Redirect("/tailscale");
    });
    app.MapPost("/tailscale/confirm",async()=> { await appliance.ConfirmAdmin(); return Results.Redirect("/tailscale"); });
    app.MapReboot(appliance.Agent,appliance.BootId);
    app.MapDisplayPower(appliance.Agent);
    app.MapGet("/local/console-frame",(HttpContext ctx,int? columns,int? rows)=>{
        var frame=LocalConsole.ExportFrame(columns??100,rows??40,out var sleeping);
        ctx.Response.Headers["X-Xur-Console-Power"]=sleeping?"off":"on";
        return Results.Text(frame,"text/plain; charset=utf-8");
    });
    app.MapGet("/local/status",()=>Results.Text(JsonSerializer.Serialize(new { urls=appliance.Urls(),tailscale=appliance.TailscaleState, diskWrites="ApprovalRequired",installer=appliance.Installer })));
    app.MapGet("/local/console-home",()=>Results.Text(LocalConsole.Home()));
    app.MapGet("/local/network",()=>Results.Json(appliance.Network()));
    app.MapGet("/local/login",()=>Results.Text(appliance.Installer ? "Complete device installation with xur setup. Account creation follows reboot." : auth.AccountConfigured ? "User: "+auth.Username+"\nSign in with your username and password." : "Access code: "+auth.DisplayCode+"\nOpen the web manager to create the required administrator account."));
    app.MapGet("/local/tailscale",()=>Results.Json(new { state=appliance.TailscaleState, url=appliance.TailUrl }));
    app.MapGet("/local/hardware",async()=>Results.Text(await appliance.Agent.GetStringAsync("/hardware")));
    app.MapGet("/local/logs",async()=>Results.Text(await diagnosticLogs.Read()));
    app.MapPost("/local/qr",async Task<IResult>()=>await appliance.StartQr()?Results.Text("Real QR enrollment started on local and serial consoles"):Results.Conflict(new{error=appliance.EnrollmentError}));
    app.MapGet("/local/update-all",async Task<IResult>()=> {
        if(appliance.Installer)return Results.Conflict();
        using var result=await appliance.Agent.GetAsync("/update-all");
        return Results.Content(await result.Content.ReadAsStringAsync(),"application/json",statusCode:(int)result.StatusCode);
    });
    app.MapPost("/local/update-all/start",async Task<IResult>()=> {
        if(appliance.Installer)return Results.Conflict();
        using var result=await appliance.Agent.PostAsync("/update-all",null);
        return Results.Content(await result.Content.ReadAsStringAsync(),"application/json",statusCode:(int)result.StatusCode);
    });
    app.MapPost("/local/{action}",async(string action)=>{ if(action is not ("reboot" or "poweroff")) return Results.BadRequest(); return Results.StatusCode((int)(await appliance.Agent.PostAsync("/power/"+action,null)).StatusCode); });
    if(!appliance.Installer)
    {
        live.Register(appliance,profileManager,unslothServe,studioSession);
        app.RefreshAfterChanges(live);
        app.MapHttpPerformance(httpStore,httpMetrics,live:live);
        app.MapTraceDiagnostics(appliance.Agent, gatewayClient);
    }
    app.MapProfiles(appliance,profileManager,catalog);
    links?.MapLocal(app);
    links?.MapManagement(app);
    app.MapNetworkShares(appliance);
    app.MapRobotProxy(appliance);
    app.MapUpdates(appliance);
    app.MapNetworkSettings(appliance);
    app.MapConsoleSetup(appliance);
    app.MapModelLab(appliance,profileManager,gatewayData,gatewayClient,maintenance,live);
    app.Map("/inference/{**path}",async(HttpContext c,string? path)=> {
        if(appliance.Installer){c.Response.StatusCode=409;return;}
        if(c.Request.Method=="GET" && path is {} routePath && routePath.TrimEnd('/').IndexOf('/')<0)
        {
            var route=routePath.TrimEnd('/');
            var state=await profileManager.State();
            if(state.Active?.Workloads.FirstOrDefault(w=>w.Route==route && w.Recipe.Engine=="audio.cpp") is {} audio)
            {
                if(!c.Request.Path.Value!.EndsWith('/')){c.Response.Redirect(c.Request.Path+"/"+c.Request.QueryString);return;}
                await AudioCppProxy.ForwardPage(c,gatewayData,route+"/",audio.Id);return;
            }
        }
        await StreamProxy.Forward(c,gatewayData,"http://localhost/"+(path??"")+c.Request.QueryString);
    });
    app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
    if(!appliance.Installer){var tokenPath=Path.Combine(identityDirectory,"bootstrap-token");auth.Initialize(!auth.AccountConfigured&&File.Exists(tokenPath)?File.ReadAllText(tokenPath).Trim():null);}
    using var setupClient=LocalClient.Create(socket);
    var consoleMenu=new ConsoleMaintenance(appliance.Agent,appliance.Installer,setupClient:setupClient);
    void ShowConsoleMenu(){if(consoleMenu.Closed)LocalConsole.Status(appliance,auth,restoreSelection:true);else LocalConsole.OpenMaintenance(consoleMenu.Screen);}
    async Task RefreshConsoleProfile()
    {
        if(appliance.Installer)return;
        try{LocalConsole.SetProfile(await profileManager.ConsoleProfileName(profileAccess));}
        catch{LocalConsole.SetProfile(null);}
    }
    var networkRefreshGate=new SemaphoreSlim(1,1);
    bool consoleReady=false;
    app.MapGet("/local/diagnostics/console",async Task<IResult>()=>{
        if(!appliance.Installer || !consoleReady)return Results.StatusCode(503);
        await networkRefreshGate.WaitAsync();
        try{return Results.Json(LocalConsole.DiagnosticSnapshot());}finally{networkRefreshGate.Release();}
    });
    app.MapPost("/local/diagnostics/console/action",async Task<IResult>(ConsoleDiagnosticAction action)=>{
        if(!appliance.Installer || !consoleReady)return Results.StatusCode(503);
        await networkRefreshGate.WaitAsync();
        try{return await ConsoleDiagnosticSession.Act(action,LocalConsole.DiagnosticSnapshot,LocalConsole.ConsumeDiagnosticRevision,
            option=>DispatchConsoleKey((char)option),async text=>{LocalConsole.ClearText();await consoleMenu.Submit(text);ShowConsoleMenu();});}
        finally{networkRefreshGate.Release();}
    });
    await app.StartAsync();
    var certificateMaintenance = tailnetHttp3.MaintainCertificate(app.Lifetime.ApplicationStopping);
    var linkMaintenance = linkRegistry?.CheckGrants(app.Lifetime.ApplicationStopping);
    var modelSync = t3Models?.Watch(async stop=>auth.AccountConfigured &&
        (await appliance.Agent.GetFromJsonAsync<T3CodeStatus>("/t3-code/status",stop))?.State=="Running",
        app.Lifetime.ApplicationStopping, async stop=>auth.AccountConfigured &&
        await appliance.Agent.GetFromJsonAsync<T3OsStatus>("/t3os/status",stop) is { Running:true, Enabled:true, Operation:null });
    await using var switcher=new ProfileSwitcherBroker(profileManager,async(uid,cancellation)=> {
        using var response=await runtimeClient.GetAsync("/profile-switcher/session/"+uid,cancellation);
        if(response.StatusCode==System.Net.HttpStatusCode.NotFound)return null;
        response.EnsureSuccessStatusCode();return await response.Content.ReadFromJsonAsync<ProfileSwitcherSession>(cancellation);
    },maintenance.Enter,maintenance.Exit,profileAccess,async(actor,request,cancellation)=>{
        using var response=request.Action=="display-state"
            ?await runtimeClient.GetAsync("/displays?workstation="+Uri.EscapeDataString(actor.WorkloadId),cancellation)
            :await runtimeClient.PostAsJsonAsync(request.Action=="display-wake"?"/displays/wake":"/displays/power",
                request.Action=="display-wake"?(object)new DisplayWakeRequest(actor.WorkloadId):new DisplayPowerRequest(request.Id??"",request.Action=="display-off"?"off":"on",actor.WorkloadId),cancellation);
        var data=await response.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException(data.TryGetProperty("error",out var error)?error.GetString():"CEC request failed.");
        return data;
    });
    if(!appliance.Installer)switcher.Start(ProfileSwitcherTransport.SocketPath(appliance.RunDirectory),app.Lifetime.ApplicationStopping);
    if(!appliance.Installer && !File.Exists(ApplicationMaintenance.Marker))
    {
        if(profileManager.Transfer is {Busy:true})_=profileManager.RecoverStorage(appliance.Agent,app.Lifetime.ApplicationStopping);
        else await profileManager.Resume(automatic:true);
    }
    if(!appliance.Installer)_=Task.Run(()=>profileManager.WatchModels(app.Lifetime.ApplicationStopping));
    File.SetUnixFileMode(socket,UnixFileMode.UserRead|UnixFileMode.UserWrite);
    if(!appliance.Installer){File.SetUnixFileMode(serveSocket,UnixFileMode.UserRead|UnixFileMode.UserWrite);File.SetUnixFileMode(unslothSocket,UnixFileMode.UserRead|UnixFileMode.UserWrite);}
    await RefreshConsoleProfile();
    await LocalConsole.Start(appliance,auth);
    app.Lifetime.ApplicationStopping.Register(LocalConsole.Stop);
    if(appliance.Installer){await consoleMenu.Open("setup");ShowConsoleMenu();}
    else if(await profileManager.RestoreThinClients(appliance.Agent,profileAccess,app.Lifetime.ApplicationStopping))
    {await consoleMenu.Open("thin-clients");ShowConsoleMenu();}
    consoleReady=true;
    async Task RefreshNetworkConsole()
    {
        if(!await networkRefreshGate.WaitAsync(0))return;
        try
        {
            LocalConsole.Refresh();
            if(LocalConsole.ViewingMaintenance){await consoleMenu.Refresh();LocalConsole.OpenMaintenance(consoleMenu.Screen,refreshOnly:true);}
        }
        catch{ /* A transient hot-plug failure must not stop later address updates. */ }
        finally{networkRefreshGate.Release();}
    }
    System.Net.NetworkInformation.NetworkAddressChangedEventHandler addressChanged=(_,_)=>_ = Task.Run(RefreshNetworkConsole);
    System.Net.NetworkInformation.NetworkAvailabilityChangedEventHandler availabilityChanged=(_,_)=>_ = Task.Run(RefreshNetworkConsole);
    System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=addressChanged;
    System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged+=availabilityChanged;
    app.Lifetime.ApplicationStopping.Register(()=>{
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=addressChanged;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged-=availabilityChanged;
    });
    async Task DispatchConsoleKey(char key)
    {
        if(LocalConsole.ViewingMaintenance)
        {
            switch(consoleMenu.Screen.Options.FirstOrDefault(o=>o.Enabled&&o.Key==key)?.Command)
            {
                case "logs":LocalConsole.UpdateLogs(await diagnosticLogs.Read(console:true));LocalConsole.OpenLogs();return;
                case "qr":
                    if(!await appliance.StartQr()){await consoleMenu.Open("computer-name",parent:"network-login");ShowConsoleMenu();}
                    return;
                default:await consoleMenu.Select(key);ShowConsoleMenu();return;
            }
        }
        if(key=='0'){if(!LocalConsole.ReturnToSection())LocalConsole.Status(appliance,auth);return;}
        if(!LocalConsole.IsRootKey(key,appliance.Installer))return;
        if(ConsoleMaintenance.RootView(key) is {} view)
        {await consoleMenu.Open(view);ShowConsoleMenu();return;}
        switch(key)
        {
            case '4':LocalConsole.Show("Hardware",await appliance.Agent.GetStringAsync("/hardware"));break;
            case '5':LocalConsole.UpdateLogs(await diagnosticLogs.Read(console:true));LocalConsole.OpenLogs();break;
        }
    }
    // Call while holding the same gate for keyboard, serial and gamepad input.
    async Task<bool> WakeConsoleDisplays()
    {
        try{using var response=await appliance.Agent.PostAsJsonAsync("/displays/wake",new DisplayWakeRequest(ConsoleOnly:true));
            var result=response.IsSuccessStatusCode?await response.Content.ReadFromJsonAsync<DisplayPowerResult>():null;
            return result?.ConsumeInput==true||result?.Woken>0;}
        catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){return false;}
    }
    async Task HandleConsoleInput(bool plain,string? line,ConsoleKeyAction action,char? typed,bool logTerminal,string trigger="console-keyboard")
    {
        try
        {
            consoleMenu.ProfileTrigger=trigger;
            if(plain||typed.HasValue||action!=ConsoleKeyAction.None)
            {
                var cecWake=await WakeConsoleDisplays();
                if(LocalConsole.ConsumeWakeInput(plain,typed,action)||cecWake)return;
            }
            LocalConsole.ConsumeDiagnosticRevision();
            char? key;
            if(plain)
            {
                if(LocalConsole.EditingText){if(line=="/cancel")await consoleMenu.Select('0');else await consoleMenu.Submit(line!);ShowConsoleMenu();return;}
                key=LocalConsole.SelectLine(line!);
            }
            else
            {
                if(logTerminal)
                {
                    if(action is ConsoleKeyAction.Enter or ConsoleKeyAction.Back){LocalConsole.Status(appliance,auth);await Processes.Run("chvt",["3"]);}
                    else if(action is ConsoleKeyAction.PageDown or ConsoleKeyAction.PageUp)LocalConsole.Page(action==ConsoleKeyAction.PageDown?1:-1);
                    return;
                }
                if(LocalConsole.EditingText)
                {
                    if(action==ConsoleKeyAction.Enter){var value=LocalConsole.TextValue;LocalConsole.ClearText();await consoleMenu.Submit(value);ShowConsoleMenu();}
                    else if(action==ConsoleKeyAction.Back && typed==null){await consoleMenu.Select('0');ShowConsoleMenu();}
                    else if(typed.HasValue)LocalConsole.EditText(typed.Value);
                    return;
                }
                if(action==ConsoleKeyAction.None)return;
                key=LocalConsole.Navigate(action);
            }
            // Page keys are distinct from selecting an option whose internal key is n or p.
            if(action is ConsoleKeyAction.PageDown or ConsoleKeyAction.PageUp || (plain && LocalConsole.Command(line!) is 'n' or 'p'))
                LocalConsole.Page(key=='n'?1:-1);
            else if(key.HasValue)await DispatchConsoleKey(key.Value);
        }
        catch{LocalConsole.Show("Action unavailable","Press Esc / B / 0 to return to the menu and retry.");}
    }
    async Task Input(TextReader input, bool logTerminal)
    {
        var keys=new ConsoleKeyReader();var buffer=new char[1];Task<int>? read=null;
        bool plain=Environment.GetEnvironmentVariable("XUR_CONSOLE")=="stdio";
        while(!app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            string? line=null;ConsoleKeyAction action=ConsoleKeyAction.None;char? typed=null;
            // Never hold the console gate while waiting for a physical keystroke.
            if(plain){line=await input.ReadLineAsync();if(line==null)break;}
            else
            {
                read??=input.ReadAsync(buffer,0,1);
                if(keys.AwaitingEscape && await Task.WhenAny(read,Task.Delay(100))!=read)action=keys.FlushEscape();
                else
                {
                    if(await read==0)break;
                    read=null;var escaped=keys.InEscapeSequence || buffer[0]=='\x1b';action=keys.Read(buffer[0]);if(!escaped)typed=buffer[0];
                }
            }
            await networkRefreshGate.WaitAsync();
            try{await HandleConsoleInput(plain,line,action,typed,logTerminal);}
            finally{networkRefreshGate.Release();}
        }
    }
    if(Environment.GetEnvironmentVariable("XUR_CONSOLE") == "stdio") _ = Task.Run(()=>Input(Console.In,false));
    else
    {
        foreach(var path in new[]{"/dev/tty3","/dev/ttyS0","/dev/tty2"}) _ = Task.Run(async()=>{
            try { using var input = new StreamReader(LocalConsole.OpenDevice(path,FileAccess.Read)); await Input(input,path=="/dev/tty2"); } catch { }
        });
        _ = Task.Run(async()=>{
            using var gamepads=new ConsoleGamepadInput(textContext:()=>LocalConsole.GamepadTextContext,clearPreview:()=>LocalConsole.SetControllerPreview(null));
            await gamepads.Run(async(input,logTerminal)=>{
                if(input.Activity)
                {
                    var cecWake=await WakeConsoleDisplays();
                    if(LocalConsole.Wake()||cecWake){LocalConsole.SetControllerPreview(null);return true;}
                }
                LocalConsole.ApplyControllerInput(input);
                if(input.Action!=ConsoleKeyAction.None)await HandleConsoleInput(false,null,input.Action,null,logTerminal,"console-controller");
                return false;
            },networkRefreshGate,app.Lifetime.ApplicationStopping);
        });
    }
    _ = Task.Run(async()=>{
        while(!app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            await Task.Delay(500);
            if(!await networkRefreshGate.WaitAsync(0))continue;
            try{
                if(LocalConsole.ViewingMaintenance&&(consoleMenu.Screen.Id=="wifi-scanning" || consoleMenu.StartingClient))
                {await consoleMenu.Refresh();LocalConsole.OpenMaintenance(consoleMenu.Screen,refreshOnly:true);}
                LocalConsole.Refresh();
            }catch{ /* Retry on the next tick, including during link changes. */ }
            finally{networkRefreshGate.Release();}
        }
    });
    // The local console and proxy maintenance are always subscribers. Manager
    // tabs join these reads, including the initial server-rendered notice.
    if(!appliance.Installer)
    {
        _ = Task.Run(async()=>{
            await foreach(var frame in live.Watch("notice",app.Lifetime.ApplicationStopping))
                if(frame.Value is UpdateNotice notice)LocalConsole.UpdateWindow(notice.Window);
        });
        _ = Task.Run(async()=>{
            // Repair the separate workload proxy after tailscaled/control restarts.
            await foreach(var _ in live.Watch("unsloth",app.Lifetime.ApplicationStopping)) { }
        });
    }
    // Network enrollment must not wait behind journal or update requests.
    if(!appliance.Installer)_ = Task.Run(async()=>{
        while(!app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            await appliance.RefreshTailscale();
            try{LocalConsole.Refresh();}catch{}
            await Task.Delay(appliance.TailscaleState=="Running"?3000:1000);
        }
    });
    _ = Task.Run(async()=>{
        while(!app.Lifetime.ApplicationStopping.IsCancellationRequested)
        {
            await Task.Delay(5000);
            await RefreshConsoleProfile();
            if(!await networkRefreshGate.WaitAsync(0))continue;
            try{if(LocalConsole.ViewingMaintenance)
            {
                await consoleMenu.Refresh();
                LocalConsole.OpenMaintenance(consoleMenu.Screen,refreshOnly:true);
            }}catch{ /* Keep subsequent refreshes alive after a temporary agent failure. */ }
            finally{networkRefreshGate.Release();}
            try { LocalConsole.UpdateLogs(await diagnosticLogs.Read(console:true)); } catch { }
        }
    });
    // Stopping callbacks run in reverse order. Pause before the host starts
    // closing the connections that carry the browser's checkpoint.
    var shutdown = app.WaitForShutdownAsync();
    using var pause = app.Lifetime.ApplicationStopping.Register(sessions.Pause);
    await shutdown;
    await certificateMaintenance;
    if (linkMaintenance != null) await linkMaintenance;
    if (modelSync != null) await modelSync;
}
record EndpointIdentity(string Kind);
record ApiBootstrapRequest(string? Token);

record ApiAccountRequest(string? Username,string? Password);
