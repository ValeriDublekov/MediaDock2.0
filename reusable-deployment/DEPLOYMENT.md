# Deployment and configuration guide

This guide describes a pattern to adapt, not a verified installation. The
new project and its runtime contract are not known yet. Review the
[reference snapshots](reference/) rather than executing them: they operate on
MediaDock's production paths, services and database.

## Separate the projects

Before any writes, inspect the host's current Compose projects and published
ports, Docker networks/volumes, systemd units/timers, firewall, backups and
available disk space. Agree on a distinct checkout/staging directory, Compose
project name, image names, database and volume names, API port, deploy/backup
units, state/log/lock files and backup directory. Use explicit Compose project,
file, environment file and project directory in every operational command.
Never use an existing project's `.env`, volume, database or credentials for the
new project. Keep the existing deployment and its firewall rules untouched.

The [Compose example](templates/compose.yaml.example) is intentionally
incomplete: adapt the API image, application-specific configuration, health
checks, migration entrypoint and storage to the new application. It has no
published database port and publishes the API on loopback by default. Use a
different free API port. With `--env-file`, Compose `config` may reveal secrets:
do not paste or store its output in logs or chat.

## Network and secrets

- Keep the API loopback-bound by default. Loopback is not authentication; other
  local host processes can still connect.
- If LAN access is explicitly approved, bind a specific trusted interface and
  use a narrowly scoped Docker-aware host firewall allowlist for the new API
  port; test allowed and denied clients without weakening existing rules.
  Treat an unauthenticated API as unsafe for untrusted clients.
- For internet exposure, independently implement and verify authentication,
  authorization, HTTPS and edge policy. A tunnel, reverse proxy, firewall or
  forwarded headers alone do not provide application authorization. Trust
  forwarded headers only from the actual dedicated proxy network and configure
  the application's exact proxy-hop behavior.
- Keep secrets in a separately protected, ignored host environment file or a
  secrets manager, with least-privilege access. Never put secrets in Git,
  command arguments, browser bundles, logs or copied example files. Account
  for credentials in database dumps and for application key rings in backups.
  Docker socket access is effectively root access; only trusted code may use it.

## Gate, backup, migration and rollout

The disabled [deployment](templates/deploy.sh.example) and
[backup](templates/backup.sh.example) templates specify the required stages.
Before enabling either, implement and test the application-specific steps in an
isolated environment, including negative paths:

1. A clean checkout of the exact approved commit; run web lint/tests/build,
   .NET unit and Docker-backed integration tests, and build the actual release
   image. Do not mount production secrets or volumes in the gate.
2. Serialize backup/deployment operations. Make an independently scoped,
   protected database dump, validate its archive, and regularly test a restore
   into an isolated database. Include other persistent application state.
   Archive listing alone is not proof of restoreability.
3. Inspect the exact target database and pending EF migrations, assess data
   loss, validate the backup and obtain explicit operator approval before
   applying production migrations. A readiness endpoint does not establish
   migration state. Do not assume EF `Down` restores deleted data.
4. Deploy the validated, commit-tagged image; verify readiness, application
   behavior, running image identity and target commit. Record success only
   after verification. Persist a failure marker before the first production
   mutation and block further deploys after a failure until reviewed recovery.
5. Document and rehearse recovery from a verified backup and the previous
   release. Do not automatically roll back an incompatible schema, delete
   volumes or replace the existing project's resources.

Set up separate systemd services/timers only after manual deployment and
restore drills succeed. Avoid overlapping host backup windows and coordinate
any shared backup lock with the existing backup operator. Do not enable a
timer merely because a template exists. Deployment, firewall, migration and
backup changes each require appropriate operator approval.
