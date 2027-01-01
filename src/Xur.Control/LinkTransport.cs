using System.Diagnostics;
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

public sealed record LinkRequest(string Action, string Id, string? StationId = null, string? Pin = null,
    string? Secret = null, string? Name = null);
public sealed record LinkOffer(string Id, string Address);
public sealed record LinkInventory(bool ShareMoonlight, LinkDesktop[] Desktops, bool ShareModels = false);
public sealed record LinkedServer(string Id, string Name, string Address, string State, LinkDesktop[] Desktops,
    double? RoundTripMs = null, bool ShareModels = false);

public class LinkTransport(X509Certificate2 identity,
    Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null)
{
    public const string Path = "/links/v1";
    public const string ChatPath = Path + "/chat/completions";
    public const string LinkHeader = "X-Xur-Link";
    public const string Host = "links.xur.invalid";
    public string Fingerprint { get; } = identity.GetCertHashString(HashAlgorithmName.SHA256);
    public sealed class MachineConnection;

    static bool Current(X509Certificate? certificate) => certificate is X509Certificate2 leaf &&
        leaf.NotBefore.ToUniversalTime() <= DateTime.UtcNow && DateTime.UtcNow < leaf.NotAfter.ToUniversalTime();

    // Select a separate identity via SNI. A normal manager connection never
    // requests a browser's client certificate. No additional port or DNS needed.
    public void Listen(ListenOptions listener, X509Certificate2 manager)
    {
        listener.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = hello =>
            {
                if (hello.ClientHelloInfo.ServerName != Host)
                    return ValueTask.FromResult(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = manager,
                        ApplicationProtocols = hello.SslStream == null ? [SslApplicationProtocol.Http3] :
                            [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11]
                    });
                hello.Connection.Features.Set(new MachineConnection());
                return ValueTask.FromResult(new SslServerAuthenticationOptions
                {
                    ServerCertificate = identity,
                    ApplicationProtocols = [SslApplicationProtocol.Http11],
                    EnabledSslProtocols = SslProtocols.Tls13,
                    AllowTlsResume = false,
                    ClientCertificateRequired = true,
                    // Self-signed peers prove key possession at handshake. The
                    // protocol checks the actual leaf pin or a one-use invite
                    // before any action. Never accept an HTTP certificate header.
                    RemoteCertificateValidationCallback = (_, cert, _, _) => Current(cert)
                });
            }
        });
    }

    HttpClient Client(LinkPeer peer, TimeSpan timeout, Action? handshake = null)
    {
        if (!peer.Valid()) throw new InvalidOperationException("Invalid linked server.");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectCallback = connect,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            SslOptions = new()
            {
                EnabledSslProtocols = SslProtocols.Tls13, AllowTlsResume = false,
                ClientCertificates = [identity],
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    handshake?.Invoke();
                    return Current(cert) && cert!.GetCertHashString(HashAlgorithmName.SHA256) == peer.Certificate;
                }
            }
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new UriBuilder("https", peer.Address, 8443).Uri,
            MaxResponseContentBufferSize = 512 * 1024,
            Timeout = timeout
        };
        // SocketsHttpHandler uses Host for TLS SNI and the URI for routing.
        client.DefaultRequestHeaders.Host = Host;
        return client;
    }

    public virtual async Task<T> Send<T>(LinkPeer peer, LinkRequest request, CancellationToken stop,
        Action<TimeSpan>? onRoundTrip = null)
    {
        int handshakes = 0;
        using var client = Client(peer, TimeSpan.FromSeconds(request.Action == "pair" ? 45 : 5),
            () => Interlocked.Increment(ref handshakes));
        if (request.Action == "models") client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
        var result = await Post<T>(client, request, stop);
        if (onRoundTrip == null || request.Action != "inventory") return result;

        // Time a small request on the authenticated connection. Never report
        // a new handshake or workstation discovery as link latency.
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(stop);
        probe.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            var start = Stopwatch.GetTimestamp();
            if (await Post<bool>(client, new("status", request.Id), probe.Token) && handshakes == 1)
                onRoundTrip(Stopwatch.GetElapsedTime(start));
        }
        catch (HttpRequestException e) when (e.StatusCode != HttpStatusCode.Gone) { }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or JsonException) { }
        return result;
    }

    static async Task<T> Post<T>(HttpClient client, LinkRequest request, CancellationToken stop)
    {
        using var body = JsonContent.Create(request);
        await body.LoadIntoBufferAsync(4096, stop);
        using var response = await client.PostAsync(Path, body, stop);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(stop) ?? throw new JsonException();
    }

    public async Task<bool> Chat(ServerLink link,HttpContext context,HttpContent body)
    {
        using var client = Client(link.Peer,TimeSpan.FromMinutes(5));
        using var request = new HttpRequestMessage(HttpMethod.Post,ChatPath) { Content=body };
        request.Headers.Add(LinkHeader,link.RemoteId);
        return await ModelRelay.Send(context,client,request);
    }
}
