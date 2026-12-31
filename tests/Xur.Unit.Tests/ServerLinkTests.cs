using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static partial class StreamingClientTests
{
    static async Task Protocol(string root, Workload workload, Action<bool,string> check)
    {
        var clock = new Clock();
        var ports = new Dictionary<string,int>();
        var servers = new List<WebApplication>();
        var certificates = new List<X509Certificate2>();
        var approvals = new List<LinkApproval>();
        Action? beforeLinkRequest = null;
        using var manager = LocalTls.Load(root);
        string SocketPath(int number) => Path.GetFullPath(".build/evidence/links-" + Environment.ProcessId + "-" + number + ".sock");
        static string Address(int number) => "192.168.2." + number;
        static string Id() => Guid.NewGuid().ToString("N");
        static async Task<bool> Refused(Func<Task> action)
        {
            try { await action(); return false; }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException) { return true; }
        }

        // The routing shim gives each loopback socket a distinct LAN address.
        // Use the production TLS handshakes, protocol and local launch endpoints.
        LinkTransport Transport(int source, X509Certificate2 certificate) => new(certificate, async (connection,ct) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0." + source),0));
                await socket.ConnectAsync(IPAddress.Loopback,ports[connection.DnsEndPoint.Host],ct);
                return new NetworkStream(socket,ownsSocket:true);
            }
            catch { socket.Dispose(); throw; }
        });

        async Task<LinkRegistry> Machine(int number, string? localAddress = null)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root,number.ToString())).FullName;
            var cert = LocalTls.Load(folder,links:true);
            certificates.Add(cert);
            var transport = Transport(number,cert);
            var registry = new LinkRegistry(folder,"Server "+number,transport,clock,()=>[localAddress??Address(number)]);
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Loopback,0,c=>transport.Listen(c,manager));
                k.ListenUnixSocket(SocketPath(number));
            });
            var app=builder.Build();
            servers.Add(app);
            app.Use(async (context,next) =>
            {
                if (context.Connection.RemoteIpAddress is {} ip)
                {
                    context.Connection.RemoteIpAddress=IPAddress.Parse(Address(ip.GetAddressBytes()[3]));
                    if (context.Request.Path.StartsWithSegments("/local")) { context.Response.StatusCode=404; return; }
                    if (context.Request.Path == LinkTransport.Path) beforeLinkRequest?.Invoke();
                }
                await next();
            });
            var agent=new HttpClient(new Agent(approvals)){BaseAddress=new Uri("http://localhost")};
            app.Lifetime.ApplicationStopped.Register(agent.Dispose);
            var endpoints = new LinkEndpoints(registry,agent);
            endpoints.UseProtocol(app,()=>true);
            endpoints.MapLocal(app);
            endpoints.MapManagement(app);
            app.MapGet("/admin",()=>"manager");
            await app.StartAsync();
            ports[Address(number)]=new Uri(app.Urls.Single(u=>u.StartsWith("https:"))).Port;
            return registry;
        }

        try
        {
            var other=await Machine(1);
            var seat=await Machine(2);
            var host=await Machine(3);
            var translated=await Machine(4,"10.0.0.4");
            var share=new LinkPolicy(true);
            var receive=new LinkPolicy();
            var wrongAddress=false;
            try {host.Invite(Address(2),share);} catch(InvalidOperationException){wrongAddress=true;}
            check(wrongAddress,"An invitation can only advertise a local private address");
            var stale=host.Invite(Address(3),share);
            clock.Now=clock.Now.AddMinutes(10);
            check(await Refused(()=>seat.Connect(stale,receive,default)),"Ten-minute invitations expire");
            string Invite()=>host.Invite(Address(3),share);
            var replaced=Invite();
            var code=Invite();
            check(await Refused(()=>seat.Connect(replaced,receive,default)) &&
                await Refused(()=>host.Connect(code,receive,default)),"Replaced and self invitations fail");
            check(await Refused(()=>translated.Connect(code,receive,default)) && host.Links.Length==0 && translated.Links.Length==0,
                "A translated source address cannot finalize a grant");
            var calls=0;
            var persistedEarly=false;
            beforeLinkRequest=()=>
            {
                if (++calls!=2) return;
                persistedEarly=host.Links.Length!=0 || seat.Links.Length!=0;
                clock.Now=clock.Now.AddMinutes(10);
            };
            check(await Refused(()=>seat.Connect(Invite(),share,default)) && calls==2 && !persistedEarly &&
                host.Links.Length==0 && seat.Links.Length==0,"Expiry during confirmation leaves no provisional grants on either server");
            beforeLinkRequest=null;

            using var hostManager=LocalClient.Create(SocketPath(3));
            using var clientManager=LocalClient.Create(SocketPath(2));
            using var inviteResponse=await hostManager.PostAsync("/links/invite",new FormUrlEncodedContent(
                [new("address",Address(3)),new("moonlight","true"),new("months","3")]));
            code=(await inviteResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("invitation").GetString()!;
            using var connected=await clientManager.PostAsync("/links/manage",new FormUrlEncodedContent(
                [new("action","connect"),new("invitation",code)]));
            check(connected.StatusCode==HttpStatusCode.Redirect && connected.Headers.Location?.OriginalString=="/links",
                "The manager forms create and redeem a direct invitation with independent policies");
            check(await Refused(()=>other.Connect(code,receive,default)),"A second identity cannot replay an invitation");
            var local=seat.Links.Single();
            var remote=host.Links.Single();
            var path=root+"/2/links.json";
            check(File.GetUnixFileMode(path)==(UnixFileMode.UserRead|UnixFileMode.UserWrite) &&
                !File.ReadAllText(path).Contains(code.Split('.')[2]) && local.Id==remote.RemoteId && remote.Id==local.RemoteId &&
                local.Id!=remote.Id && local.Expires()==clock.Now.AddMonths(3) && !local.Options.ShareMoonlight,
                "Both ends store independent private grants without the invitation secret and default to three calendar months");
            using var reopened=LocalTls.Load(root+"/2",links:true);
            var seatTransport=Transport(2,reopened);
            var call=new LinkRequest("status",remote.Id);
            check(await seatTransport.Send<bool>(local.Peer,call,default) &&
                await Refused(()=>seatTransport.Send<bool>(local.Peer with{Certificate=new string('1',64)},call,default)) &&
                await Refused(()=>Transport(2,certificates[0]).Send<bool>(local.Peer,call,default)) &&
                await Refused(()=>Transport(1,reopened).Send<bool>(local.Peer,call,default)) &&
                await Refused(()=>seatTransport.Send<bool>(local.Peer,call with{Action="members"},default)),
                "Reloaded identities work, while a wrong server pin, client certificate, source address or unsupported operation fails closed");

            HttpClient DirectClient(bool link, X509Certificate2? identity=null)
            {
                var pin=(link?certificates[2]:manager).GetCertHashString(HashAlgorithmName.SHA256);
                var handler=new HttpClientHandler{UseProxy=false,ServerCertificateCustomValidationCallback=(_,cert,_,_)=>
                    cert?.GetCertHashString(HashAlgorithmName.SHA256)==pin};
                if(identity!=null)handler.ClientCertificates.Add(identity);
                var http=new HttpClient(handler){BaseAddress=new Uri("https://127.0.0.1:"+ports[Address(3)])};
                if(link) http.DefaultRequestHeaders.Host=LinkTransport.Host;
                return http;
            }
            using var noCertificate=DirectClient(true);
            using var browser=DirectClient(false);
            using var machine=DirectClient(true,reopened);
            async Task NoCertificate()
            {
                using var response=await noCertificate.PostAsJsonAsync(LinkTransport.Path,call);
                response.EnsureSuccessStatusCode();
            }
            check(await Refused(NoCertificate) && (await browser.PostAsJsonAsync(LinkTransport.Path,call)).StatusCode==HttpStatusCode.Forbidden &&
                (await machine.GetAsync("/admin")).StatusCode==HttpStatusCode.Forbidden && await browser.GetStringAsync("/admin")=="manager",
                "Only mTLS can access the link protocol and link connections cannot reach the ordinary manager");

            await seat.Connect(other.Invite(Address(1),new(true,0)),new(true,0),default);
            var publicDirectory=await clientManager.GetStringAsync("/api/links");
            var directory=JsonSerializer.Deserialize<LinkedServer[]>(
                JsonSerializer.Deserialize<JsonElement>(publicDirectory).GetProperty("servers"), JsonSerializerOptions.Web)!;
            check(directory.Length==2 && directory.All(s=>s.State=="Online") &&
                !publicDirectory.Contains(local.Peer.Certificate) && !publicDirectory.Contains(local.RemoteId) &&
                (await host.Directory(default)) is [{State:"Private", Desktops.Length:0}] &&
                (await other.Directory(default)).Length==1,
                "Inventory is direct, non-transitive and filtered by each host's own Moonlight permission");
            check(await Refused(()=>host.Request<bool>(remote,"pair",default,"7","1234")) &&
                await Refused(()=>host.Request<bool>(remote,"started",default,"7")) && approvals.Count==0,
                "The reverse direction cannot approve pairings or extend the timer without a grant");
            await servers[0].StopAsync();
            var remaining=await seat.Directory(default,measureLatency:true);
            check(remaining.Single(s=>s.State=="Online").RoundTripMs>0 &&
                remaining.Single(s=>s.State=="Unreachable").RoundTripMs==null &&
                (await host.Directory(default,measureLatency:true)) is [{State:"Private", RoundTripMs:>0}] &&
                directory.All(s=>s.RoundTripMs==null) && seat.Links.All(l=>l.LastUsed==null) && host.Links.Single().LastUsed==null,
                "Only the link map measures reachable peers, including private ones, without extending inactivity");
            var probeCalls=0;
            beforeLinkRequest=()=>{if(++probeCalls==2) throw new IOException("Status unavailable");};
            var partial=await host.Directory(default,measureLatency:true);
            beforeLinkRequest=null;
            check(probeCalls==2 && partial is [{State:"Private", RoundTripMs:null}],
                "A failed status probe preserves a successful inventory without inventing a latency");
            clock.Now=clock.Now.AddMonths(2);
            var target=new MoonlightSettings(NodeId:local.Id,StationId:"7");
            Task Launch(Commands commands)=>new StreamingClientRuntime(commands.Run,()=>LocalClient.Create(SocketPath(2)))
                .Launch(workload with{Moonlight=target},Gpu,Account(workload));
            var fake=new Commands{FailAt="start"};
            check(await Refused(()=>Launch(fake)) && seat.Active(local.Id)!.LastUsed==null && host.Active(remote.Id)!.LastUsed==null,
                "Status checks, discovery and a failed start never refresh inactivity");
            fake=new Commands{Paired=false};
            await Launch(fake);
            check(approvals.Count==1 && approvals[0].Address==Address(2) && approvals[0].Id==remote.Id &&
                approvals[0].StationId=="7" && approvals[0].Pin.Length==4 && fake.Calls.Any(a=>a.Contains("stream")&&a.Contains("192.168.2.3:48089")) &&
                Direct(fake.Calls.Single(a=>a.Contains(StreamingClientRuntime.PairDialog)),workload) && NoDesktop(fake) &&
                fake.Calls.FindIndex(a=>a.Contains("stop")) < fake.Calls.FindLastIndex(a=>a.Contains("list")) &&
                seat.Active(local.Id)!.Expires()==clock.Now.AddMonths(3) && host.Active(remote.Id)!.LastUsed==clock.Now,
                "With a third server offline, direct pairing uses the socket IP and the selected port, verifies Moonlight and renews both timers");
            fake=new Commands{Paired=false,ClosePairEarly=true};
            check(await Refused(()=>Launch(fake)) && fake.Calls.Any(a=>a.Contains("stop")) && !fake.Calls.Any(a=>a.Contains("stream")),
                "Closing the native pairing window early cancels the approval and prevents streaming");
            var pending = JsonSerializer.SerializeToElement(new { pairings=new[] { new{id="wrong",address="192.168.2.1"},new{id="right",address="::ffff:192.168.2.2"} } });
            check(LinkStreaming.Match(pending,Address(2))=="right" && LinkStreaming.Match(pending,Address(3))==null,
                "The host matches the authenticated client IP including mapped IPv4");
            bool ambiguous=false;
            try { LinkStreaming.Match(JsonSerializer.SerializeToElement(new{pairings=new[]{new{address=Address(2)},new{address=Address(2)}}}),Address(2)); }
            catch(InvalidOperationException){ambiguous=true;}
            check(ambiguous,"Ambiguous requests fail without approving either client");

            var managed=Guid.NewGuid().ToString();
            var legacy=Guid.NewGuid().ToString();
            var clients=JsonSerializer.SerializeToElement(new { named_certs = new[] {
                new{name="Xur link "+remote.Id,uuid=managed}, new{name="Xur cluster "+Id(),uuid=legacy},
                new{name="My laptop",uuid=Guid.NewGuid().ToString()} } });
            check(LinkStreaming.Removed(clients,host.Links,clock.Now).SequenceEqual([legacy]),
                "Upgrade retires legacy cluster pairings while retaining manual and active pairings");
            using var disabled=await hostManager.PostAsync("/links/manage",new FormUrlEncodedContent(
                [new("action","edit"),new("id",remote.Id),new("months","0")]));
            check(disabled.Headers.Location?.OriginalString=="/links" && host.Active(remote.Id)?.Options==new LinkPolicy(false,0),
                "The editor can select Permanent independently of Moonlight access");
            check((await seat.Inventory(local,default)) is {ShareMoonlight:false,Desktops.Length:0} &&
                await Refused(()=>Launch(new())) && LinkStreaming.Removed(clients,host.Links,clock.Now).SequenceEqual([managed,legacy]),
                "Turning off sharing prevents a previously paired client from launching and retires its managed certificate");
            host.Edit(remote.Id,share);
            clock.Now=clock.Now.AddMonths(3);
            var expired=false;
            try {host.Edit(remote.Id,new(true,0));}catch(InvalidOperationException){expired=true;}
            check(expired && seat.Active(local.Id)==null && host.Active(remote.Id)==null && await Refused(()=>Launch(new())) &&
                (await host.Directory(default,measureLatency:true)) is [{State:"Expired", RoundTripMs:null}] &&
                LinkStreaming.Removed(clients,host.Links,clock.Now).Contains(managed) && seat.Links.Single(l=>l.Id!=local.Id).Active(clock.Now.AddYears(10)),
                "Idle links expire at the calendar boundary, cannot be revived by editing, and leave permanent links intact");
            await seat.Connect(Invite(),receive,default);
            var fresh=seat.Links.Single(l=>l.Peer.Address==Address(3)&&l.Active(clock.Now));
            check(fresh.Id!=local.Id && await Refused(()=>Launch(new())),"Re-enrollment never silently redirects an old profile");
            await seat.Revoke(fresh.Id);
            check(seat.Active(fresh.Id)==null && host.Active(fresh.RemoteId)==null &&
                await Refused(()=>seatTransport.Send<bool>(fresh.Peer,new("status",fresh.RemoteId),default)),
                "Revocation from either end disables both sides");
            var offline=seat.Links.Single(l=>l.Peer.Address==Address(1));
            await seat.Revoke(offline.Id);
            check(seat.Active(offline.Id)==null && (await other.Directory(default)) is [{State:"Removed"}] && other.Links.Length==0,
                "Offline revocation commits locally and the other end retires its grant on authenticated reconnect");
        }
        finally
        {
            foreach(var server in servers){await server.StopAsync();await server.DisposeAsync();}
            foreach(var cert in certificates)cert.Dispose();
            for(int i=1;i<=servers.Count;i++)File.Delete(SocketPath(i));
        }
    }

    sealed class Agent(List<LinkApproval> approvals):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken stop)
        {
            if(request.RequestUri!.AbsolutePath=="/links/desktops")
                return new(HttpStatusCode.OK){Content=JsonContent.Create(new[]{new LinkDesktop("7","Games",48089,"Ready")})};
            if(request.RequestUri.AbsolutePath!="/links/approve")return new(HttpStatusCode.NotFound);
            approvals.Add((await request.Content!.ReadFromJsonAsync<LinkApproval>(stop))!);
            return new(HttpStatusCode.OK);
        }
    }
}
