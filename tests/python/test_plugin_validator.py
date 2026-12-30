import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SKILL = ROOT / "skills/daxing-plugin-dev"
VALIDATOR = SKILL / "validate_plugin.py"


def run(*args):
    env = dict(os.environ, PYTHONIOENCODING="utf-8")
    return subprocess.run([sys.executable, "-I", str(VALIDATOR), *args], capture_output=True, text=True,
                          encoding="utf-8", env=env)


class PluginValidatorTests(unittest.TestCase):
    def test_templates_validate_and_show_expected_results(self):
        profit = run(str(ROOT / "market/templates/profit.json"))
        self.assertEqual(profit.returncode, 0, profit.stderr)
        self.assertIn("平台费 / Fee  5.00 元", profit.stdout)
        self.assertIn("预估利润 / Profit  25.00 元", profit.stdout)
        self.assertIn("利润率 / Margin  25.00%", profit.stdout)
        stock = run(str(ROOT / "market/templates/stock.json"))
        self.assertEqual(stock.returncode, 0, stock.stderr)
        self.assertIn("建议补货 / Reorder  4.00 件", stock.stdout)
        title = run(str(ROOT / "market/templates/title.json"))
        self.assertEqual(title.returncode, 0, title.stderr)
        self.assertIn("API 1 清单校验通过", title.stdout)

    def test_form_input_override_and_division_by_zero(self):
        stock = ROOT / "market/templates/stock.json"
        double = run(str(stock), "--input", json.dumps({"stock": "8", "min": "12", "policy": "双倍 / Double"}))
        self.assertEqual(double.returncode, 0, double.stderr)
        self.assertIn("建议补货 / Reorder  16.00 件", double.stdout)
        profit = ROOT / "market/templates/profit.json"
        zero = run(str(profit), "--input", json.dumps({
            "product": "示例", "price": "0", "cost": "60", "packing": "2", "shipping": "8", "rate": "5"
        }))
        self.assertEqual(zero.returncode, 1)
        self.assertIn("步骤 ratio 的除数不能为零", zero.stderr)

    def test_rejects_document_limits_and_unsafe_or_extra_fields(self):
        with tempfile.TemporaryDirectory() as directory:
            folder = Path(directory)
            profit = json.loads((ROOT / "market/templates/profit.json").read_text(encoding="utf-8"))
            cases = {
                "percent.json": {**profit, "form": {**profit["form"], "fields": [
                    {**field, "value": "120"} if field["key"] == "rate" else field for field in profit["form"]["fields"]
                ]}},
                "text-ref.json": {**profit, "form": {**profit["form"], "steps": [
                    {**profit["form"]["steps"][0], "left": "product"}
                ] + profit["form"]["steps"][1:]}},
                "extra.json": {**profit, "form": profit["form"], "assembly": "evil.dll"},
            }
            for name, payload in cases.items():
                path = folder / name
                path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
                result = run(str(path))
                self.assertEqual(result.returncode, 1, name)
            self.assertIn("0–100", run(str(folder / "percent.json")).stderr)
            self.assertIn("text 字段不能参与计算", run(str(folder / "text-ref.json")).stderr)
            self.assertIn("存在额外字段", run(str(folder / "extra.json")).stderr)
            duplicate = folder / "duplicate.json"
            duplicate.write_text('{"id":"a.b","id":"c.d"}', encoding="utf-8")
            self.assertIn("重复 JSON 字段", run(str(duplicate)).stderr)

    def test_api3_features_validate_and_calculate(self):
        payload = {
            "id": "mytools.api3test", "name": "API3 测试", "version": "1.0.0", "author": "我的工作台",
            "category": "商品", "description": "测试 API 3 声明式能力", "api": 3, "action": "form.calculate",
            "permission": "form.input", "limit": 0,
            "form": {
                "fields": [
                    {"key": "customer", "label": "客户", "type": "text", "value": "张三"},
                    {"key": "start", "label": "开始日期", "type": "date", "value": "2026-12-01"},
                    {"key": "days", "label": "天数", "type": "number", "value": "10"},
                    {"key": "region", "label": "地区", "type": "select", "value": "华东", "choices": ["华东", "华北"]},
                    {"key": "note", "label": "备注", "type": "text", "value": "", "required": False},
                    {"key": "items", "label": "明细", "type": "rows", "value": "商品A,100,60\n商品B,80,50", "columns": [
                        {"key": "item", "label": "商品", "type": "text", "value": "商品A"},
                        {"key": "price", "label": "售价", "type": "money", "value": "100"},
                        {"key": "cost", "label": "成本", "type": "money", "value": "60"}]}],
                "tables": [{"key": "rates", "label": "地区费率表", "values": {"华东": "0.05", "华北": "0.08"}}],
                "steps": [
                    {"key": "ship_date", "op": "dateadd", "left": "start", "right": "days", "label": "发货日期"},
                    {"key": "duration", "op": "datediff", "left": "ship_date", "right": "start", "label": "间隔天数"},
                    {"key": "rate", "op": "lookup", "left": "region", "table": "rates", "label": "地区费率"},
                    {"key": "fee", "op": "mul", "left": "price", "right": "rate", "label": "平台费"},
                    {"key": "profit", "op": "sub", "left": "price", "right": "cost"},
                    {"key": "profit_amount", "op": "sub", "left": "profit", "right": "fee", "label": "利润", "unit": " 元"},
                    {"key": "high", "op": "gt", "left": "profit_amount", "right": "30"},
                    {"key": "alert", "op": "text", "template": "高利润", "label": "提示", "showWhen": "high"},
                    {"key": "summary", "op": "text", "template": "{customer}：{item}，发货 {ship_date}", "label": "汇总"}]}}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "api3.json"
            path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
            default = run(str(path))
            self.assertEqual(default.returncode, 0, default.stderr)
            self.assertIn("发货日期  2026-12-11", default.stdout)
            self.assertIn("利润  35.00 元", default.stdout)
            self.assertIn("提示  高利润", default.stdout)
            custom = run(str(path), "--input", json.dumps({
                "customer": "李四", "start": "2026-12-01", "days": "10", "region": "华北",
                "items": "商品A,100,60\n商品B,80,50"}))
            self.assertEqual(custom.returncode, 0, custom.stderr)
            lines = custom.stdout.splitlines()
            self.assertIn("利润  32.00 元", lines[2])
            self.assertIn("提示  高利润", lines[2])
            self.assertIn("利润  23.60 元", lines[3])
            self.assertNotIn("提示  高利润", lines[3])

            empty = json.loads(json.dumps(payload))
            empty["form"]["fields"][5] = {
                "key": "items", "label": "明细", "type": "rows", "value": "", "required": False,
                "columns": [{"key": "item", "label": "商品", "type": "text", "value": "示例"},
                            {"key": "price", "label": "售价", "type": "money", "value": "10"},
                            {"key": "cost", "label": "成本", "type": "money", "value": "5"}]}
            for step in empty["form"]["steps"]:
                if step["key"] == "summary":
                    step["template"] = "{item}：{price}"
            empty_path = Path(directory) / "empty.json"
            empty_path.write_text(json.dumps(empty, ensure_ascii=False), encoding="utf-8")
            no_rows = run(str(empty_path))
            self.assertEqual(no_rows.returncode, 0, no_rows.stderr)
            self.assertIn("没有可计算的明细行", no_rows.stdout)

            bad = json.loads(json.dumps(payload))
            bad["form"]["steps"][-1]["template"] = "{missing}"
            bad_path = Path(directory) / "bad.json"
            bad_path.write_text(json.dumps(bad, ensure_ascii=False), encoding="utf-8")
            result = run(str(bad_path))
            self.assertEqual(result.returncode, 1)
            self.assertIn("template 占位符", result.stderr)

    def test_skill_api3_example_validates(self):
        import re
        doc = (SKILL / "SKILL.md").read_text(encoding="utf-8")
        blocks = re.findall(r"```text\n(.*?)\n```", doc, re.S)
        example, = [block for block in blocks if '"api": 3' in block]
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "skill-api3.json"
            path.write_text(example, encoding="utf-8")
            result = run(str(path))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("发货日期  2026-12-11", result.stdout)
            self.assertIn("利润  35.00 元", result.stdout)
            self.assertIn("提示  高利润", result.stdout)
            strict = run(str(path), "--strict-ui")
            self.assertEqual(strict.returncode, 0, strict.stderr)
            self.assertIn("UI 规范检查通过", strict.stdout)

    def test_exported_null_optional_fields_are_treated_as_absent(self):
        doc = (SKILL / "SKILL.md").read_text(encoding="utf-8")
        import re
        blocks = re.findall(r"```text\n(.*?)\n```", doc, re.S)
        example, = [block for block in blocks if '"api": 3' in block]
        payload = json.loads(example)
        payload["form"]["tables"][0]["values"] = payload["form"]["tables"][0]["values"]
        for field in payload["form"]["fields"]:
            field.setdefault("required", None)
            field.setdefault("columns", None)
            field.setdefault("choices", None)
        for column in payload["form"]["fields"][-1]["columns"]:
            column.setdefault("required", None)
            column.setdefault("choices", None)
        for step in payload["form"]["steps"]:
            step.setdefault("showWhen", None)
            step.setdefault("label", None)
            step.setdefault("unit", None)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "exported.json"
            path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
            result = run(str(path))
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("利润  35.00 元", result.stdout)

    def test_ui_spec_warnings_strict_mode_and_native_manifest(self):
        for name in ("title", "profit", "stock"):
            result = run(str(ROOT / f"market/templates/{name}.json"), "--no-run", "--strict-ui")
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn("UI 规范检查通过", result.stdout)
        native = run(str(SKILL / "native-template/plugin.json"), "--strict-ui")
        self.assertEqual(native.returncode, 0, native.stderr)
        self.assertIn("原生插件 plugin.json", native.stdout)
        self.assertIn("UI 规范检查通过", native.stdout)

        fields = [
            {"key": "value", "label": "数值", "type": "number", "value": "1"},
            {"key": "mode", "label": "模式", "type": "select", "value": "标准",
             "choices": ["标准"] + [f"选项{i}" for i in range(2, 9)] + ["这是一个超过十二个字的选项文案"]},
            {"key": "note", "label": "说明：", "type": "text", "value": "示例"},
        ]
        for i in range(4, 14):
            fields.append({"key": f"extra{i}", "label": f"补充{i}", "type": "text", "value": "示例"})
        fields.append({
            "key": "items", "label": "明细", "type": "rows", "value": "", "required": False,
            "columns": [{"key": f"c{i}", "label": f"列{i}", "type": "text", "value": "示例"}
                        for i in range(1, 8)]})
        steps = [{"key": f"out{i}", "op": "add", "left": "value", "right": "0", "label": f"结果{i}"}
                 for i in range(1, 7)]
        steps.append({"key": "total", "op": "add", "left": "value", "right": "0",
                      "label": "合计（元）：", "unit": " 元"})
        payload = {
            "id": "mytools.uicheck", "name": "这是一个超过十六个字的商品试算工具名称", "version": "1.0.0",
            "author": "我的工作台", "category": "商品", "description": "说明" * 60,
            "api": 3, "action": "form.calculate", "permission": "form.input", "limit": 0,
            "form": {"fields": fields, "steps": steps}}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "ui-warnings.json"
            path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
            normal = run(str(path), "--no-run")
            self.assertEqual(normal.returncode, 0, normal.stderr)
            for expected in ("UI 规范提示", "工具名称", "表单字段有 14 个", "label", "下拉选项",
                             "多行字段", "输出步骤", "不要重复写单位"):
                self.assertIn(expected, normal.stdout)
            strict = run(str(path), "--no-run", "--strict-ui")
            self.assertEqual(strict.returncode, 1)
            self.assertIn("UI 规范检查未通过", strict.stderr)

            bad_native = json.loads((SKILL / "native-template/plugin.json").read_text(encoding="utf-8"))
            bad_native["pages"] = [{
                "key": "demo", "title": "这是一个超过十二个字的页面标题：", "kind": "form",
                "fields": [{"name": "x", "label": "这是一个超过十二个字的字段标签", "type": "text",
                            "placeholder": "这是一个超过二十四字的占位提示用来展示示例内容超过上限"}],
                "columns": [{"key": "k", "title": "很长的列标题内容啊", "width": 80}] + [
                    {"key": f"k{i}", "title": f"列{i}", "width": 150} for i in range(2, 8)],
                "steps": [{"key": f"s{i}", "title": f"步骤{i}"} for i in range(1, 10)]}]
            native_path = Path(directory) / "plugin.json"
            native_path.write_text(json.dumps(bad_native, ensure_ascii=False), encoding="utf-8")
            native_warn = run(str(native_path), "--strict-ui")
            self.assertEqual(native_warn.returncode, 1)
            for expected in ("页面 title", "字段", "placeholder", "表格列", "列头", "width", "步骤"):
                self.assertIn(expected, native_warn.stdout)

    def test_skill_document_describes_bundled_validator_and_limits(self):
        doc = (SKILL / "SKILL.md").read_text(encoding="utf-8")
        self.assertIn("validate_plugin.py", doc)
        self.assertIn("install_plugin.py", doc)
        self.assertIn("update_skill.py", doc)
        self.assertIn("使用前先更新", doc)
        self.assertTrue((SKILL / "update_skill.py").is_file())
        self.assertIn("DxRuntime.dll", doc)
        self.assertIn("native-template", doc)
        self.assertIn("0–100", doc)
        self.assertIn("目前不能表达", doc)
        self.assertIn("＋ 添加工具", doc)
        self.assertIn("UI 设计规范", doc)
        self.assertIn("--strict-ui", doc)
        self.assertTrue(VALIDATOR.is_file())
        self.assertTrue((SKILL / "install_plugin.py").is_file())
        for name in ("MyPlugin.csproj", "Plugin.cs", "plugin.json"):
            self.assertTrue((SKILL / "native-template" / name).is_file())
        self.assertIn("ui-template", doc)
        self.assertIn("DxWorkbench.UiContracts.dll", doc)
        self.assertIn("原生 UI 插件", doc)
        for name in ("MyUi.Backend.csproj", "MyUi.Ui.csproj", "BackendPlugin.cs", "UiPlugin.cs", "plugin.json"):
            self.assertTrue((SKILL / "ui-template" / name).is_file())

    def test_ui_template_and_native_ui_manifest_rules(self):
        ui = run(str(SKILL / "ui-template/plugin.json"), "--strict-ui")
        self.assertEqual(ui.returncode, 0, ui.stderr)
        self.assertIn("原生 UI 插件", ui.stdout)
        self.assertIn("完全信任", ui.stdout)
        self.assertIn("UI 规范检查通过", ui.stdout)

        base = json.loads((SKILL / "ui-template/plugin.json").read_text(encoding="utf-8"))
        cases = {
            "missing-ui-permission": ({**base, "permissions": ["network"]}, "必须包含 ui"),
            "ui-without-assembly": ({k: v for k, v in base.items() if k != "uiAssembly"}, "必须提供 uiAssembly"),
            "reserved-ui-dll": ({**base, "uiAssembly": "Avalonia.Controls.dll"}, "宿主共享程序集"),
            "reserved-runtime": ({**base, "assembly": "DxRuntime.dll"}, "宿主共享程序集"),
            "bad-name": ({**base, "name": "Bad_Name"}, "name"),
            "too-many-pages": ({**base, "pages": [{}] * 11}, "pages"),
        }
        with tempfile.TemporaryDirectory() as directory:
            for name, (payload, expected) in cases.items():
                path = Path(directory) / f"{name}.json"
                path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
                result = run(str(path))
                self.assertEqual(result.returncode, 1, name)
                self.assertIn(expected, result.stderr, name)

    def test_worker_template_and_permission_v2_rules(self):
        worker = run(str(SKILL / "worker-template/plugin.json"), "--strict-ui")
        self.assertEqual(worker.returncode, 0, worker.stderr)
        self.assertIn("worker 进程插件", worker.stdout)
        self.assertIn("独立子进程", worker.stdout)

        base = json.loads((SKILL / "worker-template/plugin.json").read_text(encoding="utf-8"))
        fine = {**base, "permissions": ["network", "business.read", "business.write", "ai", "browser", "image"]}
        cases = {
            "fine-permissions": (fine, None),
            "worker-ui": ({**base, "permissions": ["ui"], "uiAssembly": "Ui.dll"}, "不能声明 uiAssembly"),
            "bad-execution": ({**base, "execution": "daemon"}, "execution"),
            "unknown-permission": ({**base, "permissions": ["network", "root"]}, "permissions 只能包含"),
            "legacy-business": ({**base, "permissions": ["business"]}, None),
        }
        with tempfile.TemporaryDirectory() as directory:
            for name, (payload, expected) in cases.items():
                path = Path(directory) / f"{name}.json"
                path.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
                result = run(str(path), "--strict-ui")
                if expected is None:
                    self.assertEqual(result.returncode, 0, result.stderr)
                else:
                    self.assertEqual(result.returncode, 1, name)
                    self.assertIn(expected, result.stderr, name)


if __name__ == "__main__":
    unittest.main()