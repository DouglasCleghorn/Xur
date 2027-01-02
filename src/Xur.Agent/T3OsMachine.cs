using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
using Xur.IO;

namespace Xur.Agent;

internal sealed record T3OsIdentity(string Owner, int Uid, int Gid, string Level);
internal enum T3OsHealth { Stopped, Unavailable, Ready }

internal interface IT3OsMachine
{
    Task<T3OsIdentity> Identity(T3OsIdentity? saved);
    Task Stop(T3OsIdentity identity);
    Task Prepare(T3OsIdentity identity, string? current, string candidate, byte[] archive, Action<string> progress);
    Task<string[]> Boot(T3OsIdentity identity, string slot, bool first, bool publish);
    Task<T3OsHealth> Health(T3OsIdentity identity, string slot);
    Task<T3CodePairing> Pair(T3OsIdentity identity, string slot);
    Task<T3SetupState> SyncModels(T3OsIdentity identity, string slot, T3OpenCodeSetup catalog);
    Task<T3OsScreen[]> Screens(T3OsIdentity identity, string slot, T3OsScreenRequest request, CancellationToken cancellation);
}

internal sealed class T3OsMachine(string root, CancellationToken stop) : IT3OsMachine
{
    const string Name = "xur-t3os";
    const string Image = "mirror.gcr.io/library/ubuntu:latest";
    const string Label = "io.xur.t3os";
    const string User = "ubuntu";
    const string Home = "/home/" + User;
    readonly T3OsScreens screens = new();
    const string Ready = """
        for service in t3code t3os-display t3os-wm t3os-panel t3os-spaced; do
          systemctl --user is-active --quiet "$service" || exit 1
        done
        test -S /tmp/t3os-spaces/ctl.sock && DISPLAY=:99 xdpyinfo >/dev/null 2>&1 &&
          curl -fsS --max-time 4 http://127.0.0.1:3773/ -o /dev/null
        """;
    string SystemRoot(string slot) => Path.Combine(root, "system-" + slot);

    // Command output can include credentials or arbitrary guest data. Expose only our own messages.
    async Task<string> Require(string exe, string[] args, string error, int timeout = 90, byte[]? input = null,
        CancellationToken? cancellation = null)
    {
        var result = await CommandRunner.Run(exe, args, timeout, cancellation ?? stop, input);
        if (result.ExitCode != 0) throw new T3OsException(error);
        return Encoding.UTF8.GetString(result.Output).Trim();
    }

    static int SubId(string file)
    {
        foreach (var line in File.ReadLines(file))
        {
            var fields = line.Split(':');
            if (fields is [Name, var start, var size] && int.TryParse(start, out var id) && id >= 65536
                && int.TryParse(size, out var count) && count >= 65536) return id;
        }
        throw new T3OsException("The xur-t3os account needs 65,536 subordinate IDs in " + file + ".");
    }

    public async Task<T3OsIdentity> Identity(T3OsIdentity? saved)
    {
        var account = await Processes.Run("getent", ["passwd", Name], cancellation: stop);
        if (account.ExitCode == 2 && saved == null)
            await Require("useradd", ["-r", "-F", "-M", "-s", "/usr/sbin/nologin", Name],
                "Could not reserve a dedicated subordinate ID range for t3os.");
        else if (account.ExitCode != 0 || !account.StandardOutput.TrimEnd().EndsWith(":/usr/sbin/nologin", StringComparison.Ordinal))
            throw new T3OsException("The xur-t3os system account is missing or has changed.");
        int uid = SubId("/etc/subuid"), gid = SubId("/etc/subgid");
        if (saved != null)
        {
            if (saved.Uid != uid || saved.Gid != gid)
                throw new T3OsException("The subordinate IDs have changed. Restore the original xur-t3os ranges.");
            return saved;
        }
        int low = RandomNumberGenerator.GetInt32(512), high = RandomNumberGenerator.GetInt32(512, 1024);
        return new(Guid.NewGuid().ToString("N"), uid, gid, $"s0:c{low},c{high}");
    }

    // T3 Code uses the guest hostname unless the user has named the environment.
    // Keep the Podman name and the persistent T3 identity independent of this label.
    internal static string GuestHostname(string machineName, T3OsIdentity identity)
    {
        const string suffix = "-t3os";
        var host = Regex.Replace(machineName.Split('.')[0].ToLowerInvariant(), "[^a-z0-9-]+", "-").Trim('-');
        if (host is "" or "localhost" or "xur" or "t3os")
            host = "xur-" + Canonical.Hash(identity.Owner)[..8];
        if (host.Length + suffix.Length > 63)
        {
            // Preserve the distinction between long names that differ only at the end.
            var tag = "-" + Canonical.Hash(host)[..8];
            host = host[..(63 - suffix.Length - tag.Length)].TrimEnd('-') + tag;
        }
        return host + suffix;
    }

