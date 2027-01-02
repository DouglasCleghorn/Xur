using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

// The active slot is the commit point. Even on process death during provisioning,
// the only filesystem eligible for automatic startup is the last successful one.
internal sealed record T3OsState(T3OsIdentity? Identity = null, string? Active = null, string? Version = null,
    string? Sha256 = null, string? Latest = null, DateTimeOffset? Checked = null, bool Enabled = false,
    bool Pending = false, string[]? Missing = null);

internal sealed class T3OsService
{
    const string Root = "/var/lib/xur-t3os";
    static readonly HttpClient Http = new() { MaxResponseContentBufferSize = 16 * 1024 * 1024, Timeout = TimeSpan.FromMinutes(3) };
    readonly IT3OsMachine machine;
    readonly IT3OsReleases releases;
    readonly Func<bool> paused;
    readonly string file;
    readonly CancellationToken stop;
    readonly SemaphoreSlim gate = new(1, 1);
    volatile T3OsState state = new();
    volatile string? operation, error;
    volatile bool running;
    readonly bool invalid;
    int attempts;
    const string NotReady = "The guest is running. Waiting for the desktop and T3 Code to become ready.";

    public T3OsService(Func<bool> paused, CancellationToken stop)
        : this(Root, new T3OsMachine(Root, stop), new T3OsReleases(Http), paused, stop) { }

    internal T3OsService(string root, IT3OsMachine machine, IT3OsReleases releases, Func<bool> paused, CancellationToken stop)
    {
        this.machine = machine;
        this.releases = releases;
        this.paused = paused;
        this.stop = stop;
        file = Path.Combine(root, "state.json");
        try
        {
            if (!File.Exists(file))
            {
                if (Directory.Exists(root) && Directory.EnumerateDirectories(root, "system-*").Any())
                    throw new InvalidDataException();
                return;
            }
            state = JsonSerializer.Deserialize<T3OsState>(File.ReadAllText(file)) ?? throw new InvalidDataException();
            if (state.Active is not (null or "a" or "b") || (state.Active == null) != (state.Version == null)
                || (state.Active != null && !Version.TryParse(state.Version, out _))
                || (state.Latest != null && !Version.TryParse(state.Latest, out _))
                || ((state.Active != null || state.Pending) && state.Identity == null)
                || (state.Enabled && state.Active == null)) throw new InvalidDataException();
        }
        catch
        {
            invalid = true;
            state = new();
            error = "Cannot read the t3os installation record. Restore state.json before starting t3os.";
        }
    }

    public bool Busy => operation != null;
    public bool UsesStorage => Busy || state.Enabled || state.Pending || running;
    public T3OsStatus Status()
    {
        var s = state;
        return new(s.Version, s.Latest, s.Checked, s.Enabled, running, operation, error, s.Missing ?? []);
    }

    void Save(T3OsState value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        NetworkShares.Write(file, JsonSerializer.Serialize(value));
        state = value;
    }

    void Enter()
    {
        if (invalid) throw new T3OsException(error!);
        if (!gate.Wait(0)) throw new T3OsException("Another t3os operation is in progress.");
        if (paused())
        {
            gate.Release();
            throw new T3OsException("Wait for Xur maintenance or the storage move to finish.");
        }
    }

    public async Task<T3CodePairing> Pair()
    {
        Enter();
        try
        {
            if (!running || !state.Enabled) throw new T3OsException("Start t3os before pairing.");
            return await machine.Pair(state.Identity!, state.Active!);
        }
        catch (Exception e) when (e is not T3OsException) { throw new T3OsException("Could not create a t3os pairing link."); }
        finally { gate.Release(); }
    }

    public async Task<T3SetupState> SyncModels(T3OpenCodeSetup catalog)
    {
        // Hold the lifecycle gate through the settings write. A test boot or
        // discarded slot must never receive a fresh inference credential.
        Enter();
        try
        {
            if (!running || !state.Enabled || state.Pending || state.Identity == null || state.Active == null)
                throw new T3OsException("Start t3os to use OpenCode.");
            return await machine.SyncModels(state.Identity, state.Active, catalog);
        }
        catch (Exception e) when (e is not T3OsException) { throw new T3OsException("Could not configure OpenCode in t3os."); }
        finally { gate.Release(); }
    }

    public async Task<T3OsScreen[]> Screens(T3OsScreenRequest request, CancellationToken cancellation)
    {
        // Polling must never hold the lifecycle gate or delay a stop. Check
        // again after capture so an update cannot publish a staging screen.
        var saved = state;
        bool Ready() => !invalid && !Busy && !paused() && running && saved.Enabled && !saved.Pending
            && saved.Active != null && saved.Identity != null && ReferenceEquals(state, saved);
        if (!Ready()) throw new T3OsException("Screens are available when t3os is running.");
        var result = await machine.Screens(saved.Identity!, saved.Active!, request, cancellation);
        if (!Ready()) throw new T3OsException("t3os changed during capture. Reconnecting…");
        return result;
    }

