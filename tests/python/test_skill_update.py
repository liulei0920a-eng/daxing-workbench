import hashlib
import json
import os
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SKILL = ROOT / "skills" / "daxing-plugin-dev"
UPDATE = SKILL / "update_skill.py"
MANIFEST = "skill-version.json"


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def default_files(version):
    return {
        "SKILL.md": ("---\nname: daxing-plugin-dev\n---\n# v%s\n" % version).encode("utf-8"),
        "update_skill.py": UPDATE.read_bytes(),
    }


def manifest_for(version, files):
    return {
        "schema": 1,
        "name": "daxing-plugin-dev",
        "version": version,
        "build": "2026-12-28",
        "files": {name: sha256(data) for name, data in sorted(files.items())},
    }


def write_skill_dir(folder, version, files):
    folder.mkdir(parents=True, exist_ok=True)
    for name, data in files.items():
        path = folder / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    manifest = manifest_for(version, files)
    (folder / MANIFEST).write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return manifest


def write_zip(path, version, files=None, corrupt=None, extra=None):
    payload = dict(default_files(version))
    if files:
        payload.update(files)
    manifest = manifest_for(version, payload)
    stored = dict(payload)
    if corrupt:
        stored[corrupt] = stored[corrupt] + b"tampered"
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as archive:
        for name in sorted(stored):
            archive.writestr(name, stored[name])
        archive.writestr(MANIFEST, json.dumps(manifest, ensure_ascii=False, indent=2) + "\n")
        if extra:
            for name, data in extra.items():
                archive.writestr(name, data)
    return manifest


def run_update(*args):
    env = os.environ.copy()
    env["PYTHONUTF8"] = "1"
    env["PYTHONIOENCODING"] = "utf-8"
    return subprocess.run(
        [sys.executable, str(UPDATE), *args],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        env=env,
    )


