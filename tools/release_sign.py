"""发布清单签名与验签（RSA-PSS + SHA-256）。

签名清单是发行版附带的小 JSON：payload 为规范化 JSON 的 base64，signature.value 为
对 payload 解码后原始字节的 RSA-PSS-SHA256 签名。客户端内置 release/release-manifest-public-key.pem
对应的公钥，在检查更新、下载、安装前验签。

私钥默认从 %USERPROFILE%/.workbuddy/dx-release-signing-key.pem 读取，也可用 DXB_SIGNING_KEY
传入路径或 PEM 文本；私钥绝不入库。
"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parent.parent
PUBLIC_KEY_PATH = ROOT / "release" / "release-manifest-public-key.pem"
SCHEMA = 1
ALGORITHM = "rsa-pss-sha256"
KEY_ID = "dx-release-2026-12-open"


def _private_key() -> bytes:
    raw = (os.environ.get("DXB_SIGNING_KEY") or "").strip()
    if raw.startswith("-----BEGIN"):
        return raw.encode("utf-8")
    path = Path(raw) if raw else Path.home() / ".workbuddy" / "dx-release-signing-key.pem"
    if not path.is_file():
        raise RuntimeError(
            "找不到发布签名私钥。请设置 DXB_SIGNING_KEY 指向私钥文件，或放到 "
            f"{path}。私钥不得提交到仓库。")
    return path.read_bytes()


def _public_key() -> bytes:
    if not PUBLIC_KEY_PATH.is_file():
        raise RuntimeError(f"缺少公钥文件：{PUBLIC_KEY_PATH}")
    return PUBLIC_KEY_PATH.read_bytes()


def canonical_payload(payload: dict) -> bytes:
    return json.dumps(payload, ensure_ascii=False, sort_keys=True, separators=(",", ":")).encode("utf-8")


def _run_openssl(args, data: bytes) -> bytes:
    exe = shutil.which("openssl")
    if not exe:
        raise FileNotFoundError("openssl not found")
    result = subprocess.run([exe, *args], input=data, capture_output=True, timeout=60)
    if result.returncode != 0:
        raise RuntimeError((result.stderr or result.stdout).decode("utf-8", "replace").strip() or "openssl failed")
    return result.stdout


def _run_powershell_sign(key_pem: bytes, data: bytes) -> bytes:
    exe = shutil.which("pwsh") or shutil.which("powershell")
    if not exe:
        raise FileNotFoundError("PowerShell not found")
    script = (
        "$ErrorActionPreference='Stop';"
        "$rsa=[System.Security.Cryptography.RSA]::Create();"
        "$rsa.ImportFromPem([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:DX_KEY_B64)));"
        "$data=[Convert]::FromBase64String($env:DX_DATA_B64);"
        "$sig=$rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss);"
        "[Console]::Out.Write([Convert]::ToBase64String($sig))"
    )
    env = {**os.environ, "DX_KEY_B64": base64.b64encode(key_pem).decode("ascii"),
           "DX_DATA_B64": base64.b64encode(data).decode("ascii")}
    result = subprocess.run([exe, "-NoProfile", "-NonInteractive", "-Command", script],
                            capture_output=True, timeout=60, env=env)
    if result.returncode != 0:
        raise RuntimeError((result.stderr or b"").decode("utf-8", "replace").strip() or "PowerShell crypto failed")
    return result.stdout


def _sign_bytes(data: bytes) -> bytes:
    if shutil.which("openssl"):
        # openssl dgst 的 -sign 需要密钥文件；通过临时文件避免把 PEM 写进命令行。
        import tempfile
        with tempfile.TemporaryDirectory(prefix="dx-sign-") as temp:
            key_path = Path(temp) / "key.pem"
            key_path.write_bytes(_private_key())
            out = _run_openssl(["dgst", "-sha256", "-sigopt", "rsa_padding_mode:pss",
                                "-sigopt", "rsa_pss_saltlen:digest", "-sign", str(key_path)], data)
            return out  # openssl dgst -sign 已输出原始二进制签名，由 make_envelope 统一编码。
    # Windows 本地没有 openssl 时走 PowerShell/.NET RSA，输入只通过环境变量传递。
    try:
        return base64.b64decode(_run_powershell_sign(_private_key(), data).decode("ascii"))
    except Exception as e:
        raise RuntimeError(f"无法签名发布清单：{e}") from e


def _verify_bytes(data: bytes, signature: bytes, public_key: bytes | None = None) -> bool:
    public_key = public_key or _public_key()
    if shutil.which("openssl"):
        import tempfile
        with tempfile.TemporaryDirectory(prefix="dx-verify-") as temp:
            pub_path = Path(temp) / "pub.pem"
            sig_path = Path(temp) / "sig.bin"
            pub_path.write_bytes(public_key)
            sig_path.write_bytes(signature)
            try:
                _run_openssl(["dgst", "-sha256", "-sigopt", "rsa_padding_mode:pss",
                              "-sigopt", "rsa_pss_saltlen:digest", "-verify", str(pub_path),
                              "-signature", str(sig_path)], data)
                return True
            except Exception:
                return False
    try:
        script = (
            "$ErrorActionPreference='Stop';"
            "$rsa=[System.Security.Cryptography.RSA]::Create();"
            "$rsa.ImportFromPem([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($env:DX_KEY_B64)));"
            "$data=[Convert]::FromBase64String($env:DX_DATA_B64);"
            "$sig=[Convert]::FromBase64String($env:DX_SIG_B64);"
            "$ok=$rsa.VerifyData($data,$sig,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pss);"
            "if($ok){[Console]::Out.Write('1')}else{exit 1}"
        )
        exe = shutil.which("pwsh") or shutil.which("powershell")
        if not exe:
            return False
        env = {**os.environ, "DX_KEY_B64": base64.b64encode(public_key).decode("ascii"),
               "DX_DATA_B64": base64.b64encode(data).decode("ascii"),
               "DX_SIG_B64": base64.b64encode(signature).decode("ascii")}
        result = subprocess.run([exe, "-NoProfile", "-NonInteractive", "-Command", script],
                                capture_output=True, timeout=60, env=env)
        return result.returncode == 0
    except Exception:
        return False


def make_envelope(payload: dict) -> dict:
    body = canonical_payload(payload)
    sig = _sign_bytes(body)
    return {
        "schema": SCHEMA,
        "payload": base64.b64encode(body).decode("ascii"),
        "signature": {"alg": ALGORITHM, "key_id": KEY_ID, "value": base64.b64encode(sig).decode("ascii")},
    }


def check_envelope(envelope: dict) -> dict:
    if not isinstance(envelope, dict) or envelope.get("schema") != SCHEMA:
        raise ValueError("发布清单格式不支持")
    sig = envelope.get("signature")
    if not isinstance(sig, dict) or sig.get("alg") != ALGORITHM or sig.get("key_id") != KEY_ID:
        raise ValueError("发布清单缺少受支持的签名")
    body = base64.b64decode(envelope.get("payload") or "")
    signature = base64.b64decode((sig or {}).get("value") or "")
    if not _verify_bytes(body, signature):
        raise ValueError("发布清单签名验证失败")
    return json.loads(body.decode("utf-8"))


def manifest_path(out_dir: Path, version: str, platform: str, arch: str = "") -> Path:
    if platform == "macos":
        return Path(out_dir) / f"DailyCheckin-{version}-manifest-{arch}.json"
    return Path(out_dir) / f"DailyCheckin-{version}-manifest.json"


def windows_manifests(out_dir, version, names):
    """旧客户端会逐项校验在线清单。安装器、可选分卷只放在完整清单中。"""
    prefix = f"DailyCheckin-{version}-"
    code = prefix + "code.zip"
    online = [code] if code in names else [n for n in names if n.endswith(".zip")]
    result = {}
    if online:
        result[manifest_path(out_dir, version, "windows")] = online
    if set(names) != set(online):
        result[Path(out_dir) / (prefix + "manifest-full.json")] = names
    return result


def verify_windows_release(out_dir, version, assets):
    names = sorted(p.name for p in assets)
    manifests = windows_manifests(out_dir, version, names)
    if manifest_path(out_dir, version, "windows") not in manifests:
        raise ValueError("缺少 Windows 在线更新 ZIP")
    for path, expected in manifests.items():
        payload = verify_asset_manifest(path, out_dir)
        if (payload.get("platform") != "windows" or payload.get("rid") != "win-x64"
                or payload.get("version") != version
                or sorted(item["name"] for item in payload["files"]) != expected):
            raise ValueError(f"Windows 签名清单与发布文件不匹配：{path.name}")
    return list(manifests)


def record_asset_manifest(out_dir, platform, rid, version, build, arch: str = "") -> Path:
    """把发行版实际产物绑定进签名清单并写入 out_dir。"""
    out_dir = Path(out_dir).resolve()
    asset_dir = out_dir
    names = []
    for p in sorted(out_dir.iterdir()):
        if not p.is_file():
            continue
        if p.name.endswith("manifest.json") or p.name == "release-manifest.json":
            continue
        if not p.name.startswith(f"DailyCheckin-{version}-"):
            continue
        if p.suffix not in {".zip", ".exe", ".dmg"}:
            continue
        if platform == "windows" and p.suffix != ".zip" and p.name != f"DailyCheckin-{version}-Setup.exe":
            continue
        if platform == "macos":
            if not (p.name.startswith(f"DailyCheckin-{version}-{arch}") or p.name == f"DailyCheckin-{version}-code.zip"):
                continue
        names.append(p.name)
    if not names:
        raise ValueError("没有找到可写入签名清单的发行文件")
    files = []
    for name in names:
        p = asset_dir / name
        h = hashlib.sha256()
        with p.open("rb") as fh:
            for block in iter(lambda: fh.read(1024 * 1024), b""):
                h.update(block)
        files.append({"name": name, "size": p.stat().st_size, "sha256": h.hexdigest()})
    manifests = (windows_manifests(out_dir, version, names) if platform == "windows"
                 else {manifest_path(out_dir, version, platform, arch or rid.removeprefix("osx-")): names})
    signed = {}
    for target, selected in manifests.items():
        payload = {"schema": SCHEMA, "version": version, "platform": platform, "rid": rid,
                   "files": [f for f in files if f["name"] in selected]}
        envelope = make_envelope(payload)
        check_envelope(envelope)
        signed[target] = envelope
    for target, envelope in signed.items():
        target.write_text(json.dumps(envelope, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return next(iter(signed))


def verify_asset_manifest(path, out_dir) -> dict:
    envelope = json.loads(Path(path).read_text(encoding="utf-8"))
    payload = check_envelope(envelope)
    out_dir = Path(out_dir)
    for item in payload.get("files", []):
        file = out_dir / item["name"]
        if not file.is_file() or file.stat().st_size != item["size"]:
            raise ValueError(f"签名清单绑定的文件缺失或大小不符：{item['name']}")
        h = hashlib.sha256()
        with file.open("rb") as fh:
            for block in iter(lambda: fh.read(1024 * 1024), b""):
                h.update(block)
        if h.hexdigest() != item["sha256"]:
            raise ValueError(f"签名清单绑定的文件 SHA-256 不符：{item['name']}")
    return payload


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--verify", type=Path, help="校验签名清单（与 --out 一起核对绑定的文件）")
    ap.add_argument("--out", type=Path, default=None)
    ap.add_argument("--record", action="store_true")
    ap.add_argument("--platform", choices=["windows", "macos"])
    ap.add_argument("--rid")
    ap.add_argument("--version")
    ap.add_argument("--build", default="")
    ap.add_argument("--arch", default="")
    args = ap.parse_args()
    if args.verify:
        payload = verify_asset_manifest(args.verify, args.out or args.verify.parent)
        print(f"manifest verified: {payload.get('platform')} {payload.get('version')} {len(payload.get('files', []))} files")
        return 0
    if args.record:
        if not all((args.out, args.platform, args.rid, args.version)):
            ap.error("--record requires --out --platform --rid --version")
        target = record_asset_manifest(args.out, args.platform, args.rid, args.version, args.build, args.arch)
        print(f"manifest written: {target}")
        return 0
    ap.error("specify --record or --verify")


if __name__ == "__main__":
    sys.exit(main())