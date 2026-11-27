# Host setup and verification

Use this as a checklist for the new project, not as permission to modify the
host. Obtain explicit approval before installation, firewall changes,
production migration or deployment. Replace every placeholder with reviewed
new-project values; never substitute MediaDock names.

Use the detailed [tunnel](TUNNEL.md), [backup](BACKUP.md),
[security](SECURITY.md), and [monitoring](MONITORING.md) guides alongside
this checklist.

## Connect and inspect

From this folder on the workstation:

```powershell
ssh -F .\.server-access.sshconfig mediadock
```

Keep the shell for the task. If administrative access is needed, run
`sudo -v` once and have the operator enter the password directly in that
terminal; never send it in chat or as a command argument. Reauthenticate in
the same shell if needed.

Record approved values for:

- Git URL, deployment branch, trusted writer policy and, for private Git,
  a restricted read-only credential and verified host keys.
- Unique deployment user/group, checkout and staging paths, Compose project,
  API image, database and volumes.
- Free API port and binding mode, app endpoint and expected image metadata;
  for LAN exposure, the approved interface, subnet and matching firewall rule.
- Deploy/backup unit names, state and log paths, operation lock, backup path,
  retention, schedule, protected off-host copy and restoration owner.
- Runtime, migration and backup database identities; protected environment
  and Data Protection key storage; exact migration and readiness contracts.

Inspect listeners, Compose projects, Docker networks/volumes and systemd
timers before selecting names or ports. Inspecting all containers or Compose
configuration can reveal secrets; do not copy such output to chat. Confirm
that new resources and any firewall rules do not collide with MediaDock or
other services. Do not expose `.env` or private credentials in logs.

## Build and install

1. Adapt the snapshots identified in [workflow](WORKFLOW.md) to the new
   repository. Add focused tests covering no-op, gate failure, migration
   failure, recovery marker, concurrent runs and wrong-target protection.
   Adapt the unit and timer references as well as their absolute paths,
   `EnvironmentFile`, sandbox write paths, ownership and execution identity.
2. On disposable infrastructure, validate the clean-SHA gate, actual
   release image, backups, exact migration command, health/image checks and
   recovery. Verify nonzero failures and no production secret mounts. Validate
   units using `systemd-analyze verify` on the host after adapting their paths.
3. Configure the new checkout, protected host environment, distinct state and
   backup directories, and new units with least privilege. Verify any
   executable invoked as root and all parent directories are not writable by
   untrusted users. Confirm the deploy account's Git fetch is non-interactive.
   Access to Docker is effectively root access, even for a non-root account.
4. Keep the new timer disabled. Arrange a protected backup and an isolated
   restore rehearsal, including application key material and any other
   persistent state. Coordinate the shared Restic backup lock and avoid
   overlapping host backup windows.
5. Explicitly approve and perform a first manual release using the
   new-project-specific bootstrap path. Verify the exact database/migration
   history, expected SHA/image, health, application behavior and networking.
   Do not assume the reference runner supports an empty first installation.
6. Only after the owner approves automated deployments and the production
   migration policy, start the new one-shot service manually and verify the
   no-op against the deployed SHA. Inspect `systemctl show`, `status
   --no-pager` and `journalctl -u <new-deploy-service> --no-pager`. The start
   can wait several minutes; do not interrupt it or start another.
7. After successful verification and explicit approval, enable the new timer.
   Push a reviewed, harmless change to the approved branch and verify one gate,
   one deployment and the expected running SHA; verify a subsequent no-op.
   Confirm the original application's units, health and firewall remain
   unchanged. A passing local suite is not identical to the Linux host gate.

For example, after installing and reviewing units named
`new-project-deploy.service` and `new-project-deploy.timer`, the operator can
use the following commands. Replace both names with the approved new-project
names. Verify and reload units only after approval for host configuration;
starting the service and enabling the timer require separate approval:

```sh
sudo systemd-analyze verify /etc/systemd/system/new-project-deploy.service /etc/systemd/system/new-project-deploy.timer
sudo systemctl daemon-reload
sudo systemctl start new-project-deploy.service
systemctl show new-project-deploy.service --property=Result --value
systemctl status --no-pager new-project-deploy.service
journalctl -u new-project-deploy.service --no-pager -n 100
sudo systemctl enable --now new-project-deploy.timer
systemctl list-timers new-project-deploy.timer --no-pager
```

Configure and review the separate backup service and timer first. Do not copy
these illustrative unit names or the reference installation commands verbatim.

## Failure handling

- **Gate failure:** the reference implementation records the failed SHA and
  skips that SHA on subsequent polls. Inspect its protected gate log; after
  fixing a transient cause, explicitly authorize retry of that SHA. Never
  bypass the gate by editing the deployed state.
- **Failure after recovery marker:** stop new automatic attempts, preserve
  logs and marker, identify exact target/previous SHA and backup, then follow
  the reviewed recovery procedure. Do not remove the marker until data,
  schema and running release are verified. Do not start an old image against
  a potentially incompatible migrated schema.
- **Recovery:** rehearse restoration to an isolated database first; obtain
  separate operator approval for production restore or data loss. Confirm
  target identities before writes. Do not delete volumes or use a different
  project's database as a rollback shortcut.

Commands and paths in the MediaDock snapshots are illustrative only. Never
clear its markers, restart its services, or change its rules while working on
the new project.
