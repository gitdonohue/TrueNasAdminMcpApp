# Security policy

## Reporting a vulnerability

Please use GitHub private vulnerability reporting on the repository rather than opening a public issue that contains credentials, host details, or an exploit against a production NAS.

## Deployment requirements

- Generate unique managed MCP keys of at least 32 random bytes and a separate, revocable TrueNAS API key. The first-run setup code is sensitive while setup is pending: complete setup promptly and do not share startup logs containing it.
- Use HTTPS for MCP. The simple first-run manifest auto-generates a self-signed certificate for encrypted initial setup; install a trusted PFX before exposing the service beyond a trusted LAN. The quick-start manifest also publishes port 8081. Plain HTTP `/Setup` and its static assets are allowed only while first-run setup is incomplete; setup entered over HTTP—including the TrueNAS API key and generated administrator token—crosses the network unencrypted, so use a trusted LAN or prefer the HTTPS setup URL. Once setup completes, HTTP `/Setup` and `/Admin` return 404. Plain HTTP `/mcp` requests are rejected until an administrator explicitly enables non-HTTPS MCP access in the admin UI; when enabled, tokens and tool traffic are unencrypted. Never enable HTTP MCP access on an untrusted network.
- Dedicated local-only HTTP ports 8082 (MCP only) and 8083 (admin only) accept plain HTTP so a local TLS reverse proxy can terminate HTTPS. Publish them only on loopback (`127.0.0.1`) or bind Kestrel directly to loopback; never expose them on a LAN/WAN interface. They still enforce MCP bearer authentication, anonymous-access policy, rate limits, MCP lockdown, and admin cookie authentication.
- Anonymous MCP access is off by default. Enabling it lets anyone who can reach the endpoint invoke tools with the server's TrueNAS permissions without a bearer token; invalid, expired, or revoked tokens are still rejected. Keep it disabled unless network isolation provides the required access control.
- MCP lockdown is available as an emergency stop: while enabled it rejects all MCP calls over HTTP and HTTPS with HTTP 503 and instructions to lift it in the admin page. The admin UI remains available. It is a service-level control, not a replacement for revoking keys or fixing an exposed network.
- Let's Encrypt certificate requests require explicit agreement to the Let's Encrypt Subscriber Agreement and use HTTP-01 validation on public port 80 (forwarded to this app's HTTP port). The issued private key, account key, and settings are stored owner-only under `/data/acme/`; protect and back up that directory. Renewal requires port 80 to remain reachable, and the configured domain must resolve to this service. Requesting a certificate does not change the HTTPS port; the certificate is selected via SNI on the existing HTTPS listener.
- Restrict the persistent `/data` directory to container UID `1000`. It contains key hashes, activity metadata, admin session protection keys, and-when configured through setup or the admin UI-the TrueNAS API key. The `dataprotection-keys/` key ring protects admin login and antiforgery cookies; losing it invalidates active admin sessions after a restart, and exposing it could allow forged admin cookies. Setup- and UI-created files are written with owner-only permissions. Never make this directory publicly readable or writable, and back it up securely.
- Keep the service on a trusted LAN or VPN. Do not expose the MCP endpoint directly to the internet.
- The zero-edit quick-start manifest uses `AllowedHosts: "*"` because the NAS address is not known in advance. It is intended for a trusted LAN; for production, restrict `AllowedHosts` and firewall access to the intended clients using the hardened deployment.
- Grant the TrueNAS API key only the roles required for your use case. Enable read-only mode for monitoring-only deployments.
- Treat write confirmation as an LLM safety control, not a replacement for network authorization, backups, or human change control.

Never include bearer tokens, API keys, PFX passwords, private keys, setup codes, dumps, or production API responses in bug reports.
