#!/usr/bin/env python3
"""校验大星工作台个人插件 JSON，并试算 API 2 / API 3 表单默认或指定输入。"""
import argparse
import datetime
import json
import re
import sys
import unicodedata
from decimal import Decimal, InvalidOperation, ROUND_HALF_UP, localcontext
from pathlib import Path

for _stream in (sys.stdout, sys.stderr):
    if hasattr(_stream, "reconfigure") and not _stream.isatty():
        _stream.reconfigure(encoding="utf-8")

ACTIONS = {
    "images.inspect": "images.metadata.selected",
    "text.check": "text.input",
    "text.count": "text.input",
    "price.quote": "numbers.input",
}
OPS2 = ("add", "sub", "mul", "div", "min", "max", "lt", "eq", "if")
OPS3 = OPS2 + ("ne", "gt", "gte", "lte", "text", "dateadd", "datediff", "lookup")
TYPES2 = ("text", "money", "number", "percent", "select")
TYPES3 = TYPES2 + ("date",)
TOP_KEYS = set("id name version author category description api action permission limit".split())
NUMBER_RE = re.compile(r"-?[0-9]+(?:\.[0-9]{1,8})?\Z")
KEY_RE = re.compile(r"[a-z][a-z0-9_]{0,30}\Z")
ID_RE = re.compile(r"[a-z][a-z0-9-]{1,30}\.[a-z][a-z0-9-]{1,30}\Z")
VERSION_RE = re.compile(r"(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}\Z")
DATE_RE = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}\Z")
PLACEHOLDER_RE = re.compile(r"\{([a-z][a-z0-9_]{0,30})\}")
TEMPLATE_RE = re.compile(r"(?:[^{}]|\{[a-z][a-z0-9_]{0,30}\})*\Z")
MAX_DECIMAL = Decimal("79228162514264337593543950335")
MAX_ROWS = 100
MAX_ROWS_TEXT = 4000
MAX_LINE = 500

# UI 设计规范：只做提示（--strict-ui 时失败），不改宿主的硬结构限制。
UI_NAME_MAX = 16
UI_DESC_MAX = 100
UI_FIELD_MAX = 12
UI_FIELD_LABEL_MAX = 12
UI_OUTPUT_LABEL_MAX = 16
UI_OUTPUT_MAX = 6
UI_OPTION_MAX = 8
UI_OPTION_LABEL_MAX = 12
UI_ROWS_COLUMNS_MAX = 6
UI_PLACEHOLDER_MAX = 24
UI_PAGE_MAX = 4
UI_TABLE_COLUMNS_MAX = 6
UI_TABLE_HEADER_MAX = 8
UI_STEP_MAX = 8


def fail(message):
    raise ValueError(message)


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            fail("重复 JSON 字段：" + key)
        result[key] = value
    return result


def reject_constant(value):
    fail("JSON 不允许非标准数值：" + value)


def utf16_len(value):
    return len(value.encode("utf-16-le")) // 2


def text_ok(value, limit):
    return (isinstance(value, str) and bool(value.strip())
            and utf16_len(value) <= limit
            and not any(unicodedata.category(c) in ("Cc", "Cf") for c in value))


def number_ok(value):
    if not isinstance(value, str) or len(value) > 28 or not NUMBER_RE.fullmatch(value):
        return False
    try:
        number = Decimal(value)
    except InvalidOperation:
        return False
    return abs(number) <= MAX_DECIMAL


def date_ok(value):
    if not isinstance(value, str) or not DATE_RE.fullmatch(value):
        return False
    try:
        datetime.date.fromisoformat(value)
        return True
    except ValueError:
        return False


def parse_json(text, label="JSON"):
    try:
        return json.loads(text, object_pairs_hook=unique, parse_constant=reject_constant)
    except json.JSONDecodeError as error:
        fail("%s 解析失败：第 %d 行第 %d 列，%s" % (label, error.lineno, error.colno, error.msg))


def drop_nulls(value):
    """导出的规范化清单会把未设置的可选键写成 null；按未设置处理。"""
    if isinstance(value, dict):
        return {key: drop_nulls(item) for key, item in value.items() if item is not None}
    if isinstance(value, list):
        return [drop_nulls(item) for item in value]
    return value


def ui_tail_bad(value):
    return value.rstrip().endswith(("：", ":", "。", "."))


def ui_unit_duplicated(label, unit):
    unit = (unit or "").strip()
    if not unit:
        return False
    compact = label.replace(" ", "")
    return (compact.endswith(unit)
            or ("（%s）" % unit) in compact or ("(%s)" % unit) in compact)


