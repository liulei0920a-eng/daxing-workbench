"""Isolated, cross-platform verification of ten independently signed module updates."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def main(core, folder):
    files = sorted(folder.glob("*.dxn"))
    assert len(files) == 10
    with tempfile.TemporaryDirectory(prefix="native-trial-") as temp:
        env = dict(os.environ, DXB_DATA_DIR=temp, DXB_CACHE_DIR=str(Path(temp)/"cache"),
                   DXB_SCHEDULER_TEST="1", DXB_SAFE_MODE="0", DXB_TEST_FULL="0", DXB_DEV_PLUGINS="0")

        def call(method, reject=False, **params):
            p = subprocess.run([core,"--mode","call","--method",method,"--params",json.dumps(params)],
                               env=env, capture_output=True, timeout=35)
            if reject:
                assert p.returncode, method
                return
            assert p.returncode == 0, (method,p.stdout[-500:],p.stderr[-500:])
            return json.loads(p.stdout)["result"]

        def apply(id, op):
            args = dict(id=id,operation=op,digest="")
            args["digest"] = call("plugin.plan",**args)["digest"]
            call("plugin.apply",**args)

        def versions():
            return {item["package"]["id"]:item["package"]["version"]
                    for item in call("market.list")["items"] if item["enabled"]}

        invalid = Path(temp)/"invalid.dxn"
        data = json.loads(files[0].read_bytes())
        data["signature"] = ("A" if data["signature"][0] != "A" else "B")+data["signature"][1:]
        invalid.write_text(json.dumps(data),encoding="utf-8")
        targets = {}
        for f in files:
            key, host, version = f.stem.split("-")
            id = "daxing."+key
            apply(id,"install")
            targets[id] = version
            if len(targets)==1:
                call("plugin.inspectNative", reject=True, location=str(invalid))
            location = str(f.resolve())
            digest = call("plugin.inspectNative", location=location)["digest"]
            call("plugin.stageNative", location=location, digest=digest)
            assert versions()[id] == version, key
            print("PASS",id,version,flush=True)
        assert versions() == targets
        # A failed startup should quarantine only the affected plugin.
        marker = Path(temp)/"extensions"/"native"/host/(key+".dxn.starting")
        marker.touch()
        expected = dict(targets)
        expected[id] = host
        assert versions() == expected and not marker.exists()
        for name in targets:
            if name != id:
                apply(name,"rollback")
        assert versions() == dict.fromkeys(targets,host)
        print("PASS invalid signature, recovery after interrupted startup and rollback")


if __name__=="__main__":
    main(Path(sys.argv[1]).resolve(),Path(sys.argv[2]).resolve())
