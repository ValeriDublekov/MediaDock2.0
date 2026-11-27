# Reusable deployment starter

This folder is a portable starting point for another React + .NET project on
the same server. It is not a ready-to-run deployment and does not change the
existing application. No server state has been inspected or changed.

1. Read [server access](SERVER_ACCESS.md) and [deployment](DEPLOYMENT.md).
2. Record the new project's own repository, Compose project, ports, database,
   host paths, service names, backup and recovery plan. Confirm they do not
   collide with the existing application before making host changes.
3. Adapt the [Compose](templates/compose.yaml.example),
   [deployment](templates/deploy.sh.example) and
   [backup](templates/backup.sh.example) templates to that project.
   The shell templates stop immediately until deliberately edited.
4. Install the [Copilot instructions](copilot/project.instructions.md) in
   the new repository after replacing their project-specific assumptions.
5. Follow [Python tools](PYTHON_TOOLS.md) to copy the desired helpers into the
   new repository's root `scripts` directory.

The local `.server-access.sshconfig` is an ignored copy of the current
workstation's SSH connection profile. Moving this folder locally preserves it,
but Git does not: transfer it separately over an approved secure channel if
needed. It references a private key, not included here. Do not commit the
profile, keys, passwords, environment files, dumps, logs, or generated artifacts.
The [profile template](templates/server-access.sshconfig.example) is safe to
version after reviewing it.

The `reference` folder contains exact copies of MediaDock scripts renamed
`.txt` for study, not reusable deployment commands. They contain hard-coded
paths, identities, names and assumptions; do not install or run them as-is.
The files are a snapshot, not automatically synchronized with their originals.