def ui_warnings_for_package(package):
    """按 SKILL.md 的 UI 设计规范给出可读提示；不改变插件的结构校验结论。"""
    warnings = []
    name = package["name"]
    if utf16_len(name) > UI_NAME_MAX:
        warnings.append("工具名称「%s」建议 %d 字以内（当前 %d 字），避免工作区卡片截断"
                        % (name, UI_NAME_MAX, utf16_len(name)))
    if ui_tail_bad(name):
        warnings.append("工具名称「%s」不要以冒号或句号结尾" % name)
    description = package["description"]
    if utf16_len(description) > UI_DESC_MAX:
        warnings.append("工具说明建议 %d 字以内（当前 %d 字）"
                        % (UI_DESC_MAX, utf16_len(description)))
    if package["api"] < 2:
        return warnings

    form = package["form"]
    fields, steps = form["fields"], form["steps"]
    if len(fields) > UI_FIELD_MAX:
        warnings.append("表单字段有 %d 个，建议不超过 %d 个；可合并同组项或拆分插件"
                        % (len(fields), UI_FIELD_MAX))
    seen_fields = {}
    for field in fields:
        label = field["label"]
        key = field["key"]
        if utf16_len(label) > UI_FIELD_LABEL_MAX:
            warnings.append("字段 %s 的 label「%s」建议 %d 字以内（当前 %d 字）"
                            % (key, label, UI_FIELD_LABEL_MAX, utf16_len(label)))
        if ui_tail_bad(label):
            warnings.append("字段 %s 的 label「%s」不要以冒号或句号结尾" % (key, label))
        norm = label.strip()
        if norm in seen_fields:
            warnings.append("字段 label「%s」与 %s 重复，用户会分不清" % (label, seen_fields[norm]))
        else:
            seen_fields[norm] = key
        if field["type"] == "select":
            choices = field.get("choices") or []
            if len(choices) > UI_OPTION_MAX:
                warnings.append("字段 %s 的下拉选项有 %d 个，建议不超过 %d 个"
                                % (key, len(choices), UI_OPTION_MAX))
            for choice in choices:
                if utf16_len(choice) > UI_OPTION_LABEL_MAX:
                    warnings.append("字段 %s 的选项「%s」建议 %d 字以内（当前 %d 字）"
                                    % (key, choice, UI_OPTION_LABEL_MAX, utf16_len(choice)))
        if field["type"] == "rows":
            columns = field.get("columns") or []
            if len(columns) > UI_ROWS_COLUMNS_MAX:
                warnings.append("多行字段 %s 有 %d 列，建议不超过 %d 列，避免横向滚动过多"
                                % (key, len(columns), UI_ROWS_COLUMNS_MAX))
            seen_columns = {}
            for column in columns:
                clabel, ckey = column["label"], column["key"]
                if utf16_len(clabel) > UI_FIELD_LABEL_MAX:
                    warnings.append("多行列 %s 的 label「%s」建议 %d 字以内（当前 %d 字）"
                                    % (ckey, clabel, UI_FIELD_LABEL_MAX, utf16_len(clabel)))
                if ui_tail_bad(clabel):
                    warnings.append("多行列 %s 的 label「%s」不要以冒号或句号结尾" % (ckey, clabel))
                cnorm = clabel.strip()
                if cnorm in seen_columns:
                    warnings.append("多行列 label「%s」与 %s 重复" % (clabel, seen_columns[cnorm]))
                else:
                    seen_columns[cnorm] = ckey

    labeled = [step for step in steps if step.get("label")]
    if len(labeled) > UI_OUTPUT_MAX:
        warnings.append("带 label 的输出步骤有 %d 个，建议不超过 %d 个，避免结果区过长"
                        % (len(labeled), UI_OUTPUT_MAX))
    for step in labeled:
        label, key = step["label"], step["key"]
        if utf16_len(label) > UI_OUTPUT_LABEL_MAX:
            warnings.append("输出 %s 的 label「%s」建议 %d 字以内（当前 %d 字）"
                            % (key, label, UI_OUTPUT_LABEL_MAX, utf16_len(label)))
        if ui_tail_bad(label):
            warnings.append("输出 %s 的 label「%s」不要以冒号或句号结尾" % (key, label))
        if ui_unit_duplicated(label, step.get("unit")):
            warnings.append("输出 %s 已设置 unit，label「%s」不要重复写单位" % (key, label))

    for table in form.get("tables") or []:
        label = table["label"]
        if utf16_len(label) > UI_FIELD_LABEL_MAX:
            warnings.append("查表 %s 的 label「%s」建议 %d 字以内（当前 %d 字）"
                            % (table["key"], label, UI_FIELD_LABEL_MAX, utf16_len(label)))
        if ui_tail_bad(label):
            warnings.append("查表 %s 的 label「%s」不要以冒号或句号结尾" % (table["key"], label))
    return warnings


NATIVE_NAME_RE = re.compile(r"[a-z][a-z0-9-]{1,30}\Z")
NATIVE_DLL_RE = re.compile(r"[A-Za-z0-9._-]+\.dll\Z")
NATIVE_ALLOWED_PERMISSIONS = ("network", "business", "business.read", "business.write", "automation", "ui", "ai", "browser", "image")
NATIVE_MAX_PERMISSIONS = 9
NATIVE_RESERVED_PREFIXES = ("Avalonia", "DxWorkbench", "DxCore", "SkiaSharp")


def native_reserved_dll(file_name):
    lower = file_name.lower()
    if lower == "dxruntime.dll":
        return True
    return any(lower.startswith(prefix.lower()) for prefix in NATIVE_RESERVED_PREFIXES)


def validate_native_manifest(package):
    """校验原生插件 plugin.json；返回 uiAssembly 是否启用。"""
    name = package.get("name")
    if not isinstance(name, str) or not NATIVE_NAME_RE.fullmatch(name):
        fail("name 必须是 2–31 位小写字母、数字或连字符，且以字母开头")
    version = package.get("version")
    if not isinstance(version, str) or not VERSION_RE.fullmatch(version):
        fail("version 必须是三段数字版本号，例如 1.0.0")
    assembly = package.get("assembly")
    if not isinstance(assembly, str) or not NATIVE_DLL_RE.fullmatch(assembly):
        fail("assembly 必须是根目录 .dll 文件名")
    if native_reserved_dll(assembly):
        fail("插件包不能包含宿主共享程序集：" + assembly)
    description = package.get("description", "")
    if description is not None and not isinstance(description, str):
        fail("description 必须是字符串")
    ui_assembly = package.get("uiAssembly")
    if ui_assembly is not None:
        if not isinstance(ui_assembly, str) or not NATIVE_DLL_RE.fullmatch(ui_assembly):
            fail("uiAssembly 必须是根目录 .dll 文件名")
        if native_reserved_dll(ui_assembly):
            fail("插件包不能包含宿主共享程序集：" + ui_assembly)
    execution = package.get("execution", "inproc")
    if execution is None:
        execution = "inproc"
    if not isinstance(execution, str) or execution not in ("inproc", "worker"):
        fail("execution 只能是 inproc 或 worker")
    permissions = package.get("permissions")
    if not isinstance(permissions, list) or len(permissions) == 0:
        fail("permissions 必须包含 1–9 项：" + "、".join(NATIVE_ALLOWED_PERMISSIONS))
    distinct = []
    for permission in permissions:
        if not isinstance(permission, str) or permission not in NATIVE_ALLOWED_PERMISSIONS:
            fail("permissions 只能包含：" + "、".join(NATIVE_ALLOWED_PERMISSIONS))
        if permission not in distinct:
            distinct.append(permission)
    if len(distinct) > NATIVE_MAX_PERMISSIONS:
        fail("permissions 最多 %d 项" % NATIVE_MAX_PERMISSIONS)
    if ui_assembly is not None and "ui" not in distinct:
        fail("声明 uiAssembly 时 permissions 必须包含 ui（UI 插件在前端进程内完全信任运行）")
    if ui_assembly is None and "ui" in distinct:
        fail("声明 ui 权限时必须提供 uiAssembly")
    if execution == "worker" and ui_assembly is not None:
        fail("worker 插件不能声明 uiAssembly（界面插件只能在宿主前端进程内运行）")
    pages = package.get("pages")
    if pages is not None:
        if not isinstance(pages, list) or len(pages) > 10:
            fail("pages 必须是最多 10 项的数组")
    return ui_assembly is not None


