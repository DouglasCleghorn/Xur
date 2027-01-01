# Browser requests, compression and explicit exceptions

Xur serves the manager over HTTPS, including its private Tailscale Serve socket.
Plain HTTP only redirects safe navigation; it rejects mutations. The app enables
no CORS origins. Browser requests with an Origin must match the exact scheme,
host and port. Fetch Metadata rejects cross-origin and sibling-site subrequests;
opaque (`null`) origins are rejected. The referrer policy is `same-origin` so local
forms retain their real origin while external sites receive no referrer.

All Xur Kestrel hosts disable the automatic `Server` header at the listener,
including installer diagnostics and private sockets. The streaming and
Unsloth proxies also discard any `Server` header supplied by a backend.

Direct manager HTTPS uses HTTP/1.1 and HTTP/2 over TCP 8443 and advertises
HTTP/3 over UDP 8443 through `Alt-Svc`. All three use the same certificate
and authentication checks. Some clients require a trusted certificate for QUIC
even after a user has accepted a self-signed certificate in the browser.
When MsQuic is unavailable or UDP is already occupied at startup, the manager
logs a warning and serves HTTPS over TCP alone. Keep TCP accessible even on
networks that permit UDP. The installer continues to use local sockets.

The tailnet manager URL uses Tailscale Serve on TCP 443. Xur advertises
`h3=":443"` for 60 seconds on that origin once Serve is configured and the
node certificate is ready. Kestrel terminates QUIC on UDP 443. It accepts
only the current node's Tailscale IP addresses and DNS name, checked at TLS
handshake and again on each request. The manager obtains the certificate
chain and key in memory over the local tailscaled Unix socket using the
node's verified certificate domain. It refreshes them every 12 hours and
stops advertising HTTP/3 if the certificate expires or the node disconnects.
Funnel requests receive no tailnet advertisement. The host firewall limits
UDP 443 to traffic between Tailscale address ranges. The installer and agent
use the default firewalld zone and leave interface assignments alone. If
`tailscale0` uses a custom zone, allow UDP 443 there. Tailnet policy must
also permit UDP 443 from the intended clients.

Cookie-authenticated mutations require ASP.NET Core antiforgery validation.
Secure cookies (Lax for remembered sign-in, Strict for setup and antiforgery),
frame blocking, `form-action 'self'`, and the origin check are additional
protections. They do not replace token validation. Login
forms also require antiforgery. JSON bootstrap/login exchanges require JSON and
pass the same browser-origin check; HTML forms cannot submit those exchanges.

Browser account sessions have no server time limit; setup and API sessions expire
after eight hours. The persistent session cookie renews on authenticated visits.
Browser cookie validation ignores lifetime claims from older bundles while still
validating the signature, account, issuer, audience and purpose; bearer validation
enforces expiry. Lax sign-in cookies accompany safe top-level external navigation.
The login page checks for an existing session on `pageshow` and before submission,
recovering older Strict cookies and restored login tabs without asking for credentials.
Login refreshes only its antiforgery token through an uncached same-origin GET
before form submission, so restored tabs and changed login state do not discard
entered credentials. The POST still requires a valid token and cookie, including
when it negotiates JSON for the browser's optional password-save API. Only
successful password authentication can trigger that save request; a rejected save
does not affect the session. Browsers without that API use native form navigation.

`app-fetch.js` supplies the per-page request token on same-origin requests only.
Authenticated read APIs can use gzip/Brotli over HTTPS only after the server
validates that token and its cookie. Invalid tokens are rejected. No-token reads
remain uncompressed. Conditional reads use weak content ETags and `304` for
unchanged bodies. The browser retains a bounded cache in page memory only.

The manager's Blazor Interactive Server circuit uses the existing browser or
trusted administrator identity and same-origin checks. SignalR negotiation
sends the page's antiforgery token. The framework sends a form beacon to
`/_blazor/disconnect` when leaving a page. That cleanup route accepts the
framework's protected circuit ID without an antiforgery header only when
the authenticated request includes an explicit matching Origin.
Browser sign-out stops subscriptions for that session across connected tabs.
After a restart, clients check the authenticated Blazor endpoint before
resuming. The live component persists only the update notice. Private setup
flows and telemetry subscriptions are requested again by the page. Mutations
still use the authenticated forms and APIs. The circuit accepts only registered
reads with bounded ranges.
T3 setup progress stays within the requesting circuit and requires the provider
and existing flow ID. GPU and network history use per-viewer cursors, resetting
on reconnect or a change of range.

Login/setup HTML, credential minting, configuration exports, streaming inference
and downloads are outside dynamic response compression. This avoids compressing
credential-bearing or reflected HTML and does not delay streaming tokens. JSON
responses retain `Cache-Control: no-store`. Conditional reads use only page memory. Large responses spool to a
temporary file in an owner-only directory during ETag calculation; the spool is deleted when the request completes. TLS protects transport, while the request
token and origin checks restrict access to the compression oracle (BREACH).

