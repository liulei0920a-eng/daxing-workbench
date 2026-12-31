"""打包发行版：把发布目录拆成「代码包」+（可选）完整分卷包。

用法：
    python tools/build.py                      # 先出 dist/DxWorkbench（默认在 D:\\DxBuild）
    python tools/make_release.py               # 只打代码包（日常发版用这个）
    python tools/make_release.py --full        # 额外打完整分卷（给老更新器过渡用）

产物：<DXB_WORK>/release_out/
    DailyCheckin-<版本>-code.zip                 代码层，约 7MB，每次更新只下它
    DailyCheckin-<版本>-partNofM.zip             完整包（--full 才有），给老更新器

环境层（.NET 运行时 + node 驱动，约 195MB）不在这里打，用 tools/make_env.py 打到
ldaxing/huanjing。分层规则见 tools/layers.py。
"""
import argparse
import json
import os
import shutil
import sys
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import layers  # noqa: E402
import version  # noqa: E402
import workdir  # noqa: E402

ROOT = workdir.ROOT
SRC_DIST = Path(os.environ.get("DC_DIST", str(workdir.DIST)))
PKG = workdir.PKG
OUT = workdir.REL_OUT
CAP = 95 * 1024 * 1024
VERSION = version.APP_VERSION
FRONTEND_EXE = "DxWorkbench.exe"
CORE_EXE = "DxCore.exe"


def check_src() -> None:
    """发布前把「装上去也跑不起来」的情况挡掉。"""
    missing = []
    if not (SRC_DIST / FRONTEND_EXE).exists():
        missing.append(FRONTEND_EXE)
    if not (SRC_DIST / CORE_EXE).exists():
        missing.append(CORE_EXE)
    if not (SRC_DIST / "_internal").is_dir():
        missing.append("_internal")
    for rel in layers.ENV_REQUIRED:
        if not (SRC_DIST / rel).exists():
            missing.append(f"{rel}（运行时依赖）")
    if missing:
        sys.exit(f"{SRC_DIST} 里缺少：{', '.join(missing)}。请先运行 python tools/build.py")


def prepare_pkg() -> None:
    check_src()
    if PKG.parent.exists():
        shutil.rmtree(PKG.parent)
    PKG.mkdir(parents=True)
    shutil.copytree(SRC_DIST, PKG, dirs_exist_ok=True)
    for name in ("environment-manifest.json", "prepare_environment.ps1"):
        shutil.copy2(ROOT / "release" / "setup" / name, PKG / name)
    for name in ("get_env.ps1",):
        src = ROOT / "release" / name
        if src.exists():
            shutil.copy2(src, PKG / name)
    # Preserve build metadata produced with the actual binaries; never relabel an old build.
    built = json.loads((PKG / "build_info.json").read_text(encoding="utf-8"))
    if built.get("version") != VERSION or built.get("build") != version.APP_BUILD:
        raise RuntimeError("Build metadata differs from version.json; rebuild first")
    _write_env_info()


def _write_env_info() -> None:
    """给完整包写环境版本标记。

    没有它，老用户升到本版后本地就没有「环境版本」这个概念，
    下次更新会被判成「环境不匹配」而白白再下 81MB 环境包。
    代码包不会带上它（layers.is_code 排除了 env_info.json）。
    """
    n = total = 0
    for root, _dirs, names in os.walk(PKG):
        for name in names:
            p = Path(root) / name
            if layers.is_code(p.relative_to(PKG)):
                continue
            n += 1
            total += p.stat().st_size
    info = {
        "env": version.ENV_VERSION,
        "files": n,
        "bytes": total,
        "app": version.APP_NAME,
        "note": "第三方运行环境包，不含业务代码。业务代码见 ldaxing/daxing-workbench",
    }
    (PKG / layers.ENV_INFO).write_text(
        json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")


def collect():
    files = []
    for root, _dirs, names in os.walk(PKG):
        for n in names:
            p = Path(root) / n
            files.append((p, p.stat().st_size))
    files.sort(key=lambda x: x[0].as_posix())
    return files


def group_by(files, limit_raw):
    groups, cur, cur_size = [], [], 0
    for p, size in files:
        if cur and cur_size + size > limit_raw:
            groups.append(cur)
            cur, cur_size = [], 0
        cur.append(p)
        cur_size += size
    if cur:
        groups.append(cur)
    return groups


def build(groups):
    OUT.mkdir(exist_ok=True)
    made = []
    for i, group in enumerate(groups, 1):
        name = OUT / f"DailyCheckin-{VERSION}-part{i}of{len(groups)}.zip"
        with zipfile.ZipFile(name, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
            for p in group:
                z.write(p, p.relative_to(PKG.parent))
        made.append((name, name.stat().st_size, len(group)))
    return made


def build_code(files):
    """代码包：只有代码层，单个 zip。日常更新只下它。"""
    OUT.mkdir(exist_ok=True)
    name = OUT / f"DailyCheckin-{VERSION}-code.zip"
    with zipfile.ZipFile(name, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for p in files:
            z.write(p, p.relative_to(PKG.parent))
    return [(name, name.stat().st_size, len(files))]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--full", action="store_true",
                    help="额外打完整分卷包（给 1.7.0 之前的老更新器过渡用）")
    ap.add_argument("--defer-signing", action="store_true", help="将签名留给独立签名机，上传前仍必须验签")
    args = ap.parse_args()

    print(f"=== 打包 v{VERSION} ===")
    print(f"源目录 {SRC_DIST}")
    prepare_pkg()
    files = collect()
    total_raw = sum(s for _p, s in files)
    print(f"发布目录 {len(files)} 个文件，{total_raw/1024/1024:.1f}MB")

    OUT.mkdir(exist_ok=True)
    for old in OUT.glob("*.zip"):
        old.unlink()

    code_files = [p for p, _s in files
                  if layers.is_code(p.relative_to(PKG))]
    made = build_code(code_files)
    print(f"代码包（环境版本 {version.ENV_VERSION}）：")
    for name, sz, cnt in made:
        print(f"  {name.name}: {sz/1024/1024:.1f}MB, {cnt} 个文件")
    if args.full:
        build_parts(files)
    else:
        print("未指定 --full，不打完整分卷")
    # 所有分卷生成后再签名，在线更新清单只绑定实际下载的代码包。
    if not args.defer_signing:
        import release_sign
        manifest = release_sign.record_asset_manifest(OUT, "windows", "win-x64", VERSION, version.APP_BUILD)
        print(f"签名校验清单：{manifest.name}")


def build_parts(files):
    for limit_raw in (220, 200, 180, 160, 140, 120, 100, 80):
        groups = group_by(files, limit_raw * 1024 * 1024)
        made = build(groups)
        if all(sz <= CAP for _n, sz, _c in made):
            print(f"完整包 原始阈值 {limit_raw}MB → {len(made)} 个包")
            for name, sz, cnt in made:
                print(f"  {name.name}: {sz/1024/1024:.1f}MB, {cnt} 个文件")
            print(f"完整包压缩后合计 {sum(sz for _n, sz, _c in made)/1024/1024:.1f}MB")
            return
        for name in OUT.glob(f"DailyCheckin-{VERSION}-part*.zip"):
            name.unlink()
    sys.exit("无法在阈值范围内分包")


if __name__ == "__main__":
    main()
