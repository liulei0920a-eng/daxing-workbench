"""把 macOS 产物发到 GitHub Releases。

用法（令牌从环境变量读，不落盘）：
    GH_TOKEN=<token> python tools/publish_github.py --arch arm64
    GH_TOKEN=<token> python tools/publish_github.py --arch arm64 --keep
    python tools/publish_github.py --dry-run          # 只印要传什么，不联网

Windows 侧仍走 Gitee（tools/publish_release.py），两边互不影响。
"""
import argparse
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import version  # noqa: E402

OWNER = "liulei0920a-eng"
REPO = "daxing-workbench"
VERSION = version.APP_VERSION
TAG = f"v{VERSION}"
TITLE = f"v{VERSION} · {version.APP_NAME}（macOS）"
ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "dist-mac"


def _changelog(ver: str) -> str:
    p = ROOT / "docs" / "CHANGELOG.md"
    if not p.exists():
        return ""
    text = p.read_text(encoding="utf-8")
    m = re.search(rf"^##\s*v?{re.escape(ver)}\b[^\n]*\n(.*?)(?=^##\s|\Z)", text, re.S | re.M)
    return m.group(1).strip() if m else ""


def body() -> str:
    changes = _changelog(VERSION) or "改动见仓库 `docs/CHANGELOG.md`。"
    return f"""## 安装（macOS 12+ · Apple Silicon / Intel）

下载 **DailyCheckin-{VERSION}-{{arch}}.dmg**，打开后把「大星网络工作台」拖进「应用程序」。

未做 Apple 公证（没有开发者证书），首次打开会被 Gatekeeper 拦，三种放行方式任选：

1. Finder 里右键点 App → 打开 → 再点一次「打开」
2. 终端：`xattr -dr com.apple.quarantine "/Applications/大星网络工作台.app"`
3. 系统设置 → 隐私与安全性 → 底部「仍要打开」

打卡走 Playwright：装了 Microsoft Edge 就用 Edge，没装会退回自带 Chromium（首次需下载）。

## 本版改动（v{VERSION}）

{changes}

## 数据位置

`~/Library/Application Support/DailyCheckin/`（配置、日志、登录态、加密密钥）。
定时任务在 `~/Library/LaunchAgents/com.daxing.dailycheckin.plist`。
"""


def api(method: str, url: str, token: str, data=None, ctype="application/json", timeout=180):
    req = urllib.request.Request(url, data=data, method=method)
    req.add_header("Authorization", f"Bearer {token}")
    req.add_header("Accept", "application/vnd.github+json")
    req.add_header("X-GitHub-Api-Version", "2022-11-28")
    req.add_header("User-Agent", "daily-checkin-release")
    if data is not None:
        req.add_header("Content-Type", ctype)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            raw = r.read()
            return r.status, (json.loads(raw.decode("utf-8")) if raw else {})
    except urllib.error.HTTPError as e:
        raw = e.read().decode("utf-8", "ignore")
        return e.code, raw[:500]


def make_code_zip(dest: Path) -> Path:
    """源码包用 git archive 出，跟 Gitee 那边保持一致。"""
    if dest.exists():
        print(f"源码包已存在，跳过：{dest.name}")
        return dest
    print(f"生成源码包：{dest.name}")
    subprocess.run(
        ["git", "archive", "--format=zip", f"--prefix=DailyCheckin-{VERSION}/",
         "-o", str(dest), "HEAD"],
        cwd=str(ROOT), check=True)
    return dest