    internal static string[] Isolation(T3OsIdentity identity) =>
    [
        "--name=" + Name, "--label=" + Label + "=" + identity.Owner,
        "--hostname=" + GuestHostname(Environment.MachineName, identity),
        $"--uidmap=0:{identity.Uid}:65536", $"--gidmap=0:{identity.Gid}:65536",
        "--security-opt=label=type:container_init_t", "--security-opt=label=level:" + identity.Level
    ];

    sealed record Instance(string Id, bool Running, string Root);
    async Task<Instance?> Inspect(T3OsIdentity identity, CancellationToken? cancellation = null)
    {
        var exists = await Processes.Run("podman", ["container", "exists", Name], cancellation: cancellation ?? stop);
        if (exists.ExitCode == 1) return null;
        const string error = "Cannot verify the t3os container identity. Check Podman and the xur-t3os name.";
        if (exists.ExitCode != 0) throw new T3OsException(error);
        var fields = (await Require("podman", ["container", "inspect", "--format",
            "{{.Id}}|{{index .Config.Labels \"" + Label + "\"}}|{{.State.Running}}|{{.Rootfs}}", Name],
            error, cancellation: cancellation)).Split('|');
        if (fields.Length != 4 || !Regex.IsMatch(fields[0], "^[a-f0-9]{64}$") || fields[1] != identity.Owner
            || !bool.TryParse(fields[2], out var running)) throw new T3OsException(error);
        return new(fields[0], running, fields[3]);
    }

    public async Task Stop(T3OsIdentity identity)
    {
        await screens.Close();
        if (await Inspect(identity) is not { } box) return;
        if (box.Running) await Require("podman", ["stop", "--time=45", box.Id], "Could not shut down t3os.");
        // Also removes an abandoned, mounted seed container after an interrupted initial copy.
        await Require("podman", ["rm", "--force", box.Id], "Could not detach the t3os filesystem.");
    }

    async Task Seed(T3OsIdentity identity, string destination)
    {
        await Require("podman", ["pull", Image], "Could not pull " + Image + ". Check the Google registry mirror.", 900);
        var id = await Require("podman", ["create", ..Isolation(identity), "--pull=never", Image], "Could not create the Ubuntu base.");
        try
        {
            var path = await Require("podman", ["mount", id], "Could not mount the Ubuntu base.");
            await Copy(path, destination);
        }
        finally { await Stop(identity); }
        if (File.Exists("/sys/fs/selinux/enforce"))
            await Require("chcon", ["-R", "system_u:object_r:container_file_t:" + identity.Level, destination],
                "Could not label the Ubuntu filesystem for SELinux.", 300);
    }

    Task<string> Copy(string source, string destination) =>
        Require("cp", ["-a", "--reflink=auto", "--", source, destination],
            "Could not copy the t3os filesystem. Check free space on the system drive.", 3600);

    public async Task Prepare(T3OsIdentity identity, string? current, string candidate, byte[] archive, Action<string> progress)
    {
        var path = SystemRoot(candidate);
        if (current == candidate || current != null && !Directory.Exists(SystemRoot(current)))
            throw new T3OsException("Cannot verify the active t3os system. Both copies have been preserved.");
        await Require("rm", ["-rf", "--one-file-system", "--", path], "Could not clear the inactive t3os copy.", 900);
        if (current == null) await Seed(identity, path);
        else await Copy(SystemRoot(current), path);
        progress("Installing t3os packages, desktop and agent tools");
        using var resource = typeof(T3OsMachine).Assembly.GetManifestResourceStream("Xur.T3OsInstall")!;
        using var reader = new StreamReader(resource);
        var script = "exec >/var/log/xur-t3os-install.log 2>&1\n" + await reader.ReadToEndAsync(stop);
        try
        {
            await Require("podman", ["run", "-i", ..Isolation(identity), "--rootfs", path, "/bin/bash", "-c", script,
                "xur-t3os-install", current == null ? "install" : "update"],
                "t3os setup failed. Check the inactive system’s /var/log/xur-t3os-install.log and network access.", 7200, archive);
        }
        finally { await Stop(identity); }
    }

    static string[] UserArguments(string id) =>
    [
        "--user=1000:1000", "--workdir=" + Home, "--env=HOME=" + Home, "--env=USER=" + User,
        "--env=XDG_RUNTIME_DIR=/run/user/1000", "--env=PATH=" + Home + "/.local/bin:/usr/local/bin:/usr/bin:/bin",
        id
    ];
    static string[] AsUser(string id, params string[] command) => ["exec", ..UserArguments(id), ..command];

