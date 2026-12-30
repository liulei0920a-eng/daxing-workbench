#!/usr/bin/env python3
"""更新大星工作台插件开发 Skill。--latest --read 下载正式签名包并输出更新后的文档。

用法（Python 3.9+，只用标准库）：
  python update_skill.py
  python update_skill.py --zip daxing-plugin-dev.zip
  python update_skill.py --app "D:/Apps/DailyCheckin/DxWorkbench.exe"
  python update_skill.py --check

默认调用本机已安装的 DxWorkbench（需要 v2.4.1 或更高）：
  DxWorkbench --export-plugin-dev-skill <临时.zip>

导出包必须带 `skill-version.json` 清单；脚本校验版本、文件清单和每个文件的 SHA256 后
才覆盖写入当前 Skill 目录。只管理清单列出的文件，不删除用户自己放进目录的其他文件。
"""
import argparse
import base64
import http.client
import urllib.request
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path


SKILL_NAME = "daxing-plugin-dev"
MANIFEST = "skill-version.json"
SKILL_FILE = "SKILL.md"
UPDATE_SCRIPT = "update_skill.py"
MIN_EXPORT_VERSION = (2, 4, 1)
MAX_ZIP_ENTRIES = 64
MAX_UNCOMPRESSED_BYTES = 64 * 1024 * 1024


