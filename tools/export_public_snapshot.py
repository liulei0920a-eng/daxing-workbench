"""导出可公开的干净源码快照：不带历史，排除待核资产，并扫描凭据/推广残留。

用法：
    python tools/export_public_snapshot.py --out ../daxing-workbench-public
    python tools/export_public_snapshot.py --out /tmp/preview --worktree   # 提交前检查当前工作区

默认从当前 HEAD 用 `git archive` 导出，因此不会带 .git 历史和未提交文件。
`--worktree` 仅用于提交前本地预览（按 git ls-files 复制已跟踪与未忽略的新文件）。
"""
from __future__ import annotations

import argparse
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import release_manifest  # noqa: E402

EXCLUDED_PATHS = {
    "assets/ddddocr/common_old.onnx",
    "src/DxCore/models/common_old.onnx",
    "src/DxCore/models/charset_old.json",
}
EXCLUDED_DIRS = {
    ".git", ".work", "dist", "dist-mac", "release_out", "release_pkg", "test_output",
    "screenshots", "bin", "obj", "__pycache__", ".venv", "venv", "profiles",
}
EXCLUDED_SUFFIXES = {".onnx", ".key", ".p12", ".pfx"}
ALLOWED_PEM = {"release/release-manifest-public-key.pem"}

SCAN_RULES = [
    ("推广邀请参数", re.compile(r"yonghu=[A-Za-z0-9_-]+")),
    ("疑似访问令牌", re.compile(r"(?:access_token|private_token|gt_token)\s*[=:]\s*['\"]?([A-Za-z0-9_-]{12,})")),
    ("私钥块", re.compile(r"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----")),
    ("GitHub 令牌", re.compile(r"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b|\bgithub_pat_[A-Za-z0-9_]{20,}\b")),
]


def _git(*args: str) -> str:
    git = release_manifest.find_git()
    result = subprocess.run([git, *args], cwd=str(ROOT), capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        raise RuntimeError((result.stderr or result.stdout).strip() or f"git {' '.join(args)} failed")
    return result.stdout


def _excluded(rel: str) -> bool:
    rel = rel.replace("\\", "/")
    if rel in EXCLUDED_PATHS:
        return True
    if rel.endswith(".pem") and rel not in ALLOWED_PEM:
        return True
    parts = rel.split("/")
    if any(part in EXCLUDED_DIRS for part in parts):
        return True
    if any(rel.endswith(suffix) for suffix in EXCLUDED_SUFFIXES):
        return True
    return False


def _extract_head(out: Path) -> None:
    with tempfile.TemporaryDirectory(prefix="dx-snapshot-") as temp:
        archive = Path(temp) / "src.zip"
        git = release_manifest.find_git()
        result = subprocess.run(
            [git, "archive", "--format=zip", "--prefix=snapshot/", "-o", str(archive), "HEAD"],
            cwd=str(ROOT), capture_output=True, text=True, encoding="utf-8")
        if result.returncode != 0:
            raise RuntimeError((result.stderr or result.stdout).strip() or "git archive failed")
        with zipfile.ZipFile(archive) as zf:
            zf.extractall(temp)
        source = Path(temp) / "snapshot"
        for item in source.rglob("*"):
            rel = item.relative_to(source).as_posix()
            if _excluded(rel):
                continue
            dest = out / rel
            if item.is_dir():
                dest.mkdir(parents=True, exist_ok=True)
            else:
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(item, dest)


def _copy_worktree(out: Path) -> None:
    files = _git("ls-files", "-co", "-z", "--exclude-standard").split("\0")
    for rel in files:
        rel = rel.replace("\\", "/")
        if not rel or _excluded(rel):
            continue
        src = ROOT / rel
        if src.is_symlink() or not src.is_file():
            continue
        dest = out / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dest)


def scan(root: Path) -> list[str]:
    hits: list[str] = []
    for path in sorted(root.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(root).as_posix()
        if rel == "tools/export_public_snapshot.py":
            continue  # 规则本身不算泄漏
        try:
            text = path.read_text(encoding="utf-8")
        except (UnicodeDecodeError, OSError):
            continue
        for label, rule in SCAN_RULES:
            match = rule.search(text)
            if match:
                hits.append(f"{rel}: {label}")
    return hits


def export(out: Path, worktree: bool = False) -> dict:
    out = out.resolve()
    if out == ROOT or ROOT in out.parents and out != ROOT:
        # 允许在仓库外，禁止覆盖仓库自身或仓库内的受控目录
        if out == ROOT:
            raise RuntimeError("不能导出到仓库根目录")
    if out.exists() and any(out.iterdir()):
        raise RuntimeError(f"输出目录必须为空：{out}")
    out.mkdir(parents=True, exist_ok=True)
    if worktree:
        _copy_worktree(out)
    else:
        _extract_head(out)
    # 再次清理（防止 worktree 模式或归档带来遗留）
    for item in sorted(out.rglob("*"), reverse=True):
        rel = item.relative_to(out).as_posix()
        if _excluded(rel):
            if item.is_dir():
                shutil.rmtree(item, ignore_errors=True)
            elif item.exists():
                item.unlink()
    hits = scan(out)
    if hits:
        shutil.rmtree(out, ignore_errors=True)
        raise RuntimeError("快照扫描发现敏感或推广残留：\n  " + "\n  ".join(hits))
    files = [p for p in out.rglob("*") if p.is_file()]
    total = sum(p.stat().st_size for p in files)
    return {"out": str(out), "files": len(files), "bytes": total,
            "excluded": sorted(EXCLUDED_PATHS)}


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", required=True, help="空输出目录（建议在仓库外）")
    parser.add_argument("--worktree", action="store_true", help="提交前预览：复制当前工作区文件而不是 HEAD")
    args = parser.parse_args(argv)
    try:
        info = export(Path(args.out), worktree=args.worktree)
    except Exception as exc:
        print(f"导出失败：{exc}", file=sys.stderr)
        return 1
    print(f"已导出公开快照：{info['out']}（{info['files']} 个文件，{info['bytes'] / 1024 / 1024:.1f} MB）")
    print("已排除：" + "、".join(info["excluded"]))
    print("凭据/推广扫描：通过")
    return 0


if __name__ == "__main__":
    sys.exit(main())