def ui_warnings_for_native(manifest):
    """原生插件 plugin.json 的页面 UI 提示；完整结构与权限校验仍由宿主完成。
    UI 插件（声明 uiAssembly）的 pages 可省略，页面由插件自己的 Avalonia 代码提供。"""
    warnings = []
    description = manifest.get("description")
    if isinstance(description, str) and utf16_len(description) > UI_DESC_MAX:
        warnings.append("插件说明建议 %d 字以内（当前 %d 字）"
                        % (UI_DESC_MAX, utf16_len(description)))
    pages = manifest.get("pages")
    if pages is None:
        return warnings
    if not isinstance(pages, list):
        return warnings
    if len(pages) > UI_PAGE_MAX:
        warnings.append("pages 有 %d 个页面，建议不超过 %d 个；优先一页解决一个问题"
                        % (len(pages), UI_PAGE_MAX))
    for page in pages:
        if not isinstance(page, dict):
            continue
        title = page.get("title")
        if isinstance(title, str):
            if utf16_len(title) > UI_FIELD_LABEL_MAX:
                warnings.append("页面 title「%s」建议 %d 字以内（当前 %d 字）"
                                % (title, UI_FIELD_LABEL_MAX, utf16_len(title)))
            if ui_tail_bad(title):
                warnings.append("页面 title「%s」不要以冒号或句号结尾" % title)
        kind = page.get("kind") or "table"
        if kind not in ("table", "form", "steps"):
            warnings.append("页面 %s 的 kind 只能是 table / form / steps" % page.get("key", "?"))

        fields = page.get("fields")
        if isinstance(fields, list):
            if len(fields) > UI_FIELD_MAX:
                warnings.append("页面 %s 的表单字段有 %d 个，建议不超过 %d 个"
                                % (page.get("key", "?"), len(fields), UI_FIELD_MAX))
            seen_fields = {}
            for field in fields:
                if not isinstance(field, dict):
                    continue
                label = field.get("label") or field.get("name") or ""
                if not isinstance(label, str):
                    continue
                if label:
                    if utf16_len(label) > UI_FIELD_LABEL_MAX:
                        warnings.append("页面 %s 字段「%s」建议 %d 字以内（当前 %d 字）"
                                        % (page.get("key", "?"), label, UI_FIELD_LABEL_MAX,
                                           utf16_len(label)))
                    if ui_tail_bad(label):
                        warnings.append("页面 %s 字段「%s」不要以冒号或句号结尾"
                                        % (page.get("key", "?"), label))
                    norm = label.strip()
                    if norm in seen_fields:
                        warnings.append("页面 %s 字段 label「%s」重复"
                                        % (page.get("key", "?"), label))
                    else:
                        seen_fields[norm] = field.get("name", "?")
                placeholder = field.get("placeholder")
                if isinstance(placeholder, str) and utf16_len(placeholder) > UI_PLACEHOLDER_MAX:
                    warnings.append("页面 %s 字段「%s」的 placeholder 建议 %d 字以内"
                                    % (page.get("key", "?"), label, UI_PLACEHOLDER_MAX))
                options = field.get("options")
                if isinstance(options, list):
                    if len(options) > UI_OPTION_MAX:
                        warnings.append("页面 %s 字段「%s」的下拉选项有 %d 个，建议不超过 %d 个"
                                        % (page.get("key", "?"), label, len(options), UI_OPTION_MAX))
                    for option in options:
                        if isinstance(option, str):
                            olabel = option
                        elif isinstance(option, dict):
                            olabel = (option.get("label") or option.get("title")
                                      or option.get("value") or option.get("key") or "")
                        else:
                            olabel = ""
                        if isinstance(olabel, str) and utf16_len(olabel) > UI_OPTION_LABEL_MAX:
                            warnings.append("页面 %s 的选项「%s」建议 %d 字以内"
                                            % (page.get("key", "?"), olabel, UI_OPTION_LABEL_MAX))

        columns = page.get("columns")
        if isinstance(columns, list):
            if len(columns) > UI_TABLE_COLUMNS_MAX:
                warnings.append("页面 %s 的表格列有 %d 个，建议不超过 %d 列"
                                % (page.get("key", "?"), len(columns), UI_TABLE_COLUMNS_MAX))
            seen_columns = {}
            for column in columns:
                if not isinstance(column, dict):
                    continue
                header = column.get("title") or column.get("label") or column.get("key") or ""
                if isinstance(header, str) and header:
                    if utf16_len(header) > UI_TABLE_HEADER_MAX:
                        warnings.append("页面 %s 的列头「%s」建议 %d 字以内（当前 %d 字）"
                                        % (page.get("key", "?"), header, UI_TABLE_HEADER_MAX,
                                           utf16_len(header)))
                    if ui_tail_bad(header):
                        warnings.append("页面 %s 的列头「%s」不要以冒号或句号结尾"
                                        % (page.get("key", "?"), header))
                    norm = header.strip()
                    if norm in seen_columns:
                        warnings.append("页面 %s 的列头「%s」重复" % (page.get("key", "?"), header))
                    else:
                        seen_columns[norm] = column.get("key", "?")
                width = column.get("width")
                if (isinstance(width, (int, float)) and not isinstance(width, bool)
                        and not 120 <= width <= 320):
                    warnings.append("页面 %s 的列「%s」width 建议 120–320（当前 %s）"
                                    % (page.get("key", "?"), header, width))

        steps = page.get("steps")
        if isinstance(steps, list):
            if len(steps) > UI_STEP_MAX:
                warnings.append("页面 %s 有 %d 个步骤，建议不超过 %d 步"
                                % (page.get("key", "?"), len(steps), UI_STEP_MAX))
            for step in steps:
                if not isinstance(step, dict):
                    continue
                stitle = step.get("title") or step.get("key") or ""
                if isinstance(stitle, str) and stitle:
                    if utf16_len(stitle) > UI_FIELD_LABEL_MAX:
                        warnings.append("页面 %s 的步骤「%s」建议 %d 字以内"
                                        % (page.get("key", "?"), stitle, UI_FIELD_LABEL_MAX))
                    if ui_tail_bad(stitle):
                        warnings.append("页面 %s 的步骤「%s」不要以冒号或句号结尾"
                                        % (page.get("key", "?"), stitle))
    return warnings