class UpdateError(RuntimeError):
    pass


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def sha256_file(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def parse_version(value):
    if not isinstance(value, str):
        return None
    parts = value.strip().split(".")
    if len(parts) != 3:
        return None
    try:
        numbers = tuple(int(part) for part in parts)
    except ValueError:
        return None
    if any(number < 0 for number in numbers):
        return None
    return numbers


def normalize_name(name):
    if not isinstance(name, str) or not name:
        raise UpdateError("Skill 包内存在空文件名。")
    if "\\" in name or "\x00" in name or name.startswith("/") or ":" in name:
        raise UpdateError("Skill 包内存在不安全的路径：%s" % name)
    parts = name.split("/")
    if any(part in ("", ".", "..") for part in parts):
        raise UpdateError("Skill 包内存在不安全的路径：%s" % name)
    return name


def resolve_inside(folder, name):
    path = folder
    for part in normalize_name(name).split("/"):
        path = path / part
        if path.is_symlink():
            raise UpdateError("不覆盖符号链接：%s" % name)
    path = path.resolve()
    root = folder.resolve()
    try:
        path.relative_to(root)
    except ValueError:
        raise UpdateError("路径越过 Skill 目录：%s" % name)
    return path


def validate_manifest_bytes(data):
    try:
        manifest = json.loads(data.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise UpdateError("skill-version.json 无法解析：%s" % error)
    if not isinstance(manifest, dict):
        raise UpdateError("skill-version.json 格式错误。")
    if manifest.get("schema") != 1:
        raise UpdateError("不支持的 skill-version.json schema。")
    if manifest.get("name") != SKILL_NAME:
        raise UpdateError("Skill 名称不匹配：%s" % manifest.get("name"))
    if parse_version(manifest.get("version")) is None:
        raise UpdateError("skill-version.json 版本号无效：%s" % manifest.get("version"))
    if not isinstance(manifest.get("build"), str) or not manifest["build"].strip():
        raise UpdateError("skill-version.json 缺少 build 日期。")
    files = manifest.get("files")
    if not isinstance(files, dict) or not files:
        raise UpdateError("skill-version.json 缺少 files 清单。")
    if MANIFEST in files:
        raise UpdateError("skill-version.json 不能列出自身。")
    for name, digest in files.items():
        normalize_name(name)
        if not isinstance(digest, str) or len(digest) != 64 or any(c not in "0123456789abcdef" for c in digest):
            raise UpdateError("文件哈希格式错误：%s" % name)
    if SKILL_FILE not in files:
        raise UpdateError("Skill 包缺少 SKILL.md。")
    if UPDATE_SCRIPT not in files:
        raise UpdateError("Skill 包缺少 update_skill.py，无法继续自动更新。")
    return manifest


def read_local_state(folder):
    manifest_path = resolve_inside(folder, MANIFEST)
    if not manifest_path.is_file():
        return {"manifest": None, "mismatches": ["skill-version.json"]}
    try:
        manifest_bytes = manifest_path.read_bytes()
        manifest = validate_manifest_bytes(manifest_bytes)
    except (OSError, UpdateError) as error:
        return {"manifest": None, "mismatches": ["skill-version.json: %s" % error]}
    mismatches = []
    for name, expected in manifest["files"].items():
        path = resolve_inside(folder, name)
        if not path.is_file():
            mismatches.append(name)
            continue
        try:
            if sha256_file(path) != expected:
                mismatches.append(name)
        except OSError:
            mismatches.append(name)
    return {"manifest": manifest, "mismatches": mismatches}


def inspect_package(zip_path):
    zip_path = Path(zip_path).expanduser().resolve()
    if not zip_path.is_file():
        raise UpdateError("找不到 Skill 压缩包：%s" % zip_path)
    try:
        archive = zipfile.ZipFile(zip_path)
    except zipfile.BadZipFile:
        raise UpdateError("Skill 压缩包损坏：%s" % zip_path)
    with archive:
        infos = archive.infolist()
        if len(infos) > MAX_ZIP_ENTRIES:
            raise UpdateError("Skill 压缩包文件数量超过上限。")
        total = sum(info.file_size for info in infos)
        if total > MAX_UNCOMPRESSED_BYTES:
            raise UpdateError("Skill 压缩包解压后体积超过上限。")
        entries = {}
        for info in infos:
            if info.is_dir():
                raise UpdateError("Skill 压缩包不应包含目录条目：%s" % info.filename)
            name = normalize_name(info.filename)
            if name in entries:
                raise UpdateError("Skill 压缩包包含重复文件：%s" % name)
            entries[name] = info
        if MANIFEST not in entries:
            raise UpdateError("Skill 包缺少 skill-version.json。")
        manifest_bytes = read_entry(archive, entries[MANIFEST])
        manifest = validate_manifest_bytes(manifest_bytes)
        expected = set(manifest["files"]) | {MANIFEST}
        if set(entries) != expected:
            extra = sorted(set(entries) - expected)
            missing = sorted(expected - set(entries))
            detail = []
            if extra:
                detail.append("多余文件：%s" % "、".join(extra[:5]))
            if missing:
                detail.append("缺少文件：%s" % "、".join(missing[:5]))
            raise UpdateError("Skill 包内容与 skill-version.json 不一致（%s）。" % "；".join(detail))
        payloads = {}
        for name in sorted(manifest["files"]):
            data = read_entry(archive, entries[name])
            if sha256_bytes(data) != manifest["files"][name]:
                raise UpdateError("文件哈希校验失败：%s" % name)
            payloads[name] = data
    return manifest, manifest_bytes, payloads


def read_entry(archive, info):
    if info.file_size > MAX_UNCOMPRESSED_BYTES:
        raise UpdateError("Skill 包内文件过大：%s" % info.filename)
    with archive.open(info, "r") as handle:
        data = handle.read(MAX_UNCOMPRESSED_BYTES + 1)
    if len(data) > MAX_UNCOMPRESSED_BYTES:
        raise UpdateError("Skill 包内文件过大：%s" % info.filename)
    return data


def write_atomic(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, name = tempfile.mkstemp(dir=path.parent)
    temp = Path(name)
    try:
        with os.fdopen(fd, "wb") as handle:
            handle.write(data)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temp, path)
    finally:
        try:
            if temp.exists():
                temp.unlink()
        except OSError:
            pass


def prune_empty_dirs(folder, path):
    root = folder.resolve()
    current = path.resolve().parent
    while current != root:
        try:
            current.relative_to(root)
        except ValueError:
            break
        try:
            current.rmdir()
        except OSError:
            break
        current = current.parent


def apply_package(folder, manifest, manifest_bytes, payloads, current_manifest):
    folder.mkdir(parents=True, exist_ok=True)
    old_names = set(current_manifest["files"]) if current_manifest else set()
    new_names = set(manifest["files"])
    paths = {name: resolve_inside(folder, name) for name in old_names | new_names | {MANIFEST}}
    for name, path in paths.items():
        if path.exists() and not path.is_file():
            raise UpdateError("目标路径不是文件：%s" % name)
        if (name in new_names - old_names and name not in (SKILL_FILE, UPDATE_SCRIPT)
                and path.exists() and path.read_bytes() != payloads[name]):
            raise UpdateError("目标目录已有同名自定义文件，已停止更新：%s" % name)
    with tempfile.TemporaryDirectory(prefix="dx-skill-backup-") as tmp:
        backup = {}
        for index, (name, path) in enumerate(paths.items()):
            if path.exists():
                backup[name] = shutil.copy2(path, Path(tmp) / str(index))
        changed = []
        try:
            for name in sorted(new_names) + [MANIFEST]:
                write_atomic(paths[name], manifest_bytes if name == MANIFEST else payloads[name])
                changed.append(name)
            removed = 0
            for name in sorted(old_names - new_names):
                if name in backup and sha256_file(paths[name]) == current_manifest["files"][name]:
                    paths[name].unlink()
                    changed.append(name)
                    prune_empty_dirs(folder, paths[name])
                    removed += 1
        except OSError:
            for name in reversed(changed):
                if name in backup:
                    write_atomic(paths[name], backup[name].read_bytes())
                else:
                    paths[name].unlink(missing_ok=True)
            raise
    return len(new_names), removed


def executable_name():
    return "DxWorkbench.exe" if os.name == "nt" else "DxWorkbench"


def app_candidates(explicit=None):
    candidates = []
    if explicit:
        candidates.append(Path(explicit).expanduser())
    env = os.environ.get("DXB_APP")
    if env:
        candidates.append(Path(env).expanduser())
    if os.name == "nt":
        try:
            import winreg  # type: ignore
            with winreg.OpenKey(
                winreg.HKEY_CURRENT_USER,
                r"Software\Microsoft\Windows\CurrentVersion\Uninstall\DailyCheckin",
            ) as key:
                location, _ = winreg.QueryValueEx(key, "InstallLocation")
                if location:
                    candidates.append(Path(location) / "DxWorkbench.exe")
        except OSError:
            pass
        local = os.environ.get("LOCALAPPDATA")
        if local:
            candidates.append(Path(local) / "Programs" / "DailyCheckin" / "DxWorkbench.exe")
        candidates.append(Path("D:/Apps/DailyCheckin/DxWorkbench.exe"))
        for folder in os.environ.get("PATH", "").split(os.pathsep):
            if folder:
                candidates.append(Path(folder) / "DxWorkbench.exe")
    elif sys.platform == "darwin":
        candidates.extend([
            Path("/Applications/大星网络工作台.app/Contents/MacOS/DxWorkbench"),
            Path.home() / "Applications/大星网络工作台.app/Contents/MacOS/DxWorkbench",
        ])
    found = shutil.which("DxWorkbench")
    if found:
        candidates.append(Path(found))
    return candidates


def find_app(explicit=None):
    for candidate in app_candidates(explicit):
        path = candidate
        if path.is_dir():
            path = path / executable_name()
        if path.is_file():
            return path.resolve()
    raise UpdateError(
        "找不到本机大星网络工作台（DxWorkbench）。请先安装 v2.4.1 或更高版本，"
        "或用 --app <DxWorkbench路径> 指定，或用 --zip <daxing-plugin-dev.zip> 离线更新。"
    )


def run_app(app, arguments, timeout=30):
    try:
        result = subprocess.run(
            [str(app)] + arguments,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        raise UpdateError("调用本机工作台超时：%s" % app)
    except OSError as error:
        raise UpdateError("无法启动本机工作台：%s" % error)
    if result.returncode != 0:
        detail = (result.stderr or result.stdout or "").strip()
        raise UpdateError("本机工作台返回错误（退出码 %s）：%s" % (result.returncode, detail[:800]))
    return (result.stdout or "").strip()


def app_version(app):
    output = run_app(app, ["--version-json"], timeout=20)
    try:
        data = json.loads(output.splitlines()[-1])
        version = data["version"]
    except (IndexError, ValueError, KeyError, TypeError):
        raise UpdateError("无法读取本机工作台版本，请确认安装包完整。")
    parsed = parse_version(version)
    if parsed is None:
        raise UpdateError("本机工作台版本号无效：%s" % version)
    return version, parsed


def export_from_app(app, destination, include_local_paths=False):
    version, parsed = app_version(app)
    if parsed < MIN_EXPORT_VERSION:
        raise UpdateError(
            "本机工作台 v%s 不支持导出最新 Skill，请先将工作台升级到 v%d.%d.%d 或更高，"
            "或用 --zip <官方 daxing-plugin-dev.zip> 离线更新。"
            % ((version,) + MIN_EXPORT_VERSION)
        )
    try:
        arguments = ["--export-plugin-dev-skill", str(destination)]
        if include_local_paths:
            arguments.append("--include-local-paths")
        output = run_app(app, arguments, timeout=60)
    except UpdateError as error:
        raise UpdateError("%s（本机工作台 v%s）" % (error, version))
    if not destination.is_file() or destination.stat().st_size == 0:
        raise UpdateError("本机工作台没有生成 Skill 包：%s" % (output or "无输出"))
    return version


# The channel is separate from application releases. Only a signed manifest can
# select the bytes to install. Never send local paths or repository credentials.
CHANNELS = (
    "https://raw.githubusercontent.com/liulei0920a-eng/daxing-workbench/plugin-skill/",
    "https://gitee.com/ldaxing/daxing-workbench/raw/plugin-skill/",
)
ARCHIVE = SKILL_NAME + ".zip"
LOCAL = "workbench.local.json"
PUBLIC_KEY = b"""-----BEGIN PUBLIC KEY-----
MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAs3ELsypf3k1QJLksejpQ
JthBtKvlF8cW2wf4+8ts0v0PjMaPRl7mtIMEQcNeFumQCrgxGgKFwy4XO33EsTm7
+oMvvbxSaj4qs7ctIDOiEGkZcoP0/GMWb3rUxs0i0wNABMJmidqRSNR7L0k9kphD
LZ2ICuvEewO4ebBG+FepHUeGHMixD4mtPeJqUf/ezgjvxjTfl2wtFzTcJ9MZjINS
J8KpVsuDWmVuNvVf+BDeejjvxbOIB1cowzfeF4us2sLyqWn2Wl44rWZU0fkp1geH
w26cq1qHA71/eZH05oeG1fCysCxoaudhQ/wx9lR2JT7P2APF+sL2hM+f/giIwIhp
Spd2tB2KvhSNkojDoxX/KIIRKGI37Nilee5mPwnXVIdA5It2/dh9tCVp3PFSzJiH
bt4przZTjTJQmryeh0JTs8NOMJuF1fdTs+qDOP3sAppV6Kn0UCPxRZsuuhF8NzNq
Xi+dvY8/GxQ7m3k3ooO9kshFxvKVHQ7JjNl9C6h0mC0fAgMBAAE=
-----END PUBLIC KEY-----
"""


def verify_signature(body, signature):
    with tempfile.TemporaryDirectory(prefix="dx-skill-verify-") as tmp:
        root = Path(tmp)
        (root / "key.pem").write_bytes(PUBLIC_KEY)
        (root / "sig").write_bytes(signature)
        if os.name == "nt":
            # Windows PowerShell 5.1 lacks ImportFromPem. Use CNG and the same
            # release public key's modulus and exponent.
            command = [str(Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"),
                       "-NoProfile", "-NonInteractive", "-Command", """
                $ErrorActionPreference = 'Stop'
                $p = New-Object System.Security.Cryptography.RSAParameters
                $p.Modulus = [Convert]::FromBase64String('s3ELsypf3k1QJLksejpQJthBtKvlF8cW2wf4+8ts0v0PjMaPRl7mtIMEQcNeFumQCrgxGgKFwy4XO33EsTm7+oMvvbxSaj4qs7ctIDOiEGkZcoP0/GMWb3rUxs0i0wNABMJmidqRSNR7L0k9kphDLZ2ICuvEewO4ebBG+FepHUeGHMixD4mtPeJqUf/ezgjvxjTfl2wtFzTcJ9MZjINSJ8KpVsuDWmVuNvVf+BDeejjvxbOIB1cowzfeF4us2sLyqWn2Wl44rWZU0fkp1geHw26cq1qHA71/eZH05oeG1fCysCxoaudhQ/wx9lR2JT7P2APF+sL2hM+f/giIwIhpSpd2tB2KvhSNkojDoxX/KIIRKGI37Nilee5mPwnXVIdA5It2/dh9tCVp3PFSzJiHbt4przZTjTJQmryeh0JTs8NOMJuF1fdTs+qDOP3sAppV6Kn0UCPxRZsuuhF8NzNqXi+dvY8/GxQ7m3k3ooO9kshFxvKVHQ7JjNl9C6h0mC0f')
                $p.Exponent = [Convert]::FromBase64String('AQAB')
                $rsa = [System.Security.Cryptography.RSACng]::new()
                $rsa.ImportParameters($p)
                $ok = $rsa.VerifyData([IO.File]::ReadAllBytes((Join-Path $PWD 'body')),
                    [IO.File]::ReadAllBytes((Join-Path $PWD 'sig')),
                    [Security.Cryptography.HashAlgorithmName]::SHA256,
                    [Security.Cryptography.RSASignaturePadding]::Pss)
                if (!$ok) { exit 1 }
            """]
        else:
            command = ["openssl", "dgst", "-sha256", "-verify", "key.pem", "-signature", "sig",
                       "-sigopt", "rsa_padding_mode:pss", "-sigopt", "rsa_pss_saltlen:32", "body"]
        (root / "body").write_bytes(body)
        if subprocess.run(command, cwd=root, capture_output=True, timeout=15).returncode:
            raise UpdateError("官方 Skill 签名验证失败。")


def signed_release(raw):
    envelope = json.loads(raw)
    if not isinstance(envelope, dict) or envelope.get("schema") != 1:
        raise UpdateError("不支持的 Skill 发布清单。")
    sig = envelope.get("signature")
    if not isinstance(sig, dict) or sig.get("alg") != "rsa-pss-sha256" or sig.get("key_id") != "dx-release-2026-12-open":
        raise UpdateError("未知的 Skill 发布密钥。")
    body = base64.b64decode(envelope["payload"], validate=True)
    verify_signature(body, base64.b64decode(sig["value"], validate=True))
    item = json.loads(body)
    if (not isinstance(item, dict) or item.get("name") != SKILL_NAME
            or not parse_version(item.get("version")) or type(item.get("size")) is not int
            or not 0 < item["size"] <= MAX_UNCOMPRESSED_BYTES
            or not isinstance(item.get("sha256"), str) or len(item["sha256"]) != 64):
        raise UpdateError("签名清单与插件开发 Skill 不匹配。")
    return item


def fetch(url, limit):
    req = urllib.request.Request(url, headers={"User-Agent": "Daxing-Plugin-Skill", "Cache-Control": "no-cache"})
    with urllib.request.urlopen(req, timeout=20) as response:
        if not response.geturl().startswith("https://"):
            raise UpdateError("下载连接不安全。")
        data = response.read(limit + 1)
    if len(data) > limit:
        raise UpdateError("下载文件超出限制。")
    return data


def download_latest(destination):
    errors = []
    for base in CHANNELS:
        try:
            release = signed_release(fetch(base + "skill-release.json", 16384))
            data = fetch(base + ARCHIVE, release["size"])
            if len(data) != release["size"] or sha256_bytes(data) != release["sha256"]:
                raise UpdateError("下载包与签名清单不一致。")
            destination.write_bytes(data)
            manifest, raw, files = inspect_package(destination)
            if manifest["version"] != release["version"] or LOCAL in files or "## 本机工作台 / Local Workbench".encode() in files[SKILL_FILE]:
                raise UpdateError("线上包不是对应版本的通用 Skill。")
            return (manifest, raw, files), base.split("/")[2]
        except (OSError, ValueError, KeyError, TypeError, UpdateError, zipfile.BadZipFile,
                http.client.HTTPException, subprocess.TimeoutExpired) as error:
            errors.append("%s: %s" % (base.split("/")[2], error))
    raise UpdateError("无法核实线上最新版，已保留原目录。%s" % " / ".join(errors))


def preserve_paths(folder, current, package):
    """Personalization is entirely local. Never use a downloaded executable path."""
    manifest, raw, files = package
    md = resolve_inside(folder, SKILL_FILE)
    local = resolve_inside(folder, LOCAL)
    if current and LOCAL in current["files"] and local.is_file() and sha256_file(local) == current["files"][LOCAL]:
        hint = local.read_bytes().strip()
    else:
        old = md.read_bytes().replace(b"\r\n", b"\n") if md.is_file() else b""
        marker = "## 本机工作台 / Local Workbench".encode()
        if marker not in old:
            if current and LOCAL in current["files"]:
                raise UpdateError("无法恢复本机路径，请重新从工作台导出。")
            return package
        section = old.split(marker, 1)[1].split(b"\n## ", 1)[0]
        hint = section.split(b"```json\n", 1)[-1].split(b"\n```", 1)[0].strip()
    paths = json.loads(hint)
    if not isinstance(paths, dict) or not paths.get("installDir") or b"```" in hint:
        raise UpdateError("本机路径格式错误。")
    section = ("## 本机工作台 / Local Workbench\n\n```json\n" + hint.decode() +
               "\n```\n\n本机路径仅供定位，执行前确认安装可信。换机后重新导出。"
               " Verify the local installation before use. Keep paths private.\n").encode()
    files[LOCAL] = hint + b"\n"
    doc = files[SKILL_FILE]
    index = doc.index(b"\n## ") + 1
    files[SKILL_FILE] = doc[:index] + section + b"\n" + doc[index:]
    for name in (SKILL_FILE, LOCAL):
        manifest["files"][name] = sha256_bytes(files[name])
    raw = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n").encode()
    return manifest, raw, files


def main(argv=None):
    parser = argparse.ArgumentParser(description="从公开频道、本机大星网络工作台或离线 ZIP 更新插件开发 Skill。")
    parser.add_argument("--dir", default=str(Path(__file__).resolve().parent), help="要更新的 Skill 目录（默认当前脚本所在目录）")
    source_group = parser.add_mutually_exclusive_group()
    source_group.add_argument("--latest", action="store_true", help="从 GitHub 或 Gitee 下载签名的最新版")
    parser.add_argument("--read", action="store_true", help="成功后读取并输出本地 SKILL.md")
    source_group.add_argument("--app", help="DxWorkbench 可执行文件路径，或设置环境变量 DXB_APP")
    source_group.add_argument("--zip", help="离线 Skill ZIP 路径（校验清单与 SHA256 后更新）")
    parser.add_argument("--allow-downgrade", action="store_true", help="允许用旧版本离线包覆盖当前目录")
    parser.add_argument("--check", action="store_true", help="只检查：已最新返回 0，可更新/需修复返回 10")
    args = parser.parse_args(argv)
    if args.allow_downgrade and not args.zip:
        parser.error("只有 --zip 离线包允许显式降级")
    folder = Path(args.dir).expanduser().resolve()
    if args.read and hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")

    def finish():
        if args.read and not args.check:
            print((folder / SKILL_FILE).read_text(encoding="utf-8"))
        return 0

    try:
        if (folder.parent.parent / "src/DxWorkbench.App/DxWorkbench.App.csproj").is_file() and folder.parent.name == "skills":
            raise UpdateError("请更新 Agent 安装的 Skill 副本，勿覆盖工作台源码目录。")
        if (folder / "SKILL.md").is_file() and not (folder / MANIFEST).is_file():
            if "name: daxing-plugin-dev" not in (folder / SKILL_FILE).read_text(encoding="utf-8")[:500]:
                raise UpdateError("目标目录包含其他 Skill。")
        local = read_local_state(folder)
        current_manifest = local["manifest"]
        current_version = current_manifest["version"] if current_manifest else None
        temp_dir = None
        try:
            if args.latest:
                with tempfile.TemporaryDirectory(prefix="dx-skill-download-") as tmp:
                    package, source = download_latest(Path(tmp) / ARCHIVE)
                manifest, manifest_bytes, payloads = preserve_paths(folder, current_manifest, package)
            elif args.zip:
                package_path = Path(args.zip).expanduser().resolve()
                source = "离线包"
            else:
                temp_dir = tempfile.TemporaryDirectory(prefix="dx-skill-update-")
                package_path = Path(temp_dir.name) / "daxing-plugin-dev.zip"
                app = find_app(args.app)
                # Preserve the download choice. Never run executables named by an imported file.
                localized = bool(current_manifest and "workbench.local.json" in current_manifest["files"])
                host_version = export_from_app(app, package_path, localized)
                source = "本机工作台 v%s" % host_version
            if not args.latest:
                manifest, manifest_bytes, payloads = inspect_package(package_path)
        finally:
            if temp_dir is not None:
                temp_dir.cleanup()
        new_version = manifest["version"]
        old_parsed = parse_version(current_version) if current_version else None
        new_parsed = parse_version(new_version)
        if old_parsed is not None and old_parsed > new_parsed and not args.allow_downgrade:
            print("Skill 当前版本 %s 高于%s %s，保留现有版本（不自动降级）。" % (current_version, source, new_version))
            return finish()
        intact = bool(current_manifest) and not local["mismatches"]
        paths_key = "workbench.local.json"
        paths_changed = intact and current_manifest["files"].get(paths_key) != manifest["files"].get(paths_key)
        if current_version == new_version and intact and not paths_changed and (not args.latest or current_manifest["files"] == manifest["files"]):
            print("Skill 已是最新版本 %s（与%s一致）。" % (new_version, source))
            return finish()
        if args.check:
            if paths_changed and current_version == new_version:
                print("工作台路径已变化，可更新本机路径。")
            elif current_version == new_version:
                print("Skill 版本 %s 有 %d 个文件缺失或变化，可修复（%s）。" % (
                    new_version, len(local["mismatches"]), source))
            else:
                print("发现 Skill 更新：%s → %s（%s）。" % (current_version or "未安装", new_version, source))
            return 10
        written, removed = apply_package(folder, manifest, manifest_bytes, payloads, current_manifest)
        if paths_changed and current_version == new_version:
            print("Skill 已更新本机路径（%s）。" % source)
        elif current_version == new_version:
            print("Skill 同版本文件不完整，已修复：%s（%s，校验写入 %d 项，恢复 %d 项）。" % (
                new_version, source, written, len(local["mismatches"])))
        elif current_version:
            print("Skill 已更新：%s → %s（%s，写入 %d 项，移除 %d 项旧文件）。" % (
                current_version, new_version, source, written, removed))
        else:
            print("Skill 已安装：%s（%s，写入 %d 项）。" % (new_version, source, written))
        print("请重新读取 SKILL.md 和需要的脚本后再继续使用。")
        return finish()
    except (UpdateError, ValueError, zipfile.BadZipFile) as error:
        print("Skill 更新失败：%s" % error, file=sys.stderr)
        return 1
    except OSError as error:
        print("Skill 更新失败：%s" % error, file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())