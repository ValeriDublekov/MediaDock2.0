# Host Schedule

## Current Production Deployment (2026-09-30)

The standalone production checkout is `/opt/docker/projects/mediadock-next`,
first deployed from GitHub `main` commit `2dd39927d5a0b02d74c9f7f8e3212a8e74c731c8`.
Read `/var/lib/mediadock-deploy/deploy-state` for the live deployed SHA. The legacy
monorepo checkout is retained at
`/opt/docker/projects/mediadock-next-legacy-20260930` for rollback. Production
uses PostgreSQL database `mediadock2` with baseline migration
`20260930122500_InitialRelationalSchema`; the original `mediadock` database and
its six migrations remain intact. The deployment backup
`daily-20260930T150707Z.dump` passed `pg_restore -l` and is present in Restic.
The UI is available to trusted LAN clients at
`http://<server-LAN-IPv4>:8081/`; the actual host address is stored only in
server configuration. The app has no login. PostgreSQL remains bound to
`127.0.0.1:5432`.

- `mediadock-next-deploy.timer` is enabled and checks the new GitHub `main`
	every five minutes after each check finishes; the first post-cutover poll
	completed as a no-op on the deployed commit.
- `mediadock-next-backup.timer` is enabled for 03:00 UTC; the existing Restic timer starts at about 03:30 UTC with up to 15 minutes of random delay.
- The deploy dump is root-only and has been confirmed in the latest Restic snapshot.
- This host still runs the pre-background-jobs release. The legacy Worker service is installed, its timer is not installed or enabled, and no scan has run. The repository's API-hosted ingestion migrations have not been deployed.
- LAN readiness/UI/catalog checks returned HTTP 200. Router port-forward and non-LAN denial checks remain unverified.
- Since 2026-10-09, the remote-managed Cloudflare Tunnel for `media.valyo.eu` routes to `http://api:8080`. An unauthenticated HTTPS readiness request returned HTTP 302 at Cloudflare Access. The pinned cloudflared connector has no published host ports, uses `/etc/cloudflared/media.valyo.eu.token` (`root:cloudflared`, mode `0440`), and shares a dedicated bridge with the API only. Direct-origin non-LAN denial and router port-forward checks remain unverified.

The installation instructions below describe how to provision or operate the units; this status block records the verified production state.

## LAN API Firewall

The optional `mediadock-next-firewall.service` reads `/etc/default/mediadock-next-firewall`. Create that root-owned host file with `APP_BIND_ADDRESS`, `APP_PORT`, and `TRUSTED_LAN_CIDR` before enabling the unit; use a specific IPv4 bind and the intended trusted subnet. Keep the real host address and subnet out of Git. The unit limits filtering to the configured API destination and must not be treated as authentication.

## Cloudflare Tunnel

The API and PostgreSQL share the Compose default network, so do not attach the
Tunnel connector to that network. Use the separate Docker bridge
`mediadock-next-cloudflared`, attach only the API container to it, and configure
the Cloudflare public hostname service as `http://api:8080`. The checked-in
`deploy/attach-cloudflared-network.sh` helper restores the API attachment after
the deployment service recreates the API container.

Install the helper and systemd drop-in, create the external network, then reload
systemd and run the helper once for the current API container:

```sh
sudo install -o root -g root -m 0750 deploy/attach-cloudflared-network.sh /usr/local/sbin/mediadock-next-attach-cloudflared-network
sudo install -d -o root -g root -m 0755 /etc/systemd/system/mediadock-next-deploy.service.d
sudo install -o root -g root -m 0644 deploy/systemd/mediadock-next-deploy-cloudflared.conf /etc/systemd/system/mediadock-next-deploy.service.d/10-cloudflared.conf
sudo docker network create mediadock-next-cloudflared
sudo systemctl daemon-reload
sudo /usr/local/sbin/mediadock-next-attach-cloudflared-network
```

Store the remote-managed tunnel token in `/etc/cloudflared/media.valyo.eu.token`
as `root:65532` mode `0440`; the connector runs as UID/GID `65532` and mounts
that file read-only. Enter the token at a hidden terminal prompt, never in a
command argument or repository file. Run the connector on the dedicated bridge,
pin its image by digest, use a restart policy, and do not publish host ports.
Cloudflare Access remains the external access gate; the application itself has
no API authorization. Confirm that the host firewall continues to limit direct
API access to the trusted LAN.

