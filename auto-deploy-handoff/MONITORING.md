# Monitoring and alerts

Implement and configure monitoring for the new project; nothing in this
handoff provisions an alert receiver. Choose an owner, an independently
reachable delivery channel, escalation policy, and a way to test delivery.
Avoid putting tokens, credentials, private data or full environment values
in alerts and logs.

## Required signals

| Signal | Trigger and response |
| --- | --- |
| Deployment or gate failure | Alert on a failed deploy unit or gate-failed marker with project and SHA; inspect protected logs. A failed SHA may be skipped on later polls, so a one-time failure must not disappear unnoticed. |
| Recovery marker | Alert while a post-backup failure marker exists; block new deploys and use the approved recovery procedure. |
| Backup failure or staleness | Alert on failed backup service, missing recent successful dump, or missed off-host snapshot containing it. Agree freshness thresholds from the actual schedules and recovery objective. |
| Restore drill | Track last successful isolated local and off-host restore; alert when the agreed interval expires or a drill fails. |
| Availability | Probe the new service from the appropriate internal and external vantage points, distinguish an expected Access challenge from application health, and alert on sustained failure. Do not expose private health endpoints merely to simplify monitoring. |
| Tunnel | Alert on connector disconnection and verify the actual hostname route after recreation; connector process health alone is insufficient. |
| Capacity and security | Alert on disk/backup space, repeated authentication or authorization failures, unusual deployment attempts and critical resource exhaustion. Set thresholds and avoid sensitive data in notifications. |

Use systemd `OnFailure` or a monitoring agent for unit failures and an
independent periodic check for stale backups and persistent markers.
`OnFailure` alone cannot detect an overdue timer, missing off-host snapshot,
or a marker left behind after an earlier failure. Define deduplication,
re-notification and escalation so failure is not hidden by later no-op runs.
Check the monitoring service and delivery path themselves.

The MediaDock deployment source contains optional best-effort **success**
email; an unconfigured or failed email does not fail deployment, and it is not
a failure, backup-staleness or availability alert. Do not assume existing
server monitoring or email delivery covers the new project.

## Verification

1. In a disposable or explicitly approved test environment, trigger a gate
   failure, recovery marker and failed/late backup; confirm each alert reaches
   the intended recipient with useful, redacted details.
2. Simulate an unavailable API or tunnel and verify both detection and
   recovery notifications. Test missed timer and off-host freshness detection
   independently of a successful service exit.
3. Confirm an alert is raised when the restore-drill age exceeds its
   threshold. Check monitor self-health and delivery failure escalation.
4. Record test time, recipient/owner and observed result without secrets;
   never disrupt the existing production service to test alerts.
