# -*- coding: utf-8 -*-
"""清空下载缓存（和「关于与更新 → 清理下载缓存」同一套逻辑）。

缓存目录跟着数据目录走：Windows 是 %APPDATA%\\DailyCheckin\\cache\\update，
macOS 是 ~/Library/Application Support/DailyCheckin/cache/update。
"""
import os
import shutil
import sys
from pathlib import Path


def cache_root() -> Path:
    if sys.platform == "darwin":
        base = Path.home() / "Library" / "Application Support" / "DailyCheckin"
    else:
        base = Path(os.environ.get("APPDATA") or Path.home()) / "DailyCheckin"
    return base / "cache" / "update"


def tree_size(p: Path) -> int:
    return sum(f.stat().st_size for f in p.rglob("*") if f.is_file()) if p.is_dir() else 0


root = cache_root()
freed = 0
if root.is_dir():
    for p in root.iterdir():
        if p.is_dir():
            freed += tree_size(p)
            shutil.rmtree(p, ignore_errors=True)
        else:
            freed += p.stat().st_size
            p.unlink(missing_ok=True)
print(f"缓存目录 {root}")
print(f"已清理 {freed / 1048576:.0f} MB，剩余 {tree_size(root) / 1048576:.1f} MB")