    internal string[] BootArguments(T3OsIdentity identity, string slot, bool publish) =>
    [
        "run", "--detach", ..Isolation(identity), "--systemd=always", "--shm-size=1g",
        ..publish ? new[] { $"--publish={T3OsStatus.Port}:3773", $"--publish={T3OsStatus.SshPort}:22" } : ["--network=none"],
        "--rootfs", SystemRoot(slot), "/sbin/init"
    ];

    public async Task<string[]> Boot(T3OsIdentity identity, string slot, bool first, bool publish)
    {
        await Identity(identity);
        var id = await Require("podman", BootArguments(identity, slot, publish),
            "Could not boot t3os. Check Podman and ports 3774 and 2223.");
        if (first)
        {
            await Require("podman", AsUser(id, "/bin/bash", "-c", """
                until systemctl --user show-environment >/dev/null 2>&1; do sleep 1; done
                exec t3 up --lan --yes
                """), "The T3 Code user service could not be set up.", 180);
        }
        await Require("podman", AsUser(id, "timeout", "120", "/bin/bash", "-c", "until (\n" + Ready + "\n); do sleep 2; done"),
            "The t3os desktop or T3 Code failed its startup check.", 150);
        var missing = await Require("podman", AsUser(id, "head", "-c", "256", "/var/lib/t3os/missing"),
            "Cannot read the t3os tool installation status.");
        return missing.Split('\n').Where(item => item is "Codex" or "Claude" or "Vite" or "uv" or "tools" or "Playwright").ToArray();
    }

    async Task<string?> Running(T3OsIdentity identity, string slot, CancellationToken? cancellation = null) =>
        await Inspect(identity, cancellation) is { Running: true } box && box.Root == SystemRoot(slot) ? box.Id : null;

    internal static string[] ModelCommand(string id) =>
        ["podman", "exec", "-i", ..UserArguments(id), "/usr/bin/python3", "-I", "-c", T3Setup.Helper];

    public async Task<T3SetupState> SyncModels(T3OsIdentity identity, string slot, T3OpenCodeSetup catalog)
    {
        var id = await Running(identity, slot) ?? throw new T3OsException("Start t3os to use OpenCode.");
        return await T3Setup.RunHelper(ModelCommand(id), new { action = "sync-models", catalog }, ModelResult, stop);
    }

    // Never relay a guest-supplied message, URL or credential to the manager.
    internal static T3SetupState ModelResult(string output) =>
        JsonSerializer.Deserialize<T3SetupState>(output, JsonSerializerOptions.Web)?.State switch
        {
            "MissingKey" => new("MissingKey", "OpenCode needs an inference key."),
            "Missing" => new("Missing", "OpenCode is missing in t3os."),
            "Succeeded" => new("Succeeded", "OpenCode model list updated."),
            _ => new("Failed", "Check the OpenCode provider settings in t3os. Xur will retry automatically.")
        };

    internal static string[] ScreenArguments(string id) =>
        ["exec", "-i", ..UserArguments(id), "/usr/bin/python3", "-I", "-u", "-c", T3OsScreens.Reader];

    public async Task<T3OsScreen[]> Screens(T3OsIdentity identity, string slot, T3OsScreenRequest request, CancellationToken cancellation)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, stop);
        return await screens.Read(slot, request, async token =>
        {
            var id = await Running(identity, slot, token) ?? throw new T3OsException("Start t3os to see its screens.");
            return new System.Diagnostics.ProcessStartInfo("podman", ScreenArguments(id));
        }, lifetime.Token);
    }

    public async Task<T3OsHealth> Health(T3OsIdentity identity, string slot)
    {
        if (await Running(identity, slot) is not { } id) return T3OsHealth.Stopped;
        var probe = await Processes.Run("podman", AsUser(id, "/bin/bash", "-c", Ready), 15, stop);
        return probe.ExitCode == 0 ? T3OsHealth.Ready : T3OsHealth.Unavailable;
    }

    public async Task<T3CodePairing> Pair(T3OsIdentity identity, string slot)
    {
        const string error = "Could not create a t3os pairing link. Check that T3 Code is ready.";
        var id = await Running(identity, slot) ?? throw new T3OsException(error);
        var data = await Require("podman", AsUser(id, "t3", "auth", "pairing", "create",
            "--ttl", "5m", "--label", "Xur t3os", "--json"), error, 30);
        var pair = JsonSerializer.Deserialize<T3CodePairing>(data, JsonSerializerOptions.Web);
        if (pair == null || string.IsNullOrWhiteSpace(pair.Credential) || pair.Credential.Length > 4096
            || pair.ExpiresAt <= DateTimeOffset.UtcNow) throw new T3OsException(error);
        return pair;
    }
}
