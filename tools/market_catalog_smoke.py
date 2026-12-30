"""Exercise the offline registry and a throwaway minimal client with the same test key."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def exercise(root):
    with tempfile.TemporaryDirectory(prefix="dx-catalog-") as temp:
        tmp=Path(temp)
        env=dict(os.environ, DXB_DATA_DIR=str(tmp/"data"), DXB_CACHE_DIR=str(tmp/"cache"),
                 DXB_SCHEDULER_TEST="1", DXB_TEST_FULL="0", DXB_SAFE_MODE="0", DXB_DEV_PLUGINS="0")
        def run(*args):
            subprocess.run(args,cwd=tmp,check=True,timeout=150,env=env)

        # Only the disposable build trusts the test key. Never modify a production resource.
        for f in ("Directory.Build.props","version.json","global.json"):
            shutil.copy(ROOT/f,tmp/f)
        for folder in ("DxCore","DxRuntime","Shared"):
            shutil.copytree(ROOT/"src"/folder,tmp/"src"/folder,
                            ignore=shutil.ignore_patterns("bin","obj","*.onnx","*.user"))
        market=tmp/"market"
        shutil.copytree(ROOT/"market/packages",market/"packages")
        shutil.copy(ROOT/"market/native.pub",market)
        shutil.copy(root/"registry.py",market)
        (market/"community").mkdir()
        shutil.copy(root/"templates/title.json",market/"community/mytools.title-28.json")
        doc=json.loads((root/"templates/profit.json").read_text(encoding="utf-8"))
        key=tmp/"test.key"
        run("openssl","genrsa","-out",key,"2048")
        run("openssl","rsa","-in",key,"-pubout","-out",market/"trust.pub")
        run("dotnet","build","src/DxCore/DxCore.csproj","-p:DxMinimal=true","--artifacts-path","artifacts","-v","quiet")
        core=tmp/"artifacts/bin/DxCore/debug"/("DxCore.exe" if os.name=="nt" else "DxCore")
        def call(method,fail=False,**params):
            proc=subprocess.run([core,"--mode","call","--method",method,"--params",json.dumps(params)],
                                cwd=tmp,env=env,capture_output=True,timeout=30)
            if fail:
                assert proc.returncode!=0,method
                return
            assert proc.returncode==0,(method,proc.stdout[-500:],proc.stderr[-500:])
            return json.loads(proc.stdout)["result"]

        def publish(rev,revoked=()):
            (market/"community/mytools.profit.json").write_text(json.dumps(doc),encoding="utf-8")
            (market/"revoked.json").write_text(json.dumps(revoked),encoding="utf-8")
            run(sys.executable,"-I",market/"registry.py","release","--key",key,"--revision",str(rev))
            run(sys.executable,"-I",market/"registry.py","audit")
            if rev==1:
                prior=call("market.refresh",location=str(market/"dist/catalog.json"))
                assert not any(item["package"]["api"]==2 for item in prior["items"])
            call("market.refresh",location=str(market/"dist/catalog-v2.json"))

        def apply(operation):
            req=dict(id=doc["id"],operation=operation,digest="")
            req["digest"]=call("plugin.plan",**req)["digest"]
            call("plugin.apply",**req)

        def item():
            return next(x for x in call("market.list")["items"] if x["package"]["id"]==doc["id"])

        publish(1)
        apply("install")
        digest=item()["digest"]
        inputs={field["key"]:field["value"] for field in doc["form"]["fields"]}
        args=dict(id=doc["id"],digest=digest,text=json.dumps(inputs))
        assert "25.00%" in call("plugin.invoke",**args)["lines"][-1]
        doc["version"]="1.1.0"
        publish(2)
        apply("update")
        assert item()["package"]["version"]=="1.1.0"
        apply("rollback")
        assert item()["digest"]==digest
        publish(3,[digest])
        assert item()["revoked"]
        call("plugin.invoke",fail=True,**args)
        call("market.refresh",fail=True,location=str(market/"dist/catalog.json"))
        print("PASS Python dual catalogs, minimal .NET client, install, calculation, upgrade, rollback, revocation and downgrade refusal")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--registry",type=Path,default=ROOT/"market")
    exercise(parser.parse_args().registry.resolve())
