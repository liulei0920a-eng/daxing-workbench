"""统一决定「构建产物放哪」：默认全部落在 D 盘，C 盘只留源码。

为什么要单独一个模块：build / make_release / publish_release / 截图脚本各自
硬编码 `dist/`、`release_out/`，一跑构建就在 C 盘堆 1~2G，清起来还容易漏。
这里集中解析一次，所有脚本共用。

优先级：
    1. 环境变量 DXB_WORK（临时改道、CI 用）
    2. 第一个存在且可写的非 C 盘 → <盘符>:\\DxBuild
    3. 都不可用 → 仓库内 .work/（会被 .gitignore 忽略，不污染 git）

    python tools/workdir.py        # 打印当前解析结果与占用体积
"""
import os
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

# 产物根目录下各子目录的用途，clean_build.py 按这张表清理
LAYOUT = {
    "build": "dotnet / PyInstaller 中间产物（含 core 子目录）",
    "dist": "组装好的发布目录（DxWorkbench.exe + DxCore.exe + _internal）",
    "release_pkg": "打分卷前的复制目录",
    "release_out": "发布用的分卷 zip",
    "env_pkg": "环境包打包目录（第三方运行时）",
    "screenshots": "界面截图",
}


def _pick() -> Path:
    env = os.environ.get("DXB_WORK")
    if env:
        return Path(env).expanduser().resolve()
    for letter in "DEFGHIJ":
        drive = Path(f"{letter}:/")
        try:
            if drive.is_dir() and os.access(str(drive), os.W_OK):
                return drive / "DxBuild"
        except OSError:
            continue
    return ROOT / ".work"


WORK = _pick()

BUILD = WORK / "build"
DIST_ROOT = WORK / "dist"
DIST = DIST_ROOT / "DxWorkbench"
FRONT_OUT = BUILD / "frontend"
CORE_OUT = BUILD / "core"
BACK_OUT = BUILD / "backend"
BACK_WORK = BUILD / "pyinstaller"
PKG_ROOT = WORK / "release_pkg"
PKG = PKG_ROOT / "DailyCheckin"
REL_OUT = WORK / "release_out"
# 环境包（第三方运行时）单独一套：打包目录 + 分卷输出
ENV_PKG = WORK / "env_pkg" / "DailyCheckin"
ENV_OUT = REL_OUT / "env"
SHOTS = WORK / "screenshots"
# 开发虚拟环境也放产物盘：500MB 的 site-packages 没必要占 C 盘
VENV = WORK / ".venv"

FRONTEND_EXE = "DxWorkbench.exe"
CORE_EXE = "DxCore.exe"


def size_of(path: Path) -> int:
    """目录/文件字节数，取不到算 0（删到一半的文件不抛异常）。"""
    try:
        if path.is_file():
            return path.stat().st_size
        total = 0
        for p in path.rglob("*"):
            try:
                if p.is_file():
                    total += p.stat().st_size
            except OSError:
                pass
        return total
    except OSError:
        return 0


def human(n: int) -> str:
    for unit in ("B", "KB", "MB", "GB"):
        if n < 1024 or unit == "GB":
            return f"{n:.1f}{unit}" if unit != "B" else f"{n}B"
        n /= 1024
    return f"{n:.1f}GB"


def free_gb(path: Path) -> float:
    try:
        p = path
        while not p.exists() and p.parent != p:
            p = p.parent
        return shutil.disk_usage(str(p)).free / (1024 ** 3)
    except OSError:
        return -1.0


def describe() -> str:
    lines = [f"产物根目录：{WORK}（剩余 {free_gb(WORK):.1f}GB）"]
    for name, note in LAYOUT.items():
        d = WORK / name
        mark = human(size_of(d)) if d.exists() else "—"
        lines.append(f"  {name:<12} {mark:>9}  {note}")
    return "\n".join(lines)


if __name__ == "__main__":
    print(describe())
