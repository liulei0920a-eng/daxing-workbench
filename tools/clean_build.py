"""清理构建产物：C 盘只留源码，其他都归零。

    python tools/clean_build.py             # 清中间产物 + 分卷 + 截图，保留 dist/ 与 obj/
    python tools/clean_build.py --deep      # 连 src/**/obj 一起清（下次构建会全量重编，慢 1~2 分钟）
    python tools/clean_build.py --all       # 连 dist/ 一起清（发布完之后用）
    python tools/clean_build.py --venv      # 连 .venv 一起清（换 Python 版本时用）
    python tools/clean_build.py --dry-run   # 只统计能省多少，不删

清的东西分两类：

1. 产物目录（默认 D:\\DxBuild，见 workdir.py）——build / dist / release_pkg /
   release_out / screenshots，全部可重建
2. 仓库里被 dotnet、Python 撒下的碎屑——src/**/bin、__pycache__、*.pyc；
   这些藏在源码目录里最容易被忘掉，一次也有几百 MB

**为什么默认保留 src/**/obj**：1.8G 里 bin 占 1.77G、obj 只占 29M，但 obj 是
dotnet 增量编译的命门（NuGet assets、编译缓存都在里面）。删掉 obj 只会让下一次
dotnet publish 从 restore + 全量编译重来，多等 1~2 分钟，省的空间可以忽略。
真要彻底清（换 SDK / 换 RID、怀疑产物被污染）就加 --deep。

刻意不动：源码、docs、tools、.git、release/*.bat、配置。
"""
import argparse
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import workdir  # noqa: E402

ROOT = workdir.ROOT


def _targets(include_dist: bool, include_venv: bool,
             deep: bool = False) -> list[tuple[Path, str]]:
    # build/ 拆成三项：frontend / core / pyinstaller 是可弃的中间产物，
    # 而 build/backend（Python 内核成品）算缓存——复用它能省掉 PyInstaller 那 30s，
    # 所以只有 --deep 才删。
    t: list[tuple[Path, str]] = [
        (workdir.FRONT_OUT, "界面 publish 输出"),
        (workdir.CORE_OUT, ".NET 内核 publish 输出"),
        (workdir.BACK_WORK, "PyInstaller 工作目录"),
        (workdir.PKG_ROOT, "打分卷复制目录"),
        (workdir.REL_OUT, "发布分卷"),
        (workdir.ENV_PKG.parent, "环境包打包目录"),
        (workdir.SHOTS, "界面截图"),
    ]
    if deep:
        t.append((workdir.BACK_OUT, "Python 内核成品（复用可省 30s）"))
    if include_dist:
        t.append((workdir.DIST_ROOT, "发布目录"))
    if include_venv:
        t.append((ROOT / ".venv", "开发虚拟环境"))
    # 源码目录里的碎屑：bin 是 publish 的中间副本，删了不影响增量编译
    pats = [("src/*/bin", "dotnet 输出")]
    if deep:
        pats.append(("src/*/obj", "dotnet 增量编译缓存"))
    for pat, note in pats:
        for p in ROOT.glob(pat):
            t.append((p, note))
    return t


def _junk_files() -> list[Path]:
    """__pycache__ 与 *.pyc，跳过产物根（已在上面整体处理）。"""
    out = []
    work = workdir.WORK.resolve()
    for p in ROOT.rglob("__pycache__"):
        try:
            p.resolve().relative_to(work)
            continue
        except ValueError:
            pass
        if ".venv" in p.parts or ".git" in p.parts:
            continue
        out.append(p)
    return out


def clean(include_dist: bool = True, include_venv: bool = False,
          dry_run: bool = False, deep: bool = False) -> int:
    """返回释放的字节数。deep=True 才连 obj 一起清（下次构建全量重编）。"""
    items = [(p, n) for p, n in _targets(include_dist, include_venv, deep) if p.exists()]
    junk = _junk_files()

    total = sum(workdir.size_of(p) for p, _ in items) + sum(workdir.size_of(p) for p in junk)
    if not items and not junk:
        print("没有需要清理的东西，已经是干净的")
        return 0

    for p, note in items:
        print(f"  {'[预演] ' if dry_run else ''}删除 {p}  ({workdir.human(workdir.size_of(p))}, {note})")
        if not dry_run:
            shutil.rmtree(p, ignore_errors=True)
    if junk:
        jz = sum(workdir.size_of(p) for p in junk)
        print(f"  {'[预演] ' if dry_run else ''}删除 {len(junk)} 个 __pycache__ 目录 ({workdir.human(jz)})")
        if not dry_run:
            for p in junk:
                shutil.rmtree(p, ignore_errors=True)

    print(("可释放 " if dry_run else "已释放 ") + workdir.human(total))
    if not dry_run and workdir.BUILD.is_dir() and not any(workdir.BUILD.iterdir()):
        workdir.BUILD.rmdir()   # 只留下空壳的 build/ 没意义
    return total


def main_for_env() -> int:
    """只清环境包相关产物：发完环境包后调用，不动 dist 和代码分卷。"""
    total = 0
    for p, note in ((workdir.ENV_PKG.parent, "环境包打包目录"),
                    (workdir.ENV_OUT, "环境分卷")):
        if not p.exists():
            continue
        sz = workdir.size_of(p)
        total += sz
        print(f"  删除 {p}  ({workdir.human(sz)}, {note})")
        shutil.rmtree(p, ignore_errors=True)
    print("已释放 " + workdir.human(total))
    return 0


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--all", action="store_true", help="连 dist 一起清")
    ap.add_argument("--deep", action="store_true",
                    help="连 src/**/obj 一起清（下次构建全量重编，多等 1~2 分钟）")
    ap.add_argument("--venv", action="store_true", help="连 .venv 一起清")
    ap.add_argument("--dry-run", action="store_true", help="只看不删")
    args = ap.parse_args()

    print(f"产物根目录：{workdir.WORK}")
    clean(include_dist=args.all, include_venv=args.venv,
          dry_run=args.dry_run, deep=args.deep)
    if not args.dry_run:
        print("\n清理后：")
        print(workdir.describe())
        print(f"C 盘仓库体积：{workdir.human(workdir.size_of(ROOT))}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
