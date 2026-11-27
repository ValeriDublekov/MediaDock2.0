---
applyTo: "**"
---

# Project instructions template

Adapt this file and copy it to `.github/instructions/` in the new repository.
Replace this paragraph with the project's documentation index and actual test
commands; do not reference files that do not exist.

- Respond in English or Bulgarian. Inspect the worktree and preserve unrelated
  changes; read the documentation relevant to the task before editing.
- Treat source and tests as authoritative; existing documentation is not proof
  of what is deployed. Make focused changes and validate the behavior changed.
- Reuse an existing SSH session when practical. Keep passwords, private keys,
  host connection metadata, environment files and backup contents out of chat
  and Git. The operator enters sudo passwords directly in the terminal.
- Do not deploy, migrate a production database, alter firewall rules or change
  host services without explicit approval. Check exact target and current state.
  Maintain separate resources for projects on the same host.
- Default the API to loopback. An approved LAN deployment needs a specific
  interface and an API-port-scoped host firewall allowlist. Authentication,
  authorization and HTTPS require their own verification.
- Keep temporary output under an ignored repository-local directory. Review
  large diffs in bounded pages and keep sensitive data out of artifacts.
- For tests use the new repository's documented runner and narrowest relevant
  suite. Integration tests require Docker if the project uses Testcontainers;
  report an unavailable Docker daemon as a blocker. Do not assume the
  MediaDock suite names or test paths apply.
- Require a validated backup, explicit target, migration review, gate and
  recovery plan before production database changes. Readiness is not evidence
  of migration state. Never delete persistent volumes as routine cleanup.
- Before frontend tests or browser-driven checks, ask the user for approval.
  For substantial changes, offer the full local suite before push and explain
  how it differs from the deployment gate.
