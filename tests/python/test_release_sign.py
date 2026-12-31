import base64
import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location(
    "release_sign", Path(__file__).resolve().parents[2] / "tools" / "release_sign.py")
sign = importlib.util.module_from_spec(spec)
spec.loader.exec_module(sign)


class ReleaseSignTests(unittest.TestCase):
    def test_openssl_returns_unmodified_binary(self):
        binary = b" \x00\xff\x01\n"
        with patch.object(sign.shutil, "which", return_value="openssl"), \
             patch.object(sign, "_private_key", return_value=b"test"), \
             patch.object(sign, "_run_openssl", return_value=binary):
            envelope = sign.make_envelope({"test": True})
            self.assertEqual(base64.b64decode(envelope["signature"]["value"]), binary)

    def test_failed_verification_does_not_write_manifest(self):
        with tempfile.TemporaryDirectory() as tmp, \
             patch.object(sign, "_sign_bytes", return_value=b"invalid"), \
             patch.object(sign, "_verify_bytes", return_value=False):
            out = Path(tmp)
            (out / "DailyCheckin-9.9.9-code.zip").write_bytes(b"test")
            with self.assertRaisesRegex(ValueError, "签名验证失败"):
                sign.record_asset_manifest(out, "windows", "win-x64", "9.9.9", "")
            self.assertFalse(list(out.glob("*.json")))

    @unittest.skipUnless(shutil.which("openssl"), "OpenSSL required")
    def test_signed_assets_round_trip(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            key, pub = root / "private.pem", root / "public.pem"
            subprocess.run(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt",
                            "rsa_keygen_bits:2048", "-out", str(key)], check=True, capture_output=True)
            subprocess.run(["openssl", "pkey", "-in", str(key), "-pubout", "-out", str(pub)],
                           check=True, capture_output=True)
            with patch.dict(os.environ, DXB_SIGNING_KEY=str(key)), patch.object(sign, "PUBLIC_KEY_PATH", pub):
                for platform, rid, arch, suffix in [
                    ("macos", "osx-arm64", "arm64", "arm64.dmg"),
                    ("windows", "win-x64", "", "code.zip"),
                ]:
                    with self.subTest(platform=platform):
                        out = root / platform
                        out.mkdir()
                        asset = out / ("DailyCheckin-9.9.9-" + suffix)
                        asset.write_bytes(b"sample-A")
                        path = sign.record_asset_manifest(out, platform, rid, "9.9.9", "", arch)
                        payload = sign.verify_asset_manifest(path, out)
                        self.assertEqual(payload["rid"], rid)
                        self.assertEqual(payload["files"][0]["name"], asset.name)
                        asset.write_bytes(b"sample-B")
                        with self.assertRaisesRegex(ValueError, "SHA-256"):
                            sign.verify_asset_manifest(path, out)

    def test_windows_update_excludes_manual_assets_and_publisher_checks_both_manifests(self):
        with tempfile.TemporaryDirectory() as tmp, \
             patch.object(sign, "_sign_bytes", return_value=b"test"), \
             patch.object(sign, "_verify_bytes", return_value=True):
            out = Path(tmp).resolve()
            version = "2.4.20"
            code, setup, part = assets = [out / f"DailyCheckin-{version}-{suffix}"
                                          for suffix in ("code.zip", "Setup.exe", "part1of1.zip")]
            for asset in assets:
                asset.write_bytes(b"test")
            online = sign.record_asset_manifest(out, "windows", "win-x64", version, "")
            full = out / f"DailyCheckin-{version}-manifest-full.json"
            self.assertEqual(sign.verify_windows_release(out, version, assets), [online, full])
            self.assertEqual([f["name"] for f in sign.verify_asset_manifest(online, out)["files"]],
                             [code.name])
            setup.write_bytes(b"fake")
            with self.assertRaisesRegex(ValueError, "SHA-256"):
                sign.verify_windows_release(out, version, assets)
            setup.write_bytes(b"test")
            shutil.copyfile(full, online)
            with self.assertRaisesRegex(ValueError, "不匹配"):
                sign.verify_windows_release(out, version, assets)
            code.unlink()
            sign.record_asset_manifest(out, "windows", "win-x64", version, "")
            self.assertEqual([f["name"] for f in sign.verify_asset_manifest(online, out)["files"]],
                             [part.name])
            with self.assertRaisesRegex(ValueError, "ZIP"):
                sign.verify_windows_release(out, version, [setup])
