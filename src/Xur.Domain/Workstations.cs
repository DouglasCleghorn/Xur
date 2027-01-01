namespace Xur.Domain;
public record StationStreamStatus(string Id,string State,bool Headless,string? Error=null,int Port=47989,string Version="2026.914.233613");
public record StationPairRequest(string PairingId,string Pin,string Name);

// Private agent-to-control response. Only the display name and numeric IDs cross into the browser.
public record MoonlightWebEndpoint(int Port, string Header, string CertificateHash);
public record MoonlightWebSession(string Name, uint HostId, uint AppId, MoonlightWebEndpoint Endpoint);