def emit_ui_warnings(warnings, strict):
    if not warnings:
        print("UI 规范检查通过。")
        return 0
    print("UI 规范提示（%d 项，建议按 SKILL.md 的 UI 设计规范调整）：" % len(warnings))
    for warning in warnings:
        print("  - " + warning)
    if strict:
        print("UI 规范检查未通过：请按以上提示修正后重试。", file=sys.stderr)
        return 1
    return 0


def parse_rows(text, columns):
    rows = []
    for raw in str(text).replace("\r\n", "\n").replace("\r", "\n").split("\n"):
        if not raw.strip():
            continue
        if len(raw) > 500:
            fail("明细行第 %d 行超过 500 字符" % (len(rows) + 1))
        delimiter = "\t" if "\t" in raw and "," not in raw else ","
        cells, current, quoted, i = [], [], False, 0
        while i < len(raw):
            c = raw[i]
            if quoted:
                if c == '"':
                    if i + 1 < len(raw) and raw[i + 1] == '"':
                        current.append('"')
                        i += 1
                    else:
                        quoted = False
                else:
                    current.append(c)
            elif c == '"' and not current:
                quoted = True
            elif c == delimiter:
                cells.append("".join(current).strip())
                current = []
            else:
                current.append(c)
            i += 1
        if quoted:
            fail("明细行第 %d 行：明细行引号未闭合" % (len(rows) + 1))
        cells.append("".join(current).strip())
        if len(cells) != len(columns):
            fail("明细行第 %d 行需要 %d 列，实际 %d 列" % (len(rows) + 1, len(columns), len(cells)))
        for index, cell in enumerate(cells):
            if len(cell) > 120 or any(unicodedata.category(ch) in ("Cc", "Cf") for ch in cell):
                fail("明细行第 %d 行第 %d 列超过 120 字符或含控制字符" % (len(rows) + 1, index + 1))
            column = columns[index]
            if column["type"] != "text" and not cell and column.get("required", True):
                fail("明细行第 %d 行第 %d 列 %s 不能为空" % (len(rows) + 1, index + 1, column["label"]))
        rows.append(cells)
        if len(rows) > MAX_ROWS:
            fail("明细行最多 %d 行" % MAX_ROWS)
    return rows


def validate_package(p):
    if not isinstance(p, dict):
        fail("插件清单必须是单个 JSON 对象")
    if "api" not in p:
        fail("缺少必填字段：api")
    api = p["api"]
    if type(api) is not int or api not in (1, 2, 3):
        fail("api 必须是整数 1、2 或 3")
    required = TOP_KEYS | ({"form"} if api >= 2 else set())
    missing = [key for key in sorted(required) if key not in p]
    extra = [key for key in sorted(p) if key not in required]
    if missing:
        fail("缺少字段：" + "、".join(missing))
    if extra:
        fail("存在额外字段：" + "、".join(extra))

    for name in ("id", "version", "action", "permission", "name", "author", "category", "description"):
        value = p[name]
        if not isinstance(value, str) or not value.strip() or any(unicodedata.category(c) in ("Cc", "Cf") for c in value):
            fail("%s 必须是非空字符串，且不能含控制或格式字符" % name)
    limits = {"id": 64, "version": 64, "action": 64, "permission": 64,
              "name": 32, "author": 48, "category": 12, "description": 240}
    for name, limit in limits.items():
        if utf16_len(p[name]) > limit:
            fail("%s 最多 %d 个 UTF-16 单元" % (name, limit))

    if not ID_RE.fullmatch(p["id"]):
        fail("id 必须是两段 a.b，每段 2–31 位、小写字母开头，仅含小写字母、数字或短横线")
    if p["id"].startswith("daxing."):
        fail("id 不能使用保留的 daxing. 前缀")
    if not VERSION_RE.fullmatch(p["version"]):
        fail("version 必须是 x.y.z，每段 0–99999 且不能有前导零")
    if type(p["limit"]) is not int:
        fail("limit 必须是整数")

    if api >= 2:
        if p["action"] != "form.calculate" or p["permission"] != "form.input" or p["limit"] != 0:
            fail("API %d 必须使用 action=form.calculate、permission=form.input、limit=0" % api)
        validate_form(p["form"], api)
        return

    expected = ACTIONS.get(p["action"])
    if expected is None:
        fail("未开放的 action，只能是 images.inspect、text.check、text.count 或 price.quote")
    if expected != p["permission"]:
        fail("%s 需要 permission=%s" % (p["action"], expected))
    if p["action"] == "text.check":
        if not 1 <= p["limit"] <= 500:
            fail("text.check 的 limit 必须在 1–500 之间")
    elif p["limit"] != 0:
        fail("%s 的 limit 必须为 0" % p["action"])


