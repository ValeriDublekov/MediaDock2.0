# Python tools

The `scripts` folder contains unchanged standard-library copies from MediaDock.
They require Python 3.10 or later. Copy selected files into `scripts` directly
under the new repository root; the scripts derive that root from their own
location, not from the current working directory. Running them in this bundle
inspects the bundle rather than an unrelated project. Configure `.test-tmp/`
as ignored in the new repository before using helpers that write artifacts.

```powershell
python -B scripts\inspect_diff.py --list
python -B scripts\inspect_diff.py --file path\to\file --start-line 1 --lines 100
python -B scripts\report_file_lines.py --min-lines 300
python -B scripts\check_markdown_links.py
python -B scripts\inspect_ef_migration.py path\to\Migration.cs --snapshot path\to\YourDbContextModelSnapshot.cs
```

`inspect_diff.py` compares tracked changes against `HEAD`; it excludes untracked
files and retains large diff snapshots under `.test-tmp/`. The line inventory
skips known generated directories and unreadable/binary files. The Markdown
checker examines local inline links and anchors, not external links. The EF
inspector is a review aid, not a migration or data-loss proof; pass the new
project's snapshot explicitly because its default filename is MediaDock-specific.

The [runner reference](reference/run_tests.py.txt) is not generic: project
paths, test framework/report options and suite names must be adapted and
tested for the new repository. Likewise, the deployment image verifier expects
MediaDock-specific metadata; it is supplied only as a reference. Do not copy
these files into a live deployment unchanged.