For HTTPS-aware application callbacks, set the ignored production `.env`
variable `FORWARDED_HEADERS_TRUSTED_NETWORK` to the subnet of this dedicated
bridge. Read it with
`sudo docker network inspect mediadock-next-cloudflared --format '{{(index .IPAM.Config 0).Subnet}}'`.
The API honors `X-Forwarded-Proto` and `X-Forwarded-For` only from that CIDR and
only one hop; forwarded-header processing stays disabled when the variable is empty.
The forwarded client address also partitions API rate limits. Never
use the Compose default network or a wildcard CIDR as the trusted network.

These host-side systemd units are for a single Ubuntu host. The production
Compose project is installed at `/opt/docker/projects/mediadock-next` and
uses its ignored `.env` file. The `mediadock` OS account must be able to access
the Docker socket for the deployment gate and Testcontainers; membership in the
`docker` group grants root-equivalent host access.

## Database dump

Install the root-only PostgreSQL dump script and its timer before the existing
Restic timer. The dump runs at 03:00 UTC, writes custom-format archives under
`/opt/docker/backups/mediadock-next`, validates each archive with `pg_restore -l`,
and keeps the newest 14 daily dumps. The existing Restic backup already covers
`/opt/docker`; it starts at 03:30 UTC with its configured randomized delay. Both
jobs use `/run/lock/homeserver-restic.lock` so they do not overlap.

```sh
sudo install -o root -g root -m 0750 deploy/backup.sh /usr/local/sbin/mediadock-next-backup
sudo install -o root -g root -m 0644 deploy/systemd/mediadock-next-backup.service /etc/systemd/system/mediadock-next-backup.service
sudo install -o root -g root -m 0644 deploy/systemd/mediadock-next-backup.timer /etc/systemd/system/mediadock-next-backup.timer
sudo systemctl daemon-reload
sudo systemctl enable --now mediadock-next-backup.timer
```

Run one dump manually before accepting the schedule:

```sh
sudo systemctl start mediadock-next-backup.service
sudo systemctl status --no-pager mediadock-next-backup.service
```

The dump contains the database-stored OMDb key. Keep the backup directory
root-only and never print the archive or the production `.env`.

## One-Time Baseline Reset (Per Environment)

The schema now has one baseline migration, `20260930122500_InitialRelationalSchema`, replacing the previous six-migration chain. An existing database whose `__EFMigrationsHistory` contains the old migration IDs cannot apply this baseline in place: EF will consider it pending and its table creation will collide with the existing schema. This is an explicit data/schema reset, not a normal deployment migration. The deployment script does not delete the Compose `postgres_data` volume.

Perform this procedure separately for each environment, only after its owner approves the data disposition:

1. Confirm that no required data will be lost or that required data has a reviewed export/import path. Record the target environment and approval; do not infer approval from a successful build or deployment gate.
2. Create a final custom-format PostgreSQL dump with the root-only backup service. Validate it with `pg_restore -l` and verify restoreability in an isolated database. The dump contains the plaintext OMDb key and must remain root-only.
3. Disable that environment's deployment timer, stop active deploy/API writers, and explicitly disable/stop any legacy Worker timer/service before the schema operation.
4. Use the separately approved database-administration procedure for that environment to provision an empty database or fresh volume. Retain the old volume and verified dump until application checks pass. Do not use `docker compose down -v` as routine cleanup and do not add volume deletion to `deploy.sh`.
5. Start PostgreSQL and select the validated API image from the release containing the new baseline. Confirm the ignored `.env` selects the approved empty target database (for this production cutover, `POSTGRES_DB=mediadock2`), not the preserved legacy database. Never rely on Compose's default `mediadock-next-api` tag: it may still point to an older release. Replace `YOUR_VALIDATED_RELEASE_SHA` with the full validated release SHA and run the one-shot migration profile from the Compose project directory with that image pinned:

	```sh
	cd /opt/docker/projects/mediadock-next
	release_sha=YOUR_VALIDATED_RELEASE_SHA
	docker image inspect "mediadock-next-api:$release_sha" >/dev/null
	API_IMAGE="mediadock-next-api:$release_sha" docker compose --project-name mediadock-next --project-directory "$PWD" --env-file "$PWD/.env" --file "$PWD/compose.yaml" --profile tools run --rm --no-deps migrate
	```

