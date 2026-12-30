"""UI 语义快照：不启动界面、不截图，纯静态解析出「页面里有什么」。

用途：agent 改页面 / 加功能后，用文本断言代替看图确认界面结构。
  * 页面清单来自 PageCatalog.cs（key / 标题 / 顺序 / VM 类型）
  * 控件树来自 Views/**/*.axaml（类型 / 文本 / Command / Binding / x:Name）
  * VM 的属性与命令来自 [ObservableProperty] / [RelayCommand]（源码生成器约定）
  * --check 额外做一致性断言：axaml 绑定的属性/命令在对应 VM 里是否存在

用法：
    python tools/ui_tree.py                         # 输出全量 JSON 到 stdout
    python tools/ui_tree.py --page tasks            # 只看某个页面（按 key 或标题子串）
    python tools/ui_tree.py --check                 # 一致性断言，问题写 stderr、退出码非 0
    python tools/ui_tree.py --out D:/DxBuild/ui.json  # 写文件（Windows 原生 python 读得到）

不依赖第三方库，只读源码，不改任何文件。
"""
from __future__ import annotations

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APP = ROOT / "src" / "DxWorkbench.App"
VIEWS = APP / "Views"
VMS = APP / "ViewModels"
CATALOG = APP / "Services" / "PageCatalog.cs"

XAML_NS = "{https://github.com/avaloniaui}"
X_NS = "{http://schemas.microsoft.com/winfx/2006/xaml}"

# {Binding Foo} / {Binding Foo, Mode=...} / {CompiledBinding Foo}
BIND_RE = re.compile(r"\{(?:Compiled)?Binding\s+([A-Za-z_][A-Za-z0-9_.]*)")
# new("key", "标题", Icons.X, 10, rpc => new SomeViewModel(rpc))
PAGE_RE = re.compile(
    r'new\(\s*"([^"]+)"\s*,\s*"([^"]+)"\s*,\s*Icons\.\w+\s*,\s*(\d+)\s*,'
    r'\s*rpc\s*=>\s*new\s+(\w+)'
)
OBS_RE = re.compile(r"\[ObservableProperty\]\s+private\s+[\w<>?\[\],\s]+?\s+_(\w+)")
RELAY_RE = re.compile(r"\[RelayCommand[^\]]*\]\s*(?:(?:////?[^\n]*\n)\s*)*"
                      r"(?:private|public|internal)\s+[\w<>?,\[\]\s]+?\s+(\w+)\s*\(")
# 普通公开属性：public ObservableCollection<X> Name { get; } / public string Name => ...
PROP_RE = re.compile(r"public\s+[\w<>?\[\],\.]+\s+(\w+)\s*(?:\{|=>)")
# record 位置参数：record RunningRow(string Job, string Name, string AgeText, ...)
RECORD_RE = re.compile(r"record\s+\w+\s*\(([^)]*)\)")
RECORD_ARG_RE = re.compile(r"[\w<>?\[\],\.]+\s+(\w+)\s*(?=,|\]|$)")


def _plain(tag: str) -> str:
    return tag.split("}")[-1] if "}" in tag else tag


def parse_catalog() -> list[dict]:
    if not CATALOG.exists():
        return []
    text = CATALOG.read_text(encoding="utf-8")
    pages = []
    for key, title, order, vm in PAGE_RE.findall(text):
        pages.append({"key": key, "title": title, "order": int(order),
                      "viewmodel": vm, "axaml": _axaml_for(vm)})
    return sorted(pages, key=lambda p: (p["order"], p["key"]))


def _axaml_for(vm: str) -> str | None:
    """CheckinPageViewModel -> Views/Pages/CheckinPage.axaml（约定优先，找不到再全局搜）。"""
    name = vm[:-9] if vm.endswith("ViewModel") else vm
    # 约定名优先，再试加 Page 后缀（PluginPagesViewModel -> PluginPagesPage.axaml）
    for candidate in (f"{name}.axaml", f"{name}Page.axaml"):
        guessed = VIEWS / "Pages" / candidate
        if guessed.exists():
            return str(guessed.relative_to(ROOT)).replace("\\", "/")
    # 兜底：全 Views 下按名字前缀搜
    for hit in VIEWS.rglob(f"{name}*.axaml"):
        return str(hit.relative_to(ROOT)).replace("\\", "/")
    return None


def parse_vm(vm_name: str) -> dict:
    """从 VM 源码提取属性与命令名。源码生成器约定：_x -> X, Foo() -> FooCommand。"""
    hits = list(VMS.rglob(f"{vm_name}.cs"))
    if not hits:
        return {"file": None, "properties": [], "commands": []}
    path = hits[0]
    parts = [path] + sorted(path.parent.glob(f"{vm_name}.*.cs"))
    text = "\n".join(part.read_text(encoding="utf-8") for part in parts)
    props = {raw[0].upper() + raw[1:] for raw in OBS_RE.findall(text)}
    props |= {p for p in PROP_RE.findall(text) if p[0].isupper()}
    commands = set()
    for name in RELAY_RE.findall(text):
        base = name[:-5] if name.endswith("Async") else name
        commands.add(base if base.endswith("Command") else base + "Command")
    return {"file": str(path.relative_to(ROOT)).replace("\\", "/"),
            "files": [str(part.relative_to(ROOT)).replace("\\", "/") for part in parts],
            "properties": sorted(props), "commands": sorted(commands)}


