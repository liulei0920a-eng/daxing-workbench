import contextlib
import importlib.util
import io
from pathlib import Path
import tempfile
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("update_smoke", ROOT / "tools/update_smoke.py")
smoke = importlib.util.module_from_spec(spec)
spec.loader.exec_module(smoke)


class UpdateSmokeExeResolutionTests(unittest.TestCase):
    def _touch(self, path):
        path = Path(path)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"stub")
        return path

    def test_explicit_exe_overrides_current_build_artifacts(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self._touch(root / ".work/artifacts/bin/DxCore/debug" / smoke.CORE_NAME)
            explicit = self._touch(root / "custom" / smoke.CORE_NAME)
            self.assertEqual(smoke.resolve_exe(str(explicit), root=root, env={}), explicit.resolve())

    def test_prefers_dev_build_artifact_over_dist(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            debug = self._touch(root / ".work/artifacts/bin/DxCore/debug" / smoke.CORE_NAME)
            self._touch(root / "dist/DxWorkbench" / smoke.CORE_NAME)
            self.assertEqual(
                smoke.resolve_exe(root=root, env={}, dist_dir=root / "dist/DxWorkbench"),
                debug.resolve(),
            )

    def test_falls_back_to_dist_core_when_artifacts_missing(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            dist = self._touch(root / "dist/DxWorkbench" / smoke.CORE_NAME)
            self.assertEqual(
                smoke.resolve_exe(root=root, env={}, dist_dir=root / "dist/DxWorkbench"),
                dist.resolve(),
            )

    def test_uses_dxb_work_build_artifact_when_set(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            custom_work = root / "custom-work"
            artifact = self._touch(custom_work / "artifacts/bin/DxCore/release" / smoke.CORE_NAME)
            self.assertEqual(
                smoke.resolve_exe(root=root, env={"DXB_WORK": str(custom_work)}),
                artifact.resolve(),
            )

    def test_missing_core_reports_build_hint_and_checked_paths(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            with self.assertRaises(FileNotFoundError) as caught:
                smoke.resolve_exe(root=root, env={})
            message = str(caught.exception)
            self.assertIn("python tools/dev.py build", message)
            self.assertIn("--exe", message)
            self.assertIn(".work", message)

    def test_missing_explicit_exe_returns_2_without_launching_core(self):
        with tempfile.TemporaryDirectory() as directory:
            missing = Path(directory) / "missing-core"
            output = io.StringIO()
            with contextlib.redirect_stderr(output):
                code = smoke.main(["--exe", str(missing)])
            self.assertEqual(code, 2)
            self.assertIn("指定的内核不存在", output.getvalue())

    def test_build_env_sets_isolated_dirs_and_scheduler_without_mutating_base(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            data = root / "data"
            cache = root / "cache"
            base = {"KEEP": "1"}
            env = smoke.build_env(data, cache, base)
            self.assertIsNot(env, base)
            self.assertEqual(env["DXB_DATA_DIR"], str(data))
            self.assertEqual(env["DXB_CACHE_DIR"], str(cache))
            self.assertEqual(env["DXB_SCHEDULER_TEST"], "1")
            self.assertEqual(env["KEEP"], "1")
            self.assertEqual(base, {"KEEP": "1"})

    def test_core_launches_with_data_cache_and_scheduler_env(self):
        captured = {}

        class FakePopen:
            def __init__(self, args, **kwargs):
                captured["args"] = args
                captured["env"] = kwargs["env"]

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            with mock.patch.object(smoke.subprocess, "Popen", FakePopen):
                smoke.Core(str(root / "data"), str(root / "cache"), "DxCore.exe")
            self.assertEqual(captured["args"], ["DxCore.exe", "--mode", "serve"])
            self.assertEqual(captured["env"]["DXB_DATA_DIR"], str(root / "data"))
            self.assertEqual(captured["env"]["DXB_CACHE_DIR"], str(root / "cache"))
            self.assertEqual(captured["env"]["DXB_SCHEDULER_TEST"], "1")

    def _run_smoke_with_fake_core(self, raise_on_call):
        created = {}
        original_mkdtemp = tempfile.mkdtemp

        def fake_mkdtemp(prefix=None):
            path = original_mkdtemp(prefix=prefix)
            created["root"] = Path(path)
            return path

        class FakeCore:
            def __init__(self, data_dir, cache_dir, exe):
                created["data"] = Path(data_dir)
                created["cache"] = Path(cache_dir)
                created["exe"] = exe
                if not Path(data_dir).is_dir() or not Path(cache_dir).is_dir():
                    raise AssertionError("data/cache 子目录应在启动内核前创建")
                if Path(data_dir).parent != Path(cache_dir).parent:
                    raise AssertionError("data/cache 应位于同一临时根目录")

            def call(self, method, params=None):
                if raise_on_call:
                    raise RuntimeError("stub failure")
                return {"result": {}}

            def wait_job(self, rid_resp, timeout=120):
                return {"event": "job.done", "data": {"result": {"newer": False, "message": "ok"}}}

            def close(self):
                created["closed"] = True

        with mock.patch.object(smoke.tempfile, "mkdtemp", side_effect=fake_mkdtemp), \
                mock.patch.object(smoke, "Core", FakeCore), \
                mock.patch.object(smoke, "check", lambda *args, **kwargs: None), \
                contextlib.redirect_stdout(io.StringIO()):
            if raise_on_call:
                with self.assertRaisesRegex(RuntimeError, "stub failure"):
                    smoke.run_smoke("stub-core")
            else:
                self.assertEqual(smoke.run_smoke("stub-core"), 0)
        return created

    def test_run_smoke_cleans_temp_root_and_dirs_after_success(self):
        created = self._run_smoke_with_fake_core(False)
        self.assertEqual(created["exe"], "stub-core")
        self.assertTrue(created["closed"])
        self.assertFalse(created["root"].exists())
        self.assertFalse(created["data"].exists())
        self.assertFalse(created["cache"].exists())

    def test_run_smoke_cleans_temp_root_and_dirs_after_exception(self):
        created = self._run_smoke_with_fake_core(True)
        self.assertTrue(created["closed"])
        self.assertFalse(created["root"].exists())
        self.assertFalse(created["data"].exists())
        self.assertFalse(created["cache"].exists())


if __name__ == "__main__":
    unittest.main()