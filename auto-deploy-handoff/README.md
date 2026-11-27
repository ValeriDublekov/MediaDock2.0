# Automatic deployment handoff

This folder is a self-contained handoff for implementing the existing
MediaDock-style Git-to-server workflow for a **different project on the same
server**. It provides instructions and exact source snapshots, not a finished
deployment for the new project. No host configuration has been changed.

1. Read [workflow and adaptation](WORKFLOW.md) to understand the behavior and
   the code that must change.
2. Follow [host setup and verification](HOST_SETUP.md), including the manual
   first release, recovery drill, and approval before enabling the timer.
3. Plan the [Cloudflare Tunnel](TUNNEL.md), [automatic backup and recovery](BACKUP.md),
   [security controls](SECURITY.md), and [monitoring and alerts](MONITORING.md)
   before exposing or operating the new application.
4. Give [Copilot handoff](COPILOT_HANDOFF.md) to the assistant working in the
   new repository. It must inspect that repository before implementation.
5. The [reference snapshots](reference/) are the MediaDock implementation,
   renamed `.txt` to discourage accidental execution. They are **not safe to
   install or run unchanged**. Their paths, user, database, image, port,
   service and migration assumptions belong to MediaDock.

On 2026-11-23 a read-only SSH check showed the existing
`mediadock-next-deploy.timer` and `mediadock-next-backup.timer` enabled and
active, the last deployment service result `success`, and the firewall service
active. The deployment timer showed a five-minute `OnUnitInactiveSec`. This
does not verify which commit is running, the installed script contents,
current migration state, backup restorability, or reachability from the LAN.
Source snapshots below describe the repository implementation, not proof of
the installed version.

The ignored `.server-access.sshconfig` is copied from the current workstation
and contains the server address and SSH user, but no private key. Transfer it
locally with this folder or separately by an approved secure method; it will
not be included in Git. Its referenced private key must exist on the new
workstation. Never commit the profile, key, passwords, production `.env`, dumps
or logs.