    // Reject invalid requests synchronously. Long downloads and system boots continue
    // independently of the manager connection, with progress available via Status.
    public Task Begin(string action)
    {
        Enter();
        try
        {
            if (action is not ("check" or "install" or "update" or "start" or "stop" or "restart")
                || (action == "install" && state.Active != null)
                || (action == "start" && state.Enabled)
                || (action == "restart" && !state.Enabled)
                || (action is "start" or "stop" or "restart" or "update" && state.Active == null)
                || (action == "update" && !Status().UpdateAvailable))
                throw new T3OsException("That action is unavailable. Refresh the t3os status.");
            operation = "Preparing t3os";
            attempts = 0;
            error = null;
            return Task.Run(async () =>
            {
                try
                {
                    if (action is "check" or "install" or "update")
                    {
                        if (state.Pending && action != "check") await Recover();
                        await Release(action);
                    }
                    else
                    {
                        Save(state with { Enabled = action != "stop", Pending = true });
                        await Recover();
                    }
                }
                catch (Exception e)
                {
                    error = Message(e);
                    if (state.Pending && action is ("update" or "install") && !stop.IsCancellationRequested)
                    {
                        try { await Recover(); }
                        catch (Exception recovery) { error += " Recovery failed. " + Message(recovery); }
                    }
                }
                finally { operation = null; gate.Release(); }
            });
        }
        catch { gate.Release(); throw; }
    }

    string Message(Exception e) => e switch
    {
        T3OsException known => known.Message,
        HttpRequestException => "Could not retrieve the upstream t3os release. Check network access to GitHub.",
        OperationCanceledException => operation + " timed out or was interrupted.",
        _ => operation + " failed. Check Podman, network access and free space on the system drive."
    };

    async Task Release(string action)
    {
        operation = "Checking GitHub for the latest t3os release";
        var latest = await releases.Latest(stop);
        var selected = state.Latest;
        Save(state with { Latest = latest, Checked = DateTimeOffset.UtcNow });
        if (action == "check") return;
        if (action == "update" && (latest != selected || !Status().UpdateAvailable))
            throw new T3OsException("The upstream release changed. Review the new version before updating.");

        operation = "Downloading and verifying t3os " + latest;
        var release = await releases.Download(latest, stop);
        var identity = await machine.Identity(state.Identity);
        var first = state.Active == null;
        var candidate = state.Active == "a" ? "b" : "a";
        var enable = first || state.Enabled;
        Save(state with { Identity = identity, Pending = true });
        operation = "Stopping t3os";
        await machine.Stop(identity);
        running = false;
        operation = first ? "Preparing Ubuntu" : "Copying the stopped system and home directory";
        await machine.Prepare(identity, state.Active, candidate, release.Archive, message => operation = message);
        operation = "Testing the desktop and T3 Code";
        // A saved pairing must not give a client access to a test copy that could be discarded.
        var missing = await machine.Boot(identity, candidate, first, publish: first);
        if (!first)
        {
            await machine.Stop(identity);
            if (enable)
            {
                operation = "Starting t3os " + latest;
                await machine.Boot(identity, candidate, false, true);
            }
        }
        Save(state with { Active = candidate, Version = release.Version, Sha256 = release.Sha256,
            Enabled = enable, Pending = false, Missing = missing });
        running = enable;
    }

    async Task Recover()
    {
        operation = "Stopping t3os";
        await machine.Stop(state.Identity!);
        running = false;
        if (state.Enabled)
        {
            operation = "Starting t3os " + state.Version;
            await machine.Boot(state.Identity!, state.Active!, false, true);
            running = true;
        }
        if (state.Pending) Save(state with { Pending = false });
    }

    internal async Task Reconcile()
    {
        if (invalid || (!state.Pending && !state.Enabled) || paused() || !gate.Wait(0)) return;
        try
        {
            if (state.Pending)
            {
                error ??= "A t3os operation was interrupted. The last saved installation was retained.";
                await Recover();
            }
            else if (state.Enabled)
            {
                var health = await machine.Health(state.Identity!, state.Active!);
                // A slow service or a native T3 update must never terminate live agent sessions.
                if (health == T3OsHealth.Unavailable)
                {
                    error ??= NotReady;
                    running = false;
                    return;
                }
                if (health == T3OsHealth.Stopped) await Recover();
                if (error == NotReady) error = null;
            }
            running = state.Enabled;
            attempts = 0;
        }
        catch (Exception e)
        {
            running = false;
            error = Message(e);
            attempts++;
        }
        finally { operation = null; gate.Release(); }
    }

    public async Task Watch()
    {
        while (!stop.IsCancellationRequested)
        {
            if (attempts < 5) await Reconcile();
            await Task.Delay(TimeSpan.FromSeconds(30), stop);
        }
    }
}