6. Verify that `__EFMigrationsHistory` contains the approved migrations, then start the API and check `/health/ready`, `/api/catalog`, and `/api/oscars`. Confirm provider settings use singleton `id = 1` and the scheduler checkpoint is initialized without an immediate historical catch-up.
7. Keep the verified dump and old volume until API checks and an explicitly approved manual job succeed. Scan scheduling is now API-hosted; do not reinstall a Worker service or timer.

Never point the one-shot migration profile at the old schema as a substitute for this procedure. The 2026-09-30 production cutover used a separate empty `mediadock2` database with explicit approval; the original `mediadock` database was not reset. Any future reset requires its own environment-specific approval.

## Automated deployment

The deployment unit fetches only the exact public GitHub repository
`https://github.com/ValeriDublekov/MediaDock2.0.git` and only its `main` branch.
It creates a clean worktree without `.env`, runs `deploy/test.sh`, builds
images tagged with the full commit SHA, and embeds `YYYY.MM.DD+<7-character-SHA>`
from the commit's UTC committer date. After readiness, it verifies that the running
API container uses the target image and has the exact target SHA and version in
its build metadata before recording success. The protected `/api/version` route
remains available to authorized callers. Python 3 is required on the host for
the container metadata check. It creates and validates a database dump
before the migration command, and checks `/health/ready` plus the configured
API bind after startup. It records the deployed SHA in
`/var/lib/mediadock-deploy`; that directory is root-owned and group-readable by
the deployment account, while its state files remain root-managed. Gate and
deployment logs under `/var/log` are root-only.

For a deployment with a new commit, the journal and
`/var/log/mediadock-next-deploy.log` record start times and elapsed seconds for
the checkout, staging gate, production build, backup, migration and restart,
readiness, and finalization. The overall elapsed time starts after the new SHA
has been selected and includes notification delivery. The journal and
`/var/log/mediadock-next-gate-<first-12-SHA-characters>.log` contain start and
finish times and durations for each individual web, .NET, and image-build gate
step, including failures. A skipped polling run does not execute these steps.
For example:

```sh
sudo journalctl -u mediadock-next-deploy.service --since '24 hours ago' --no-pager
sudo ls -lt /var/log/mediadock-next-gate-*.log
sudo less /var/log/mediadock-next-gate-0123456789ab.log
sudo less /var/log/mediadock-next-deploy.log
```

After a successful deployment, the runner refreshes its root-owned installed
copy from the validated staging worktree, so future changes to `deploy.sh` take
effect on the following deployment. The gate uses the new checkout's
`deploy/test.sh` immediately; production-stage timing requires the updated
installed runner. Existing hosts need this one-time runner refresh because
an older installed copy cannot update itself. From the production checkout:

```sh
sudo install -o root -g root -m 0750 deploy/deploy.sh /usr/local/sbin/mediadock-next-deploy
```

After a new version passes the staging gate, database backup, migration, and
readiness check, the deploy script can send a success email over SMTP. A run
with no new commit sends no email. Configure the non-secret settings in
`/etc/default/mediadock-next-deploy`:

```ini
DEPLOY_NOTIFY_TO=recipient@example.net
DEPLOY_NOTIFY_FROM=mediadock@example.net
DEPLOY_SMTP_URL=smtps://smtp.provider.example:465
DEPLOY_SMTP_NETRC_FILE=/etc/mediadock-next-deploy.smtp.netrc
```

The sender must be accepted by the relay. Create the credential file with
`sudo install -o root -g root -m 0600 /dev/null /etc/mediadock-next-deploy.smtp.netrc`,
then edit it with `sudoedit`. Its `machine` value must match the SMTP URL host:

```text
machine smtp.provider.example
login smtp-account
password smtp-app-password
```

Keep real credentials out of Git. The deploy script requires the netrc file to
be a regular root-owned file with mode `600`, and requires TLS for SMTP. If
configuration is missing or sending fails, the successful deployment remains
successful; the outcome is recorded in the root-only deployment log. Email
delivery is best-effort and is not retried automatically.

If the clean staging gate fails, the failing commit SHA is recorded in
`/var/lib/mediadock-deploy/gate-failed`; later five-minute polls skip that SHA
instead of repeating the full test suite. A newer `main` commit is tested
normally. To retry the same commit after fixing a transient host issue, clear
the marker and start the service explicitly:

```sh
sudo rm -f /var/lib/mediadock-deploy/gate-failed
sudo systemctl start mediadock-next-deploy.service
```

