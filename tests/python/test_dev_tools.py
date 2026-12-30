import importlib.util
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("dev_tools", ROOT / "tools/dev.py")
dev = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dev)


class DevDotnetSelectionTests(unittest.TestCase):
    def test_prefers_dotnet_root_with_sdk10_over_stale_path_entry(self):
        name = "dotnet.exe" if os.name == "nt" else "dotnet"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            local = root / "local-dotnet"
            (local / "sdk" / "10.0.100").mkdir(parents=True)
            (local / name).write_text("", encoding="utf-8")
            stale = root / "stale-dotnet"
            (stale / "sdk" / "6.0.100").mkdir(parents=True)
            (stale / name).write_text("", encoding="utf-8")
            env = {"DOTNET_ROOT": str(local)}
            with patch.dict(os.environ, env, clear=True), \
                    patch.object(Path, "home", return_value=root / "empty-home"), \
                    patch.object(dev, "MAC_DOTNET_ROOTS", ()), \
                    patch.object(dev.shutil, "which", return_value=str(stale / name)):
                self.assertEqual(Path(dev.find_dotnet()), (local / name).resolve())

    def test_falls_back_to_path_when_no_candidate_has_sdk10(self):
        name = "dotnet.exe" if os.name == "nt" else "dotnet"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            stale = root / "stale-dotnet"
            (stale / "sdk" / "6.0.100").mkdir(parents=True)
            (stale / name).write_text("", encoding="utf-8")
            with patch.dict(os.environ, {}, clear=True), \
                    patch.object(Path, "home", return_value=root / "empty-home"), \
                    patch.object(dev, "MAC_DOTNET_ROOTS", ()), \
                    patch.object(dev.shutil, "which", return_value=str(stale / name)):
                self.assertEqual(Path(dev.find_dotnet()), (stale / name).resolve())
                with self.assertRaisesRegex(RuntimeError, ".NET 10 SDK"):
                    dev.find_dotnet(require_sdk10=True)

    def test_finder_path_can_use_user_sdk_without_dotnet_in_path(self):
        name = "dotnet.exe" if os.name == "nt" else "dotnet"
        with tempfile.TemporaryDirectory() as directory:
            home = Path(directory)
            sdk = home / ".dotnet"
            (sdk / "sdk" / "10.0.404").mkdir(parents=True)
            (sdk / name).write_text("", encoding="utf-8")
            with patch.dict(os.environ, {"PATH": "/usr/bin:/bin"}, clear=True), \
                    patch.object(Path, "home", return_value=home), \
                    patch.object(dev, "MAC_DOTNET_ROOTS", ()), \
                    patch.object(dev.shutil, "which", return_value=None):
                self.assertEqual(Path(dev.find_dotnet(require_sdk10=True)), (sdk / name).resolve())

    def test_mac_finds_standard_sdk_when_path_has_only_old_runtime(self):
        name = "dotnet.exe" if os.name == "nt" else "dotnet"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            sdk = root / "standard-dotnet"
            (sdk / "sdk" / "10.0.100").mkdir(parents=True)
            (sdk / name).write_text("", encoding="utf-8")
            old = root / "old"
            old.mkdir()
            (old / name).write_text("", encoding="utf-8")
            with patch.dict(os.environ, {}, clear=True), \
                    patch.object(Path, "home", return_value=root / "empty-home"), \
                    patch.object(dev.sys, "platform", "darwin"), \
                    patch.object(dev, "MAC_DOTNET_ROOTS", (str(sdk),)), \
                    patch.object(dev.shutil, "which", return_value=str(old / name)):
                self.assertEqual(Path(dev.find_dotnet(require_sdk10=True)), (sdk / name).resolve())


if __name__ == "__main__":
    unittest.main()
