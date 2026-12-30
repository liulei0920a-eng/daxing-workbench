import importlib.util
import subprocess
import sys
from pathlib import Path
import tempfile
import re
import unittest
import json

source=Path(__file__).resolve().parents[2]/"market/registry.py"
spec=importlib.util.spec_from_file_location("registry",source)
registry=importlib.util.module_from_spec(spec)
spec.loader.exec_module(registry)


class RegistryTests(unittest.TestCase):
    def test_downloadable_skill_example_is_a_valid_submission(self):
        doc = (source.parents[1] / "skills/daxing-plugin-dev/SKILL.md").read_text(encoding="utf-8")
        examples = re.findall(r"```json\n(.*?)\n```", doc, re.S)
        example, = [entry for entry in examples if json.loads(entry)["api"]==1]
        for entry in examples:
            registry.validate(json.loads(entry))
        with tempfile.TemporaryDirectory() as d:
            proposal = Path(d)
            (proposal / "community").mkdir()
            (proposal / "community/mylogin.title-20.json").write_text(example, encoding="utf-8")
            package, = registry.check(proposal)
            self.assertEqual(package["action"], "text.check")
            self.assertEqual(package["limit"], 20)

    def test_ownership_and_versions(self):
        with tempfile.TemporaryDirectory() as d:
            root=Path(d)
            (root/"community").mkdir()
            original=registry.catalog(source.parent)
            for k,item in original.items():
                (root/"community"/(k+".json")).write_text(json.dumps(item),encoding="utf-8")
            p=original["sample.short-title"]
            dest=root/"community/sample.short-title.json"
            dest.write_text(json.dumps(p|{"limit":8}),encoding="utf-8")
            with self.assertRaises(ValueError):
                registry.check(root,source.parent,"sample")
            dest.write_text(json.dumps(p|{"version":"1.0.1"}),encoding="utf-8")
            with self.assertRaises(ValueError):
                registry.check(root,source.parent,"thirdparty")
            self.assertEqual(len(original),len(registry.check(root,source.parent,"sample")))

    def test_rejects_unknown_actions_and_extra_fields(self):
        p=registry.catalog(source.parent)["sample.short-title"]
        for bad in [dict(action="native"),dict(action="release.build"),dict(id="daxing.fake"),
                    dict(limit=True),dict(permission="business.get"),dict(assembly="a.dll"),
                    dict(api=2),dict(id="../test"),dict(name="a\u202eb")]:
            with self.assertRaises(ValueError):
                registry.validate(p|bad)

    def test_duplicate_fields_rejected(self):
        with self.assertRaises(ValueError):
            registry.unique([("a",1),("a",2)])

    def test_form_templates_match_skill_and_reject_unsafe_or_incomplete_rules(self):
        doc=(source.parents[1]/"skills/daxing-plugin-dev/SKILL.md").read_text(encoding="utf-8")
        examples=[json.loads(entry) for entry in re.findall(r"```json\n(.*?)\n```",doc,re.S)]
        for name in ("profit","stock"):
            tool=registry.validate_file(source.parent/"templates"/(name+".json"))
            self.assertIn(tool,examples)
            form=tool["form"]
            for bad in (dict(op="shell"),dict(right="future"),dict(command="run"),dict(key="bad.key"),
                        dict(left=None),dict(when="1")):
                steps=[form["steps"][0]|bad,*form["steps"][1:]]
                with self.assertRaises(ValueError):
                    registry.validate(tool|{"form":form|{"steps":steps}})
            for bad in ({"fields":[]},{"steps":[None]},{"steps":form["steps"]*20},{"rpc":"business.get"}):
                with self.assertRaises(ValueError):
                    registry.validate(tool|{"form":form|bad})

    def test_capabilities_describe_all_templates(self):
        caps=json.loads(subprocess.check_output([sys.executable,"-I",str(source),"capabilities"]))
        for api in ("api1","api2"):
            protocol=caps[api]
            for name in protocol["templates"]:
                tool=registry.validate_file(source.parent/"templates"/(name+".json"))
                self.assertEqual(protocol["permissions"][tool["action"]],tool["permission"])
                if "form" in tool:
                    for step in tool["form"]["steps"]:
                        self.assertIn(step["op"],protocol["operators"])
