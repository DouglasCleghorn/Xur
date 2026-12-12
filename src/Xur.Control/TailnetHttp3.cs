using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Xur.Domain;

namespace Xur.Control;

// Serve owns TCP 443 and forwards to serve.sock. QUIC terminates here, so it
// needs the same certificate and an independent, authenticated peer lookup.
internal sealed class TailnetHttp3(Appliance appliance, ApplicationLog log) : IDisposable
{
    readonly int port = int.TryParse(Environment.GetEnvironmentVariable("XUR_TAILSCALE_QUIC_PORT"), out var p)
        && p is > 0 and <= 65535 ? p : 443;
    readonly HttpClient daemon = LocalClient.Create(Environment.GetEnvironmentVariable("XUR_TAILSCALED_SOCKET")
        ?? "/run/tailscale/tailscaled.sock");
    sealed record Identity(string Host, string StableId, SslStreamCertificateContext Chain);
    volatile Identity? identity;
    bool listening;
    (string Host, string StableId)? lastNode;
    long retryAt;

    public void Configure(KestrelServerOptions kestrel)
    {
        var reason = port == appliance.Port + 363 ? "port reserved for direct HTTPS" : LocalTls.QuicUnavailableReason(port);
        if (reason != null)
        {
            log.Write("Tailscale", LogLevel.Warning, $"QUIC unavailable ({reason}). Tailscale HTTPS will use Serve over TCP.");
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

    SslStreamCertificateContext? Current(TailnetNode node)
    {
        if (identity is not { } id || id.Host != node.Host || id.StableId != node.StableId) return null;
        var leaf = id.Chain.TargetCertificate;
        var now = DateTime.UtcNow;
        return leaf.NotBefore.ToUniversalTime() <= now && now < leaf.NotAfter.ToUniversalTime() ? id.Chain : null;
    }

    // Certificate issuance can take time. Keep it off the enrollment and
    // request paths, and never request a name supplied by a client.
    public async Task MaintainCertificate(CancellationToken stop)
    {
        try
        {
            while (listening && !stop.IsCancellationRequested)
            {
                try { await Refresh(stop); }
                catch (Exception error) when (!stop.IsCancellationRequested)
                {
                    retryAt = Environment.TickCount64 + 60_000;
                    // Never log the daemon response, which contains private key material.
                    log.Write("Tailscale", LogLevel.Warning, $"Could not refresh the Tailscale HTTP/3 certificate ({error.GetType().Name}). Retrying automatically.");
                }
                await Task.Delay(TimeSpan.FromSeconds(3), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    async Task Refresh(CancellationToken stop)
    {
        var node = appliance.HttpsNode;
        if (node == null)
        {
            identity = null;
            lastNode = null;
            return;
        }
        // A wall-clock correction can invalidate a previously valid chain
        // before its next scheduled refresh. Keep failed attempts rate limited.
        if (lastNode == (node.Host, node.StableId) && Environment.TickCount64 < retryAt &&
            (identity == null || Current(node) != null)) return;
        if (Current(node) == null) identity = null;
        lastNode = (node.Host, node.StableId);
        retryAt = 0;
        var pem = await daemon.GetStringAsync($"/localapi/v0/cert/{node.Host}?type=pair&min_validity=24h", stop);
        var certificates = new X509Certificate2Collection();
        X509Certificate2? leaf = X509Certificate2.CreateFromPem(pem, pem);
        try
        {
            var now = DateTime.UtcNow;
            var remaining = leaf.NotAfter.ToUniversalTime() - now;
            if (!leaf.MatchesHostname(node.Host, allowWildcards: false, allowCommonName: false) ||
                remaining <= TimeSpan.Zero || leaf.NotBefore.ToUniversalTime() > now)
                throw new InvalidDataException();
            certificates.ImportFromPem(pem);
            var chain = SslStreamCertificateContext.Create(leaf, certificates, offline: true);
            if (appliance.HttpsNode is not { } current || lastNode != (current.Host, current.StableId)) return;
            identity = new(node.Host, node.StableId, chain);
            leaf = null; // The published context owns the leaf while handshakes are in flight.
            retryAt = Environment.TickCount64 + (long)Math.Min(TimeSpan.FromHours(12).TotalMilliseconds, remaining.TotalMilliseconds / 2);
        }
        finally
        {
            leaf?.Dispose();
            foreach (var certificate in certificates) certificate.Dispose();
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
        if (!IsTailnetQuic(context) || connection.RemoteIpAddress is not { } ip || appliance.HttpsNode is not { } self)
            return false;
        return await self.IsAdministrator(daemon, new IPEndPoint(ip, connection.RemotePort), admin, context.RequestAborted) &&
            appliance.HttpsNode is { } current && current.StableId == self.StableId &&
            current.Matches(self.Host, connection.LocalIpAddress);
    }

    public void Dispose() => daemon.Dispose();
}