def parse_axaml(rel: str | None) -> dict:
    if not rel:
        return {"file": None, "root": None, "controls": 0,
                "texts": [], "bindings": [], "commands": [], "names": []}
    path = ROOT / rel
    try:
        tree = ET.parse(path)
    except ET.ParseError as e:
        return {"file": rel, "error": str(e), "root": None, "controls": 0,
                "texts": [], "bindings": [], "commands": [], "names": []}
    root = tree.getroot()
    texts, bindings, commands, names = [], [], [], []
    count = 0
    for el in root.iter():
        if not isinstance(el.tag, str):
            continue
        count += 1
        tag = _plain(el.tag)
        if tag in ("TextBlock", "Label", "Button", "RadioButton", "CheckBox"):
            for attr in ("Text", "Content"):
                val = el.get(attr)
                if val and not val.startswith("{"):
                    texts.append(val.strip())
        for key, value in el.attrib.items():
            plain = key.split("}")[-1]
            if plain == "Name" and X_NS in key:
                names.append(value)
                continue
            for m in BIND_RE.finditer(value):
                name = m.group(1)
                if plain == "Command":
                    commands.append(name)
                else:
                    bindings.append(name)
    root_cls = root.get(X_NS + "Class") or root.get("Class")
    return {"file": rel, "root": root_cls, "controls": count,
            "texts": list(dict.fromkeys(texts)),
            "bindings": sorted(set(bindings)),
            "commands": sorted(set(commands)),
            "names": sorted(set(names))}


def build(page_filter: str | None = None) -> dict:
    pages = parse_catalog()
    if page_filter:
        needle = page_filter.lower()
        pages = [p for p in pages
                 if needle in p["key"].lower() or needle in p["title"].lower()
                 or needle in p["viewmodel"].lower()]
    result = []
    for p in pages:
        view = parse_axaml(p["axaml"])
        vm = parse_vm(p["viewmodel"])
        result.append({**p, "view": view, "vm": vm})
    return {"version": 1, "source": "static", "pages": result}


def check(snapshot: dict) -> list[str]:
    """断言只报「全项目都找不到」的符号，避免 DataTemplate 行模型造成的误报。"""
    issues: list[str] = []
    known_props: set[str] = set()
    known_cmds: set[str] = set()
    for cs in list(VMS.rglob("*.cs")) + list((APP / "Services").rglob("*.cs")):
        text = cs.read_text(encoding="utf-8")
        known_props |= {raw[0].upper() + raw[1:] for raw in OBS_RE.findall(text)}
        known_props |= {p for p in PROP_RE.findall(text) if p[0].isupper()}
        for block in RECORD_RE.findall(text):
            known_props |= set(RECORD_ARG_RE.findall(block))
        for name in RELAY_RE.findall(text):
            base = name[:-5] if name.endswith("Async") else name
            known_cmds.add(base if base.endswith("Command") else base + "Command")
    # 行模型里声明的 public 属性（XxxRow 等）通常也在 GalleryModels.cs / VM 旁，已并入上面。

    for p in snapshot["pages"]:
        label = f'{p["key"]}({p["title"]})'
        if not p["axaml"]:
            issues.append(f"{label}: 找不到对应 axaml（VM={p['viewmodel']}）")
            continue
        if "error" in p["view"]:
            issues.append(f"{label}: axaml 解析失败：{p['view']['error']}")
            continue
        if not p["vm"]["file"]:
            issues.append(f"{label}: 找不到 VM 源码 {p['viewmodel']}.cs")
            continue
        for cmd in p["view"]["commands"]:
            # Release.AutoDetectCommand 这类嵌套路径取末段
            leaf = cmd.split(".")[-1]
            if leaf not in known_cmds and cmd not in known_cmds:
                issues.append(f"{label}: Command={cmd} 全项目 VM 中都没有对应方法")
        for binding in p["view"]["bindings"]:
            leaf = binding.split(".")[-1]
            if leaf not in known_props:
                issues.append(f"{label}: Binding={binding} 全项目 VM/模型中都没有对应属性")
    return issues


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--page", help="只输出匹配的页面（key / 标题 / VM 名子串）")
    ap.add_argument("--check", action="store_true", help="一致性断言，问题写 stderr")
    ap.add_argument("--out", help="写 JSON 到文件（不传则写 stdout）")
    args = ap.parse_args()

    snap = build(args.page)
    payload = json.dumps(snap, ensure_ascii=False, indent=2)

    if args.out:
        Path(args.out).write_text(payload, encoding="utf-8")
        print(f"写入 {args.out}（{len(snap['pages'])} 个页面）", file=sys.stderr)
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        print(payload)

    if args.check:
        issues = check(snap)
        if issues:
            print(f"UI 快照断言失败（{len(issues)} 项）：", file=sys.stderr)
            for line in issues:
                print("  - " + line, file=sys.stderr)
            return 1
        print(f"UI 快照断言通过（{len(snap['pages'])} 个页面）", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
