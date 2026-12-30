"""Record and verify binaries and release assets against version.json before upload."""
import argparse
import glob
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
import version


def find_git():
    """Locate git even when the launcher PATH has no PortableGit entry."""
    candidates = []
    override = os.environ.get("DXB_GIT") or os.environ.get("GIT_EXE")
    if override:
        candidates.append(Path(override))
    found = shutil.which("git")
    if found:
        candidates.append(Path(found))
    home = Path.home()
    versions = home / ".workbuddy" / "binaries" / "PortableGit" / "versions"
    if versions.is_dir():
        candidates.extend(sorted(versions.glob("*/cmd/git.exe"), reverse=True))
    for path in (Path(r"C:\Program Files\Git\cmd\git.exe"),
                 Path("/usr/bin/git"), Path("/opt/homebrew/bin/git"), Path("/usr/local/bin/git")):
        candidates.append(path)
    for candidate in candidates:
        if candidate.is_file():
            return str(candidate.resolve())
    return "git"


def digest(path):
    h = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def frontend_csproj(root=None):
    return Path(root or ROOT) / "src/DxWorkbench.App/DxWorkbench.App.csproj"


def embedded_resource_entries(csproj=None):
    """从前端 csproj 的 EmbeddedResource 清单展开得到 (源文件路径, LogicalName)。"""
    csproj = Path(csproj).resolve() if csproj else frontend_csproj()
    if not csproj.is_file():
        return []
    try:
        tree = ET.parse(csproj)
    except ET.ParseError as error:
        raise ValueError(f"无法解析前端工程嵌入资源清单 {csproj}：{error}")
    entries = []
    base = csproj.parent
    for element in tree.iter():
        if element.tag.rsplit("}", 1)[-1] != "EmbeddedResource":
            continue
        include = (element.attrib.get("Include") or "").strip()
        if not include:
            continue
        logical = (element.attrib.get("LogicalName") or "").strip()
        for item in include.split(";"):
            item = item.strip()
            if not item:
                continue
            if any(ch in item for ch in "*?["):
                matches = sorted(Path(p).resolve() for p in glob.glob(str(base / item), recursive=True))
                if not matches:
                    raise ValueError(f"前端嵌入资源未匹配到文件：{csproj} -> {item}")
            else:
                path = (base / item).resolve()
                if not path.is_file():
                    raise ValueError(f"前端嵌入资源不存在：{csproj} -> {item}")
                matches = [path]
            for path in matches:
                name = logical.replace("%(Filename)", path.stem) if "%(Filename)" in logical else logical
                entries.append((path, name))
    seen = set()
    result = []
    for path, name in entries:
        key = (str(path), name)
        if key in seen:
            continue
        seen.add(key)
        result.append((path, name))
    return result


def skill_archive_path(logical):
    """把前端 EmbeddedResource 的 LogicalName 映射回 Skill ZIP 条目名。"""
    if logical.startswith("daxing-plugin-dev/"):
        return logical[len("daxing-plugin-dev/"):]
    if logical.startswith("template.") and logical.endswith(".json"):
        return "templates/" + logical[len("template."):]
    return None


