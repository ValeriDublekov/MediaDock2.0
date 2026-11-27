# Automatic backup and recovery

Use the MediaDock [backup script](reference/backup.sh.txt),
[service](reference/mediadock-next-backup.service.txt), and
[timer](reference/mediadock-next-backup.timer.txt) as implementation
references only. They are tied to MediaDock's Compose project, database,
paths and permissions. Do not execute or install them for the new project.

## Schedule and protect

1. Identify the new project's exact database, Compose project, storage
   volumes, uploaded files, configuration, encryption keys and ASP.NET Data
   Protection key ring. Choose the required recovery point and retention
   periods, restore owner, backup identity and a separate protected directory.
2. Adapt the backup implementation to take a PostgreSQL custom-format dump
   with an appropriate `pg_dump` version, verify the target and database
   health, write a restricted temporary file, validate its archive, and publish
   it atomically only on success. Never print the credentials or dump contents.
   Failed commands must produce a nonzero result and an alert.
3. Implement a separate one-shot service and timer; review execution
   identity, systemd paths, permissions and schedule before enabling. Keep
   the deployment's fresh pre-migration backup independent of the daily
   schedule. Ensure concurrent new-project backup and deploy operations cannot
   produce an inconsistent recovery point.
4. Coordinate with the host's Restic job using its verified shared lock and
   schedule. Historical MediaDock documentation describes a 03:00 UTC dump,
   Restic around 03:30 UTC, and `/run/lock/homeserver-restic.lock`; verify
   current host settings. A lock prevents overlap, not ordering or inclusion:
   ensure the new dump finishes before the relevant off-host snapshot, and
   alert if it is late or missing. Do not alter the existing job unilaterally.
5. Include the new backup path in an approved encrypted off-host backup,
   verify actual snapshot inclusion and retention, and protect repository
   credentials and encryption keys separately. Confirm restores are possible
   if the server is lost. A local dump alone is not off-host protection.
6. Back up or explicitly define recovery for application secrets and Data
   Protection keys. If keys are intentionally not restored, document forced
   reauthentication and other consequences. Keep production and development
   keys separate. Dumps and backups can themselves contain secrets.

## Restore drill and acceptance

- Check `pg_restore -l` for archive readability, then actually restore a
  selected dump into an isolated, explicitly identified disposable database.
  Never point a restore drill at the running project or another project's DB.
- Verify schema/migration history, representative data and application
  behavior with the intended compatible image, plus uploaded files and key
  recovery or documented reauthentication. Use sanitized data where possible
  and protect all restored data and credentials.
- Restore from the off-host snapshot as well, not only the local dump. Record
  the backup and release identity, completion time, results and any gaps;
  periodically repeat and alert on missed/stale backups and failed drills.
- For a production rollback, obtain separate approval, preserve the failure
  marker and exact dump/SHA, stop the relevant writers, verify the target, and
  follow the rehearsed recovery plan. Do not assume EF `Down` restores data
  or delete any persistent volume as routine cleanup.
