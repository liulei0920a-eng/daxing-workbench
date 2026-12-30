"""把 release_out 里的分卷包发到 Gitee 发行版。

用法（令牌从环境变量读，不落盘）：
    GT=<私人令牌> python tools/publish_release.py            # 发布成功后自动清理产物
    GT=<私人令牌> python tools/publish_release.py --keep     # 保留本地分卷（重新发版时省时间）
"""
import argparse
import json
import mimetypes
import os
import re
import sys
import urllib.error
import urllib.request
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import version  # noqa: E402
import workdir  # noqa: E402

OWNER = "ldaxing"
REPO = "daxing-workbench"
VERSION = version.APP_VERSION
TAG = f"v{VERSION}"
TITLE = f"v{VERSION} · {version.APP_NAME}（每日打卡 / 商品图 / 产品图 / AI）"
OUT = workdir.REL_OUT


def _changelog(ver: str) -> str:
    """取 docs/CHANGELOG.md 里 ## v<版本> 那一节（到下一个 ## 为止）。"""
    p = workdir.ROOT / "docs" / "CHANGELOG.md"
    if not p.exists():
        return ""
    text = p.read_text(encoding="utf-8")
    m = re.search(rf"^##\s*v?{re.escape(ver)}\b[^\n]*\n(.*?)(?=^##\s|\Z)",
                  text, re.S | re.M)
    return m.group(1).strip() if m else ""


CHANGES = _changelog(VERSION) or "改动见仓库 `docs/CHANGELOG.md`。"

def _code_size() -> str:
    """代码包体积按实际产物算——1.8 起界面是自包含的，早就不是 7MB 了。"""
    p = OUT / f"DailyCheckin-{VERSION}-code.zip"
    if not p.exists():
        return "约 85MB"
    return f"约 {p.stat().st_size / 1024 / 1024:.0f}MB"


def _has_parts() -> bool:
    """只有 make_release.py --full 才会产出分卷包，没打就别在说明里提。"""
    return any(OUT.glob(f"DailyCheckin-{VERSION}-part*.zip"))


def _has_setup() -> bool:
    """Setup.exe 只有跑过 make_installer.py 才有；没打就不能让说明指向它。"""
    return (OUT / f"DailyCheckin-{VERSION}-Setup.exe").is_file()


_PARTS_NOTE = f"""> 本发行版另外附带完整分卷包 `DailyCheckin-{VERSION}-part*.zip`，
> 那是给 **1.7.0 之前的老版本**的更新器用的，新装不需要它。
"""


_INSTALL_SETUP = f"""## 安装（Windows 10/11 x64）

下载 **DailyCheckin-{VERSION}-Setup.exe**，双击按向导选择安装目录与快捷方式。
首次安装自动从公开环境仓库下载、校验各分卷运行组件；已有兼容环境直接复用。
公开下载无需令牌。程序没有 Windows 代码签名，更新清单另有签名。
"""

# 没打安装包时不能让说明让人去下 Setup.exe：那个附件根本不存在。
_INSTALL_CODE = f"""## 安装（Windows 10/11 x64）

下载 **DailyCheckin-{VERSION}-code.zip**，解压后直接运行 `DxWorkbench.exe`；
缺少运行组件时在同一目录执行 `get_env.ps1` 从公开环境仓库补齐。
想要快捷方式和卸载入口请用 Setup.exe。
公开下载无需令牌。程序没有 Windows 代码签名，更新清单另有签名。
"""


def build_body() -> str:
    code_size = _code_size()
    parts = _PARTS_NOTE if _has_parts() else ""
    install = _INSTALL_SETUP if _has_setup() else _INSTALL_CODE
    return f"""{install}
## 本版改动（v{VERSION}）

{CHANGES}

## 配置与数据

「设置与更新 → 配置备份」支持 JSON 导入/导出，导入前可预览并自动适配其他电脑的输出路径。
「数据与缓存」支持迁移目录，原目录保留备份。完整备份包含明文敏感信息，请妥善保管。
升级与卸载保留账号配置及个人数据。

## 兼容更新

v2.4.18 更换了发布公钥，旧版请先手动安装一次，之后可在「设置与更新 → 关于与更新」在线更新。本版提供代码包（{code_size}），本机环境匹配时无需重下环境。
运行环境：https://gitee.com/ldaxing/huanjing/releases
安装文档：docs/安装与下载.md
"""


BODY = build_body()


def multipart(fields, files):
    """files: [(field_name, Path)]"""
    boundary = "----wb" + uuid.uuid4().hex
    parts = []
    for k, v in fields.items():
        parts.append(
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"{k}\"\r\n\r\n{v}\r\n".encode("utf-8")
        )
    for field, path in files:
        ctype = mimetypes.guess_type(path.name)[0] or "application/octet-stream"
        parts.append(
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"{field}\"; "
            f"filename=\"{path.name}\"\r\nContent-Type: {ctype}\r\n\r\n".encode("utf-8")
        )
        parts.append(path.read_bytes())
        parts.append(b"\r\n")
    parts.append(f"--{boundary}--\r\n".encode("utf-8"))
    return b"".join(parts), f"multipart/form-data; boundary={boundary}"


