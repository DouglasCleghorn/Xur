using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Xur.Domain;

namespace Xur.Control;

internal sealed record TailnetNode(string Host, IPAddress[] Addresses)
{
    public static TailnetNode? FromStatus(JsonElement status, string host)
    {
        if (Uri.CheckHostName(host) != UriHostNameType.Dns ||
            !status.TryGetProperty("CertDomains", out var domains) || domains.ValueKind != JsonValueKind.Array ||
            !domains.EnumerateArray().Any(d => d.ValueKind == JsonValueKind.String && d.GetString() == host) ||
            !status.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) return null;

        var addresses = ips.EnumerateArray().Where(ip => ip.ValueKind == JsonValueKind.String)
            .Select(ip => IPAddress.TryParse(ip.GetString(), out var value) ? value : null).OfType<IPAddress>().ToArray();
        return addresses.Length == 0 ? null : new(host, addresses);
    }

    public bool Matches(string? name, IPAddress? address) =>
        Host.Equals(name, StringComparison.OrdinalIgnoreCase) && address != null &&
        Addresses.Contains(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}

// Serve owns TCP 443 and forwards to serve.sock. QUIC terminates here, so it
// needs the same certificate and an independent, authenticated peer lookup.
internal sealed class TailnetHttp3(Appliance appliance, ApplicationLog log) : IDisposable
{
    readonly int port = int.TryParse(Environment.GetEnvironmentVariable("XUR_TAILSCALE_QUIC_PORT"), out var p)
        && p is > 0 and <= 65535 ? p : 443;
    readonly HttpClient daemon = LocalClient.Create(Environment.GetEnvironmentVariable("XUR_TAILSCALED_SOCKET")
        ?? "/run/tailscale/tailscaled.sock");
    sealed record Identity(string Host, SslStreamCertificateContext Chain);
    volatile Identity? identity;
    bool listening;
    string? lastHost;
    DateTimeOffset retry;

    public void Configure(KestrelServerOptions kestrel)
    {
        if (port == appliance.Port + 363 || LocalTls.QuicUnavailableReason(port) != null)
        {
            log.Write("Tailscale", LogLevel.Warning, $"UDP {port} unavailable. Tailscale HTTPS will use Serve over TCP.");
            return;
        }
        daemon.BaseAddress = new Uri("http://local-tailscaled.sock/");
        daemon.Timeout = TimeSpan.FromMinutes(1);
        kestrel.ListenAnyIP(port, listener =>
        {
            listener.Protocols = HttpProtocols.Http3;
            listener.UseHttps(new TlsHandshakeCallbackOptions
            {
                OnConnection = hello =>
                {
                    var local = (hello.Connection.LocalEndPoint as IPEndPoint)?.Address;
                    if (appliance.HttpsNode is not { } node || !node.Matches(hello.ClientHelloInfo.ServerName, local) ||
                        Current(node) is not { } chain) throw new AuthenticationException("Unknown Tailscale endpoint");
                    return ValueTask.FromResult(new SslServerAuthenticationOptions
                    {
                        ApplicationProtocols = [SslApplicationProtocol.Http3],
                        ServerCertificateContext = chain
                    });
                }
            });
        });
        listening = true;
    }

    SslStreamCertificateContext? Current(TailnetNode node) =>
        identity is { } id && id.Host == node.Host && id.Chain.TargetCertificate.NotAfter.ToUniversalTime() > DateTime.UtcNow
            ? id.Chain : null;

    // Certificate issuance can take time. Keep it off the enrollment and
    // request paths, and never request a name supplied by a client.
    public async Task MaintainCertificate(CancellationToken stop)
    {
        while (listening && !stop.IsCancellationRequested)
        {
            await Refresh(stop);
            await Task.Delay(TimeSpan.FromSeconds(3), stop);
        }
    }

    async Task Refresh(CancellationToken stop)
    {
        var host = appliance.HttpsNode?.Host;
        if (host != lastHost)
        {
            identity = null;
            lastHost = host;
            retry = default;
        }
        if (host == null || DateTimeOffset.UtcNow < retry) return;
        try
        {
            var pem = await daemon.GetStringAsync($"/localapi/v0/cert/{host}?type=pair&min_validity=24h", stop);
            var leaf = X509Certificate2.CreateFromPem(pem, pem);
            if (!leaf.MatchesHostname(host, allowWildcards: false, allowCommonName: false) ||
                leaf.NotAfter.ToUniversalTime() <= DateTime.UtcNow || leaf.NotBefore.ToUniversalTime() > DateTime.UtcNow)
                throw new CryptographicException();
            var certificates = new X509Certificate2Collection();
            certificates.ImportFromPem(pem);
            var chain = SslStreamCertificateContext.Create(leaf, certificates, offline: true);
            if (appliance.HttpsNode?.Host != host) return;
            identity = new(host, chain);
            retry = DateTimeOffset.UtcNow.AddHours(12);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or CryptographicException or ArgumentException or InvalidOperationException)
        {
            retry = DateTimeOffset.UtcNow.AddMinutes(1);
            log.Write("Tailscale", LogLevel.Warning, "Could not refresh the Tailscale HTTP/3 certificate. Retrying automatically.");
        }
    }

    bool IsTailnetQuic(HttpContext context) => listening && context.Connection.LocalPort == port &&
        HttpProtocol.IsHttp3(context.Request.Protocol);

    public bool Accept(HttpContext context)
    {
        var serve = context.Features.Get<EndpointIdentity>()?.Kind == "serve";
        if (!serve && !IsTailnetQuic(context)) return true;
        var request = context.Request;
        var node = appliance.HttpsNode;
        if (node == null || Current(node) == null || request.Host.Port is not (null or 443) ||
            !node.Host.Equals(request.Host.Host, StringComparison.OrdinalIgnoreCase)) return serve;
        if (serve)
        {
            if (!request.Headers.ContainsKey("Tailscale-Funnel-Request"))
                context.Response.Headers.AltSvc = $"h3=\":{port}\"; ma=60";
            return true;
        }
        // Also recheck established connections after logout or a node rename.
        return node.Matches(request.Host.Host, context.Connection.LocalIpAddress);
    }

    public async Task<bool> IsAdministrator(HttpContext context, string admin)
    {
        var connection = context.Connection;
        if (!IsTailnetQuic(context) || connection.RemoteIpAddress is not { } ip) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var peer = new IPEndPoint(ip, connection.RemotePort);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            using var response = await daemon.GetAsync("/localapi/v0/whois?proto=udp&addr=" +
                Uri.EscapeDataString(peer.ToString()), timeout.Token);
            if (!response.IsSuccessStatusCode) return false;
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(context.RequestAborted));
            var root = json.RootElement;
            var node = root.GetProperty("Node");
            // As with Serve, tagged nodes have no user identity. Reject routers
            // representing a subnet and require the peer's own host address.
            var address = $"{ip}/{(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)}";
            return (!node.TryGetProperty("Tags", out var tags) || tags.GetArrayLength() == 0) &&
                node.GetProperty("Addresses").EnumerateArray().Any(a => a.GetString() == address) &&
                root.GetProperty("UserProfile").GetProperty("LoginName").GetString() == admin;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    public void Dispose() => daemon.Dispose();
}