The deployment runner uses
`/var/lib/mediadock-deploy/mediadock-next-operation.lock` to serialize deployment
operations across reboots. Immediately
before stopping the API, deployment writes `/var/lib/mediadock-deploy/deploy-failed`
with the target SHA, last-good SHA, and exact validated dump path. A failed
migration leaves this marker in place; later deployments refuse to proceed
until an operator restores and verifies the previous state.

### Web Deployment Control

The optional Configuration panel reads status and requests runs through a
host-only Unix socket. The host service runs as root but accepts only status,
an immediate start of `mediadock-next-deploy.service`, or a retry that clears
the `gate-failed` marker. It never clears `deploy-failed`. Keep the API
firewall restricted to the trusted LAN: every allowed client can start the
full staging, backup, migration, and restart pipeline.

Install and enable the control service on the host:

```sh
sudo install -o root -g root -m 0750 deploy/deploy-control.py /usr/local/sbin/mediadock-next-deploy-control
sudo install -o root -g root -m 0644 deploy/systemd/mediadock-next-deploy-control.service /etc/systemd/system/mediadock-next-deploy-control.service
sudo systemctl daemon-reload
sudo systemctl enable --now mediadock-next-deploy-control.service
sudo systemctl status --no-pager mediadock-next-deploy-control.service
```

In the production checkout's ignored `.env`, set the Compose bind source to
the persistent systemd state directory:

```ini
DEPLOY_CONTROL_SOCKET_DIR=/var/lib/mediadock-deploy-control
```

Deploy a release containing the API socket client and Compose mount, or
recreate the API after setting the path so the container receives the
read-only socket-directory mount. The local Compose default is
`./.deploy-control`; without the host service, deployment status is unavailable
and deployment buttons cannot start a run.

The panel polls while a run is active and shows the last check result, deployed
SHA, gate/recovery markers, and all available journal lines for the current or
last deployment invocation. After a skipped check, it shows the latest
deployment it can find in the journal instead of replacing its output with
the skip; the status and start time still describe the latest check. If no
earlier deployment is available, the skipped check remains visible. The gate
streams each test/build step's complete output, including warnings, and its
duration. Older releases already truncated that output, so missing lines
cannot be recovered from their journal or gate log. Journal rotation, rate
limits, and other host logging settings can also affect what is available;
the new gate's complete output is separately saved to the root-only
`/var/log/mediadock-next-gate-<first-12-SHA-characters>.log`. Full logs may
contain sensitive operational data; restrict panel access to trusted
administrators or the trusted LAN as appropriate. The panel waits for the new
invocation before displaying its output. **Check and deploy now** starts
the normal runner immediately; if GitHub `main` is already deployed it is a
no-op. **Retry failed gate** clears only a valid staging-gate failure marker
and then starts the runner. It does not bypass the staging gate or the shared
operation lock. A `deploy-failed` marker disables scheduled and manual starts;
use the recovery procedure below instead of retrying.

The installed deployment-control service is not refreshed automatically. After
an approved release containing control-service changes, update and restart it
from the production checkout:

```sh
sudo install -o root -g root -m 0750 deploy/deploy-control.py /usr/local/sbin/mediadock-next-deploy-control
sudo systemctl restart mediadock-next-deploy-control.service
```

For a new host, install the files and host-only bind configuration, but keep
the timer disabled until the clean-main gate and unit validation have passed:

```sh
sudo install -o root -g root -m 0750 deploy/deploy.sh /usr/local/sbin/mediadock-next-deploy
sudo install -o root -g root -m 0644 deploy/systemd/mediadock-next-deploy.service /etc/systemd/system/mediadock-next-deploy.service
sudo install -o root -g root -m 0644 deploy/systemd/mediadock-next-deploy.timer /etc/systemd/system/mediadock-next-deploy.timer
sudo install -o root -g root -m 0600 deploy/systemd/mediadock-next-deploy.env.example /etc/default/mediadock-next-deploy
sudo install -d -o root -g mediadock -m 0750 /var/lib/mediadock-deploy
sudo install -d -o root -g root -m 0700 /var/lib/mediadock-deploy/docker
sudo install -o root -g mediadock -m 0660 /dev/null /var/lib/mediadock-deploy/mediadock-next-operation.lock
sudo systemctl daemon-reload
sudo systemctl is-enabled mediadock-next-deploy.timer || true
```

Replace the placeholder in `/etc/default/mediadock-next-deploy` locally, then
run the service once and inspect its result before enabling the timer:

