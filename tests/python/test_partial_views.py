import importlib.util
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("ui_tree", ROOT / "tools/ui_tree.py")
ui_tree = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ui_tree)
generator_spec = importlib.util.spec_from_file_location("gen_rpc_proxy", ROOT / "tools/gen_rpc_proxy.py")
generator = importlib.util.module_from_spec(generator_spec)
generator_spec.loader.exec_module(generator)


class PartialViewTests(unittest.TestCase):
    def test_rpc_defaults_are_preserved_for_properties_and_parameters(self):
        field = {"name": "dryRun", "type": {"type": "boolean"}, "required": False, "default": True}
        extra = []
        generator.emit_record("PreviewRequest", {"fields": [field]}, 0, extra, set())
        self.assertIn("bool DryRun { get; init; } = true", "\n".join(extra))
        declaration, _ = generator.param_spec(field, "PreviewRequest", [], set())
        self.assertEqual("bool dryRun = true", declaration)
        self.assertEqual('"a\\\"b"', generator.field_default({"default": 'a"b'}, "string"))
        self.assertEqual("3", generator.field_default({"default": 3}, "int"))
        self.assertEqual("long", generator.csharp_type({"type": "integer", "name": "Int64"}, "Result", "bytes", 0, [], set()))

    def test_partial_viewmodel_includes_commands_from_each_responsibility(self):
        gallery = ui_tree.parse_vm("GalleryPageViewModel")
        self.assertGreater(len(gallery["files"]), 1)
        self.assertTrue({"GenerateCommand", "AddRootCommand", "ClearSearchCommand"}.issubset(gallery["commands"]))
        release = ui_tree.parse_vm("ReleasePanelViewModel")
        self.assertGreater(len(release["files"]), 1)
        self.assertTrue({"BuildCommand", "UploadCommand", "PullCommand", "ClearLogCommand"}.issubset(release["commands"]))
