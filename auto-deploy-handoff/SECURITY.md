# Security checklist

Complete and verify these controls for the new application; the existing
MediaDock configuration is not evidence that they are already in place.
Review host state first and obtain explicit approval before security,
credential, network or production changes.

## Access and network

- Keep the API loopback-bound by default and PostgreSQL private. Loopback
  prevents direct remote access but does not authenticate local processes; a
  proxy or tunnel can still expose a loopback service.
- For approved LAN access, bind a specific trusted interface and enforce an
  API-port-only Docker-aware firewall allowlist. Test both allow and deny paths
  without modifying or removing existing project rules.
- For internet access, require HTTPS and the approved edge policy, plus
  application authentication and authorization on protected endpoints.
  Cloudflare Access and firewalls do not replace app authorization. Verify
  direct-origin, router forwarding, alternate hostname and IPv4/IPv6 bypass
  denial from appropriate external and untrusted LAN clients.
- Trust forwarded headers only from the actual dedicated proxy network and
  correct hop count. Verify client-IP attribution and spoofing resistance;
  the application's rate limits depend on that attribution.
- Validate the real login flow, exact HTTPS callback, cookie flags, CSRF/origin
  checks, roles and anonymous API denial. Configure HSTS only after verifying
  HTTPS for the relevant hostnames. Check private response caching and
  security headers; test CSP before enforcing it. Do not expose development
  mock-auth services via a tunnel or port forward.

## Privileges, secrets and deployment

- Give the API a non-superuser database runtime role with only needed
  privileges; use separate controlled migration/administration credentials
  and test both allowed operations and denied DDL.
- Keep secrets, SSH keys, tunnel tokens, logs and backups out of Git and
  chat. Protect host files and backups with appropriate permissions and
  encryption; rotate exposed credentials. Do not include secrets in process
  arguments or client bundles.
- Docker socket access is effectively root. Run the release gate only on
  trusted reviewed commits, restrict branch writers and Docker access, and
  keep production secrets and volumes out of the gate.
- Avoid a root deployment-control socket unless required; if implemented,
  restrict caller identity, directory and socket permissions, and verify an
  unrelated host user cannot invoke it. A read-only bind mount does not stop
  connections to a Unix socket.
- Protect Data Protection keys and other state, or document forced
  reauthentication as part of recovery. Verify complete isolated restore.
- Configure reasonable rate and resource limits, administrator MFA,
  protected and redacted audit logs, dependency/image scanning for the exact
  release, patch cadence and incident ownership.

Record evidence against the actual deployed SHA/image and repeat relevant
checks after network, container or security changes. Passing tests or a health
check is not proof that external access and authorization are correct.
