# Copilot handoff for the new project

Use this prompt after moving the folder into the new project's workspace:

> Implement server-side automatic deployment from the approved Git branch,
> using the MediaDock behavior described in this folder as a reference.
> First inspect this project's source, tests, Compose configuration, existing
> deployment instructions and repository status. Identify its actual Git URL,
> branch, services, ports, database, migrations, tests and health/version
> contracts. Ask the owner for missing choices rather than assuming them.
>
> Implement an independent systemd timer and one-shot deployment pipeline
> with a clean commit-pinned staging gate, web lint/tests/build, .NET unit and
> applicable Docker-backed integration tests, isolated image build, protected
> fresh backup, reviewed migrations, SHA-tagged release, readiness and image
> identity checks, locks, failure markers, logs and operator-led recovery.
> Handle the first installation explicitly. Preserve no-op and failed-SHA
> behavior. Use dedicated names, paths, credentials, database and volumes;
> leave the existing MediaDock installation untouched.
>
> Read the tunnel, backup, security and monitoring guides in this folder.
> Design the approved Tunnel/Access route and reconnection behavior; independent
> scheduled backups, off-host protection and restore drills; least-privilege
> authorization and network controls; and actionable failure and staleness
> alerts. Treat these guides as requirements to adapt, not proof that the
> corresponding host settings or monitoring already exist.
>
> Reconcile unattended deployment with production migration approval: fail
> closed when a migration requires approval that is not recorded for the
> exact change and target. Do not silently skip a backup, test or check.
> Cover success, no-op, failure, concurrency and wrong-target cases with
> focused tests and provide a setup/restore runbook.
>
> Default to loopback; any LAN access needs a specific-interface bind and
> independently scoped host firewall allowlist. Keep keys, passwords, host
> address and credentials out of tracked files and logs. SSH profile access
> is described in the handoff; reuse the shell and let the operator enter
> sudo passwords directly. Ask before deploying, changing host/network
> configuration, applying production migrations or enabling the timer.
> Verify host state, do not infer it from repository files. A Docker socket
> is root-equivalent; only trusted reviewed code and operators may access it.

The reference files are snapshots, not commands to run. The new project must
implement and test its own solution, including any differing database,
authentication, application and deployment contracts.
