using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Xur.Domain;

namespace Xur.Control.Components;

public partial class UpdateDashboard : IDisposable
{
    [Inject] Appliance Device { get; set; } = null!;
    [Inject] LiveFeed Feed { get; set; } = null!;
    [Inject] LiveConnection Connection { get; set; } = null!;
    [Inject] IJSRuntime JS { get; set; } = null!;
    [Inject] NavigationManager Navigation { get; set; } = null!;

    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? subscription;
    OsUpdateStatus? os, scheduleStatus;
    ApplicationUpdateStatus? app;
    UpdateAllStatus? all;
    string? sending, error, confirm;
    bool offline;
    int revision;

    bool Busy => !RendererInfo.IsInteractive || sending != null || offline || all?.Busy == true || app?.Busy == true || os?.Busy == true;
    bool Queued => os?.Pending != null || os?.RollbackQueued == true;
    bool CanChangeOs => os is { Current: not null, Problem: null } && !Queued;
    bool OsAvailable => os?.Available != null && os.Available.Digest != os.Current?.Digest;
    bool AppAvailable => app?.Available != null && app.Available.Id != app.Current.Id;
    bool Failed => os?.Operation?.Stage is "Failed" or "Interrupted";
    bool StageFailed => Failed && os?.Operation?.Action == "stage";
    string OsError => os?.Logs.Contains("fsetxattr(security.selinux)", StringComparison.Ordinal) == true
        ? "SELinux rejected a file label in the new image. No update was queued. Review the log before retrying."
        : os?.Operation?.Message ?? "Check the OS update log before retrying.";
    string Channel => app?.Development == true ? "Local build" : app?.Channel == "nightly" ? "Nightly" : "Stable";
    static string When(double value) => DateTimeOffset.FromUnixTimeSeconds((long)value).ToLocalTime().ToString("MMM d, HH:mm");
    static string ActionName(string? action) => action switch
    {
        "stage" => "Preparing OS update", "rollback" => "Queuing rollback", "check" => "Checking for updates", _ => "Updating OS"
    };

    protected override Task OnInitializedAsync() => Read(lifetime.Token);

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            Connection.Changed += OnConnection;
            Connection.VisibilityChanged += OnConnection;
            OnConnection();
        }
        return Task.CompletedTask;
    }

    void OnConnection() => _ = InvokeAsync(() =>
    {
        if (lifetime.IsCancellationRequested) return;
        if (!Connection.Connected || Connection.SignedOut || !Connection.Visible)
        {
            subscription?.Cancel();
            subscription = null;
            return;
        }
        if (subscription == null)
        {
            subscription = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _ = Watch(subscription);
        }
    });

    async Task Watch(CancellationTokenSource source)
    {
        var stop = source.Token;
        try
        {
            // A shared compact revision includes schedule, deployment and log
            // changes. Read the complete records only when something changes.
            await foreach (var frame in Feed.Watch("updates", stop))
            {
                if (stop.IsCancellationRequested) break;
                if (frame.Failed) offline = true;
                else if (!offline && frame.Value is UpdateProgress progress && progress == UpdateProgress.From(os, app, all)) continue;
                else await Read(stop);
                if (!stop.IsCancellationRequested) StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            if (subscription == source) subscription = null;
            source.Dispose();
        }
    }

    async Task<T?> Get<T>(string path, CancellationToken stop) where T:class
    {
        try { return await Device.Agent.GetFromJsonAsync<T>(path, stop); }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException) { return null; }
    }

    async Task Read(CancellationToken stop)
    {
        var started = ++revision;
        var system = Get<OsUpdateStatus>("/updates", stop);
        var application = Get<ApplicationUpdateStatus>("/application-updates", stop);
        var batch = Get<UpdateAllStatus>("/update-all", stop);
        await Task.WhenAll(system, application, batch);
        if (stop.IsCancellationRequested || revision != started) return;
        var next = await system;
        var nextApp = await application;
        if (os?.Previous != next?.Previous || os?.Pending != next?.Pending || os?.RollbackQueued != next?.RollbackQueued ||
            app?.Previous?.Id != nextApp?.Previous?.Id) confirm = null;
        (os, app, all) = (next, nextApp, await batch);
        // Keep any open draft mounted while a failed probe disables writes.
        if (os != null) scheduleStatus = os;
        offline = os == null && app == null && all == null;
    }

    async Task Refresh()
    {
        error = null;
        await Read(lifetime.Token);
    }

    Task ChangeOs(string action) => Send("/api/updates", new OsUpdateAction(action), action);
    Task ChangeApp(string action) => Send("/api/application-updates", new ApplicationUpdateRequest(action), "app-" + action);
    Task UpdateAll() => Send("/api/update-all", null, "all");
    Task Reboot() => Send("/api/power/reboot", null, "reboot");
    async Task<string?> Configure(OsUpdateAction request) => await Send("/api/updates", request, request.Action, true);

    async Task<string?> Send(string path, object? payload, string action, bool schedule = false)
    {
        if (Busy || !Connection.Connected || Connection.SignedOut) return "Wait for the current operation to finish.";
        if (action == "reboot" && os?.ReadyToReboot != true ||
            action is "check" or "stage" or "rollback" && !CanChangeOs) return "Refresh the OS status.";
        sending = action;
        confirm = error = null;
        if (schedule) StateHasChanged();
        try
        {
            var rejected = await JS.InvokeAsync<string?>("xurUpdateAction", lifetime.Token, path, payload);
            if (rejected != null)
            {
                if (!schedule) error = rejected;
                return rejected;
            }
            if (action == "reboot") Navigation.NavigateTo("/reboot?boot=" + Device.BootId, forceLoad: true);
            else await Read(lifetime.Token);
            return null;
        }
        catch (Exception e) when (e is JSException or OperationCanceledException)
        {
            const string interrupted = "Connection interrupted. Check the current status before trying again.";
            if (!schedule) error = interrupted;
            return interrupted;
        }
        finally
        {
            sending = null;
            if (schedule && !lifetime.IsCancellationRequested) StateHasChanged();
        }
    }

    public void Dispose()
    {
        Connection.Changed -= OnConnection;
        Connection.VisibilityChanged -= OnConnection;
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
