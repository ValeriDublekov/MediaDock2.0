import importlib.util
import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


MODULE_PATH = Path(__file__).with_name("deploy-control.py")
SPEC = importlib.util.spec_from_file_location("deploy_control", MODULE_PATH)
assert SPEC is not None and SPEC.loader is not None
deploy_control = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(deploy_control)

VERIFY_SPEC = importlib.util.spec_from_file_location("verify_deployed_image", Path(__file__).with_name("verify_deployed_image.py"))
assert VERIFY_SPEC is not None and VERIFY_SPEC.loader is not None
verify_deployed_image = importlib.util.module_from_spec(VERIFY_SPEC)
VERIFY_SPEC.loader.exec_module(verify_deployed_image)


def find_bash() -> str | None:
    if os.name == "nt":
        git = shutil.which("git")
        if git:
            git_bash = Path(git).resolve().parent.parent / "bin" / "bash.exe"
            if git_bash.is_file():
                return str(git_bash)
        return None
    return shutil.which("bash")


class GateTimingTests(unittest.TestCase):
    def test_gate_overlaps_checks_and_waits_for_both_before_build(self) -> None:
        bash = find_bash()
        if not bash:
            self.skipTest("Bash is required to exercise the deployment gate")
        source = Path(__file__).with_name("test.sh").read_text(encoding="utf-8")
        function = source[source.index("run_gate_checks() {"):source.index("\nprintf 'Validating commit")]
        script = "set -Eeuo pipefail\n" + function + """
    expected_web_status="$1"
    expected_dotnet_status="$2"
run_web_checks() {
    touch web-started
    for attempt in {1..100}; do
        if [[ -f dotnet-started ]]; then break; fi
        sleep .02
    done
    [[ -f dotnet-started ]] || return 99
    printf 'web finished\\n'
    return "$expected_web_status"
}
run_dotnet_checks() {
    touch dotnet-started
    for attempt in {1..100}; do
        if [[ -f web-started ]]; then break; fi
        sleep .02
    done
    [[ -f web-started ]] || return 98
    printf 'dotnet finished\\n'
    return "$expected_dotnet_status"
}
run_gate_checks
printf 'build started\\n'
"""
        root = Path(__file__).resolve().parent.parent
        for web_status, dotnet_status in ((0, 0), (7, 0), (0, 8), (7, 8)):
            with self.subTest(web=web_status, dotnet=dotnet_status), tempfile.TemporaryDirectory(
                dir=root / ".test-tmp"
            ) as temp_dir:
                result = subprocess.run(
                    [bash, "-c", script, "gate-join-test", str(web_status), str(dotnet_status)],
                    cwd=temp_dir, capture_output=True, text=True, timeout=15, check=False,
                )
                self.assertEqual(result.returncode, web_status or dotnet_status, result.stderr)
                self.assertCountEqual(result.stdout.splitlines()[:2], ["web finished", "dotnet finished"])
                self.assertEqual(result.stdout.splitlines()[2:], ["build started"] if not result.returncode else [])

    def test_gate_records_timing_for_success_and_failure(self) -> None:
        bash = find_bash()
        if not bash:
            self.skipTest("Bash is required to exercise the deployment gate")
        source = Path(__file__).with_name("test.sh").read_text(encoding="utf-8")
        function = source[source.index("run_logged() {"):source.index("\nprintf 'Validating commit")]
        root = Path(__file__).resolve().parent.parent
        with tempfile.TemporaryDirectory(dir=root / ".test-tmp") as temp_dir:
            script = (
                'TEMP_DIR="$1"\n'
                + function
                + '\nrun_logged success "successful step" sh -c "seq 1 150"\n'
                + 'run_logged failure "failing step" sh -c "echo first-error; seq 1 150; echo last-error >&2; exit 7"\n'
            )
            result = subprocess.run(
                [bash, "-c", script, "gate-timing-test", Path(temp_dir).as_posix()],
                cwd=root, capture_output=True, text=True, check=False,
            )
        self.assertEqual(result.returncode, 7, result.stderr)
        timestamp = r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:\d{2}"
        self.assertRegex(result.stdout, timestamp + r" \[success\] started: successful step")
        self.assertRegex(result.stdout, timestamp + r" \[success\] passed in \d+ seconds")
        self.assertRegex(result.stdout, timestamp + r" \[failure\] started: failing step")
        self.assertRegex(result.stderr, timestamp + r" \[failure\] failed after \d+ seconds")
        self.assertIn("\n1\n2\n", result.stdout)
        self.assertEqual(result.stdout.count("\n150\n"), 2)
        self.assertIn("first-error", result.stdout)
        self.assertIn("last-error", result.stdout)

    def test_deployment_stages_record_completion_and_failure(self) -> None:
        bash = find_bash()
        if not bash:
            self.skipTest("Bash is required to exercise deployment stages")
        source = Path(__file__).with_name("deploy.sh").read_text(encoding="utf-8")
        functions = source[source.index("stage_begin() {"):source.index("\ncleanup() {")]
        root = Path(__file__).resolve().parent.parent
        with tempfile.TemporaryDirectory(dir=root / ".test-tmp") as temp_dir:
            log_file = Path(temp_dir) / "deploy.log"
            script = (
                'log_file="$1"\n' + functions
                + '\nstage_begin staging-gate\nstage_end\nstage_begin backup\nstage_failed\n'
            )
            result = subprocess.run(
                [bash, "-c", script, "deployment-timing-test", log_file.as_posix()],
                cwd=root, capture_output=True, text=True, check=False,
            )
            log = log_file.read_text(encoding="utf-8")
        self.assertEqual(result.returncode, 0, result.stderr)
        timestamp = r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:\d{2}"
        self.assertRegex(log, timestamp + r" \[staging-gate\] started")
        self.assertRegex(log, timestamp + r" \[staging-gate\] completed in \d+ seconds")
        self.assertRegex(log, timestamp + r" \[backup\] started")
        self.assertRegex(log, timestamp + r" \[backup\] failed after \d+ seconds")


