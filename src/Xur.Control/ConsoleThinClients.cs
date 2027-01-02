using System.Net.Http.Json;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed class ConsoleThinClients(HttpClient client)
{
    const string Path = "/local/thin-clients";
    const string MoonlightExit = "Hold L3 + R3 for 3 seconds to quit Moonlight.";
    ThinClientMenu? menu;
    bool boot;
    string? choosing;
    string? notice;
    ClientTarget[] choices = [];
    ThinClientDesktop[]? desktops;
    LinkedWorkstation? selected;
    public bool Closed { get; private set; }
    public bool Starting => menu?.Progress != null;

    public ConsoleScreen Screen
    {
        get
        {
            var options = new List<ConsoleOption>();
            var lines = new List<string>();
            void AddChoice(int index, string label, bool enabled)
            {
                label = LocalConsole.Clean(label).Replace('\n', ' ');
                if (label.Length > 25) lines.Add($"{index+1}. {label}");
                options.Add(new((char)(256+index), label.Length > 25 ? label[..24]+"…" : label, enabled));
            }
            var title = boot ? "Start on boot" : "Thin clients";
            if (notice != null) lines.Add(notice);
            if (menu != null)
            {
                if (menu.Progress != null)
                {
                    lines.Add(menu.Progress);
                    lines.Add("First launch downloads the client. Keep this server online.");
                }
                else if (menu.Error != null) lines.Add(menu.Error);

                if (choosing != null)
                {
                    title = ThinClients.Name(choosing) + (boot ? " at boot" : "") + " · Display";
                    lines.Add("Choose a seat or display. All outputs on the GPU go together.");
                    if (choosing == ThinClients.Moonlight && !boot) lines.Add(MoonlightExit);
                    for (var i = 0; i < choices.Length; i++) AddChoice(i, choices[i].Label, !Starting);
                }
                else if (desktops != null)
                {
                    title = "Moonlight · Workstation";
                    var canStart = !Starting && menu.Robotics == null && menu.Targets.Any(t => t.Owner == null);
                    if (!canStart) lines.Add("Go back to check display and gamepad availability.");
                    else
                    {
                        lines.Add(desktops.Any(d => d.Target != null)
                            ? "Choose a linked workstation. Xur handles pairing."
                            : "No linked workstations are ready.");
                        lines.Add(MoonlightExit);
                        if (desktops.Any(d => d.State is "Stopped" or "No workstations loaded"))
                            lines.Add("Load the workstation profile on its server, then refresh.");
                    }
                    for (int i = 0; i < desktops.Length; i++)
                    {
                        var d = desktops[i];
                        var label = string.IsNullOrEmpty(d.Name) ? d.Server : $"{d.Server} · {d.Name}";
                        if (d.Target == null) label += " · " + d.State;
                        AddChoice(i, label, canStart && d.Target != null);
                    }
                    options.Add(new('m', "Open Moonlight picker", canStart));
                }
                else
                {
                    if (menu.Robotics is { } robot)
                    {
                        lines.Add(robot.Reason());
                        if (robot.WorkloadName == null)
                            lines.Add("Check the robotics service, then refresh.");
                        else if (!boot)
                            lines.Add("Use a keyboard to open Switch profile. Choose a profile without robotics or review Unload all.");
                    }
                    else if (!Starting)
                    {
                        if (boot) lines.Add("Choose a client to turn automatic startup on or off.");
                        else
                        {
                            lines.Add("Moonlight offers linked workstations or its own picker.");
                            lines.Add(MoonlightExit);
                            lines.Add("Anyone at this console can use its linked and paired computers.");
                        }
                    }
                    var available = menu.Targets.Where(t => t.Owner == null).ToArray();
                    var canStart = !Starting && menu.Robotics == null && available.Length > 0;
                    if (menu.Targets.Length == 0) lines.Add("Connect a display and refresh.");
                    else if (available.Length == 1) lines.Add("Display: " + available[0].Label);
                    else if (available.Length > 1 && menu.Robotics == null) lines.Add("Choose a display after selecting a client.");
                    foreach (var target in menu.Targets.Where(t => t.Owner != null))
                        lines.Add($"{target.Label} · In use by {target.Owner}");
                    void Add(char key, string kind)
                    {
                        var label = ThinClients.Name(kind);
                        var saved = menu.Boot.SingleOrDefault(c => c.Kind == kind);
                        if (boot)
                        {
                            label = (saved == null ? "Enable " : "Disable ") + label;
                            if (saved != null)
                            {
                                var target = menu.Targets.FirstOrDefault(t => t.Gpu == saved.Gpu && t.SeatId == saved.SeatId);
                                lines.Add($"{ThinClients.Name(kind)} at boot: {target?.Label ?? "Display unavailable"}");
                            }
                        }
                        options.Add(new(key, label, canStart || (boot && saved != null)));
                    }
                    Add('m', ThinClients.Moonlight);
                    Add('s', ThinClients.SteamLink);
                    if (!boot) options.Add(new('b', "Start on boot · " + (menu.Boot.Length == 0 ? "Off" : "On")));
                    if (!boot && menu.Robotics?.WorkloadName != null) options.Add(new('f', "Switch profile"));
                }
            }
            if (choosing == null) options.Add(new('v', "Refresh"));
            options.Add(new('0', choosing == null && desktops == null && !boot ? "Back to menu" : "Back"));
            return new(choosing != null ? "thin-client-display" : desktops != null ? "thin-client-desktops" : boot ? "thin-client-boot" : "thin-clients",
                title, LocalConsole.Clean(string.Join('\n', lines)), options.ToArray());
        }
    }

    public async Task Open()
    {
        Closed = boot = false;
        choosing = notice = null;
        desktops = null;
        selected = null;
        await Refresh();
    }

    public async Task Refresh()
    {
        // A refresh cannot silently retarget a highlighted display. The
        // service rechecks the selected GPU and seat revision on submission.
        if (choosing == null) await Request();
        if (menu == null) desktops = null;
    }

    async Task Discover()
    {
        try
        {
            desktops = await client.GetFromJsonAsync<ThinClientDesktop[]>(Path + "/desktops") ?? throw new JsonException();
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            desktops = null;
            menu = null;
            notice = "Thin clients are disabled. Check Profile access in Settings.";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            desktops = [];
            notice = "Cannot check Links. Refresh to try again.";
        }
    }

    Task Launch(ClientTarget target, string kind)
    {
        var choice = target.Select(kind, selected);
        choosing = null;
        desktops = null;
        selected = null;
        return Request(choice);
    }

    async Task Request(ThinClientChoice? choice = null)
    {
        try
        {
            using var response = choice == null ? await client.GetAsync(Path)
                : await client.PostAsJsonAsync(Path + (boot ? "/boot" : "/start"), choice);
            if (response.IsSuccessStatusCode)
            {
                if (menu == null) notice = null;
                menu = await response.Content.ReadFromJsonAsync<ThinClientMenu>() ?? throw new JsonException();
                return;
            }
            var error = await response.Content.ReadFromJsonAsync<JsonElement>();
            notice = error.TryGetProperty("error", out var message) ? message.GetString() : "Thin clients unavailable.";
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden || choice == null) menu = null;
            else if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                // A reservation can appear after the user chose a display.
                await Refresh();
                if (notice == menu?.Robotics?.Reason()) notice = null;
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            menu = null;
            notice = "Thin client service unavailable. Refresh before trying again.";
        }
    }

    public async Task Select(char key)
    {
        if (Screen.Options.SingleOrDefault(o => o.Key == key)?.Enabled != true) return;
        notice = null;
        if (key == '0')
        {
            if (choosing != null) { choosing = null; selected = null; }
            else if (desktops != null) desktops = null;
            else if (boot) boot = false;
            else { Closed = true; return; }
            await Refresh();
            return;
        }
        if (key == 'v')
        {
            await Refresh();
            if (desktops != null) await Discover();
            return;
        }
        if (key == 'b') { boot = true; return; }
        if (choosing != null)
        {
            await Launch(choices[key-256], choosing);
            return;
        }
        if (desktops != null)
            selected = key == 'm' ? null : desktops[key-256].Target;
        else if (key == 'm' && !boot)
        {
            await Discover();
            // Preserve the one-step native launch for an unlinked console.
            if (desktops is not { Length: 0 } || notice != null) return;
            desktops = null;
        }
        else if (key is not ('m' or 's')) return;
        var kind = key == 's' ? ThinClients.SteamLink : ThinClients.Moonlight;
        if (boot && menu!.Boot.Any(c => c.Kind == kind))
        {
            await Request(new(kind));
            return;
        }
        choices = menu!.Targets.Where(t => t.Owner == null).ToArray();
        if (choices.Length == 1) await Launch(choices[0], kind);
        else choosing = kind;
    }
}
