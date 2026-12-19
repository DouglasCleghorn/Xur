// Exercise the real manager with exact protocol versions. A TCP retry must not
// make the QUIC test pass. Trust only this test instance's generated certificate.
#:property RestorePackagesWithLockFile=false
#:property Http3Support=true
using System.Net;
using System.Security.Cryptography.X509Certificates;

if (!System.Net.Quic.QuicConnection.IsSupported) throw new Exception("Missing MsQuic in the HTTP/3 probe");
using var certificate = X509CertificateLoader.LoadPkcs12FromFile(args[0], null);
using var handler = new HttpClientHandler
{
    UseProxy = false,
    AllowAutoRedirect = false,
    ServerCertificateCustomValidationCallback = (_, peer, _, _) => certificate.Equals(peer)
};
using var client = new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:19173"), Timeout = TimeSpan.FromSeconds(10) };
foreach (var version in new[] { HttpVersion.Version11, HttpVersion.Version20, HttpVersion.Version30 })
{
    using var request = new HttpRequestMessage(HttpMethod.Get, "/health")
    {
        Version = version,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact
    };
    using var response = await client.SendAsync(request);
    response.EnsureSuccessStatusCode();
    if (response.Headers.Contains("Server")) throw new Exception($"HTTP/{version} disclosed the server");
    if (response.Version != version) throw new Exception($"Expected HTTP/{version}, received {response.Version}");
    if (version.Major < 3 && (!response.Headers.TryGetValues("Alt-Svc", out var values) ||
        !values.Any(value => value.Contains("h3=\":19173\""))))
        throw new Exception($"HTTP/{version} did not advertise HTTP/3 on the HTTPS port");
}
using var denied = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/profiles")
{
    Version = HttpVersion.Version30, VersionPolicy = HttpVersionPolicy.RequestVersionExact
});
if (denied.StatusCode != HttpStatusCode.Unauthorized) throw new Exception("Expected an unauthenticated HTTP/3 request to be rejected");
Console.Error.WriteLine("Direct HTTPS passed over HTTP/1.1, HTTP/2 and HTTP/3, including Alt-Svc and authentication.");
