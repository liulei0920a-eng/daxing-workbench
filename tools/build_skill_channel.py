"""Build the public plugin-skill branch payload from a verified desktop build.

Run with --app <DxWorkbench executable> --out <separate channel checkout>.
Keep previous bootstrap files so an older standalone document can still update.
No upload is performed here.
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import zipfile

import release_manifest
import release_sign


def build(app, out):
    with tempfile.TemporaryDirectory(prefix="dx-public-skill-") as tmp:
        package = Path(tmp) / "daxing-plugin-dev.zip"
        subprocess.run([str(app), "--export-plugin-dev-skill", str(package)], check=True, timeout=90)
        info = release_manifest.verify_exported_skill_zip(package, runtime_dir=app.parent)
        allowed = {release_manifest.skill_archive_path(name)
                   for _, name in release_manifest.embedded_resource_entries()}
        allowed.discard(None)
        allowed.update(("lib/DxRuntime.dll", "lib/DxWorkbench.UiContracts.dll"))
        if set(info["files"]) != allowed or "workbench.local.json" in allowed:
            raise ValueError("Refusing to publish a personalized or unexpected Skill package")
        with zipfile.ZipFile(package) as z:
            doc, updater = z.read("SKILL.md"), z.read("update_skill.py")
        pin = hashlib.sha256(updater).hexdigest() + ".py"
        if ("bootstrap/" + pin).encode() not in doc or "## 本机工作台 / Local Workbench".encode() in doc:
            raise ValueError("Check update_skill.py SHA-256 in SKILL.md and remove local paths")
        payload = {"name": info["name"], "version": info["version"],
                   "sha256": release_manifest.digest(package), "size": package.stat().st_size}
        envelope = release_sign.make_envelope(payload)
        if release_sign.check_envelope(envelope) != payload:
            raise ValueError("Skill signature mismatch")
        (out / "bootstrap").mkdir(parents=True, exist_ok=True)
        (out / "bootstrap" / pin).write_bytes(updater)
        (out / "SKILL.md").write_bytes(doc)
        (out / package.name).write_bytes(package.read_bytes())
        (out / "skill-release.json").write_text(json.dumps(envelope, indent=2) + "\n", encoding="utf-8")
        print(payload)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--app", required=True, type=Path)
    parser.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    build(args.app.resolve(), args.out.resolve())