def validate_form(form, api):
    modern = api == 3
    allowed_keys = {"fields", "steps"} | ({"tables"} if modern else set())
    if not isinstance(form, dict) or not {"fields", "steps"} <= set(form) <= allowed_keys:
        fail("form 必须包含 fields 和 steps" + ("，可选 tables" if modern else " 两个字段"))
    fields, steps = form["fields"], form["steps"]
    if not isinstance(fields, list) or not 1 <= len(fields) <= (32 if modern else 24):
        fail("form.fields 需要 1–%d 个字段" % (32 if modern else 24))
    if not isinstance(steps, list) or not 1 <= len(steps) <= (96 if modern else 64):
        fail("form.steps 需要 1–%d 个步骤" % (96 if modern else 64))

    keys, numbers, texts, dates = set(), set(), set(), set()
    tables, numeric_tables = {}, set()

    def add(item, kind):
        key = item.get("key") if isinstance(item, dict) else None
        if not isinstance(key, str) or not KEY_RE.fullmatch(key):
            fail("%s key 必须符合 [a-z][a-z0-9_]{0,30}" % kind)
        if key in keys:
            fail("%s key 重复：%s" % (kind, key))
        keys.add(key)
        return key

    table_defs = form.get("tables", []) if modern else []
    if not isinstance(table_defs, list) or len(table_defs) > 8:
        fail("form.tables 最多 8 张表")
    for table in table_defs:
        if not isinstance(table, dict):
            fail("form.tables 不能包含非对象")
        key = add(table, "查表")
        if not text_ok(table.get("label"), 32):
            fail("查表 %s 的 label 需要 1–32 个字符，且不能全是空白或包含控制/格式字符" % key)
        values = table.get("values")
        if not isinstance(values, dict) or not 1 <= len(values) <= 50:
            fail("查表 %s 需要 1–50 组键值" % table["label"])
        for k, v in values.items():
            if not text_ok(k, 64):
                fail("查表 %s 的键需要 1–64 个字符且不能含控制/格式字符" % table["label"])
            if not isinstance(v, str) or len(v) > 120 or any(unicodedata.category(c) in ("Cc", "Cf") for c in v):
                fail("查表 %s 的值最多 120 字符且不能含控制/格式字符" % table["label"])
        if all(number_ok(v) for v in values.values()):
            numeric_tables.add(key)
        tables[key] = table

    def read_default(field, label, kind, value, choices, optional):
        if kind == "text":
            if optional and value == "":
                return
            if not text_ok(value, 120):
                fail("%s 默认值不能为空、不能全是空白或包含控制/格式字符，最多 120 字符" % label)
            return
        if kind == "select":
            if (not isinstance(choices, list) or not 2 <= len(choices) <= 16
                    or not all(text_ok(choice, 32) for choice in choices)
                    or len(set(choices)) != len(choices)):
                fail("下拉字段 %s 的 choices 需要 2–16 个互不相同的非空选项，每项最多 32 字符" % label)
            if optional and value == "":
                return
            if value not in choices:
                fail("字段 %s 的默认值必须属于 choices" % label)
            return
        if kind == "date":
            if optional and value == "":
                return
            if not date_ok(value):
                fail("日期字段 %s 需要 yyyy-MM-dd 格式" % label)
            return
        if optional and value == "":
            return
        if not number_ok(value):
            fail("%s 需要十进制数字：最长 28 字符、最多 8 位小数，不能带空格、正号或科学计数法" % label)
        if kind == "percent" and not 0 <= Decimal(value) <= 100:
            fail("%s 应在 0–100 之间（5 表示 5%%）" % label)

    rows_seen = False
    for index, field in enumerate(fields, 1):
        if not isinstance(field, dict):
            fail("第 %d 个字段不是对象" % index)
        required = {"key", "label", "type", "value"}
        extra = {"required", "columns"} if modern else set()
        if not required <= set(field) <= required | {"choices"} | extra:
            fail("第 %d 个字段必须包含 key/label/type/value%s" % (
                index, "，可选 required/columns，只有 select 可以带 choices" if modern else "，且只有 select 可以带 choices"))
        key = add(field, "字段")
        label, kind, value = field["label"], field["type"], field.get("value", "")
        if not text_ok(label, 32):
            fail("字段 %s 的 label 需要 1–32 个字符，且不能全是空白或包含控制/格式字符" % key)
        if not modern and "required" in field:
            fail("API 2 字段不支持 required；升级到 API 3 后可用可选字段")
        if modern and "required" in field and type(field["required"]) is not bool:
            fail("字段 %s 的 required 必须是布尔值" % key)
        if not modern and "columns" in field:
            fail("只有 API 3 支持批量多行字段")
        if kind == "rows":
            if not modern:
                fail("只有 API 3 支持 rows 批量多行字段")
            if rows_seen:
                fail("每个表单最多一个 rows 字段")
            rows_seen = True
            if "choices" in field:
                fail("多行字段 %s 不能设置 choices" % label)
            if not isinstance(value, str) or len(value) > MAX_ROWS_TEXT:
                fail("多行字段 %s 的默认内容最多 %d 字符，且不能含非法控制字符" % (label, MAX_ROWS_TEXT))
            if any(ord(c) < 32 and c not in "\n\r\t" for c in value) or any(
                    unicodedata.category(c) == "Cf" for c in value):
                fail("多行字段 %s 的默认内容最多 %d 字符，且不能含非法控制字符" % (label, MAX_ROWS_TEXT))
            columns = field.get("columns")
            if not isinstance(columns, list) or not 1 <= len(columns) <= 12:
                fail("多行字段 %s 需要 1–12 个列定义" % label)
            for column in columns:
                if not isinstance(column, dict):
                    fail("多行字段 %s 的列不能为 null" % label)
                required_col = {"key", "label", "type", "value"}
                if not required_col <= set(column) <= required_col | {"choices", "required"}:
                    fail("多行字段 %s 的列需要 key/label/type/value，可选 choices/required" % label)
                ckey = add(column, "列")
                clabel, ckind, cvalue = column["label"], column["type"], column.get("value", "")
                if not text_ok(clabel, 32):
                    fail("列 %s 的 label 需要 1–32 个字符" % ckey)
                if "required" in column and type(column["required"]) is not bool:
                    fail("列 %s 的 required 必须是布尔值" % ckey)
                if ckind not in TYPES3:
                    fail("列 %s 的 type 只能是 text、number、money、percent、select 或 date" % clabel)
                if ckind != "select" and "choices" in column:
                    fail("列 %s 只有 select 可以设置 choices" % clabel)
                read_default(column, clabel, ckind, cvalue, column.get("choices"), column.get("required") is False)
                if ckind == "text":
                    texts.add(ckey)
                elif ckind == "date":
                    dates.add(ckey)
                elif ckind == "select":
                    texts.add(ckey)
                    numbers.add(ckey)
                else:
                    numbers.add(ckey)
            sample = parse_rows(value, columns)
            if field.get("required", True) and not sample:
                fail("必填多行字段 %s 至少需要一行默认内容，或在 API 3 中设置 required=false" % label)
            continue
        if "columns" in field:
            fail("字段 %s 只有 rows 可以设置 columns" % label)
        allowed_types = TYPES3 if modern else TYPES2
        if kind not in allowed_types:
            fail("字段 %s 的 type 只能是 %s" % (key, "、".join(allowed_types)))
        if kind != "select" and "choices" in field:
            fail("字段 %s 只有 select 可以设置 choices" % label)
        read_default(field, label, kind, value, field.get("choices"), modern and field.get("required") is False)
        if kind == "text":
            texts.add(key)
        elif kind == "date":
            dates.add(key)
        elif kind == "select":
            texts.add(key)
            numbers.add(key)
        else:
            numbers.add(key)

    def known_number(token):
        return isinstance(token, str) and (token in numbers or number_ok(token))

    def known_text(token):
        return isinstance(token, str) and (token in texts or token in dates or token in numbers)

    def known_date(token):
        return isinstance(token, str) and token in dates

    allowed_ops = OPS3 if modern else OPS2
    for index, step in enumerate(steps, 1):
        if not isinstance(step, dict):
            fail("第 %d 个步骤不是对象" % index)
        required = {"key", "op", "left", "right"} if not modern else {"key", "op"}
        extra = {"label", "unit", "when"} | ({"template", "table", "showWhen", "left", "right"} if modern else set())
        if not required <= set(step) <= required | extra:
            fail("第 %d 个步骤必须包含 key/op/left/right，可选 label/unit%s" % (
                index, "，API 3 可用 template/table/showWhen，只有 if 可以带 when" if modern else "，只有 if 可以带 when"))
        key = add(step, "步骤")
        op, left, right = step["op"], step.get("left"), step.get("right")
        if not modern and ({"template", "table", "showWhen"} & set(step)):
            fail("API 2 步骤不支持 template、table 或 showWhen；升级到 API 3 后可用")
        if not modern and op == "rows":
            fail("步骤 %s 的 op 不支持" % key)
        if op not in allowed_ops:
            fail("步骤 %s 的 op 不支持，只能是 %s" % (key, "、".join(allowed_ops)))
        for name, limit in (("label", 32), ("unit", 10)):
            if name in step:
                value = step[name]
                if not isinstance(value, str) or (value != "" and not text_ok(value, limit)):
                    fail("步骤 %s 的 %s 最多 %d 字符，且不能全是空白或包含控制/格式字符" % (key, name, limit))
        if "showWhen" in step and not known_number(step["showWhen"]):
            fail("步骤 %s 的 showWhen 只能引用前面已定义的数值字段、数值步骤或十进制常量" % key)
        if op == "text":
            if left is not None or right is not None or "when" in step or "table" in step:
                fail("步骤 %s 的 text 只能填写 template 与可选 showWhen" % key)
            template = step.get("template")
            if (not isinstance(template, str) or not TEMPLATE_RE.fullmatch(template) or not text_ok(template, 240)):
                fail("步骤 %s 的 template 需要 1–240 个字符，占位符格式为 {key} 且花括号必须配对" % key)
            for match in PLACEHOLDER_RE.finditer(template):
                if not known_text(match.group(1)):
                    fail("步骤 %s 的 template 占位符 {%s} 只能引用前面已定义的字段或步骤" % (key, match.group(1)))
            texts.add(key)
            continue
        if "template" in step:
            fail("步骤 %s 只有 text 可以填写 template" % key)
        if op == "dateadd":
            if not known_date(left):
                fail("步骤 %s 的 dateadd 需要引用前置日期字段或日期步骤作为 left" % key)
            if not known_number(right):
                fail("步骤 %s 的 dateadd 需要整数天数作为 right（前置数值或常量）" % key)
            if "when" in step or "table" in step:
                fail("步骤 %s 的 dateadd 不能填写 when 或 table" % key)
            dates.add(key)
            continue
        if op == "datediff":
            if not known_date(left) or not known_date(right):
                fail("步骤 %s 的 datediff 需要 left/right 都引用前置日期字段或日期步骤" % key)
            if "when" in step or "table" in step:
                fail("步骤 %s 的 datediff 不能填写 when 或 table" % key)
            numbers.add(key)
            continue
        if op == "lookup":
            table_name = step.get("table")
            if not isinstance(table_name, str) or table_name not in tables:
                fail("步骤 %s 的 lookup 需要引用 tables 中已定义的 table" % key)
            if not known_text(left):
                fail("步骤 %s 的 lookup 的 left 只能引用前面已定义的字段或步骤" % key)
            if "when" in step:
                fail("步骤 %s 的 lookup 不能填写 when" % key)
            fallback = step.get("right")
            if table_name in numeric_tables:
                if fallback not in (None, "") and not number_ok(fallback):
                    fail("步骤 %s 的 lookup 数值表 fallback 必须是十进制常量，或省略" % key)
                numbers.add(key)
            else:
                if fallback not in (None, "") and not (isinstance(fallback, str) and text_ok(fallback, 120)):
                    fail("步骤 %s 的 lookup fallback 最多 120 字符且不能含控制/格式字符" % key)
                texts.add(key)
            continue
        if "table" in step:
            fail("步骤 %s 只有 lookup 可以填写 table" % key)
        if not known_number(left) or not known_number(right):
            if modern:
                fail("步骤 %s 的 left/right 只能引用前面已定义的数值字段、数值步骤或十进制常量" % key)
            fail("步骤 %s 的 left/right 只能引用前面已定义的数值字段、数值步骤或十进制常量；text 字段不能参与计算" % key)
        if op == "if":
            if not known_number(step.get("when")):
                fail("步骤 %s 使用 if 时必须填写有效 when（前置数值键或十进制常量）" % key)
        elif "when" in step:
            fail("步骤 %s 只有 if 可以填写 when" % key)
        numbers.add(key)
    if not any(step.get("label") for step in steps):
        fail("至少为一个结果步骤填写 label")