class DeployedImageVerificationTests(unittest.TestCase):
    def setUp(self) -> None:
        self.container = {
            "State": {"Running": True},
            "Image": "sha256:expected",
            "Config": {"Image": "mediadock-next-api:commit", "Env": [
                "MediaDock__CommitSha=commit", "MediaDock__Version=version", "SECRET=not-for-logs"
            ]},
        }
        self.image = {"Id": "sha256:expected"}

    def verify(self) -> bool:
        results = [
            subprocess.CompletedProcess([], 0, json.dumps([self.container]), ""),
            subprocess.CompletedProcess([], 0, json.dumps([self.image]), ""),
        ]
        with patch.object(verify_deployed_image.subprocess, "run", side_effect=results):
            return verify_deployed_image.verify_deployed_image("container", "mediadock-next-api:commit", "commit", "version")

    def test_running_container_with_matching_build_is_accepted(self) -> None:
        self.assertTrue(self.verify())

    def test_mismatched_or_stopped_container_is_rejected(self) -> None:
        for field in ("image", "tag", "sha", "version", "duplicate", "stopped"):
            with self.subTest(field=field):
                self.setUp()
                if field == "image":
                    self.image["Id"] = "sha256:other"
                elif field == "tag":
                    self.container["Config"]["Image"] = "other"
                elif field == "sha":
                    self.container["Config"]["Env"][0] = "MediaDock__CommitSha=other"
                elif field == "version":
                    self.container["Config"]["Env"][1] = "MediaDock__Version=other"
                elif field == "duplicate":
                    self.container["Config"]["Env"].append("mediadock__version=other")
                else:
                    self.container["State"]["Running"] = False
                self.assertFalse(self.verify())

    def test_docker_failure_is_rejected(self) -> None:
        with patch.object(verify_deployed_image.subprocess, "run", side_effect=subprocess.CalledProcessError(1, "docker")):
            self.assertFalse(verify_deployed_image.verify_deployed_image("container", "image", "commit", "version"))


class DeploymentControlTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp_dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp_dir.cleanup)
        self.state_dir = Path(self.temp_dir.name)
        self.state_dir.mkdir(exist_ok=True)

    def test_retry_clears_only_gate_marker_and_starts_fixed_unit(self) -> None:
        gate_marker = self.state_dir / "gate-failed"
        gate_marker.write_text("a" * 40, encoding="ascii")
        command_results = [
            subprocess.CompletedProcess([], 3, "", ""),
            subprocess.CompletedProcess([], 0, "", ""),
        ]

        with patch.object(deploy_control, "STATE_DIR", self.state_dir), patch.object(
            deploy_control, "run_command", side_effect=command_results
        ) as run_command:
            status, response = deploy_control.start_deployment("retry_failed_gate")

        self.assertEqual(status, 202)
        self.assertFalse(gate_marker.exists())
        self.assertEqual(run_command.call_args_list[1].args[0], ["systemctl", "start", "--no-block", deploy_control.DEPLOY_UNIT])
        self.assertEqual(response["message"], "Deployment check queued.")

    def test_recovery_marker_blocks_all_deployment_actions(self) -> None:
        (self.state_dir / "deploy-failed").write_text("target_sha=" + "b" * 40, encoding="ascii")

        with patch.object(deploy_control, "STATE_DIR", self.state_dir), patch.object(
            deploy_control, "run_command"
        ) as run_command:
            status, response = deploy_control.start_deployment("check")

        self.assertEqual(status, 409)
        self.assertEqual(response["message"], "Deployment recovery is required before another run.")
        run_command.assert_not_called()

    def test_status_exposes_failed_gate_and_recovery_state(self) -> None:
        (self.state_dir / "deploy-state").write_text("deployed_sha=" + "c" * 40, encoding="ascii")
        (self.state_dir / "gate-failed").write_text("d" * 40, encoding="ascii")
        (self.state_dir / "deploy-failed").write_text(
            "target_sha=" + "e" * 40 + "\n", encoding="ascii"
        )
        command_results = [
            subprocess.CompletedProcess([], 0, "ActiveState=failed\nSubState=failed\nResult=exit-code\nExecMainStatus=1\nInvocationID=" + "f" * 32 + "\n", ""),
            subprocess.CompletedProcess([], 0, "2026-12-04T10:00:00+0000 host deploy: The gate failed\n", ""),
        ]

        with patch.object(deploy_control, "STATE_DIR", self.state_dir), patch.object(
            deploy_control, "run_command", side_effect=command_results
        ) as run_command:
            status = deploy_control.deployment_status()

        self.assertEqual(status["deployedSha"], "c" * 40)
        self.assertEqual(status["gateFailedSha"], "d" * 40)
        self.assertTrue(status["recoveryRequired"])
        self.assertEqual(status["failureTargetSha"], "e" * 40)
        self.assertEqual(status["recentOutput"], ["2026-12-04T10:00:00+0000 host deploy: The gate failed"])
        self.assertEqual(status["invocationId"], "f" * 32)
        self.assertIn("_SYSTEMD_INVOCATION_ID=" + "f" * 32, run_command.call_args_list[1].args[0])
        self.assertIn("short-iso", run_command.call_args_list[1].args[0])

    def test_status_does_not_read_old_output_without_a_valid_invocation(self) -> None:
        for invocation_id in ("", "not-an-invocation"):
            with self.subTest(invocation_id=invocation_id), patch.object(
                deploy_control, "STATE_DIR", self.state_dir
            ), patch.object(
                deploy_control, "run_command",
                return_value=subprocess.CompletedProcess([], 0, "InvocationID=" + invocation_id + "\n", ""),
            ) as run_command:
                status = deploy_control.deployment_status()

            self.assertEqual(status["recentOutput"], [])
            self.assertIsNone(status["invocationId"])
            self.assertEqual(run_command.call_count, 1)

    def test_status_returns_all_lines_for_current_invocation(self) -> None:
        lines = [f"line {number}" for number in range(150)]
        results = [
            subprocess.CompletedProcess([], 0, "ActiveState=active\nInvocationID=" + "f" * 32 + "\n", ""),
            subprocess.CompletedProcess([], 0, "\n".join(lines) + "\n", ""),
        ]
        with patch.object(deploy_control, "STATE_DIR", self.state_dir), patch.object(
            deploy_control, "run_command", side_effect=results
        ) as run_command:
            status = deploy_control.deployment_status()

        self.assertEqual(status["recentOutput"], lines)
        self.assertNotIn("-n", run_command.call_args_list[1].args[0])

    def test_skipped_check_keeps_last_deployment_output(self) -> None:
        current_id = "a" * 32
        previous_id = "b" * 32
        results = [
            subprocess.CompletedProcess([], 0, f"ActiveState=inactive\nInvocationID={current_id}\n", ""),
            subprocess.CompletedProcess([], 0, "deployment skipped; already deployed\n", ""),
            subprocess.CompletedProcess([], 0, json.dumps({"_SYSTEMD_INVOCATION_ID": previous_id}), ""),
            subprocess.CompletedProcess([], 0, "first warning\nlast line\n", ""),
        ]
        with patch.object(deploy_control, "STATE_DIR", self.state_dir), patch.object(
            deploy_control, "run_command", side_effect=results
        ) as run_command:
            status = deploy_control.deployment_status()

        self.assertEqual(status["invocationId"], current_id)
        self.assertEqual(status["recentOutput"], ["first warning", "last line"])
        self.assertIn("_SYSTEMD_INVOCATION_ID=" + previous_id, run_command.call_args_list[3].args[0])

    def test_skipped_check_remains_visible_if_previous_log_is_unavailable(self) -> None:
        results = [
            subprocess.CompletedProcess([], 0, "ActiveState=inactive\nInvocationID=" + "a" * 32 + "\n", ""),
            subprocess.CompletedProcess([], 0, "deployment skipped; already deployed\n", ""),
            subprocess.CompletedProcess([], 0, "not json", ""),
        ]
        with patch.object(deploy_control, "STATE_DIR", self.state_dir), patch.object(
            deploy_control, "run_command", side_effect=results
        ):
            status = deploy_control.deployment_status()

        self.assertEqual(status["recentOutput"], ["deployment skipped; already deployed"])

if __name__ == "__main__":
    unittest.main()