def verify_exported_skill_zip(zip_path, csproj=None, expect_version=None, expect_build=None, runtime_dir=None):
    """校验实际导出的 Skill ZIP：清单哈希自洽、脚本与源码一致，并可比对发货程序集。"""
    zip_path = Path(zip_path)
    if not zip_path.is_file():
        raise ValueError(f"Skill ZIP 不存在：{zip_path}")
    expected = {}
    for source, logical in embedded_resource_entries(csproj):
        archive_name = skill_archive_path(logical)
        if archive_name:
            expected[archive_name] = source
    if not expected:
        raise ValueError("前端工程没有找到插件开发 Skill 的嵌入资源")
    with zipfile.ZipFile(zip_path) as archive:
        names = archive.namelist()
        if len(names) != len(set(names)):
            raise ValueError("Skill ZIP 包含重复条目")
        payloads = {name: archive.read(name) for name in names if not name.endswith("/")}
    if "skill-version.json" not in payloads:
        raise ValueError("Skill ZIP 缺少 skill-version.json")
    try:
        manifest = json.loads(payloads["skill-version.json"].decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise ValueError(f"skill-version.json 无法解析：{error}")
    if not isinstance(manifest, dict) or manifest.get("schema") != 1 or manifest.get("name") != "daxing-plugin-dev":
        raise ValueError("skill-version.json schema 或名称不匹配")
    want_version = expect_version or version.APP_VERSION
    want_build = expect_build or version.APP_BUILD
    if manifest.get("version") != want_version or manifest.get("build") != want_build:
        raise ValueError(f"Skill ZIP 版本与当前构建不一致：{manifest.get('version')}/{manifest.get('build')}，期望 {want_version}/{want_build}")
    files = manifest.get("files")
    if not isinstance(files, dict) or "SKILL.md" not in files or "update_skill.py" not in files:
        raise ValueError("Skill ZIP 清单缺少必需文件")
    expected_names = set(files) | {"skill-version.json"}
    if set(payloads) != expected_names:
        missing = sorted(expected_names - set(payloads))
        extra = sorted(set(payloads) - expected_names)
        raise ValueError(f"Skill ZIP 内容与清单不一致：缺 {missing[:3]} 多 {extra[:3]}")
    for name, expected_hash in files.items():
        if hashlib.sha256(payloads[name]).hexdigest() != expected_hash:
            raise ValueError(f"Skill ZIP 文件哈希不匹配：{name}")
    for name, source in expected.items():
        if name not in payloads:
            raise ValueError(f"Skill ZIP 缺少源码嵌入文件：{name}")
        if payloads[name] != source.read_bytes():
            raise ValueError(f"Skill ZIP 内容与当前源码不一致：{name}（请重新构建再打包）")
    for runtime in ("lib/DxRuntime.dll", "lib/DxWorkbench.UiContracts.dll"):
        if runtime not in payloads or not payloads[runtime]:
            raise ValueError(f"Skill ZIP 缺少运行时程序集：{runtime}")
    if runtime_dir is not None:
        runtime_dir = Path(runtime_dir)
        for runtime, filename in (("lib/DxRuntime.dll", "DxRuntime.dll"),
                                  ("lib/DxWorkbench.UiContracts.dll", "DxWorkbench.UiContracts.dll")):
            shipped = runtime_dir / filename
            if not shipped.is_file():
                raise ValueError(f"发货目录缺少运行时程序集：{shipped}")
            if payloads[runtime] != shipped.read_bytes():
                raise ValueError(f"Skill ZIP 运行时程序集与实际发货不一致：{runtime}（请重新构建再打包）")
    return manifest


def verify_exported_skill(front, csproj=None):
    """从构建产物导出实际 Skill ZIP 并校验，防止二进制里嵌入旧脚本/模板或旧 DLL。"""
    command = [str(front), "--export-plugin-dev-skill"]
    if Path(front).suffix == ".dll":
        dotnet = str(Path(os.environ["DOTNET_ROOT"]) / ("dotnet.exe" if os.name == "nt" else "dotnet")) if os.environ.get("DOTNET_ROOT") else "dotnet"
        command.insert(0, dotnet)
    with tempfile.TemporaryDirectory(prefix="dx-skill-") as temp:
        zip_path = Path(temp) / "daxing-plugin-dev.zip"
        result = subprocess.run([*command, str(zip_path)], capture_output=True, text=True, encoding="utf-8", timeout=60)
        if result.returncode != 0 or not zip_path.is_file():
            detail = (result.stderr or result.stdout or "").strip()
            raise ValueError(f"Skill ZIP 导出失败：{detail or '未生成文件'}")
        return verify_exported_skill_zip(zip_path, csproj, runtime_dir=Path(front).resolve().parent)


def source_digest(root=None):
    root = Path(root).resolve() if root is not None else ROOT
    h = hashlib.sha256()
    paths = [root / "version.json", root / "Directory.Build.props", root / "Directory.Build.targets",
             root / "global.json", root / "version.py", root / "build_mac.sh"]
    paths.extend((root / "market/templates").glob("*.json"))
    paths.extend((root / "market/packages").glob("daxing.*.json"))
    paths.extend((root / "market").glob("*.pub"))
    # 开发 Skill 的所有脚本、模板全部纳入摘要；清单直接读前端工 EmbeddedResource，新增文件不会漏。
    for source, _ in embedded_resource_entries(frontend_csproj(root)):
        paths.append(source)
    for folder in ("src", "tools"):
        base = root / folder
        if not base.is_dir():
            continue
        paths.extend(p for p in base.rglob("*") if p.is_file()
                     and p.suffix in {".cs", ".csproj", ".axaml", ".py"}
                     and not {"bin", "obj", "__pycache__"}.intersection(p.parts))
    unique = {}
    for p in paths:
        path = Path(p).resolve()
        if not path.is_file():
            raise ValueError(f"source file missing: {path}")
        try:
            rel = path.relative_to(root).as_posix()
        except ValueError:
            rel = path.as_posix()
        unique[rel] = path
    for rel in sorted(unique):
        h.update(rel.encode())
        h.update(bytes.fromhex(digest(unique[rel])))
    return h.hexdigest()


def binary_version(binary, frontend=False):
    command = [str(binary), "--version-json"] if frontend else [str(binary), "--mode", "version"]
    if Path(binary).suffix == ".dll":
        dotnet = str(Path(os.environ["DOTNET_ROOT"]) / ("dotnet.exe" if os.name == "nt" else "dotnet")) if os.environ.get("DOTNET_ROOT") else "dotnet"
        command.insert(0, dotnet)
    result = subprocess.run(command, capture_output=True, text=True, encoding="utf-8", timeout=30, check=True)
    return json.loads(result.stdout)


def record(dist, out, platform, rid, sign=True):
    dist, out = Path(dist).resolve(), Path(out).resolve()
    core = dist / ("DxCore.exe" if platform == "windows" else "backend/DxCore")
    front = dist / ("DxWorkbench.exe" if platform == "windows" else "DxWorkbench")
    for path, frontend in ((core, False), (front, True)):
        data = binary_version(path, frontend)
        if data["version"] != version.APP_VERSION or data["build"] != version.APP_BUILD:
            raise ValueError(f"binary version mismatch: {path}: {data}")
    verify_exported_skill(front)
    assets = sorted(out.glob(f"DailyCheckin-{version.APP_VERSION}-*"))
    assets = [p for p in assets if p.is_file() and p.suffix in {".exe", ".zip", ".dmg"}]
    if platform == "macos":
        arch = rid.removeprefix("osx-") if hasattr(str, "removeprefix") else rid[4:]
        assets = [p for p in assets if p.name.startswith(f"DailyCheckin-{version.APP_VERSION}-{arch}")
                  or p.name == f"DailyCheckin-{version.APP_VERSION}-code.zip"]
    binaries = [core, front]
    binaries.extend(p for p in [core.with_suffix(".dll"), front.with_suffix(".dll")] if p.is_file())
    binaries.extend(sorted(core.parent.glob("DxTool.*.dll")))
    if (core.parent / "DxRuntime.dll").is_file():
        binaries.append(core.parent / "DxRuntime.dll")
    if (core.parent / "DxWorkbench.UiContracts.dll").is_file():
        binaries.append(core.parent / "DxWorkbench.UiContracts.dll")
    if not assets:
        raise ValueError("No release assets found")
    if platform == "macos":
        # Record the signed binaries we just checked, but keep them as ordinary files.
        # The temporary .app can then be removed without breaking release verification.
        if rid not in {"osx-arm64", "osx-x64"}:
            raise ValueError(f"Unsupported macOS RID: {rid}")
        evidence = out / ".manifest-binaries" / rid
        retained = []
        for binary in binaries:
            target = evidence / binary.relative_to(dist)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(binary, target)
            if digest(binary) != digest(target):
                raise ValueError(f"Binary evidence copy failed: {binary}")
            retained.append(target)
        binaries = retained
    data = {"version": version.APP_VERSION, "build": version.APP_BUILD, "env": version.ENV_VERSION,
            "platform": platform, "rid": rid, "source_sha256": source_digest(),
            "files": [{"path": str(p), "sha256": digest(p)} for p in [*binaries, *assets]]}
    git = find_git()
    commit = subprocess.run([git, "rev-parse", "HEAD"], cwd=ROOT, capture_output=True, text=True, check=True)
    data["commit"] = commit.stdout.strip()
    status = subprocess.run([git, "status", "--porcelain", "--untracked-files=no"], cwd=ROOT, capture_output=True, text=True, check=True)
    data["dirty"] = bool(status.stdout.strip())
    target = out / "release-manifest.json"
    target.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    if sign:
        import release_sign
        arch = rid.removeprefix("osx-") if platform == "macos" else ""
        release_sign.record_asset_manifest(out, platform, rid, version.APP_VERSION, version.APP_BUILD, arch)
    return target


def verify(path, require_clean=False):
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if require_clean:
        status = subprocess.run([find_git(), "status", "--porcelain", "--untracked-files=no"], cwd=ROOT, capture_output=True, text=True, check=True)
        if data.get("dirty") or status.stdout.strip():
            raise ValueError("Commit source changes and rebuild before publishing the source archive")
    for key, expected in (("version", version.APP_VERSION), ("build", version.APP_BUILD), ("env", version.ENV_VERSION)):
        if data.get(key) != expected:
            raise ValueError(f"{key} mismatch; rebuild release")
    if data.get("source_sha256") != source_digest():
        raise ValueError("Source changed since build; rebuild before upload")
    if not data.get("files"):
        raise ValueError("Release manifest has no files")
    for item in data["files"]:
        p = Path(item["path"])
        if not p.is_file() or digest(p) != item["sha256"]:
            raise ValueError(f"Missing or changed release file: {p}")
    return data


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--record", action="store_true")
    ap.add_argument("--dist", type=Path)
    ap.add_argument("--out", type=Path)
    ap.add_argument("--platform", choices=["windows", "macos"])
    ap.add_argument("--rid", default="")
    ap.add_argument("--manifest", type=Path)
    ap.add_argument("--verify-skill-zip", type=Path, help="校验导出的插件开发 Skill ZIP")
    args = ap.parse_args()
    try:
        if args.verify_skill_zip:
            verify_exported_skill_zip(args.verify_skill_zip)
            print(f"Skill ZIP verified: {args.verify_skill_zip}")
            return 0
        if args.record:
            if not all((args.dist, args.out, args.platform, args.rid)):
                ap.error("--record requires --dist, --out, --platform, --rid")
            path = record(args.dist, args.out, args.platform, args.rid)
        else:
            path = args.manifest
            if path is None:
                ap.error("--manifest is required")
        data = verify(path)
        print(f"Release verified: {data['version']} / {data['platform']} / {len(data['files'])} files")
        return 0
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f"Release verification failed: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
