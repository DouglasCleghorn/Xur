using System.Text.Json;
using Xur.Control.Components;
using Xur.Domain;

namespace Xur.Control;

public static class LiveSources
{
    public static void RefreshAfterChanges(this WebApplication app, LiveFeed feed)
    {
        app.Use(async (context, next) =>
        {
            if (HttpMethods.IsPost(context.Request.Method) && context.GetEndpoint() is RouteEndpoint route)
            {
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode is < 200 or >= 400) return Task.CompletedTask;
                    switch (route.RoutePattern.RawText)
                    {
                        case "/api/updates" or "/updates/action" or "/local/updates/{action}":
                        case "/api/update-all" or "/updates/all" or "/local/update-all/start":
                            feed.Refresh("notice", "updates"); break;
                        case "/api/application-updates" or "/application-updates/action" or "/local/application-updates/{action}":
                            feed.Refresh("updates"); break;
                        case "/api/storage/moves": feed.Refresh("moves", "locations"); break;
                        case "/api/storage/files/move" when context.Response.StatusCode==StatusCodes.Status202Accepted:
                            feed.Refresh("file-moves"); break;
                        case "/api/storage/locations": feed.Refresh("locations"); break;
                        case "/storage/refresh" or "/api/storage/usage/refresh": feed.Refresh("storage"); break;
                        case "/storage/trim": feed.Refresh("trim"); break;
                        case "/api/storage/network/runtime": feed.Refresh("shares"); break;
                        case "/models/scan" or "/api/models/scan" or "/models/delete" or "/models/import": feed.Refresh("models"); break;
                        case "/settings/network/apply" or "/settings/network/keep" or "/settings/network/revert":
                        case "/api/network/settings" or "/api/network/keep" or "/api/network/revert":
                        case "/local/network/settings" or "/local/network/keep" or "/local/network/revert":
                            feed.Refresh("network-settings"); break;
                        case "/api/benchmarks" or "/api/benchmarks/{id}/cancel": feed.Refresh("benchmark"); break;
                        case "/api/t3-code/connect": feed.Refresh("t3-models"); break;
                        case "/api/t3-code/prepare" or "/api/container-jobs": feed.Refresh("jobs"); break;
                        case "/api/t3-code/enabled" or "/api/t3-code/runtime": feed.Refresh("t3", "t3-runtime"); break;
                        case "/api/profiles/{id}/load" or "/local/profiles/apply":
                        case "/api/profiles/apply" or "/api/profiles/resume" or "/api/profiles/cancel":
                        case "/profiles/apply" or "/profiles/resume" or "/profiles/cancel":
                            feed.Refresh("profile"); break;
                    }
                    return Task.CompletedTask;
                });
            }
            await next();
        });
    }

    public static void Register(this LiveFeed feed, Appliance device, ProfileManager profiles, UnslothServe serve, UnslothSession session)
    {
        void Agent(string name, int seconds, string path) =>
            feed.Add(name, TimeSpan.FromSeconds(seconds), async stop =>
                await device.Agent.GetFromJsonAsync<JsonElement>(path, stop));

        feed.Add("notice", TimeSpan.FromSeconds(5), async stop =>
            await UpdateWindowNotice.Read(device, stop) ?? throw new IOException("Update status unavailable."));
        feed.Add("updates", TimeSpan.FromSeconds(3), async stop =>
            await device.Agent.GetFromJsonAsync<UpdateProgress>("/updates/progress", stop)
                ?? throw new IOException("Update status unavailable."));
        Agent("system", 5, "/system");
        Agent("gpu-sample", 10, "/gpu-telemetry/latest");
        feed.Add("jobs", TimeSpan.FromSeconds(3), async stop =>
            await device.Agent.GetFromJsonAsync<ContainerJobSummary[]>("/jobs?kind=container-prepare", stop)
                ?? throw new IOException("Container jobs unavailable."),
            idle: value => value is ContainerJobSummary[] jobs && !jobs.Any(job => job.Busy));
        Agent("storage", 5, "/storage-usage");
        Agent("locations", 2, "/storage/locations");
        feed.Add("file-moves", TimeSpan.FromSeconds(1), async stop =>
            (await device.Agent.GetFromJsonAsync<FileMoveStatus[]>("/jobs?kind=file-move", stop)
                ?? throw new IOException("File jobs unavailable.")).SingleOrDefault(),
            idle: value => value is not FileMoveStatus { Busy: true });
        Agent("trim", 3, "/storage/trim");
        Agent("shares", 5, "/storage/network");
        Agent("network-settings", 2, "/network/settings");
        Agent("t3", 5, "/t3-code/status");
        Agent("t3-runtime", 5, "/t3-code/runtime");

        feed.Add("moves", TimeSpan.FromSeconds(2), _ => Task.FromResult<object?>(profiles.Transfer));
        feed.Add("profile", TimeSpan.FromSeconds(3), async stop => await profiles.Progress(stop));
        feed.Add("models", TimeSpan.FromSeconds(2), async stop =>
        {
            var status = await device.Agent.GetFromJsonAsync<ModelScanStatus>("/models", stop) ?? throw new IOException();
            // Publisher changes update tiles in place. Scans and model moves
            // change the version embedded in the server-rendered page.
            return new
            {
                version = PagePolling.Models(status),
                status.AvatarsPending,
                publishers = status.Models.Where(m => m.AvatarPublisher != null)
                    .Select(m => new { m.Path, m.AvatarPublisher }).ToArray()
            };
        });
        // The console already refreshes enrollment independently of web viewers.
        feed.Add("tailscale", TimeSpan.FromSeconds(5), _ =>
            Task.FromResult<object?>(new { version = PagePolling.Tailscale(device) }));
        feed.Add("unsloth", TimeSpan.FromSeconds(5), async stop =>
            await UnslothEndpoints.Refresh(device, serve, session, stop));
        foreach (var minutes in new[] { 15, 60, 1440 })
        {
            feed.Add($"gpu:{minutes}", TimeSpan.FromSeconds(15), async stop =>
                await GpuStatusView.Observe(device, profiles, minutes, stop));
            feed.Add($"network:{minutes}", TimeSpan.FromSeconds(5), async stop =>
                await device.Agent.GetFromJsonAsync<NetworkUsageSnapshot>($"/network-usage?minutes={minutes}", stop));
        }
    }
}
