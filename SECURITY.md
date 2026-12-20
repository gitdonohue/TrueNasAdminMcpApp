# Security policy

## Reporting a vulnerability

Please use GitHub private vulnerability reporting on the repository rather than opening a public issue that contains credentials, host details, or an exploit against a production NAS.

## Deployment requirements

- Use a unique MCP bearer token of at least 32 random bytes and a separate, revocable TrueNAS API key.
- Use HTTPS for MCP. HTTP is supported only on loopback behind a TLS reverse proxy on the same NAS; never publish it to a network interface. Use `wss://` for TrueNAS unless you have explicitly assessed plaintext transport risk.
- Store credentials in read-only secret files restricted to container UID 1000, not inline in Compose. Protect the passwordless PFX as a private key. Restrict the persistent `/data` directory to UID 1000; it contains key hashes and activity metadata.
- Keep the service on a trusted LAN or VPN. Do not expose the MCP endpoint directly to the internet.
- Restrict `AllowedHosts` and firewall access to the intended clients.
- Grant the TrueNAS API key only the roles required for your use case. Set `TrueNas__ReadOnly=true` for monitoring-only deployments.
- Treat write confirmation as an LLM safety control, not a replacement for network authorization, backups, or human change control.

Never include bearer tokens, API keys, PFX passwords, private keys, dumps, or production API responses in bug reports.
