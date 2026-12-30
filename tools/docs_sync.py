#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""本地开发手册与 WorkBuddy 资料库在线文档的手工同步辅助工具。

原则：本地仓库是唯一源，线上导出只作为比对对象；本脚本从不覆盖任何文件。
用法：
    python tools/docs_sync.py scan
    python tools/docs_sync.py merge [-o D:/DxBuild/docs_merged.md]
    python tools/docs_sync.py diff <线上导出目录>
"""

from __future__ import annotations

import argparse
import difflib
import hashlib
import os
import re
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Iterable, Sequence

# 纳入同步的本地文档；顺序即合并版目录顺序。
# online_name 是资料库里对应单篇文档的导出文件名；None 表示与本地文件名相同。
@dataclass(frozen=True)
class DocSpec:
    rel: str
    online_name: str | None = None

    @property
    def basename(self) -> str:
        return self.rel.rsplit("/", 1)[-1]

    @property
    def key(self) -> str:
        return (self.online_name or self.basename).casefold()


LOCAL_DOCS: tuple[DocSpec, ...] = (
    DocSpec("skills/daxing-win-dev/SKILL.md", "Windows-开发发版手册.md"),
    DocSpec("skills/daxing-win-dev/references/architecture.md", "Windows-底层架构.md"),
    DocSpec("skills/daxing-win-dev/references/extension.md", "Windows-二次开发指南.md"),
    DocSpec("skills/daxing-win-dev/references/build-release.md", "Windows-构建安装发版命令.md"),
    DocSpec("skills/daxing-win-dev/references/pitfalls.md", "Windows-踩坑档案.md"),
    DocSpec("skills/daxing-win-dev/references/docs-sync.md"),
    DocSpec("docs/api.md"),
    DocSpec("docs/modules.md"),
    DocSpec("docs/config.md"),
    DocSpec("docs/plugins.md"),
    DocSpec("docs/rpc-proxy.md"),
    DocSpec("docs/ai-prompts.md"),
    DocSpec("docs/架构分析与二开方案.md"),
)

DEFAULT_MERGE_OUTPUT = "D:/DxBuild/docs_merged.md"


class SyncError(Exception):
    """可直接展示给用户的错误。"""


@dataclass
class DocRecord:
    spec: DocSpec
    path: Path
    data: bytes
    text: str
    sha: str
    chars: int
    lines: int

    @property
    def online_name(self) -> str:
        return self.spec.online_name or self.spec.basename


def find_repo(override: str | None = None) -> Path:
    """默认从脚本位置推断仓库根：tools/docs_sync.py -> 仓库根。"""
    if override:
        root = Path(override).expanduser()
    else:
        root = Path(__file__).resolve().parent.parent
    root = root.resolve()
    if not (root / "tools").is_dir():
        raise SyncError(f"仓库根推断失败：{root}（下面没有 tools/），请用 --repo 指定")
    return root


def decode_markdown(data: bytes) -> str:
    for encoding in ("utf-8-sig", "gb18030"):
        try:
            return data.decode(encoding)
        except UnicodeDecodeError:
            continue
    return data.decode("utf-8", errors="replace")


def sha256_hex(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def count_chars(text: str) -> int:
    """字数按非空白字符计，兼容中文与代码混排。"""
    return sum(1 for ch in text if not ch.isspace())


def collect_local(repo: Path) -> list[DocRecord]:
    records: list[DocRecord] = []
    missing: list[str] = []
    for spec in LOCAL_DOCS:
        path = repo.joinpath(*spec.rel.split("/"))
        if not path.is_file():
            missing.append(spec.rel)
            continue
        data = path.read_bytes()
        text = decode_markdown(data)
        records.append(
            DocRecord(
                spec=spec,
                path=path,
                data=data,
                text=text,
                sha=sha256_hex(data),
                chars=count_chars(text),
                lines=len(text.splitlines()),
            )
        )
    if missing:
        raise SyncError("以下本地文档缺失，请先补齐：\n  - " + "\n  - ".join(missing))
    return records


def normalize_markdown(text: str, title: str | None = None) -> str:
    """只做无损于语义的规范化：BOM、换行、行尾空白、在线导出包装标题、连续空行。"""
    text = text.replace("\ufeff", "").replace("\r\n", "\n").replace("\r", "\n")
    lines = [line.rstrip() for line in text.split("\n")]
    while lines and not lines[0].strip():
        lines.pop(0)
    if title:
        # library_export 会在正文前加一行「#  <文档标题>」，对齐去掉。
        if lines and lines[0].lstrip().startswith("#"):
            heading = lines[0].lstrip("# ").strip().casefold()
            if heading == title.casefold():
                lines.pop(0)
                while lines and not lines[0].strip():
                    lines.pop(0)
    while lines and not lines[-1].strip():
        lines.pop()
    return re.sub(r"\n{3,}", "\n\n", "\n".join(lines))


def cmd_scan(repo: Path) -> int:
    records = collect_local(repo)
    print(f"本地仓库：{repo}")
    print(f"纳入同步的文档：{len(records)} 份（源：skills/daxing-win-dev/ + 指定 docs/）")
    print("-" * 78)
    for idx, rec in enumerate(records, 1):
        print(f"[{idx:02d}] {rec.spec.rel}")
        print(f"      在线对齐：{rec.online_name} ｜ 字数：{rec.chars} ｜ 行数：{rec.lines}")
        print(f"      SHA256：{rec.sha}")
    print("-" * 78)
    print(f"合计：{len(records)} 份，{sum(r.chars for r in records)} 字（非空白字符）")
    print("提示：scan 只读取文件，不修改任何内容。")
    return 0


def heading_info(line: str) -> tuple[int, str] | None:
    match = re.match(r"^(#{1,6})\s+(.*)$", line)
    if not match:
        return None
    return len(match.group(1)), match.group(2).strip()


def strip_frontmatter(text: str) -> list[str]:
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    if lines and lines[0].strip() == "---":
        for i in range(1, len(lines)):
            if lines[i].strip() == "---":
                return lines[i + 1 :]
    return lines


def merge_body(text: str) -> tuple[str, str]:
    """返回 (文档标题, 标题降级后的正文)；跳过首行 H1 与 SKILL frontmatter。"""
    lines = strip_frontmatter(text)
    title: str | None = None
    start = 0
    in_fence = False
    for idx, line in enumerate(lines):
        if line.lstrip().startswith("```"):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        info = heading_info(line)
        if info and info[0] == 1:
            title = info[1]
            start = idx + 1
            break

    out: list[str] = []
    in_fence = False
    for line in lines[start:]:
        if line.lstrip().startswith("```"):
            in_fence = not in_fence
            out.append(line)
            continue
        if not in_fence:
            info = heading_info(line)
            if info:
                level = min(6, info[0] + 1)
                line = "#" * level + " " + info[1]
        out.append(line)
    return title or "未命名文档", "\n".join(out).strip()


def default_merge_path() -> Path:
    if os.name == "nt":
        return Path(DEFAULT_MERGE_OUTPUT)
    # 非 Windows 上 D:/ 不是绝对路径，退到当前目录，避免写出奇怪的相对路径。
    return Path.cwd() / "docs_merged.md"


def cmd_merge(repo: Path, output: str | None) -> int:
    records = collect_local(repo)
    target = Path(output).expanduser() if output else default_merge_path()
    if not target.is_absolute():
        target = Path.cwd() / target
    target.parent.mkdir(parents=True, exist_ok=True)

    parts: list[str] = [
        "# 大星网络工作台 · 开发文档合并版（Windows）",
        "",
        "> 由 `python tools/docs_sync.py merge` 生成。唯一源是仓库本地文档，"
        "请勿直接编辑本合并版；线上改动请先人工回写仓库再重新生成。",
        "",
        "## 目录",
        "",
    ]
    bodies: list[str] = []
    titles: list[str] = []
    for idx, rec in enumerate(records, 1):
        title, body = merge_body(rec.text)
        titles.append(title)
        parts.append(f"{idx}. [{title}](#doc-{idx}) — `{rec.spec.rel}`")
        bodies.append(
            "\n".join(
                [
                    f'<a id="doc-{idx}"></a>',
                    "",
                    f"## {idx}. {title}",
                    "",
                    f"> 源文件：`{rec.spec.rel}` ｜ 在线对齐：`{rec.online_name}` ｜ SHA256：`{rec.sha}`",
                    "",
                    body,
                    "",
                ]
            )
        )
    parts.append("")
    parts.extend(bodies)
    content = "\n".join(parts).rstrip() + "\n"
    with open(target, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(content)

    print(f"已合并 {len(records)} 份文档：{target}")
    print(f"输出字数：{count_chars(content)} ｜ 输出 SHA256：{sha256_hex(content.encode('utf-8'))}")
    for idx, (title, rec) in enumerate(zip(titles, records), 1):
        print(f"  {idx:02d}. {title} ← {rec.spec.rel}")
    print("注意：merge 只写输出文件，不修改源文件，也不上传资料库。")
    return 0


def collect_online(directory: Path) -> dict[str, Path]:
    if not directory.is_dir():
        raise SyncError(f"线上导出目录不存在：{directory}")
    found: dict[str, Path] = {}
    duplicates: list[str] = []
    for path in sorted(directory.rglob("*.md")):
        key = path.name.casefold()
        if key in found:
            duplicates.append(path.name)
            continue
        found[key] = path
    if duplicates:
        print("警告：导出目录存在同名 md，只取排序靠前的一份：" + "、".join(duplicates))
    return found


def first_difference(local: str, online: str) -> str:
    left = local.splitlines()
    right = online.splitlines()
    for idx, (a, b) in enumerate(zip(left, right), 1):
        if a != b:
            def clip(value: str) -> str:
                value = value.strip()
                return value if len(value) <= 60 else value[:57] + "..."

            return f"首个差异第 {idx} 行：本地「{clip(a)}」 / 线上「{clip(b)}」"
    return f"行数不同：本地 {len(left)} 行 / 线上 {len(right)} 行"


@dataclass
class DiffRow:
    name: str
    local: DocRecord | None
    online: Path | None
    exact: bool = False
    normalized_equal: bool = False
    similarity: float = 0.0
    detail: str = ""


def cmd_diff(repo: Path, directory: str) -> int:
    records = collect_local(repo)
    exported = collect_online(Path(directory).expanduser().resolve())
    local_by_key = {rec.spec.key: rec for rec in records}

    rows: list[DiffRow] = []
    for rec in records:
        online = exported.get(rec.spec.key)
        rows.append(DiffRow(name=rec.online_name, local=rec, online=online))
    used_online = {rec.spec.key for rec in records if rec.spec.key in exported}
    for key, path in exported.items():
        if key not in used_online:
            rows.append(DiffRow(name=path.name, local=None, online=path))

    buckets: dict[str, list[DiffRow]] = {
        "一致": [],
        "仅本地有": [],
        "仅线上有": [],
        "内容不同": [],
    }
    for row in rows:
        if row.local is None:
            buckets["仅线上有"].append(row)
            continue
        if row.online is None:
            buckets["仅本地有"].append(row)
            continue
        online_text = decode_markdown(row.online.read_bytes())
        row.exact = row.local.data == row.online.read_bytes()
        local_norm = normalize_markdown(row.local.text)
        online_norm = normalize_markdown(online_text, title=Path(row.name).stem)
        row.normalized_equal = local_norm == online_norm
        if row.exact or row.normalized_equal:
            buckets["一致"].append(row)
        else:
            row.similarity = difflib.SequenceMatcher(None, local_norm, online_norm).ratio()
            row.detail = first_difference(local_norm, online_norm)
            buckets["内容不同"].append(row)

    print("=" * 78)
    print("文档同步比对报告（只读，不会覆盖任何文件）")
    print(f"本地仓库：{repo}")
    print(f"线上导出目录：{Path(directory).expanduser().resolve()}")
    print(f"本地纳入 {len(records)} 份 ｜ 线上 md {len(exported)} 份 ｜ 按文件名/别名对齐")
    print("=" * 78)
    for label in ("一致", "仅本地有", "仅线上有", "内容不同"):
        items = buckets[label]
        print(f"\n【{label}】{len(items)} 份")
        if not items:
            print("  （无）")
        for row in items:
            if label == "一致":
                tag = "原始哈希相同" if row.exact else "原始哈希不同，规范化后一致"
                print(f"  {row.name} ← {row.local.spec.rel}（{tag}）")
            elif label == "仅本地有":
                print(f"  {row.name} ← {row.local.spec.rel}（线上导出目录未找到）")
            elif label == "仅线上有":
                print(f"  {row.name} ← {row.online}")
            else:
                print(f"  {row.name} ← {row.local.spec.rel} ↔ {row.online}")
                print(f"    相似度（仅供参考）：{row.similarity:.1%}；{row.detail}")
    print("\n" + "-" * 78)
    print("处置原则：以本地仓库为源；「内容不同」必须人工逐段裁决，脚本不会自动覆盖。")
    print("导出文件的包装标题、BOM/换行差异已在规范化时忽略；其余差异请按 docs-sync.md 处理。")
    return 0


def print_help_suffix() -> None:
    print("\n示例：")
    print("  python tools/docs_sync.py scan")
    print("  python tools/docs_sync.py merge -o D:/DxBuild/docs_merged.md")
    print("  python tools/docs_sync.py diff D:/DxBuild/docs_online/20261209")
    print("  python tools/docs_sync.py scan --repo D:/DxBuild/win_src")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="本地 skills/docs 与资料库在线文档的扫描、合并、比对工具（只读比对，绝不自动覆盖）"
    )
    sub = parser.add_subparsers(dest="command", required=True)

    def add_repo(p: argparse.ArgumentParser) -> None:
        p.add_argument("--repo", help="仓库根目录，默认取脚本所在目录的上一级")

    p_scan = sub.add_parser("scan", help="列出纳入同步的本地文档、字数与 SHA256")
    add_repo(p_scan)

    p_merge = sub.add_parser("merge", help="合并成带目录的 Markdown")
    add_repo(p_merge)
    p_merge.add_argument("-o", "--output", help=f"输出路径，默认 {DEFAULT_MERGE_OUTPUT}")

    p_diff = sub.add_parser("diff", help="与线上导出目录逐篇比对，输出四类报告")
    add_repo(p_diff)
    p_diff.add_argument("dir", help="线上导出的 md 文件目录")
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)
    try:
        repo = find_repo(getattr(args, "repo", None))
        if args.command == "scan":
            return cmd_scan(repo)
        if args.command == "merge":
            return cmd_merge(repo, args.output)
        if args.command == "diff":
            return cmd_diff(repo, args.dir)
    except SyncError as exc:
        print(f"错误：{exc}", file=sys.stderr)
        return 1
    except OSError as exc:
        print(f"文件操作失败：{exc}", file=sys.stderr)
        return 1
    return 1


if __name__ == "__main__":
    if len(sys.argv) == 1:
        build_parser().print_help()
        print_help_suffix()
        sys.exit(0)
    sys.exit(main())
