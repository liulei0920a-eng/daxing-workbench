import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import zipfile
from unittest.mock import patch
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[2]


def module(name):
    spec = importlib.util.spec_from_file_location(name, ROOT / "tools" / (name + ".py"))
    result = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(result)
    return result


guard = module("release_manifest")
ui = module("ui_verify")


class ReleaseGuardTests(unittest.TestCase):
    def test_asset_mutation_and_source_change_block_publish(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            asset = root / "application.zip"
            asset.write_bytes(b"built binary")
            manifest = root / "release-manifest.json"
            data = {"version": guard.version.APP_VERSION, "build": guard.version.APP_BUILD,
                    "env": guard.version.ENV_VERSION, "source_sha256": "source-A",
                    "files": [{"path": str(asset), "sha256": guard.digest(asset)}]}
            manifest.write_text(json.dumps(data), encoding="utf-8")
            with patch.object(guard, "source_digest", return_value="source-A"):
                guard.verify(manifest)
                asset.write_bytes(b"renamed old binary")
                with self.assertRaises(ValueError):
                    guard.verify(manifest)
            with patch.object(guard, "source_digest", return_value="source-B"):
                with self.assertRaises(ValueError):
                    guard.verify(manifest)

    def test_mac_manifest_survives_removing_temporary_app(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            app = root / "temporary" / "Workbench.app"
            dist = app / "Contents" / "MacOS"
            out = root / "dist-mac"
            (dist / "backend").mkdir(parents=True)
            out.mkdir()
            for name in ("DxWorkbench", "DxWorkbench.dll", "backend/DxCore", "backend/DxCore.dll"):
                (dist / name).write_bytes(name.encode())
            asset = out / f"DailyCheckin-{guard.version.APP_VERSION}-arm64.dmg"
            asset.write_bytes(b"signed disk image")
            binary_version = {"version": guard.version.APP_VERSION, "build": guard.version.APP_BUILD}
            with patch.object(guard, "binary_version", return_value=binary_version), \
                    patch.object(guard, "verify_exported_skill", return_value={}), \
                    patch.object(guard, "source_digest", return_value="source-A"), \
                    patch.object(guard.subprocess, "run", side_effect=[
                        SimpleNamespace(stdout="source-commit\n"), SimpleNamespace(stdout="")]):
                manifest = guard.record(dist, out, "macos", "osx-arm64", sign=False)
                guard.shutil.rmtree(app)
                data = guard.verify(manifest)
                self.assertTrue(all(not any(part.endswith(".app") for part in Path(item["path"]).parts) for item in data["files"]))
                evidence = out / ".manifest-binaries" / "osx-arm64" / "backend" / "DxCore"
                evidence.write_bytes(b"changed binary")
                with self.assertRaises(ValueError):
                    guard.verify(manifest)

    def test_version_mismatch_or_empty_manifest_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "release-manifest.json"
            path.write_text(json.dumps({"version": "0.0.1"}), encoding="utf-8")
            with self.assertRaises(ValueError):
                guard.verify(path)

    @staticmethod
    def _skill_repo(root):
        for name in ("version.json", "Directory.Build.props", "Directory.Build.targets",
                     "global.json", "version.py", "build_mac.sh"):
            (root / name).write_text("test\n", encoding="utf-8")
        skill = root / "src/DxWorkbench.App/DxWorkbench.App.csproj"
        skill.parent.mkdir(parents=True)
        skill.write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>'
            '<EmbeddedResource Include="../../skills/daxing-plugin-dev/SKILL.md" LogicalName="daxing-plugin-dev/SKILL.md" />'
            '<EmbeddedResource Include="../../skills/daxing-plugin-dev/update_skill.py" LogicalName="daxing-plugin-dev/update_skill.py" />'
            '<EmbeddedResource Include="../../skills/daxing-plugin-dev/worker-template/Worker.cs" LogicalName="daxing-plugin-dev/worker-template/Worker.cs" />'
            '<EmbeddedResource Include="../../market/templates/*.json" LogicalName="template.%(Filename).json" />'
            '</ItemGroup></Project>', encoding="utf-8")
        files = {
            "skills/daxing-plugin-dev/SKILL.md": b"# skill\n",
            "skills/daxing-plugin-dev/update_skill.py": b"print('update')\n",
            "skills/daxing-plugin-dev/worker-template/Worker.cs": b"// worker\n",
            "market/templates/title.json": b"{}\n",
        }
        actual = {}
        for rel, content in files.items():
            path = root / rel
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
            actual[rel] = path
        return skill, actual

    @staticmethod
    def _write_skill_zip(path, sources, mutate=None):
        payloads = {
            "SKILL.md": sources["skills/daxing-plugin-dev/SKILL.md"].read_bytes(),
            "update_skill.py": sources["skills/daxing-plugin-dev/update_skill.py"].read_bytes(),
            "worker-template/Worker.cs": sources["skills/daxing-plugin-dev/worker-template/Worker.cs"].read_bytes(),
            "templates/title.json": sources["market/templates/title.json"].read_bytes(),
            "lib/DxRuntime.dll": b"runtime",
            "lib/DxWorkbench.UiContracts.dll": b"contracts",
        }
        if mutate:
            mutate(payloads)
        manifest = {
            "schema": 1, "name": "daxing-plugin-dev",
            "version": guard.version.APP_VERSION, "build": guard.version.APP_BUILD,
            "files": {name: hashlib.sha256(data).hexdigest() for name, data in payloads.items()},
        }
        with zipfile.ZipFile(path, "w") as archive:
            for name, data in payloads.items():
                archive.writestr(name, data)
            archive.writestr("skill-version.json", json.dumps(manifest))

    def test_skill_scripts_and_templates_change_source_digest(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            csproj, files = self._skill_repo(root)
            embedded = guard.embedded_resource_entries(csproj)
            self.assertEqual(len(embedded), 4)
            baseline = guard.source_digest(root)
            for path in files.values():
                original = path.read_bytes()
                path.write_bytes(original + b"changed\n")
                self.assertNotEqual(guard.source_digest(root), baseline, f"未纳入摘要：{path}")
                path.write_bytes(original)
            self.assertEqual(guard.source_digest(root), baseline)

    def test_exported_skill_zip_must_match_current_source(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            csproj, files = self._skill_repo(root)
            package = root / "daxing-plugin-dev.zip"
            self._write_skill_zip(package, files)
            manifest = guard.verify_exported_skill_zip(package, csproj)
            self.assertEqual(manifest["version"], guard.version.APP_VERSION)
            # 实际打包时必须与发货目录中的两个运行时 DLL 逐字节一致。
            shipped = root / "dist"
            shipped.mkdir()
            (shipped / "DxRuntime.dll").write_bytes(b"runtime")
            (shipped / "DxWorkbench.UiContracts.dll").write_bytes(b"contracts")
            guard.verify_exported_skill_zip(package, csproj, runtime_dir=shipped)
            (shipped / "DxWorkbench.UiContracts.dll").write_bytes(b"stale-contracts")
            with self.assertRaises(ValueError):
                guard.verify_exported_skill_zip(package, csproj, runtime_dir=shipped)
            (shipped / "DxWorkbench.UiContracts.dll").write_bytes(b"contracts")
            for rel, path in files.items():
                original = path.read_bytes()
                path.write_bytes(original + b"# changed\n")
                with self.assertRaises(ValueError):
                    guard.verify_exported_skill_zip(package, csproj)
                path.write_bytes(original)
            tampered = root / "tampered.zip"
            self._write_skill_zip(tampered, files, mutate=lambda payloads: payloads.__setitem__("update_skill.py", b"tampered"))
            with self.assertRaises(ValueError):
                guard.verify_exported_skill_zip(tampered, csproj, runtime_dir=shipped)

    def test_probe_expectations_reject_missing_or_failed_values(self):
        self.assertEqual([("tasks.RunningCount", "==", 0)], ui.parse_expect("tasks.RunningCount==0"))
        self.assertFalse(ui.compare("<missing>", ">", 0)[0])
        self.assertFalse(ui.compare(False, "==", True)[0])
        self.assertTrue(ui.compare(0, "==", 0)[0])

    def test_git_discovery_prefers_override_then_portable_git(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            portable = root / ".workbuddy" / "binaries" / "PortableGit" / "versions" / "1.3.0" / "cmd" / "git.exe"
            portable.parent.mkdir(parents=True)
            portable.write_text("", encoding="utf-8")
            with patch.dict(guard.os.environ, {"DXB_GIT": ""}, clear=True), \
                    patch.object(Path, "home", return_value=root), \
                    patch.object(guard.shutil, "which", return_value=None):
                self.assertEqual(Path(guard.find_git()), portable.resolve())
            custom = root / "custom-git.exe"
            custom.write_text("", encoding="utf-8")
            with patch.dict(guard.os.environ, {"DXB_GIT": str(custom)}, clear=True), \
                    patch.object(Path, "home", return_value=root), \
                    patch.object(guard.shutil, "which", return_value=None):
                self.assertEqual(Path(guard.find_git()), custom.resolve())


if __name__ == "__main__":
    unittest.main()