def post(url, body, ctype, timeout=900):
    req = urllib.request.Request(url, data=body, method="POST")
    req.add_header("Content-Type", ctype)
    req.add_header("User-Agent", "daily-checkin-release")
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return r.status, json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "ignore")[:400]


def _find_release_id(base: str, tag: str):
    """按 tag 找已有发行版的 id（标签已存在时用）。"""
    token = os.environ.get("GT") or ""
    try:
        import urllib.request
        url = f"{base}/releases?access_token={token}&per_page=100"
        data = json.load(urllib.request.urlopen(url, timeout=30))
        for r in data:
            if r.get("tag_name") == tag:
                return r["id"]
    except Exception as e:
        print("查已有发行版失败：", e)
    return None


UA = "daily-checkin-release"
# Gitee 每个仓库的发行版附件配额只有 1GB，老版本全留着的话两三个版本就满了，
# 再发新版会直接 400「文件大小已超出仓库附件配额」。留最近 3 个够回退用。
KEEP_RELEASES = 3


def _api(url: str, method: str = "GET", timeout: int = 60):
    """调 Gitee API：返回 (状态码, 解析后的 JSON 或错误文本)，不抛异常。"""
    req = urllib.request.Request(url, method=method)
    req.add_header("User-Agent", UA)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            raw = r.read()
            return r.status, (json.loads(raw.decode("utf-8")) if raw else None)
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "ignore")[:200]
    except Exception as e:
        return 0, str(e)


