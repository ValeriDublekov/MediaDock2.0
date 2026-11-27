# Server access

From this folder on the current Windows workstation, connect using the copied
ignored profile:

```powershell
ssh -F .\.server-access.sshconfig mediadock
```

The alias and key path come from the copied profile; do not print or publish
its content. On a different workstation, securely transfer the profile or
copy the [example](templates/server-access.sshconfig.example) to
`.server-access.sshconfig` and privately fill in the approved values. The
private key must already be installed securely at the referenced path.

Keep the SSH terminal open and reuse it for remote commands. Run `sudo -v`
once in that session for administrative work; the operator enters the password
directly in the terminal. Never request it in chat or put it in a command,
file, or assistant input tool. Reauthenticate in the same shell if necessary;
do not change the host's sudo timeout.

The same server does not imply the same deployment directory, Compose project,
database, ports, systemd units or backups. Verify actual host state before
choosing new names and obtain separate approval for host changes. A long
systemd one-shot deployment can remain quiet while it runs: do not launch a
second copy; inspect its status and journal instead.
