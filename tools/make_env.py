"""打环境包：把发布目录里的「环境层」拆出来，分卷压缩成可上传的 zip。

    python tools/build.py            # 先出 dist/DxWorkbench
    python tools/make_env.py         # 再打环境包（默认从 dist 拆）
    python tools/publish_env.py      # 上传到 ldaxing/huanjing

环境包与代码包的分层规则见 tools/layers.py。

产物：<DXB_WORK>/release_out/env/DailyCheckin-env-<版本>-partNofM.zip
每个 zip 压缩后 < 95MB（Gitee 单文件上限 100MB）。
包内根目录是 DailyCheckin/，含 env_info.json 标记环境版本。
同时写出 release/setup/environment-manifest.json（安装器与更新器用它找环境包），
下载地址由 tools/publish_env.py 上传后回填。
"""
import json
import hashlib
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

SRC = Path(os.environ.get("DC_DIST", str(workdir.DIST)))
PKG = workdir.ENV_PKG
OUT = workdir.ENV_OUT
CAP = 95 * 1024 * 1024
ENV_VER = version.ENV_VERSION
FRONTEND_EXE = "DxWorkbench.exe"
MANIFEST = workdir.ROOT / "release" / "setup" / "environment-manifest.json"


def check_src() -> None:
    missing = []
    if not (SRC / "_internal").is_dir():
        missing.append("_internal")
    for rel in layers.ENV_REQUIRED:
        if not (SRC / rel).exists():
            missing.append(f"{rel}（运行时依赖）")
    if missing:
        sys.exit(f"{SRC} 里缺少：{', '.join(missing)}。请先运行 python tools/build.py")


def prepare_env_only() -> int:
    """只复制环境层到 PKG（代码层留给代码包）。返回环境文件数。"""
    check_src()
    if PKG.parent.exists():
        shutil.rmtree(PKG.parent)
    PKG.mkdir(parents=True)
    n = 0
    for p in sorted(SRC.rglob("*")):
        if not p.is_file():
            continue
        rel = p.relative_to(SRC)
        if layers.is_code(rel):
            continue
        dst = PKG / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(p, dst)
        n += 1
    return n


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
    OUT.mkdir(parents=True, exist_ok=True)
    made = []
    for i, group in enumerate(groups, 1):
        name = OUT / f"DailyCheckin-env-{ENV_VER}-part{i}of{len(groups)}.zip"
        with zipfile.ZipFile(name, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
            for p in group:
                z.write(p, p.relative_to(PKG.parent))
        made.append((name, name.stat().st_size, len(group)))
    return made


def _old_urls():
    """沿用上一版清单里同名同哈希分卷的下载地址（重打包同一版本时省一次查接口）。"""
    try:
        old = json.loads(MANIFEST.read_text(encoding="utf-8"))
    except Exception:
        return {}
    return {f["name"]: f.get("url", "") for f in old.get("files", []) if f.get("name")}


def write_manifest(made):
    """写安装器用的环境清单。

    url 在没上传过的时候是空串，由 tools/publish_env.py 上传后回填；
    make_installer.py 会拒绝 url 为空的清单，避免装出一个下载不到环境包的安装器。
    """
    old = _old_urls()
    files = []
    for name, size, _cnt in made:
        with name.open("rb") as fh:
            digest = hashlib.file_digest(fh, "sha256").hexdigest()
        files.append({
            "name": name.name,
            "size": size,
            "sha256": digest,
            "url": old.get(name.name, ""),
        })
    data = {"env": ENV_VER, "files": files}
    MANIFEST.parent.mkdir(parents=True, exist_ok=True)
    MANIFEST.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n",
                        encoding="utf-8")
    missing = [f["name"] for f in files if not f["url"]]
    print(f"清单 {MANIFEST.relative_to(workdir.ROOT)}：{len(files)} 个分卷，"
          f"{'全部有下载地址' if not missing else str(len(missing)) + ' 个待回填地址'}")
    if missing:
        print("  → 先跑 GT=<令牌> python tools/publish_env.py --keep 回填")
    return data


def main():
    print(f"=== 打环境包 env-{ENV_VER} ===")
    print(f"源目录 {SRC}")
    n_env = prepare_env_only()

    files = collect()
    total_raw = sum(s for _p, s in files)
    info = {
        "env": ENV_VER,
        "files": len(files),
        "bytes": total_raw,
        "app": version.APP_NAME,
        "note": "第三方运行环境包，不含业务代码。业务代码见 ldaxing/daxing-workbench",
    }
    (PKG / layers.ENV_INFO).write_text(
        json.dumps(info, ensure_ascii=False, indent=2), encoding="utf-8")
    files = collect()  # 重新收集，把 env_info.json 算进去
    total_raw = sum(s for _p, s in files)
    print(f"环境层 {len(files)} 个文件，{total_raw/1024/1024:.1f}MB")

    if OUT.exists():
        for old in OUT.glob("*.zip"):
            old.unlink()

    for limit_raw in (220, 200, 180, 160, 140, 120, 100, 80):
        groups = group_by(files, limit_raw * 1024 * 1024)
        made = build(groups)
        if all(sz <= CAP for _n, sz, _c in made):
            print(f"原始阈值 {limit_raw}MB → {len(made)} 个包")
            for name, sz, cnt in made:
                print(f"  {name.name}: {sz/1024/1024:.1f}MB, {cnt} 个文件")
            print(f"压缩后合计 {sum(sz for _n, sz, _c in made)/1024/1024:.1f}MB")
            print(f"输出目录 {OUT}")
            write_manifest(made)
            return
        for name in OUT.glob("*.zip"):
            name.unlink()
    sys.exit("无法在阈值范围内分包")


if __name__ == "__main__":
    main()