Public, immutable-at-publication static assets contain no user data or credentials.
.NET 11 `MapStaticAssets` serves publish-time gzip/Brotli variants for manager
scripts, styles and the local TrueType font. Shared styles and scripts use
content-fingerprinted URLs with immutable caching. The font has a one-hour
freshness lifetime. Stable URLs still support content-based ETags and `304`
responses. Static endpoints remain inside the security middleware. The network-only service
worker does not retain authenticated pages or API responses.

## Deliberate exceptions

- **Issued API keys and explicit bearer sessions:** nonbrowser clients can make
  authorized `/api/*` or `/inference/*` requests without a browser antiforgery
  cookie. API-key scope, expiry and revocation still apply; keys cannot mint other
  credentials. Supplying a bearer does not bypass a conflicting browser Origin or
  Fetch Metadata header. Bearer-only responses do not opt into compression.
- **Tailscale Serve** supplies a Tailscale identity header through its dedicated
  private Unix socket, matched to the confirmed administrator. Public listeners ignore that
  identity header. Serve rewrites the Host for Unix backends, so only that
  private socket accepts its overwritten `X-Forwarded-Host` to recover the original
  HTTPS origin. Public listeners ignore forwarding headers. Malformed or multiple
  forwarded hosts are rejected; Origin and Fetch Metadata checks still apply.
  Tailscale browser mutations still require antiforgery tokens.
- **Tailscale HTTP/3** uses tailscaled's local WhoIs API with the UDP peer's
  actual address and port. Administrator access requires a configured manager
  account, an untagged remote node owning that exact IP and a login matching
  the confirmed administrator. Loopback, the appliance's own Tailscale IPs
  and its stable node ID cannot grant administrator access. Local users must
  sign in separately. A failed lookup grants no identity. Normal manager
  sign-in, bearer, origin and antiforgery checks still apply. Direct HTTPS on
  8443 never uses this lookup.
- **Local console:** `/local/*` is accessible only through the private local Unix
  socket. It is not exposed through LAN HTTPS or the Serve socket.
- **t3os screen previews** use an authenticated HTTPS browser session and
  a same-origin, antiforgery-protected POST to `/api/t3os/screens`. API keys
  and bearer tokens cannot read screens. The agent verifies the active
  container and runs the reader as the guest desktop user. It accepts
  display numbers for the main desktop and registered agent screens only.
  The reader requests the list over the guest's private control socket
  and captures X11 pixels in memory. It accepts no input events, opens no
  listener and requires no VNC credentials. Responses use `private, no-store`.
- **Workstation browser access** requires an authenticated manager browser
  over HTTPS. Bearers and API keys cannot open the viewer. A request with a
  valid antiforgery token prepares one workstation and issues a single-use
  ticket that expires after two minutes. The WebSocket upgrade requires an
  explicit matching Origin and a valid ticket for that workstation. Control
  connects only to the stream route of the agent-selected loopback bridge,
  pins its certificate and supplies a private identity header. Browser cookies
  and Moonlight management requests stay out of the relay. Each bridge runs
  as a separate dynamic user and stops with its Sunshine service.
- **Workstation profile controls:** a separate length-framed JSON Unix socket
  accepts only state, preview, unload preview and plan approval. Kernel
  `SO_PEERCRED` identifies the caller, and the root-private agent validates its
  active registered workstation. Preview ownership binds UID, workstation and
  expiry; the usual plan/digest and runtime checks govern application. Display
  responses exclude private commands and configuration. Profile access policy
  is checked again on approval, and application maintenance blocks mutations.
  This socket never grants web sessions, profile editing or arbitrary agent
  actions. Web and server-console routes keep their existing transport boundaries.
- **Top-level safe navigation:** external links may open a GET/HEAD page. They do
  not authorize mutations; protected data still requires authentication. The
  public health/status and login/bootstrap entry points intentionally allow access
  before login, but account creation remains restricted to a valid setup session.
- **Static assets:** fixed CSS, JS, fonts, icons and the app manifest are public
  and precompressed without antiforgery; they contain no runtime secrets.

The settings HF_TOKEN is stored in an owner-only file and is not returned by the
token settings API, shown in a form or embedded in a recipe. The lightweight
configuration JSON excludes it; the HTTPS-only
[recovery ZIP](../usage/configuration-backup.md) includes Hugging Face credentials
and other private identities and must be stored as a private, unencrypted backup.
Direct model
requests attach it only to HTTPS `huggingface.co` on the default port. Redirects
use .NET's authorization-stripping behavior; signed CDN URLs need no bearer.
Model containers receive a read-only token file through `HF_TOKEN_PATH`, not the
secret value in process arguments. Updating/removing it applies to new model
containers after unloading/reloading; existing mounted files remain until stopped.
Downloaded models remain on disk. Logs redact raw Hugging Face tokens.

References: [ASP.NET antiforgery](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-11.0),
[HTTPS compression](https://learn.microsoft.com/en-us/aspnet/core/performance/response-compression?view=aspnetcore-11.0),
[static asset mapping](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/static-files?view=aspnetcore-11.0),
[Hugging Face environment variables](https://huggingface.co/docs/huggingface_hub/main/package_reference/environment_variables).
