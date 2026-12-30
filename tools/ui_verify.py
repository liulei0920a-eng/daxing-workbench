"""无头界面验证：启动前端 --probe → 读 JSON → 断言，全程不截图、不点坐标。

验证「每个页面真的能加载、数据条数正常」，给 agent / CI 用。

用法：
    python tools/ui_verify.py                          # 全页探针，打印摘要
    python tools/ui_verify.py --page tasks             # 只看某页
    python tools/ui_verify.py --expect 'tasks.HistoryCount>0,ai.ChatModels>0'
    python tools/ui_verify.py --out D:/DxBuild/probe.json

--expect 语法：page.key<op>value，op 支持 > >= < <= == != 和 ~（子串包含）。
多个断言用逗号分隔。值：数字 / true / false / 其它按字符串。
断言的 key 既可以是探针导出的属性，也可以是 Loaded / Status。
退出码：0 全过，1 有页面失败或断言失败，2 参数/环境问题。

原理：前端 DxWorkbench.exe --probe 会起后端、逐页 EnsureLoadedAsync、
导出每页的 Loaded/Status/数据条数到 JSON 后退出，不建窗口/托盘。
"""
from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EXE = ROOT / "src" / "DxWorkbench.App" / "bin" / "Debug" / "net10.0" / "DxWorkbench.exe"


def parse_expect(spec: str) -> list[tuple[str, str, object]]:
    out = []
    for raw in spec.split(","):
        raw = raw.strip()
        if not raw:
            continue
        for op in (">=", "<=", "==", "!=", ">", "<", "~"):
            if op in raw:
                left, right = raw.split(op, 1)
                page, _, key = left.strip().partition(".")
                if not page or not key:
                    sys.exit(f"断言格式错误：{raw}（应为 page.key<op>value）")
                val: object
                right = right.strip()
                if right.lower() == "true":
                    val = True
                elif right.lower() == "false":
                    val = False
                else:
                    try:
                        val = int(right)
                    except ValueError:
                        try:
                            val = float(right)
                        except ValueError:
                            val = right.strip('"\'')
                out.append((f"{page}.{key}", op, val))
                break
        else:
            sys.exit(f"断言缺少比较符：{raw}")
    return out


def compare(actual: object, op: str, expected: object) -> tuple[bool, str]:
    try:
        if op == "==":
            ok = actual == expected
        elif op == "!=":
            ok = actual != expected
        elif op == "~":
            ok = str(expected) in str(actual)
        elif op == ">":
            ok = actual > expected  # type: ignore[operator]
        elif op == ">=":
            ok = actual >= expected  # type: ignore[operator]
        elif op == "<":
            ok = actual < expected  # type: ignore[operator]
        elif op == "<=":
            ok = actual <= expected  # type: ignore[operator]
        else:
            ok = False
    except TypeError:
        ok = False
    return ok, f"{actual!r} {op} {expected!r}"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--exe", type=Path, default=EXE, help="DxWorkbench.exe 路径")
    ap.add_argument("--page", help="只看某页（key 或标题子串）")
    ap.add_argument("--out", help="JSON 输出路径")
    ap.add_argument("--expect", default="", help="断言表达式，逗号分隔")
    ap.add_argument("--timeout", default="120000", help="后端启动超时毫秒")
    args = ap.parse_args()

    exe = args.exe.resolve()
    if not exe.exists():
        print(f"找不到前端 exe：{exe}", file=sys.stderr)
        return 2

    keep = args.out
    tmp = None
    if not keep:
        fd, tmp = tempfile.mkstemp(prefix="dx_probe_", suffix=".json")
        os.close(fd)
        keep = tmp
    out = Path(keep).resolve()

    out.unlink(missing_ok=True)  # Never accept a snapshot left by a previous failed run.
    cmd = [str(exe), "--probe", "--out", str(out), "--timeout", args.timeout]
    if args.page:
        cmd += ["--page", args.page]
    # 不用 capture_output：沙箱里管道会挂住；让输出直接透传到终端
    timeout_s = max(30, int(args.timeout) / 1000 + 60)
    proc = subprocess.run(cmd, cwd=str(ROOT), timeout=timeout_s)
    if not out.exists():
        print("探针没有写出结果文件", file=sys.stderr)
        return 2

    data = json.loads(out.read_text(encoding="utf-8"))
    pages = {p["key"]: p for p in data.get("pages", [])}
    props: dict[str, dict] = {}
    for key, p in pages.items():
        props[key] = dict(p.get("properties", {}))
        props[key]["Loaded"] = p.get("loaded")
        props[key]["Status"] = p.get("status", "")

    s = data.get("summary", {})
    print(f"探针：{s.get('count', 0)} 页，加载成功 {s.get('loaded', 0)}，失败 {s.get('failed', 0)}")
    for key, p in pages.items():
        flag = "OK" if p.get("loaded") else "FAIL"
        print(f"  [{flag}] {key:<14} {p.get('title', ''):<12} {p.get('error') or p.get('status', '')}")

    failed = proc.returncode != 0 or not pages or bool(s.get("failed", 0)) or data.get("error") is not None
    expectations = parse_expect(args.expect) if args.expect else []
    if expectations:
        print("断言：")
        for target, op, expected in expectations:
            page, _, key = target.partition(".")
            actual = props.get(page, {}).get(key, "<缺失>")
            ok, desc = compare(actual, op, expected)
            if page not in props or key not in props[page]: ok = False
            print(f"  [{'PASS' if ok else 'FAIL'}] {target}: {desc}")
            if not ok:
                failed = True

    if tmp and Path(tmp).exists():
        Path(tmp).unlink(missing_ok=True)

    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
