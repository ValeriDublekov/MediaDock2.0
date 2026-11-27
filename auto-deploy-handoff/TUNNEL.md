# Cloudflare Tunnel handoff

This is a design and operator checklist, not a configured route. The new
hostname, access policy, connector and application contract are not known.
Get approval before changing Cloudflare, Docker networks, DNS or the host.
Check actual host and Cloudflare state first without exposing tokens.

## Existing reference and isolation

Historical MediaDock documentation describes a remote-managed Cloudflare
Tunnel, a pinned connector image, a separate Docker bridge containing its API
and connector, no connector-published host port, and Cloudflare Access. It
does not prove today's configuration or deny paths. The
[attachment helper](reference/attach-cloudflared-network.sh.txt) reconnects
MediaDock's API to its bridge; the
[systemd drop-in](reference/mediadock-next-deploy-cloudflared.conf.txt)
invokes it after a successful deploy service. Both contain MediaDock names:
adapt them; never install or run the copies unchanged.

Prefer a separately named bridge and connector for the new app. If an
operator proposes sharing an existing connector, explicitly review its access
to every attached network and the effects on the existing app; a dedicated
bridge alone does not isolate a connector with access to multiple bridges.
Never attach a connector to a Compose network containing PostgreSQL merely
for convenience. Avoid collisions in network names and container DNS aliases.

## Configure the new route

1. Choose the approved public hostname, edge access policy, connector
   ownership, image digest and update process. Decide which endpoints are
   public and which require access controls; Cloudflare Access is an extra
   perimeter, not application-level authentication or authorization.
2. Provide a dedicated bridge with only the intended connector and new API.
   The route must resolve the new API's network alias and its actual internal
   port. The connector needs no published host port. Do not expose PostgreSQL.
3. Store the connector credential in a protected host secret file or secret
   manager, not Git, logs, chat, shell history, or command arguments. Allow
   read access only to the connector's actual runtime identity; verify the
   ownership, mode and mount are appropriate for that identity. Pin the
   connector image digest and configure an appropriate restart policy.
4. Configure forwarded headers in the new application only if needed. Trust
   the actual dedicated connector network and the correct number of proxy
   hops; never trust a wildcard or the broad default Compose network. Test
   that a direct client cannot spoof the client IP or HTTPS scheme. Configure
   the exact HTTPS hostname and OAuth callback if authentication uses one.
5. Account for API container recreation and host restart. Either declare the
   external bridge in the new Compose service or implement an idempotent
   attachment helper and reviewed systemd integration. The reference
   `ExecStartPost` runs after successful service execution; it does not prove
   that the tunnel route was available during the deployment's own checks.
   Test the actual order and report reconnection failure rather than assuming
   the tunnel works.
6. Preserve loopback as the default direct bind. If LAN access is separately
   approved, use a specific interface and a scoped Docker-aware firewall
   allowlist. Check direct origin, alternate hostname, IPv4/IPv6, router
   forwarding and untrusted LAN denial without changing MediaDock rules.

## Acceptance

From approved locations, verify the expected public HTTPS hostname, Access
challenge, application login/authorization and exact callback; verify that an
unauthorized user cannot access protected API data. Test the connector and
route after API recreation, host restart and a real approved deployment.
Check network membership and DNS alias resolution. Verify that direct-origin
and untrusted-source requests are denied, with `/health` kept private or
edge-denied if that is the policy. Record results with date and deployed SHA.
Do not treat an Access redirect or a healthy connector alone as end-to-end proof.
