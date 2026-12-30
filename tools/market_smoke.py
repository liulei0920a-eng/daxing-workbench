"""Black-box checks. Never use the production data directory or scheduler."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile


def live(core):
    from core_smoke import Backend
    from unittest.mock import patch
    with tempfile.TemporaryDirectory(prefix="market-live-") as tmp, patch.dict(os.environ,
            DXB_DATA_DIR=tmp, DXB_CACHE_DIR=str(Path(tmp)/"cache"), DXB_SCHEDULER_TEST="1",
            DXB_TEST_FULL="0", DXB_SAFE_MODE="0", DXB_DEV_PLUGINS="0"):
        backend = Backend(str(core.resolve()), isolated=False)
        try:
            for op in ("install", "disable", "enable", "remove", "install"):
                args = dict(id="daxing.gallery",operation=op,digest="")
                args["digest"] = backend.call(1,"plugin.plan",args)["result"]["digest"]
                assert "result" in backend.call(2,"plugin.apply",args)
                event, data = backend.wait_job(timeout=15)
                assert event=="job.done", (event, data.get("error"))
                reply=backend.call(3,"gallery.get")
                assert bool(reply.get("error")) == (op in ("disable","remove")), op
            ai_args = dict(id="daxing.ai",operation="install",digest="")
            ai_args["digest"] = backend.call(1,"plugin.plan",ai_args)["result"]["digest"]
            assert "error" in backend.call(2,"ai.get")
            assert "error" in backend.call(2,"checkin.get")
            preview=backend.call(3,"plugin.aiModels",{"key":""})
            assert "result" in preview and "job" in preview["result"], preview
            event, data = backend.wait_job(timeout=10)
            assert event=="job.failed", (event, data.get("error"))
            assert "result" in backend.call(4,"plugin.apply",ai_args)
            event, data = backend.wait_job(timeout=15)
            assert event=="job.done", (event, data.get("error"))
            saved=backend.call(5,"ai.save",{"key":"sk-smoke-123","chat_model":"smoke-chat","image_model":"smoke-image","video_model":"smoke-video"})
            assert saved.get("result",{}).get("key_set") is True and "sk-smoke-123" not in json.dumps(saved)
            sr=saved.get("result",{})
            assert sr.get("chat_model")=="smoke-chat" and sr.get("image_model")=="smoke-image" and sr.get("video_model")=="smoke-video", sr
            loaded=backend.call(6,"ai.get")
            assert loaded.get("result",{}).get("key_set") is True and "sk-smoke-123" not in json.dumps(loaded)
            lr=loaded.get("result",{})
            assert lr.get("chat_model")=="smoke-chat" and lr.get("image_model")=="smoke-image" and lr.get("video_model")=="smoke-video", lr
            embedded=backend.call(7,"checkin.get")
            assert "result" in embedded, embedded
        finally:
            backend.close()
        print("PASS live RPC gating, reactivation and reinstall without restarting backend")


def check(core, catalog=None, native=None):
    live(core)
    with tempfile.TemporaryDirectory(prefix="market-") as tmp:
        env=dict(os.environ, DXB_DATA_DIR=tmp, DXB_CACHE_DIR=str(Path(tmp)/"cache"),
                 DXB_SCHEDULER_TEST="1",DXB_TEST_FULL="0",DXB_SAFE_MODE="0",DXB_DEV_PLUGINS="0")
        def call(method, fail=False, **params):
            proc = subprocess.run([core,"--mode","call","--method",method,"--params",json.dumps(params)],
                                  env=env,capture_output=True,timeout=30)
            if fail:
                assert proc.returncode!=0, method
                return
            assert proc.returncode==0,(method,proc.stdout[-500:],proc.stderr[-500:])
            return json.loads(proc.stdout)["result"]

        def listing():
            return {p["package"]["id"]:p for p in call("market.list")["items"]}

        def apply(id,operation):
            args=dict(id=id,operation=operation,digest="")
            args["digest"]=call("plugin.plan",**args)["digest"]
            return call("plugin.apply",**args)

        assert not any(p["installed"] for p in listing().values())
        doc = dict(id="demo.local", version="1.0.0", name="标题检查", category="商品", description="最多 28 字",
                   author="作者", api=1, action="text.check", permission="text.input", limit=28)
        key = "local:" + doc["id"]
        def inspect(plugin):
            source = json.dumps(plugin)
            return dict(json=source, digest=call("plugin.inspectLocal", json=source)["digest"])
        draft = inspect(doc)
        lines = call("plugin.previewLocal", **draft, text="字"*28+"\n"+"字"*29)["lines"]
        assert "通过" in lines[0] and "超过" in lines[1] and key not in listing()
        call("plugin.importLocal", fail=True, json=draft["json"]+" ", digest=draft["digest"])
        call("plugin.importLocal", **draft)
        call("plugin.importLocal", fail=True, **inspect(doc))
        call("plugin.importLocal", fail=True, **inspect(doc | dict(limit=32)))
        call("plugin.importLocal", **inspect(doc | dict(limit=32, version="1.1.0")))
        assert listing()[key]["previous"]=="1.0.0"
        apply(key,"rollback")
        item = listing()[key]
        assert item["package"]["version"]=="1.0.0"
        invoke = dict(id=key, digest=item["digest"],text="短袖 短袖")
        apply(key,"disable")
        call("plugin.invoke", fail=True, **invoke)
        apply(key,"enable")
        assert "重复词" in call("plugin.invoke", **invoke)["lines"][0]
        apply(key,"remove")
        assert key not in listing()
        print("PASS personal import, preview, restart, version checks, rollback, disable and uninstall")
        templates = Path(__file__).resolve().parents[1]/"market/templates"
        for name, expected in [("profit", ["25.00 元","25.00%"]), ("stock", ["4.00 件"])]:
            form = json.loads((templates/(name+".json")).read_text(encoding="utf-8"))
            draft=inspect(form)
            fields={f["key"]:f["value"] for f in form["form"]["fields"]}
            trial=call("plugin.previewLocal",**draft,text=json.dumps(fields))
            assert all(x in " ".join(trial["lines"]) for x in expected), trial
            if name=="profit":
                call("plugin.previewLocal",fail=True,**draft,text=json.dumps(fields|{"price":"0"}))
            call("plugin.importLocal",**draft)
            key="local:"+form["id"]
            invocation = dict(id=key,digest=listing()[key]["digest"],text=json.dumps(fields))
            assert call("plugin.invoke",**invocation)==trial
            if name=="profit":
                import sqlite3
                lookup=dict(id=key,digest=invocation["digest"],code="TEST-1")
                call("business.lookupForTool",fail=True,includeCost=True,**lookup)
                apply("daxing.business","install")
                call("business.get")
                db=sqlite3.connect(Path(tmp)/"business/business.db")
                db.executescript("""
                    INSERT INTO dxb_products VALUES('p','t','TEST','演示商品',0);
                    INSERT INTO dxb_skus VALUES('s','t','p','TEST-1','蓝色','{}',0);
                    INSERT INTO dxb_sku_costs VALUES('c','t','s',NULL,'CNY',60000000,8000000,2000000,0,'2020-01-01','');
                    INSERT INTO dxb_sku_costs VALUES('f','t','s',NULL,'CNY',99000000,0,0,0,'2099-01-01','');
                """)
                db.close()
                info=call("business.lookupForTool",includeCost=False,**lookup)
                assert info["product"]=="演示商品" and info["sku"]=="蓝色"
                assert all(info.get(k) is None for k in ("cost","shipping","packing","currency"))
                cost=call("business.lookupForTool",includeCost=True,**lookup)
                assert [cost[k] for k in ("cost","shipping","packing","currency")]==[60,8,2,"CNY"]
                product=lookup|dict(code="NEW",name="新商品")
                assert call("business.addForTool",**product)["code"]=="NEW"
                call("business.addForTool",fail=True,**product)
                apply(key,"disable")
                call("business.addForTool",fail=True,**(product|dict(code="OTHER")))
                call("business.lookupForTool",fail=True,includeCost=True,**lookup)
                apply(key,"enable")
                apply("daxing.business","remove")
                print("PASS SKU selection, separate cost lookup, future prices excluded and disabled plugin denied")
                call("plugin.records",operation="save",input=invocation["text"],id=key,digest=invocation["digest"])
                original=dict(id=key,digest=invocation["digest"])
                call("plugin.records",operation="defaults",input=invocation["text"],**original)
                call("plugin.importLocal",**inspect(form|{"version":"1.0.1"}))
                call("plugin.records",fail=True,operation="list",**original)
                changed=dict(id=key,digest=listing()[key]["digest"])
                call("plugin.records",operation="defaults",input=json.dumps(fields|{"price":"90"}),**changed)
                apply(key,"rollback")
                snapshot=call("plugin.records",operation="list",**original)
                assert len(snapshot["rows"])==1 and len(snapshot["defaults"])==2
                assert next(row for row in snapshot["defaults"] if row["digest"]==original["digest"])["input"]==invocation["text"]
                path,=(Path(tmp)/"plugin-data").glob("*.json")
                broken=json.loads(path.read_text())
                broken["rows"][0]["input"]="[]"
                path.write_text(json.dumps(broken))
                call("plugin.records",fail=True,operation="list",id=key,digest=invocation["digest"])
                assert call("plugin.invoke",**invocation)==trial
                apply(key,"purge")
                assert not path.exists()
                continue
            apply(key,"remove")
        print("PASS formula preview, install, profit, zero divisor and stock")
        tools = Path(tmp)/"extensions"
        # Simulate a clean upgrade without the recovery backup created by the SKU test.
        (tools/"state.json").unlink()
        (tools/"state.json.bak").unlink(missing_ok=True)
        legacy=Path(tmp)/"ui_menu.json"
        legacy.write_text("{}",encoding="utf-8")
        view=call("market.list")
        assert view["migration"] and sum(p["enabled"] for p in view["items"])==0
        assert not any(p["installed"] for p in view["items"]) and sum(1 for p in view["items"] if p["package"]["action"]=="native")==9
        call("plugin.apply",id="",operation="acceptMigration",digest="")
        assert not call("market.list")["migration"] and legacy.read_text()=="{}"
        print("PASS legacy profile migration and menu preservation")
        import shutil
        shutil.rmtree(tools)
        legacy.unlink()
        assert not any(p["installed"] for p in listing().values())
        call("release.info",fail=True)
        call("gallery.get",fail=True)
        call("business.get",fail=True)
        if catalog:
            call("market.refresh",location=str(catalog.resolve()))
            id="sample.short-title"
            apply(id,"install")
        else:
            title=json.loads((Path(__file__).resolve().parents[1]/"market/templates/title.json").read_text(encoding="utf-8"))
            call("plugin.importLocal",**inspect(title))
            id="local:"+title["id"]
        args=dict(id=id,digest=listing()[id]["digest"],text="hello hello")
        assert "重复词" in call("plugin.invoke",**args)["lines"][0]
        apply(id,"disable")
        call("plugin.invoke",fail=True,**args)
        apply(id,"enable")
        apply(id,"remove")
        call("plugin.invoke",fail=True,**args)
        for key in ["gallery","imagebatch","docs","business","shop","xiumi","ai","release","toolbox"]:
            apply("daxing."+key,"install")
        assert len([1 for p in listing().values() if p["enabled"]])==9
        local_list=call("business.localData")
        assert local_list["total"]==13 and len(local_list["items"])==13, local_list
        saved_local=call("business.saveLocalData",key="theme")
        assert saved_local["saved"]>=1 and saved_local["pending"]>=1, saved_local
        after_local=call("business.localData")
        assert any(i["key"]=="theme" and i["saved"] and i["upToDate"] for i in after_local["items"]), after_local
        assert call("business.get")["localDatasets"]>=1
        print("PASS local data structures saved to business database")
        bundled=listing()["daxing.imagebatch"]["package"]["version"]
        if native:
            location=str(native.resolve())
            plan=call("plugin.inspectNative",location=location)
            call("plugin.stageNative",location=location,digest=plan["digest"])
            batch="daxing.imagebatch"
            staged=listing()[batch]
            assert staged["previous"] and staged["package"]["version"] in plan["summary"]
            assert staged["package"]["version"]!=bundled
            apply(batch,"rollback")
            assert listing()[batch]["package"]["version"]!=staged["package"]["version"]
            print("PASS official imagebatch signed replacement and rollback",staged["package"]["version"])
        call("gallery.get")
        call("business.get")
        db=Path(tmp)/"business/business.db"
        assert db.exists()
        apply("daxing.business","remove")
        assert db.exists()
        call("business.get",fail=True)
        apply("daxing.gallery","disable")
        call("gallery.get",fail=True)
        env["DXB_SAFE_MODE"]="1"
        assert not any(p["enabled"] for p in listing().values())
        print("PASS empty workspace, install, invoke, disable, enable, remove, native module gates, data retention and safe mode")


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("core",type=Path)
    parser.add_argument("--catalog",type=Path)
    parser.add_argument("--native",type=Path)
    args=parser.parse_args()
    check(args.core,args.catalog,args.native)
