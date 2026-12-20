# Security policy

## Reporting a vulnerability

Please use GitHub private vulnerability reporting on the repository rather than opening a public issue that contains credentials, host details, or an exploit against a production NAS.

## Deployment requirements

- Use a unique MCP bearer token of at least 32 random bytes and a separate, revocable TrueNAS API key.
- Prefer HTTPS for MCP and always use `wss://` for TrueNAS unless you have explicitly assessed the risk of plaintext transport.
- Keep the service on a trusted LAN or VPN. Do not expose the HTTP endpoint directly to the internet.
- Restrict `AllowedHosts` and firewall access to the intended clients.
- Grant the TrueNAS API key only the roles required for your use case. Set `TrueNas__ReadOnly=true` for monitoring-only deployments.
- Treat write confirmation as an LLM safety control, not a replacement for network authorization, backups, or human change control.

Never include bearer tokens, API keys, PFX passwords, private keys, dumps, or production API responses in bug reports.