class SkillUpdateTests(unittest.TestCase):
    def test_same_version_refreshes_or_removes_local_paths(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            key = "workbench.local.json"
            package = root / "skill.zip"
            version = "2.4.17"
            write_skill_dir(target, version, {**default_files(version), key: b"old"})
            write_zip(package, version, {key: b"new"})
            args = ("--zip", str(package), "--dir", str(target))
            self.assertEqual(run_update(*args, "--check").returncode, 10)
            self.assertEqual(run_update(*args).returncode, 0)
            self.assertEqual((target / key).read_bytes(), b"new")
            write_zip(package, version)
            self.assertEqual(run_update(*args).returncode, 0)
            self.assertFalse((target / key).exists())

    def test_zip_update_writes_new_files_and_preserves_unknown(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            old_files = default_files("2.4.0")
            old_files["stale.txt"] = b"old managed file"
            write_skill_dir(target, "2.4.0", old_files)
            (target / "notes.txt").write_text("user notes", encoding="utf-8")
            new_files = {
                "SKILL.md": b"# new skill\n",
                "update_skill.py": UPDATE.read_bytes(),
                "templates/new.json": b'{"id":"demo"}\n',
            }
            package = root / "new.zip"
            write_zip(package, "2.4.1", new_files)
            result = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("2.4.0 → 2.4.1", result.stdout)
            self.assertEqual((target / "SKILL.md").read_bytes(), new_files["SKILL.md"])
            self.assertEqual((target / "templates/new.json").read_bytes(), new_files["templates/new.json"])
            self.assertFalse((target / "stale.txt").exists())
            self.assertEqual((target / "notes.txt").read_text(encoding="utf-8"), "user notes")
            manifest = json.loads((target / MANIFEST).read_text(encoding="utf-8"))
            self.assertEqual(manifest["version"], "2.4.1")
            self.assertEqual(set(manifest["files"]), set(new_files))
            again = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(again.returncode, 0, again.stderr)
            self.assertIn("已是最新版本 2.4.1", again.stdout)

    def test_same_version_repairs_missing_and_modified_files(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            files = default_files("2.4.1")
            write_skill_dir(target, "2.4.1", files)
            package = root / "same.zip"
            write_zip(package, "2.4.1", files)
            (target / "SKILL.md").unlink()
            result = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("已修复：2.4.1", result.stdout)
            self.assertEqual((target / "SKILL.md").read_bytes(), files["SKILL.md"])
            (target / "SKILL.md").write_text("broken", encoding="utf-8")
            result2 = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(result2.returncode, 0, result2.stderr)
            self.assertIn("已修复：2.4.1", result2.stdout)
            self.assertEqual((target / "SKILL.md").read_bytes(), files["SKILL.md"])

    def test_corrupt_zip_rejected_without_changing_files(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            write_skill_dir(target, "2.4.0", default_files("2.4.0"))
            before = (target / "SKILL.md").read_bytes()
            package = root / "bad.zip"
            write_zip(package, "2.4.1", corrupt="SKILL.md")
            result = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(result.returncode, 1)
            self.assertIn("哈希校验失败", result.stderr)
            self.assertEqual((target / "SKILL.md").read_bytes(), before)

    def test_traversal_and_unlisted_entries_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            write_skill_dir(target, "2.4.0", default_files("2.4.0"))
            traversal = root / "traversal.zip"
            write_zip(traversal, "2.4.1", extra={"../evil.txt": b"x"})
            result = run_update("--zip", str(traversal), "--dir", str(target))
            self.assertEqual(result.returncode, 1)
            self.assertIn("不安全的路径", result.stderr)
            self.assertFalse((root / "evil.txt").exists())
            unlisted = root / "unlisted.zip"
            write_zip(unlisted, "2.4.1", extra={"extra.txt": b"x"})
            result2 = run_update("--zip", str(unlisted), "--dir", str(target))
            self.assertEqual(result2.returncode, 1)
            self.assertIn("不一致", result2.stderr)

    def test_refuses_downgrade_unless_allowed(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            files = default_files("2.4.2")
            files["SKILL.md"] = b"# newer\n"
            write_skill_dir(target, "2.4.2", files)
            package = root / "old.zip"
            write_zip(package, "2.4.1")
            result = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("不自动降级", result.stdout)
            self.assertEqual((target / "SKILL.md").read_bytes(), b"# newer\n")
            forced = run_update("--zip", str(package), "--dir", str(target), "--allow-downgrade")
            self.assertEqual(forced.returncode, 0, forced.stderr)
            manifest = json.loads((target / MANIFEST).read_text(encoding="utf-8"))
            self.assertEqual(manifest["version"], "2.4.1")

    def test_check_mode_reports_update_without_writing(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            target = root / "skill"
            write_skill_dir(target, "2.4.0", default_files("2.4.0"))
            before = (target / "SKILL.md").read_bytes()
            package = root / "new.zip"
            write_zip(package, "2.4.1")
            result = run_update("--zip", str(package), "--dir", str(target), "--check")
            self.assertEqual(result.returncode, 10, result.stderr)
            self.assertIn("2.4.0 → 2.4.1", result.stdout)
            self.assertEqual((target / "SKILL.md").read_bytes(), before)
            applied = run_update("--zip", str(package), "--dir", str(target))
            self.assertEqual(applied.returncode, 0, applied.stderr)
            up_to_date = run_update("--zip", str(package), "--dir", str(target), "--check")
            self.assertEqual(up_to_date.returncode, 0, up_to_date.stderr)
            self.assertIn("已是最新版本 2.4.1", up_to_date.stdout)


class OnlineSkillTests(unittest.TestCase):
    def setUp(self):
        import importlib.util
        spec = importlib.util.spec_from_file_location("skill_updater", UPDATE)
        self.updater = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.updater)
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.folder = self.root / "installed"
        self.package = self.root / "signed.zip"
        self.doc = b"---\nname: daxing-plugin-dev\n---\n# Skill\n\n## Updated instructions\n"
        write_zip(self.package, "2.4.19", {"SKILL.md": self.doc})
        self.release = {"version": "2.4.19", "name": "daxing-plugin-dev",
                        "size": self.package.stat().st_size, "sha256": sha256(self.package.read_bytes())}

    def test_mirror_and_reload_keep_local_paths_without_sending_them(self):
        from contextlib import redirect_stdout
        from io import StringIO
        from unittest.mock import patch
        u = self.updater
        personalized = self.doc.replace(b"## Updated instructions", (
            '## 本机工作台 / Local Workbench\n\n```json\n{"installDir":"private"}\n```\n\n## Old').encode())
        self.folder.mkdir()
        (self.folder / "SKILL.md").write_bytes(personalized)
        (self.folder / "notes").write_text("keep")
        def get(url, limit):
            self.assertNotIn("private", url)
            if url.startswith(u.CHANNELS[0]):
                raise OSError("offline")
            return b"envelope" if url.endswith(".json") else self.package.read_bytes()
        output = StringIO()
        with patch.object(u, "fetch", get), patch.object(u, "signed_release", return_value=self.release), redirect_stdout(output):
            self.assertEqual(u.main(["--dir", str(self.folder), "--latest", "--check"]), 10)
            self.assertEqual((self.folder / "SKILL.md").read_bytes(), personalized)
            self.assertEqual(u.main(["--dir", str(self.folder), "--latest", "--read"]), 0)
            self.assertEqual(u.main(["--dir", str(self.folder), "--latest", "--check"]), 0)
        self.assertIn("## Updated instructions", output.getvalue())
        self.assertIn("gitee.com", output.getvalue())
        self.assertEqual((self.folder / "notes").read_text(), "keep")
        self.assertEqual(json.loads((self.folder / u.LOCAL).read_bytes())["installDir"], "private")
        self.assertFalse(u.read_local_state(self.folder)["mismatches"])

    def test_invalid_signature_or_archive_fails_before_writes(self):
        from unittest.mock import patch
        u = self.updater
        write_skill_dir(self.folder, "2.4.17", default_files("2.4.17"))
        with patch.object(u, "fetch", return_value=b'{}'):
            with self.assertRaises(u.UpdateError):
                u.download_latest(self.root / "untrusted.zip")
        with patch.object(u, "fetch", return_value=b'unexpected'), patch.object(u, "signed_release", return_value=self.release):
            with self.assertRaises(u.UpdateError):
                u.download_latest(self.root / "untrusted.zip")
        self.assertFalse((self.root / "untrusted.zip").exists())

    def test_rollback_after_partial_write(self):
        from unittest.mock import patch
        u = self.updater
        old = write_skill_dir(self.folder, "2.4.16", default_files("2.4.16"))
        write = u.write_atomic
        def fail(path, data):
            if path.name == "update_skill.py":
                raise OSError("simulated write failure")
            return write(path, data)
        with patch.object(u, "write_atomic", fail), self.assertRaises(OSError):
            u.apply_package(self.folder, *u.inspect_package(self.package), old)
        self.assertEqual(u.read_local_state(self.folder), {"manifest": old, "mismatches": []})

    def test_bootstrap_pin_matches_updater(self):
        self.assertIn("bootstrap/" + sha256(UPDATE.read_bytes()) + ".py", (SKILL / "SKILL.md").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()