# -*- coding: utf-8 -*-
"""清理旧发行版附件（仓库附件配额 1GB），再补齐当前版本的缺失分卷。

用法：GT=<token> .venv\\Scripts\\python.exe tools/prune_old_releases.py 1.6.5
"""
import json
import os
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import publish_release as pr  # noqa: E402
import workdir  # noqa: E402

TOK = os.environ["GT"]
KEEP = sys.argv[1] if len(sys.argv) > 1 else ""
BASE = f"https://gitee.com/api/v5/repos/{pr.OWNER}/{pr.REPO}"
if KEEP != pr.VERSION:
    sys.exit("请明确传入当前版本号，保留最新发行版。")


def api(url, method="GET"):
    req = urllib.request.Request(url, method=method)
    req.add_header("User-Agent", "dx-prune")
    with urllib.request.urlopen(req, timeout=120) as r:
        raw = r.read().decode("utf-8", "ignore")
    return json.loads(raw) if raw.strip().startswith(("[", "{")) else raw


rels = api(f"{BASE}/releases?access_token={TOK}&per_page=50")
print("现有发行版:", [(r["tag_name"], r["id"]) for r in rels])

if not any(r["tag_name"] == f"v{KEEP}" for r in rels):
    sys.exit("当前版本尚未发布，停止清理。")

for rel in rels:
    tag = rel["tag_name"]
    if KEEP and tag == f"v{KEEP}":
        continue
    files = api(f"{BASE}/releases/{rel['id']}/attach_files?access_token={TOK}&per_page=50")
    for a in files if isinstance(files, list) else []:
        try:
            api(f"{BASE}/releases/{rel['id']}/attach_files/{a['id']}?access_token={TOK}", "DELETE")
            print(f"  删除 {tag} {a['name']} {round((a.get('size') or 0) / 1048576, 1)}MB")
        except Exception as e:
            print(f"  删除失败 {tag} {a['name']}: {e}")

if KEEP:
    rid = next(r["id"] for r in rels if r["tag_name"] == f"v{KEEP}")
    have = {a["name"] for a in api(f"{BASE}/releases/{rid}/attach_files?access_token={TOK}&per_page=50")}
    for z in sorted(workdir.REL_OUT.glob(f"DailyCheckin-{KEEP}-part*.zip")):
        if z.name in have:
            continue
        body, ctype = pr.multipart({"access_token": TOK}, [("file", z)])
        st, resp = pr.post(f"{BASE}/releases/{rid}/attach_files", body, ctype)
        print(f"  补传 {z.name}: {st} {'OK' if st in (200, 201) else resp}")
    files = api(f"{BASE}/releases/{rid}/attach_files?access_token={TOK}&per_page=50")
    print(f"v{KEEP} 附件:", [(a["name"], round((a.get("size") or 0) / 1048576, 1)) for a in files])