def format_number(value):
    with localcontext() as output:
        output.prec = 60
        rounded = value.quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
    if rounded == 0:
        rounded = abs(rounded)
    return "%.2f" % rounded


def clip(line):
    return line if len(line) <= MAX_LINE else line[:MAX_LINE - 1] + "…"


def evaluate_form(form, raw_input, api):
    modern = api == 3
    fields, steps = form["fields"], form["steps"]
    if not isinstance(raw_input, dict):
        fail("表单输入必须是字段名到字符串值的 JSON 对象")
    known_keys = {field["key"] for field in fields}
    if modern:
        extra = [key for key in raw_input if key not in known_keys]
        if extra:
            fail("存在额外输入字段：" + "、".join(extra))
    else:
        missing = [field["key"] for field in fields if field["key"] not in raw_input]
        extra = [key for key in raw_input if key not in known_keys]
        if missing:
            fail("缺少输入字段：" + "、".join(missing))
        if extra:
            fail("包含未知输入字段：" + "、".join(extra))
    base_numbers, base_texts, base_dates = {}, {}, {}
    rows_field = None
    for field in fields:
        key = field["key"]
        if key not in raw_input:
            if modern and field.get("required") is False:
                raw = ""
            else:
                fail("缺少 %s" % field["label"])
        else:
            raw = raw_input[key]
        if field["type"] == "rows":
            rows_field = field
            if not isinstance(raw, str) or len(raw) > MAX_ROWS_TEXT:
                fail("%s 最多 %d 字符" % (field["label"], MAX_ROWS_TEXT))
            continue
        optional = modern and field.get("required") is False
        if not isinstance(raw, str):
            fail("字段 %s 的值必须是非空字符串，最多 120 字符且不能含控制/格式字符" % field["label"])
        if raw == "":
            if not optional:
                fail("字段 %s 的值必须是非空字符串，最多 120 字符且不能含控制/格式字符" % field["label"])
            if field["type"] in ("text", "select"):
                base_texts[key] = ""
                if field["type"] == "select":
                    base_numbers[key] = Decimal(0)
            elif field["type"] == "date":
                base_dates[key] = None
            else:
                base_numbers[key] = Decimal(0)
            continue
        if not text_ok(raw, 120):
            fail("字段 %s 的值必须是非空字符串，最多 120 字符且不能含控制/格式字符" % field["label"])
        kind = field["type"]
        if kind == "text":
            base_texts[key] = raw
        elif kind == "select":
            choices = field["choices"]
            if raw not in choices:
                fail("字段 %s 必须从 choices 中选择一个有效选项" % field["label"])
            base_texts[key] = raw
            base_numbers[key] = Decimal(choices.index(raw) + 1)
        elif kind == "date":
            if not date_ok(raw):
                fail("%s 需要 yyyy-MM-dd 格式" % field["label"])
            base_dates[key] = datetime.date.fromisoformat(raw)
        else:
            if not number_ok(raw):
                fail("%s 需要十进制数字：最长 28 字符、最多 8 位小数，不能带空格、正号或科学计数法" % field["label"])
            number = Decimal(raw)
            if kind == "percent":
                if not 0 <= number <= 100:
                    fail("%s 应在 0–100 之间（5 表示 5%%）" % field["label"])
                number /= 100
            base_numbers[key] = number

    tables = {table["key"]: table for table in (form.get("tables") or [])}
    numeric_tables = {key for key, table in tables.items()
                      if all(number_ok(v) for v in table["values"].values())}

    def get_number(token, numbers):
        if token in numbers:
            return numbers[token]
        if number_ok(token):
            return Decimal(token)
        fail("未知数值引用：" + str(token))

    def substitute(template, numbers, texts, dates):
        def replace(match):
            key = match.group(1)
            if key in texts:
                return texts[key]
            if key in dates:
                if dates[key] is None:
                    fail("可选日期 %s 未填写，无法用于 text" % key)
                return dates[key].isoformat()
            if key in numbers:
                return str(numbers[key])
            fail("未知引用：" + key)
        return PLACEHOLDER_RE.sub(replace, template)

    def evaluate_row(numbers, texts, dates):
        lines = []
        with localcontext() as context:
            context.prec = 28
            for step in steps:
                key, op = step["key"], step["op"]
                show = "showWhen" not in step or get_number(step["showWhen"], numbers) != 0
                try:
                    if op == "text":
                        text = substitute(step["template"], numbers, texts, dates)
                        texts[key] = text
                        if step.get("label") and show:
                            lines.append("%s  %s%s" % (step["label"], text, step.get("unit", "")))
                    elif op == "dateadd":
                        if step["left"] not in dates or dates[step["left"]] is None:
                            fail("日期 %s 未填写，无法执行 dateadd" % step["left"])
                        days = get_number(step["right"], numbers)
                        if days != int(days) or not -36500 <= days <= 36500:
                            fail("dateadd 的天数必须是 -36500 至 36500 的整数")
                        value = dates[step["left"]] + datetime.timedelta(days=int(days))
                        dates[key] = value
                        if step.get("label") and show:
                            lines.append("%s  %s%s" % (step["label"], value.isoformat(), step.get("unit", "")))
                    elif op == "datediff":
                        if step["left"] not in dates or dates[step["left"]] is None:
                            fail("日期 %s 未填写，无法执行 datediff" % step["left"])
                        if step["right"] not in dates or dates[step["right"]] is None:
                            fail("日期 %s 未填写，无法执行 datediff" % step["right"])
                        days = Decimal((dates[step["left"]] - dates[step["right"]]).days)
                        numbers[key] = days
                        if step.get("label") and show:
                            lines.append("%s  %s%s" % (step["label"], format_number(days), step.get("unit", "")))
                    elif op == "lookup":
                        table = tables[step["table"]]
                        token = step["left"]
                        if token in texts:
                            lookup_key = texts[token]
                        elif token in dates:
                            lookup_key = dates[token].isoformat() if dates[token] is not None else ""
                        elif token in numbers:
                            lookup_key = str(numbers[token])
                        else:
                            fail("未知查表键：" + token)
                        fallback = step.get("right")
                        if fallback == "":
                            fallback = None
                        hit = table["values"].get(lookup_key, fallback)
                        if hit is None:
                            fail("查表 %s 不包含键：%s" % (table["label"], lookup_key))
                        if step["table"] in numeric_tables:
                            if not number_ok(hit):
                                fail("查表 %s 的 fallback 不是数值" % table["label"])
                            value = Decimal(hit)
                            numbers[key] = value
                            if step.get("label") and show:
                                lines.append("%s  %s%s" % (step["label"], format_number(value), step.get("unit", "")))
                        else:
                            if not isinstance(hit, str):
                                hit = str(hit)
                            texts[key] = hit
                            if step.get("label") and show:
                                lines.append("%s  %s%s" % (step["label"], hit, step.get("unit", "")))
                    else:
                        left, right = get_number(step["left"], numbers), get_number(step["right"], numbers)
                        if op == "add":
                            value = left + right
                        elif op == "sub":
                            value = left - right
                        elif op == "mul":
                            value = left * right
                        elif op == "div":
                            if right == 0:
                                fail("步骤 %s 的除数不能为零" % key)
                            value = left / right
                        elif op == "min":
                            value = min(left, right)
                        elif op == "max":
                            value = max(left, right)
                        elif op == "lt":
                            value = Decimal(1) if left < right else Decimal(0)
                        elif op == "eq":
                            value = Decimal(1) if left == right else Decimal(0)
                        elif op == "ne":
                            value = Decimal(1) if left != right else Decimal(0)
                        elif op == "gt":
                            value = Decimal(1) if left > right else Decimal(0)
                        elif op == "gte":
                            value = Decimal(1) if left >= right else Decimal(0)
                        elif op == "lte":
                            value = Decimal(1) if left <= right else Decimal(0)
                        else:
                            condition = get_number(step["when"], numbers)
                            value = left if condition != 0 else right
                        if abs(value) > MAX_DECIMAL:
                            fail("步骤 %s 超出数值范围" % key)
                        numbers[key] = value
                        if step.get("label") and show:
                            lines.append("%s  %s%s" % (step["label"], format_number(value), step.get("unit", "")))
                except ArithmeticError:
                    fail("步骤 %s 超出数值范围" % key)
        return lines

    if rows_field is None:
        return [clip(line) for line in evaluate_row(base_numbers, base_texts, base_dates)]
    rows = parse_rows(raw_input.get(rows_field["key"], ""), rows_field["columns"])
    if not rows:
        if rows_field.get("required", True):
            fail("必填多行字段 %s 至少需要一行明细" % rows_field["label"])
        return ["没有可计算的明细行"]
    output = []
    for row_index, cells in enumerate(rows, 1):
        numbers = dict(base_numbers)
        texts = dict(base_texts)
        dates = dict(base_dates)
        for column, raw in zip(rows_field["columns"], cells):
            key, kind = column["key"], column["type"]
            if raw == "":
                if kind in ("text", "select"):
                    texts[key] = ""
                    if kind == "select":
                        numbers[key] = Decimal(0)
                elif kind == "date":
                    dates[key] = None
                else:
                    numbers[key] = Decimal(0)
                continue
            if kind == "text":
                texts[key] = raw
            elif kind == "date":
                if not date_ok(raw):
                    fail("明细行第 %d 行：%s 需要 yyyy-MM-dd 格式" % (row_index, column["label"]))
                dates[key] = datetime.date.fromisoformat(raw)
            elif kind == "select":
                choices = column["choices"]
                if raw not in choices:
                    fail("明细行第 %d 行：%s 必须从 choices 中选择一个有效选项" % (row_index, column["label"]))
                texts[key] = raw
                numbers[key] = Decimal(choices.index(raw) + 1)
            else:
                if not number_ok(raw):
                    fail("明细行第 %d 行：%s 需要十进制数字" % (row_index, column["label"]))
                number = Decimal(raw)
                if kind == "percent":
                    if not 0 <= number <= 100:
                        fail("明细行第 %d 行：%s 应在 0–100 之间（5 表示 5%%）" % (row_index, column["label"]))
                    number /= 100
                numbers[key] = number
        lines = evaluate_row(numbers, texts, dates)
        output.append(clip("第 %d 行：%s" % (row_index, " · ".join(lines) if lines else "无显示结果")))
    return output