def upload_asset(release_id: int, path: Path, token: str):
    size = path.stat().st_size
    print(f"上传 {path.name}（{size / 1024 / 1024:.1f} MB）…")
    url = (f"https://uploads.github.com/repos/{OWNER}/{REPO}/releases/{release_id}"
           f"/assets?name={urllib.parse.quote(path.name)}")
    # urllib 上传 100M+ 附件实测不稳（长连接中断就整体失败，Broken pipe）。
    # 改用系统 curl 流式上传：断线自动重试（--retry 3），后台跑不占 Python 内存。
    cmd = [
        "curl", "-sS", "--connect-timeout", "30", "--max-time", "3600",
        "--retry", "3", "--retry-delay", "5",
        "-X", "POST",
        "-H", f"Authorization: Bearer {token}",
        "-H", "Content-Type: application/octet-stream",
        "--data-binary", f"@{path}",
        url,
    ]
    try:
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=3700)
    except subprocess.TimeoutExpired:
        raise SystemExit(f"上传 {path.name} 超时（3600s 未完成）")
    if r.returncode != 0:
        raise SystemExit(f"上传 {path.name} 失败（curl {r.returncode}）：{r.stderr.strip()[:300]}")
    try:
        data = json.loads(r.stdout)
    except Exception:
        raise SystemExit(f"上传 {path.name} 返回不是有效 JSON：{r.stdout[:300]}")
    if data.get("state") != "uploaded":
        raise SystemExit(f"上传 {path.name} 未完成：{r.stdout[:300]}")
    print(f"  完成：{data.get('browser_download_url') or data.get('name')}")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--arch", default="", help="arm64 / x64，默认按本机")
    ap.add_argument("--repo", default=f"{OWNER}/{REPO}")
    ap.add_argument("--keep", action="store_true", help="发布后保留本地产物")
    ap.add_argument("--dry-run", action="store_true", help="只列清单，不上传")
    args = ap.parse_args()

    import release_manifest
    release_manifest.verify(OUT / "release-manifest.json", require_clean=True)

    arch = args.arch or ("arm64" if sys.platform == "darwin" and os.uname().machine == "arm64" else "x64")
    dmg = OUT / f"DailyCheckin-{VERSION}-{arch}.dmg"
    if not dmg.exists():
        raise SystemExit(f"没有 dmg：{dmg}\n先用 build_mac.sh 打包")

    code_zip = OUT / f"DailyCheckin-{VERSION}-code.zip"
    assets = [dmg]
    if not args.dry_run:
        assets.insert(0, make_code_zip(code_zip))
    else:
        assets.insert(0, code_zip)
    import release_sign
    manifest_asset = release_sign.manifest_path(OUT, VERSION, "macos", arch)
    if manifest_asset.is_file():
        release_sign.verify_asset_manifest(manifest_asset, OUT)
        assets.append(manifest_asset)
    else:
        raise SystemExit(f"缺少签名校验清单：{manifest_asset}\n请运行 build_mac.sh 重新打包并配置 DXB_SIGNING_KEY")

    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or ""
    if args.dry_run:
        print(f"目标仓库：{args.repo}")
        print(f"标签：{TAG}   标题：{TITLE}")
        for a in assets:
            print(f"  - {a.name}  {'(缺失)' if not a.exists() else f'{a.stat().st_size / 1024 / 1024:.1f} MB'}")
        return 0

    if not token:
        raise SystemExit("缺少环境变量 GH_TOKEN（GitHub 个人访问令牌，勾 repo 权限）")

    base = f"https://api.github.com/repos/{args.repo}"
    status, existing = api("GET", f"{base}/releases/tags/{TAG}", token)
    if status == 200 and isinstance(existing, dict):
        release_id = existing["id"]
        print(f"发行版已存在，复用：{TAG}（id {release_id}）")
    else:
        payload = json.dumps({
            "tag_name": TAG,
            "target_commitish": "main",
            "name": TITLE,
            "body": body().replace("{arch}", arch),
            "draft": False,
            "prerelease": False,
        }).encode("utf-8")
        status, data = api("POST", f"{base}/releases", token, data=payload)
        if status not in (200, 201):
            raise SystemExit(f"创建发行版失败（HTTP {status}）：{data}")
        release_id = data["id"]
        print(f"已创建发行版：{TAG}（id {release_id}）")

    # 同名附件先删掉，否则 GitHub 会留两份
    status, olds = api("GET", f"{base}/releases/{release_id}/assets?per_page=100", token)
    if status == 200 and isinstance(olds, list):
        for a in olds:
            if a.get("name") in {x.name for x in assets}:
                print(f"替换旧附件：{a['name']}")
                api("DELETE", f"{base}/releases/assets/{a['id']}", token)

    for a in assets:
        upload_asset(release_id, a, token)

    print(f"完成：https://github.com/{args.repo}/releases/tag/{TAG}")
    if not args.keep:
        for a in assets:
            if a.name.endswith("-code.zip") and a.exists():
                a.unlink()
                print(f"已清理：{a.name}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
