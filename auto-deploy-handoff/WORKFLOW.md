# Git-to-server workflow

## What the MediaDock source does

This is server-side polling, not a GitHub Actions workflow or webhook. The
[timer](reference/mediadock-next-deploy.timer.txt) starts a systemd one-shot
service five minutes after boot and five minutes after the previous run becomes
inactive. A long build therefore shifts the next check; overlapping deployments
are prevented with a lock.

The [deployment script](reference/deploy.sh.txt), running as root, checks its
paths, ownership, permissions, firewall and production checkout. It runs Git
operations as the dedicated deployment account, fetches the configured `main`
branch from the expected origin and compares the remote commit with the last
deployed SHA. If equal, it exits without a deploy.

For a new SHA it creates a clean detached staging worktree, without the
production `.env`, and runs the [test gate](reference/test.sh.txt) there. The
gate runs web lint, tests and build, .NET unit and Docker-backed integration
tests, then builds an API validation image. A failed gate records that SHA;
subsequent polls skip it until a new SHA arrives or an operator explicitly
clears the gate-failure marker. Gate and deployment logs are protected.

After the gate, the script fast-forwards the production checkout, builds the
release image tagged with the full SHA and embeds version metadata. It calls
the [backup service](reference/mediadock-next-backup.service.txt), checks a
fresh dump and validates its archive. It records a recovery marker containing
target SHA, previous SHA and backup path before stopping the API, runs the
one-shot migration, starts the target image, checks readiness, image/version
identity and bind address, and only then records success and removes the
recovery marker. Failure after that marker blocks later automatic attempts
until an operator handles recovery. Successful runs update the installed
runner from the validated checkout; optional success email is best-effort.

The [backup script](reference/backup.sh.txt) dumps the Compose PostgreSQL
database, validates with `pg_restore -l`, keeps 14 daily dumps and uses the
shared Restic lock. Listing an archive does **not** prove restoration.

## What must be adapted

Do not install or run these reference files. In the new repository implement
and test equivalents after identifying the actual project contract:

| Area | Required choices and changes |
| --- | --- |
| Git | Exact approved repository URL and branch, trusted writers/branch protection, public versus private fetch credentials, clean staging worktree, commit resolution and fast-forward policy. |
| Namespace | Unique project/account, checkout, staging, Compose project, service and container names, images, database, volumes, deploy state, log, lock, backup, installed scripts and systemd unit names. Never target MediaDock resources. |
| Application | Actual Dockerfile, Compose file and service names, test projects, npm scripts, .NET/Node versions, health endpoint, image metadata and method of checking the running image. |
| Database | Exact target, dedicated credentials and migration command, backup format/tool version, persistent volumes and recovery procedure. Never assume MediaDock's `migrate` profile or its database user. |
| Network | Default to loopback; configure a separate free API port. For approved LAN use, bind a specific interface and implement a matching API-port-scoped Docker-aware allowlist. MediaDock's script **rejects loopback** and requires its own firewall unit: adapt these checks rather than copying them. |
| Host services | New deploy/backup service and timer names, sandbox `ReadWritePaths`, user/group and permission checks, environment files, output retention and alerting. Review shared host resources and coordinate backups and deployment scheduling. |
| Release policy | Define who may push the tracked branch and which changes may be automatically deployed, including schema compatibility and production migration approval. An automatic push is not a blanket approval for destructive migrations. |

Use the [image verification reference](reference/verify_deployed_image.py.txt)
only after adapting its MediaDock metadata names. The
[firewall reference](reference/mediadock-next-docker-user.sh.txt) modifies a
shared `DOCKER-USER` chain: it must be carefully adapted and independently
reviewed, and must never remove or weaken the existing application's rules.
The [environment example](reference/mediadock-next-deploy.env.example.txt)
contains MediaDock-specific values, not new-project defaults.

Docker socket access is root-equivalent. A root service that executes scripts
from a repository effectively trusts anyone who can alter the tracked branch;
limit repository/branch write access, require review, and do not expose a
world-writable deployment-control socket. Do not mount production secrets or
volumes into the gate. Pin and maintain appropriate tool images and use
non-production validation settings. Only the integration gate needs the
Docker socket if its Testcontainers configuration requires it.

The first rollout needs special handling: MediaDock's existing runner requires
an already running API image with a commit-SHA tag to establish the previous
release. A new empty installation does not meet that precondition. Establish a
reviewed, validated initial release and state deliberately, or implement a
separately tested first-install path; do not invent an old SHA or disable
recovery checks.

## Security and migrations

Loopback is not authentication against local users. LAN/firewall rules are not
application authorization. Internet access additionally requires approved
authentication, authorization, HTTPS, proxy trust and denial testing.
PostgreSQL should not be publicly published. Separate runtime database
privileges from migration/administrative credentials.

Production schema changes require review of the exact target and pending
migrations, a validated fresh backup, an isolated restore drill and explicit
approval of the data outcome. Implement a fail-closed way to stop automated
rollout when that approval is absent, particularly for destructive or
backward-incompatible changes. A successful test gate, `Down` migration, or
readiness endpoint alone does not provide that approval or establish
recoverability. Keep Data Protection keys and other state in the recovery plan.