def main(argv=None):
    parser = argparse.ArgumentParser(description="离线校验大星工作台个人插件 JSON，并试算 API 2 / API 3 表单")
    parser.add_argument("file", help="UTF-8 插件 JSON，例如 mytools.profit.dxplugin.json")
    parser.add_argument("--input", help="表单输入 JSON 对象字符串；不填则用字段默认值试算")
    parser.add_argument("--no-run", action="store_true", help="只校验清单，不试算结果")
    parser.add_argument("--strict-ui", action="store_true", help="把 UI 设计规范提示视为失败（退出码 1）")
    args = parser.parse_args(argv)
    try:
        path = Path(args.file)
        if not path.is_file():
            fail("找不到文件：" + str(path))
        raw = path.read_bytes()
        if len(raw) > 65536:
            fail("插件文件不能超过 64 KB（65536 字节）")
        try:
            text = raw.decode("utf-8-sig")
        except UnicodeDecodeError:
            fail("插件文件必须是 UTF-8 编码")
        package = drop_nulls(parse_json(text, "插件 JSON"))
        if "api" not in package and ("assembly" in package or "uiAssembly" in package):
            is_ui = validate_native_manifest(package)
            if is_ui:
                print("原生 UI 插件 plugin.json：%s v%s · 界面程序集 %s（完全信任，需用户明确确认）"
                      % (package["name"], package["version"], package["uiAssembly"]))
            elif package.get("execution", "inproc") == "worker":
                print("原生 worker 进程插件 plugin.json：%s v%s · 程序集 %s（独立子进程，宿主按权限校验）"
                      % (package["name"], package["version"], package["assembly"]))
            else:
                print("原生插件 plugin.json：%s v%s · 程序集 %s"
                      % (package["name"], package["version"], package["assembly"]))
            print("完整包结构、DLL 文件与信任摘要由工作台 plugin.inspectLocalNative 校验。")
            return emit_ui_warnings(ui_warnings_for_native(package), args.strict_ui)
        validate_package(package)
        size = len(text.encode("utf-8"))
        if package["api"] == 1 and size > 8192:
            fail("API 1 文件不能超过 8192 字节")
        if package["api"] == 2 and size > 32768:
            fail("API 2 文件不能超过 32768 字节")
        print("校验通过：%s v%s · %s · %s" % (package["id"], package["version"], package["action"], package["permission"]))
        if package["api"] == 1:
            print("API 1 清单校验通过；固定动作请在工作台试跑。")
            return emit_ui_warnings(ui_warnings_for_package(package), args.strict_ui)
        if args.no_run:
            return emit_ui_warnings(ui_warnings_for_package(package), args.strict_ui)
        if args.input is not None:
            inputs = parse_json(args.input, "输入 JSON")
        else:
            inputs = {field["key"]: field.get("value", "") for field in package["form"]["fields"]}
        print("默认结果：" if args.input is None else "试算结果：")
        for line in evaluate_form(package["form"], inputs, package["api"]):
            print(line)
        return emit_ui_warnings(ui_warnings_for_package(package), args.strict_ui)
    except ValueError as error:
        print("校验失败：" + str(error), file=sys.stderr)
        return 1
    except OSError as error:
        print("校验失败：无法读取文件：" + str(error), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())