```sh
sudo systemctl start mediadock-next-deploy.service
sudo systemctl show mediadock-next-deploy.service --property=Result --value
sudo systemctl status --no-pager mediadock-next-deploy.service
```

For a failed migration or health check, disable deployment and any legacy Worker schedules,
preserve the logs, and do not start an older API until the pre-migration schema
has been restored. The deployment log records the dump path; the last successful
`deploy-state` remains unchanged until recovery. The failure marker records the
exact dump path and last-good API SHA. Inspect those values before running the
following recovery commands from Bash:

```sh
sudo systemctl disable --now mediadock-next-deploy.timer
sudo systemctl disable --now mediadock-worker.timer 2>/dev/null || true
sudo systemctl stop mediadock-worker.service 2>/dev/null || true
sudo cat /var/lib/mediadock-deploy/deploy-failed
app_dir=/opt/docker/projects/mediadock-next
dump=$(sudo awk -F= '$1 == "pre_migration_dump" { print $2; exit }' /var/lib/mediadock-deploy/deploy-failed)
previous_sha=$(sudo awk -F= '$1 == "previous_sha" { print $2; exit }' /var/lib/mediadock-deploy/deploy-failed)
compose=(docker compose --project-name mediadock-next --project-directory "$app_dir" --env-file "$app_dir/.env" --file "$app_dir/compose.yaml")
sudo "${compose[@]}" stop api
sudo docker cp "$dump" mediadock-next-db-1:/tmp/mediadock-rollback.dump
sudo docker exec -u 0 mediadock-next-db-1 chmod 0644 /tmp/mediadock-rollback.dump
sudo "${compose[@]}" exec -T db sh -c 'dropdb -U "$POSTGRES_USER" "$POSTGRES_DB" && createdb -U "$POSTGRES_USER" "$POSTGRES_DB" && pg_restore --exit-on-error -U "$POSTGRES_USER" -d "$POSTGRES_DB" /tmp/mediadock-rollback.dump'
sudo docker exec -u 0 mediadock-next-db-1 rm -f /tmp/mediadock-rollback.dump
sudo env API_IMAGE="mediadock-next-api:$previous_sha" "${compose[@]}" up -d --no-build api
api_address=$(sudo awk -F= '$1 == "APP_BIND_ADDRESS" { print $2; exit }' /etc/default/mediadock-next-deploy)
api_port=$(sudo awk -F= '$1 == "APP_PORT" { print $2; exit }' /etc/default/mediadock-next-deploy)
curl --fail --silent --show-error "http://$api_address:$api_port/health/ready"
sudo rm -f /var/lib/mediadock-deploy/deploy-failed
```

Confirm the marker values and restore result before removing the marker. Keep
the dump root-only; it contains the database-stored OMDb key. Review database
and API state before re-enabling either schedule.

Only after the manual deployment and rollback materials are reviewed may the
timer be enabled:

```sh
sudo systemctl enable --now mediadock-next-deploy.timer
```

## API-Hosted Ingestion Cutover

The new API release owns the scan schedule: 07:00 and 18:00 in
`Europe/Sofia`, with one coalesced catch-up slot after downtime. Do not install
a Worker wrapper, service, or timer. Before the first deployment of a release
containing background-job migrations, inspect the live `deploy-state`, verify a
fresh database dump and migration state, and confirm whether legacy units are
installed or active. The deployment script also stops/disables those legacy
units after its pre-migration backup and refuses to proceed while either is
active.

On the production host, verify and stop the legacy units before starting the
cutover:

```sh
systemctl is-enabled mediadock-worker.timer || true
systemctl is-active mediadock-worker.service || true
sudo systemctl disable --now mediadock-worker.timer 2>/dev/null || true
sudo systemctl stop mediadock-worker.service 2>/dev/null || true
systemctl is-active mediadock-worker.timer mediadock-worker.service
```

After the backup and migration, verify `/health/ready`, the deployed
`/api/version`, job endpoints, and the scheduler checkpoint. On first scheduler
activation there must be no immediate catch-up for a slot before activation.
Configure the OMDb key/confirmed quota and enabled feeds, then start one
operator-approved manual scan from Configuration. Before declaring rollout
complete, observe a scheduled 07:00 or 18:00 slot and exercise restart recovery
in staging. Keep the backup and rollback image until acceptance passes.

Production rollback remains an operator action: restore the exact validated
pre-migration dump and start the last-good API image using the failure-marker
procedure above. Do not start an older API against a migrated schema.