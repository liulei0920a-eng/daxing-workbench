"""把环境包分卷发到 ldaxing/huanjing（公开仓库，客户端可匿名下载）。

用法（令牌从环境变量读，不落盘）：
    GT=<私人令牌> python tools/publish_env.py           # 发布成功后清理本地产物
    GT=<私人令牌> python tools/publish_env.py --keep    # 保留本地产物

环境包的 tag 形如 env-v1，与 version.ENV_VERSION 对应。
已存在的附件会跳过，所以中断后重跑不会重复上传（配额只有 1GB）。
"""
import argparse
import json
import os
import sys
import urllib.error
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import version  # noqa: E402
import workdir  # noqa: E402
from publish_release import multipart, post  # noqa: E402

OWNER = "ldaxing"
REPO = "huanjing"
ENV_VER = version.ENV_VERSION
TAG = f"env-{ENV_VER}"
TITLE = f"env-{ENV_VER} · {version.APP_NAME} 运行环境包"
OUT = workdir.ENV_OUT

BODY = f"""## 这是什么

大星网络工作台的**第三方运行环境包**，不含任何业务代码：

- 界面依赖的 .NET / Avalonia 运行时（发布目录顶层的 dll，约 100MB）
- `_internal/playwright/driver/node.exe` —— Playwright 浏览器驱动（约 82MB）
- `_internal/ddddocr/common_old.onnx` —— 验证码识别模型（约 13MB）

合计约 219 个文件 / 195MB，单卷压缩后 81MB。界面和内核自己带业务代码与 .NET 宿主，
环境包里**不再有 Python**（1.9.18 起 Python 内核已下线）。

业务代码在主仓库：https://gitee.com/ldaxing/win

## 怎么用

正常情况下**不需要手动下载**：主程序的更新器会在本地环境版本与代码要求不一致时，
自动来这里下载对应版本的环境包。

全新安装用主仓库的 `DailyCheckin-<版本>-Setup.exe` 即可，安装向导会在首装时
自动下载本包。手动安装才需要下载分卷，解压到程序目录（与 `DxWorkbench.exe` 同级）。

## 版本

环境版本：`{ENV_VER}`

主程序 `build_info.json` 里的 `env` 字段声明它需要哪个环境版本。
只有升级第三方依赖或 .NET 运行时时才会发布新的环境版本。
"""


def _find_release_id(base: str, tag: str, token: str):
    try:
        url = f"{base}/releases?access_token={token}&per_page=100"
        data = json.load(urllib.request.urlopen(url, timeout=30))
        for r in data:
            if r.get("tag_name") == tag:
                return r["id"]
    except Exception as e:
        print("查已有发行版失败：", e)
    return None


def _asset_url(base: str, rid, asset: dict) -> str:
    """附件下载地址。优先拼公开直链（无需令牌、长期有效），其次用接口给的地址。"""
    name = asset.get("name")
    if name:
        return f"https://gitee.com/{OWNER}/{REPO}/releases/download/{TAG}/{name}"
    for key in ("browser_download_url", "download_url"):
        if asset.get(key):
            return asset[key]
    if asset.get("id"):
        return f"{base}/releases/{rid}/attach_files/{asset['id']}/download"
    return ""


def write_manifest(urls: dict) -> None:
    """把上传拿到的下载地址回填进环境清单（name → url）。"""
    path = workdir.ROOT / "release" / "setup" / "environment-manifest.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except Exception as e:
        print(f"[!] 读不到环境清单，跳过回填：{e}")
        return
    if data.get("env") != ENV_VER:
        print(f"[!] 清单环境版本是 {data.get('env')}，与 {ENV_VER} 不一致，跳过回填")
        return
    hit = 0
    for f in data.get("files", []):
        url = urls.get(f.get("name", ""))
        if url:
            f["url"] = url
            hit += 1
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"清单已回填 {hit}/{len(data.get('files', []))} 个下载地址 → {path}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--keep", action="store_true", help="发布后保留本地产物")
    args = ap.parse_args()

    token = os.environ.get("GT")
    if not token:
        sys.exit("缺少环境变量 GT（Gitee 私人令牌）")

    zips = sorted(OUT.glob("*.zip"))
    if not zips:
        sys.exit(f"{OUT} 里没有环境分卷，请先运行 tools/make_env.py")

    base = f"https://gitee.com/api/v5/repos/{OWNER}/{REPO}"
    body, ctype = multipart(
        {
            "access_token": token,
            "tag_name": TAG,
            "name": TITLE,
            "body": BODY,
            "target_commitish": "master",
            "prerelease": "false",
        },
        [],
    )
    st, resp = post(f"{base}/releases", body, ctype, timeout=120)
    print("创建发行版:", st, TAG)
    if st not in (200, 201):
        if "标签" in str(resp) and "存在" in str(resp):
            rid = _find_release_id(base, TAG, token)
            if rid:
                print(f"发行版已存在（id={rid}），直接补传附件")
            else:
                sys.exit(resp)
        else:
            sys.exit(resp)
    else:
        rid = resp["id"]
        print("release id =", rid)

    failed = []
    urls = {}
    try:
        url = f"{base}/releases/{rid}/attach_files?access_token={token}&per_page=100"
        have = {a.get("name"): a for a in json.load(urllib.request.urlopen(url, timeout=30))}
    except Exception:
        have = {}
    for z in zips:
        asset = have.get(z.name)
        if asset:
            print(f"跳过 {z.name}（已存在）")
            u = _asset_url(base, rid, asset)
            if u:
                urls[z.name] = u
            continue
        payload, ctype = multipart({"access_token": token}, [("file", z)])
        st, resp = post(f"{base}/releases/{rid}/attach_files", payload, ctype)
        ok = st in (200, 201)
        print(f"上传 {z.name}: {st} {'OK' if ok else resp}")
        if ok:
            if isinstance(resp, dict):
                u = _asset_url(base, rid, resp)
                if u:
                    urls[z.name] = u
        else:
            failed.append(z.name)

    print(f"发行版地址: https://gitee.com/{OWNER}/{REPO}/releases/tag/{TAG}")

    if failed:
        print(f"\n[!] 有 {len(failed)} 个分卷上传失败，本地产物先保留，修好后重发")
        sys.exit(1)
    write_manifest(urls)
    if args.keep:
        print(f"\n--keep 已指定，本地环境分卷保留在 {OUT}")
        return
    # 环境包内容稳定，发布后本地不必再留 700MB
    import clean_build
    print("\n=== 发布完成，清理本地产物 ===")
    clean_build.main_for_env()


if __name__ == "__main__":
    main()
