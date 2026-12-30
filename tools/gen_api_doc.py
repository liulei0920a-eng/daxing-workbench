"""从 DxCore 的契约清单生成 docs/api.md。

    python tools/gen_api_doc.py                 # 自动找已编译的 DxCore.exe
    python tools/gen_api_doc.py --exe <path>    # 指定内核
    python tools/gen_api_doc.py --check         # 只校验 schema 能跑通，不写文件

数据来源是内核的 `--mode schema`：它会先注册全部域，再把 RpcContracts 登记表
反射成字段级结构吐出来。所以文档不存在「写了但没注册」的漂移 —— 只要编译过，
文档就一定与代码一致。

typed=false 表示这个方法还是老的 `RpcHost.Method` 写法（参数从 JsonObject 手取），
如实标出来是为了让契约化迁移的进度可以被统计，而不是假装全都规范化了。
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import workdir  # noqa: E402

OUT = ROOT / "docs" / "api.md"


def find_exe(explicit: str | None) -> Path:
    cands = []
    if explicit:
        cands.append(Path(explicit))
    cands += [
        # 先源码产物、后发布目录：文档要反映刚改完的代码，而不是上一次打包的版本
        ROOT / "src" / "DxCore" / "bin" / "Release" / "net10.0" / "DxCore.exe",
        ROOT / "src" / "DxCore" / "bin" / "Debug" / "net10.0" / "DxCore.exe",
        workdir.DIST / "DxCore.exe",
    ]
    for c in cands:
        if c.is_file():
            return c
    sys.exit("找不到 DxCore.exe：先 dotnet build src/DxCore，或用 --exe 指定路径")


def read_schema(exe: Path) -> dict:
    r = subprocess.run([str(exe), "--mode", "schema"], capture_output=True, timeout=120)
    if r.returncode != 0:
        sys.exit(f"内核输出 schema 失败（退出码 {r.returncode}）：{r.stderr.decode('utf-8', 'replace')[:400]}")
    return json.loads(r.stdout.decode("utf-8-sig"))


def typename(t: dict | None) -> str:
    if not t:
        return "untyped"
    if t["type"] == "array":
        return f"{typename(t.get('items'))}[]"
    return t["name"] if t["type"] == "object" else t["type"]


def field_rows(t: dict | None) -> list[str]:
    if not t or t["type"] != "object" or not t.get("fields"):
        return []
    rows = []
    for f in t["fields"]:
        flag = "必填" if f["required"] else "可选"
        rows.append(f"| `{f['name']}` | {typename(f['type'])} | {flag} |")
    return rows


def render(schema: dict) -> str:
    methods = schema["methods"]
    total, typed = schema["total"], schema["typed"]
    by_module: dict[str, list[dict]] = {}
    for m in methods:
        by_module.setdefault(m["module"], []).append(m)

    lines = [
        "# RPC 接口清单",
        "",
        "> 本文件由 `python tools/gen_api_doc.py` 自动生成，请勿手改。",
        f"> 生成时间：{dt.datetime.now():%Y-%m-%d %H:%M}　协议版本：{schema['protocol']}",
        "",
        f"共 **{total}** 个方法，其中已契约化 **{typed}** 个"
        f"（{typed * 100 // max(total, 1)}%）。",
        "",
        "**两种写法**：",
        "",
        "- `契约`：入参/出参是 DTO，走 `RpcContracts.Map.Handle<TReq,TRes>`，"
        "字段在本文档里有完整定义，缺必填参数会被自动拦成 `invalid_arg`。",
        "- `untyped`：老的 `RpcHost.Method` 写法，参数从 `JsonObject` 手取，"
        "结构只能读源码。迁移一个方法就把 `untyped` 变成 `契约`。",
        "",
        "## 模块概览",
        "",
        "| 模块 | 方法数 | 已契约化 |",
        "| --- | --- | --- |",
    ]
    for mod in sorted(by_module):
        ms = by_module[mod]
        lines.append(f"| `{mod}` | {len(ms)} | {sum(1 for m in ms if m['typed'])} |")

    lines += ["", "## 方法清单", ""]
    for mod in sorted(by_module):
        lines += [f"### {mod}", "", "| 方法 | 契约 | 请求 | 响应 |", "| --- | --- | --- | --- |"]
        for m in sorted(by_module[mod], key=lambda x: x["name"]):
            kind = "契约" if m["typed"] else "untyped"
            lines.append(f"| `{m['name']}` | {kind} | {typename(m.get('request'))} | {typename(m.get('response'))} |")
        lines.append("")

    typed_list = [m for m in methods if m["typed"]]
    if typed_list:
        lines += ["## 契约化方法详情", ""]
        for m in sorted(typed_list, key=lambda x: x["name"]):
            req, res = m.get("request"), m.get("response")
            lines += [f"### `{m['name']}`", ""]
            if req and req.get("fields"):
                lines += [f"请求 `{req['name']}`：", "", "| 字段 | 类型 | 必填 |", "| --- | --- | --- |"]
                lines += field_rows(req)
                lines.append("")
            else:
                lines += ["请求：无参数", ""]
            if res and res.get("fields"):
                lines += [f"响应 `{res['name']}`：", "", "| 字段 | 类型 | 必填 |", "| --- | --- | --- |"]
                lines += field_rows(res)
                lines.append("")
            else:
                lines += [f"响应：`{typename(res)}`", ""]

    lines += [
        "---",
        "",
        "## 新增一个契约方法",
        "",
        "```csharp",
        "// 1) 定义 DTO（放 Contracts/，前后端共享）",
        "public sealed record EchoQuery(string Text, int Times = 1);",
        "public sealed record EchoResult(string Echo, int Length);",
        "",
        "// 2) 在任意域的 Register() 里登记",
        "RpcContracts.Map.Handle<EchoQuery, EchoResult>(\"demo.echo\",",
        "    q => new EchoResult(string.Concat(Enumerable.Repeat(q.Text, q.Times)), q.Text.Length));",
        "```",
        "",
        "3) `dotnet build src/DxCore` → `python tools/gen_api_doc.py`，文档自动出现这个方法。",
        "",
        "业务错误用 `throw new RpcException(\"not_found\", \"...\")`，前端拿到的 `error.code` 就是它。",
    ]
    return "\n".join(lines) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--exe", help="DxCore.exe 路径")
    ap.add_argument("--schema", help="已有 schema JSON，避免探测其他构建")
    ap.add_argument("--check", action="store_true", help="只校验，不写文件")
    ap.add_argument("--out", default=str(OUT), help="输出路径")
    args = ap.parse_args()

    if args.schema:
        schema = json.loads(Path(args.schema).read_text(encoding="utf-8-sig"))
    else:
        exe = find_exe(args.exe)
        print(f"内核：{exe}")
        schema = read_schema(exe)
    print(f"方法 {schema['total']} 个，已契约化 {schema['typed']} 个")
    if args.check:
        return 0

    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(render(schema), encoding="utf-8")
    print(f"已写入 {out}（{out.stat().st_size} 字节）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
