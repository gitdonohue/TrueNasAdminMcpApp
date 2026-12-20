# Security policy

## Reporting a vulnerability

Please use GitHub private vulnerability reporting on the repository rather than opening a public issue that contains credentials, host details, or an exploit against a production NAS.

## Deployment requirements

- Generate unique managed MCP keys of at least 32 random bytes and a separate, revocable TrueNAS API key. The first-run setup code is sensitive while setup is pending: complete setup promptly and do not share startup logs containing it.
- Use HTTPS for MCP. The simple first-run manifest auto-generates a self-signed certificate for encrypted initial setup; install a trusted PFX before exposing the service beyond a trusted LAN. HTTP is supported only on loopback behind a TLS reverse proxy on the same NAS; never publish it to a network interface. Use `wss://` for TrueNAS unless you have explicitly assessed plaintext transport risk.
- Restrict the persistent `/data` directory to container UID `1000`. It contains key hashes, activity metadata, and—when configured through the setup wizard—the TrueNAS API key. Setup-created files are written with owner-only permissions. Never make this directory publicly readable or writable, and back it up securely.
- Keep the service on a trusted LAN or VPN. Do not expose the MCP endpoint directly to the internet.
- The zero-edit quick-start manifest uses `AllowedHosts: "*"` because the NAS address is not known in advance. It is intended for a trusted LAN; for production, restrict `AllowedHosts` and firewall access to the intended clients using the hardened deployment.
- Grant the TrueNAS API key only the roles required for your use case. Enable read-only mode for monitoring-only deployments.
- Treat write confirmation as an LLM safety control, not a replacement for network authorization, backups, or human change control.

Never include bearer tokens, API keys, PFX passwords, private keys, setup codes, dumps, or production API responses in bug reports.