def prune_releases(base: str, token: str, keep: int = KEEP_RELEASES, dry: bool = False) -> None:
    """只保留最近 keep 个发行版，其余连附件一起删。

    配额算的是附件总字节数，所以必须先删附件再删发行版，否则腾不出空间；
    当前要发的这个 tag 无条件保留（它可能已经在上面，只是附件没传全）。
    """
    st, rels = _api(f"{base}/releases?access_token={token}&per_page=100")
    if st != 200 or not isinstance(rels, list):
        print("[清理] 读不到发行版列表，跳过清理：", rels)
        return

    rels = [r for r in rels if r.get("tag_name")]
    rels.sort(key=lambda r: str(r.get("created_at") or ""), reverse=True)

    keep_tags = {TAG}
    for r in rels:
        if len(keep_tags) >= keep:
            break
        keep_tags.add(r["tag_name"])

    drop = [r for r in rels if r.get("tag_name") not in keep_tags]
    if not drop:
        print(f"[清理] 现有发行版 {len(rels)} 个，无需清理（保留最近 {keep} 个）")
        return

    print(f"[清理] 现有 {len(rels)} 个发行版，保留 {', '.join(sorted(keep_tags))}，"
          f"删除 {len(drop)} 个旧版本")
    if dry:
        for r in drop:
            print(f"  [dry-run] 将删除 {r['tag_name']}（id={r['id']}）")
        return
    freed = 0
    for r in drop:
        rid, tag = r["id"], r["tag_name"]
        st_a, files = _api(f"{base}/releases/{rid}/attach_files?access_token={token}&per_page=100")
        if st_a == 200 and isinstance(files, list):
            for a in files:
                aid = a.get("id")
                if aid is None:
                    continue
                ds, _ = _api(f"{base}/releases/{rid}/attach_files/{aid}?access_token={token}",
                             method="DELETE")
                if ds in (200, 204):
                    freed += int(a.get("size") or 0)
                print(f"    删附件 {a.get('name')}: {ds}")
        ds, body = _api(f"{base}/releases/{rid}?access_token={token}", method="DELETE")
        print(f"  删发行版 {tag}: {ds}" + ("" if ds in (200, 204) else f" {body}"))
    if freed:
        print(f"[清理] 已释放约 {freed / 1024 / 1024:.0f}MB 附件配额")
    # 配额统计有一点延迟，立刻上传仍可能读到旧值
    import time
    time.sleep(3)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--keep", action="store_true", help="发布后保留本地分卷与 dist")
    ap.add_argument("--keep-releases", type=int, default=KEEP_RELEASES,
                    help=f"Gitee 上只保留最近 N 个发行版（默认 {KEEP_RELEASES}，"
                         f"给 1GB 附件配额腾地方）")
    ap.add_argument("--dry-run", action="store_true",
                    help="只打印要清理哪个版本、要传哪些文件，不实际删除也不上传")
    ap.add_argument("--force", action="store_true",
                    help="同名附件已存在时删掉重传（重发同一个版本必须加，"
                         "否则线上留的是上一次的包）")
    args = ap.parse_args()

    import release_manifest
    release_manifest.verify(OUT / "release-manifest.json", require_clean=True)

    token = os.environ.get("GT")
    if not token:
        sys.exit("缺少环境变量 GT（Gitee 私人令牌）")

    zips = sorted(OUT.glob(f"DailyCheckin-{VERSION}-*.zip")) + sorted(OUT.glob(f"DailyCheckin-{VERSION}-Setup.exe"))
    if not zips:
        sys.exit(f"{OUT} 里没有分卷，请先运行 tools/make_release.py")
    import release_sign
    manifest_asset = release_sign.manifest_path(OUT, VERSION, "windows")
    if not manifest_asset.is_file():
        sys.exit(f"缺少签名校验清单 {manifest_asset.name}，请先运行 tools/make_release.py / make_installer.py")
    release_sign.verify_asset_manifest(manifest_asset, OUT)
    zips.append(manifest_asset)

    base = f"https://gitee.com/api/v5/repos/{OWNER}/{REPO}"
    # 先腾地方再传：配额满了的话创建发行版能成功、传附件才 400
    prune_releases(base, token, max(1, args.keep_releases), dry=args.dry_run)
    if args.dry_run:
        print("[dry-run] 待上传：")
        for z in zips:
            print(f"    {z.name}  {z.stat().st_size / 1024 / 1024:.1f}MB")
        return
    body, ctype = multipart(
        {
            "access_token": token,
            "tag_name": TAG,
            "name": TITLE,
            "body": BODY,
            "target_commitish": "main",
            "prerelease": "false",
        },
        [],
    )
    st, resp = post(f"{base}/releases", body, ctype, timeout=120)
    print("创建发行版:", st, TAG)
    reused = False
    if st not in (200, 201):
        # 标签已存在（上次发布中途失败 / 重复执行）：找到它继续补传附件，
        # 而不是直接报错退出，留下一个没有附件的空发行版。
        if "标签" in str(resp) and "存在" in str(resp):
            rid = _find_release_id(base, TAG)
            if rid:
                print(f"发行版已存在（id={rid}），直接补传附件")
                reused = True
            else:
                sys.exit(resp)
        else:
            sys.exit(resp)
    else:
        rid = resp["id"]
        print("release id =", rid)

    failed = []
    # 同名附件的 id：配额只有 1GB，先查再决定是直接传还是替换旧的
    try:
        import urllib.request
        url = (f"{base}/releases/{rid}/attach_files?access_token={token}&per_page=100")
        have = {a.get("name"): a.get("id")
                for a in json.load(urllib.request.urlopen(url, timeout=30))}
    except Exception:
        have = {}

    # 复用已有发行版时，说明文字也得换成这次的，否则线上写的是上一次的改动
    if reused:
        patch = json.dumps({"access_token": token, "tag_name": TAG, "name": TITLE,
                            "body": BODY, "prerelease": False}).encode("utf-8")
        req = urllib.request.Request(f"{base}/releases/{rid}", data=patch, method="PATCH")
        req.add_header("Content-Type", "application/json")
        req.add_header("User-Agent", UA)
        try:
            with urllib.request.urlopen(req, timeout=120) as r:
                r.read()
            print("更新发行版说明: OK")
        except Exception as e:
            print("更新发行版说明失败（不影响附件）:", e)

    for z in zips:
        if z.name in have:
            if not args.force:
                print(f"跳过 {z.name}（已存在；重发同一版本请加 --force 替换）")
                continue
            ds, _ = _api(f"{base}/releases/{rid}/attach_files/{have[z.name]}?access_token={token}",
                         method="DELETE")
            print(f"删除旧附件 {z.name}: {ds}")
            if ds not in (200, 204):
                failed.append(z.name)
                continue
        payload, ctype = multipart({"access_token": token}, [("file", z)])
        st, resp = post(f"{base}/releases/{rid}/attach_files", payload, ctype)
        ok = st in (200, 201)
        print(f"上传 {z.name}: {st} {'OK' if ok else resp}")
        if not ok:
            failed.append(z.name)

    print("发行版地址: https://gitee.com/%s/%s/releases/tag/%s" % (OWNER, REPO, TAG))

    # 发布成功就把本地产物清掉：源码在 C 盘、包在 Gitee，本地没必要再留 500MB+
    if failed:
        print(f"\n[!] 有 {len(failed)} 个分卷上传失败，本地产物先保留，修好后重发")
        sys.exit(1)
    if args.keep:
        print(f"\n--keep 已指定，本地分卷保留在 {OUT}")
        return
    import clean_build
    print(f"\n=== 发布完成，清理本地产物（{workdir.WORK}）===")
    clean_build.clean(include_dist=True)


if __name__ == "__main__":
    main()
