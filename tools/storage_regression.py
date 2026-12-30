"""Configuration compatibility and transactional storage regression tests (isolated)."""
import argparse,json,os,subprocess,sys,time,queue
from pathlib import Path
from core_smoke import Backend,DEFAULT_EXE
ROOT=Path(__file__).resolve().parent.parent

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe",type=Path,default=DEFAULT_EXE)
    args=parser.parse_args()
    be=Backend(str(args.exe.resolve()))
    sandbox=Path(be.sandbox)
    results=[];seq=0
    def check(name,ok):
        results.append(bool(ok));print(("PASS " if ok else "FAIL ")+name,flush=True)
    def call(method,params=None,error=False):
        nonlocal seq
        seq+=1;r=be.call(seq,method,params,timeout=60)
        if not error and r.get("error"):raise RuntimeError(r["error"])
        return r if error else r.get("result") or {}
    def job(method,params,expect_error=False):
        response=call(method,params,error=True)
        if response.get("error"):
            if expect_error:return response
            raise RuntimeError(response["error"])
        jid=response["result"]["job"];deadline=time.time()+45
        while time.time()<deadline:
            try:e=be.events.get(timeout=1)
            except queue.Empty:continue
            if (e.get("data") or {}).get("job")!=jid:continue
            if e["event"]=="job.done":
                if expect_error:raise AssertionError("Expected failure")
                return e["data"]["result"]
            if e["event"] in ["job.failed","job.cancelled"]:
                if expect_error:return e
                raise RuntimeError(e)
        raise TimeoutError(method)
    try:
        source=sandbox/"export.json"
        payload={"_app":"大星网络工作台","_format":1,"_includes_secrets":True,
            "config":{"enabled":False,"accounts":[{"username":"regression@example.invalid","label":"迁移测试","enabled":True,"password":"fixture-password"}],
            "shop":{"username":"shop-fixture","password":"shop-fixture-secret","keywords":["测试"],"output_dir":"C:/Users/NoSuchProfileForRegression/Desktop/images"},
            "ai":{"key":"fixture-ai-key","output_dir":"C:/Users/NoSuchProfileForRegression/Desktop/ai"},
            "update":{"token":"fixture-gitee-token"},"gallery":{"roots":[r"C:\\Users\\NoSuchProfileForRegression\\Desktop\\images"]}}}
        source.write_text(json.dumps(payload,ensure_ascii=False),encoding="utf-8")
        preview=call("config.previewImport",{"path":str(source)})
        check("format 1 preview counts",preview["accounts"]==1 and preview["keywords"]==1)
        check("preview never returns credentials","fixture-password" not in json.dumps(preview) and "fixture-ai-key" not in json.dumps(preview))
        check("foreign profile paths detected",len(preview["warnings"])>=2)
        imported=call("config.import",{"path":str(source),"fix_paths":True})
        cfg=imported["config"]
        check("password/key/token imported without echo",cfg["accounts"][0]["password_set"] and cfg["ai"]["key_set"] and not cfg["ai"]["key"] and cfg["update"]["token_set"])
        check("foreign paths mapped to current data folder",str(sandbox) in cfg["shop"]["output_dir"] and Path(cfg["shop"]["output_dir"]).is_dir())
        check("gallery root follows output mapping",cfg["gallery"]["roots"][0]==cfg["shop"]["output_dir"])
        before=call("storage.info");data=Path(before["data_dir"])
        raw=json.loads((data/"config.json").read_text(encoding="utf-8"))
        check("credentials encrypted on disk",raw["accounts"][0]["password"]!="fixture-password" and raw["ai"]["key"]!="fixture-ai-key")
        fixture=data/"profiles"/"fixture"/"login-state.txt";fixture.parent.mkdir(parents=True);fixture.write_text("preserve-login",encoding="utf-8")
        cache=Path(before["cache_dir"]);(cache/"update").mkdir(parents=True);(cache/"update"/"package.zip").write_bytes(b"cache fixture")
        moved=sandbox/"moved-data";new_cache=sandbox/"moved-cache"
        changed=job("storage.move",{"data_dir":str(moved),"cache_dir":str(new_cache)})
        check("new storage paths enabled",Path(changed["data_dir"])==moved and Path(changed["cache_dir"])==new_cache)
        copied=json.loads((moved/"config.json").read_text(encoding="utf-8"))
        for section in ["shop","ai"]:
            if "output_dir" in raw.get(section,{}):copied[section]["output_dir"]=raw[section]["output_dir"]
        copied["gallery"]["roots"]=raw["gallery"]["roots"]
        check("configuration preserved apart from relocated output paths",copied==raw)
        check("browser login state preserved",(moved/"profiles/fixture/login-state.txt").read_text(encoding="utf-8")=="preserve-login")
        check("cache migrated",(new_cache/"update/package.zip").read_bytes()==b"cache fixture")
        check("original remains as backup",(data/"config.json").exists() and fixture.exists())
        secret_export=sandbox/"with-secrets.json"
        call("config.export",{"path":str(secret_export),"includeSecrets":True})
        exported=json.loads(secret_export.read_text(encoding="utf-8"))
        check("DPAPI decrypts after relocation",exported["config"]["accounts"][0]["password"]=="fixture-password" and exported["config"]["ai"]["key"]=="fixture-ai-key")
        # Python 过渡内核已下线（1.9.18），这条原来比对 Python 与 .NET 的路径口径，
        # 现在只能验 .NET 自己：迁移后 storage.info 必须指向新目录。
        info_after=call("storage.info")
        check(".NET reports relocated paths after move",
              Path(info_after["data_dir"])==moved and Path(info_after["cache_dir"])==new_cache)
        unrelated=new_cache/"keep-user-file.txt";unrelated.write_text("keep",encoding="utf-8")
        call("storage.clearCache")
        check("cache clear preserves data and unrelated files",not(new_cache/"update").exists() and (moved/"config.json").exists() and unrelated.exists())
        occupied=sandbox/"occupied";occupied.mkdir();(occupied/"user.txt").write_text("do not overwrite",encoding="utf-8")
        job("storage.move",{"data_dir":str(occupied),"cache_dir":str(new_cache)},True)
        check("nonempty target rejected without data loss",(occupied/"user.txt").read_text(encoding="utf-8")=="do not overwrite" and Path(call("storage.info")["data_dir"])==moved)
        job("storage.move",{"data_dir":str(moved),"cache_dir":str(moved)},True)
        check("data cannot be its own cache",Path(call("storage.info")["cache_dir"])==new_cache)
        job("storage.move",{"data_dir":str(moved/"nested"),"cache_dir":str(new_cache)},True)
        check("nested migration rejected",Path(call("storage.info")["data_dir"])==moved)
        payload["_format"]=999;source.write_text(json.dumps(payload),encoding="utf-8")
        check("future export version rejected",call("config.import",{"path":str(source)},True).get("error") is not None)
        payload["_format"]=1;payload["config"]["accounts"]*=2;source.write_text(json.dumps(payload),encoding="utf-8")
        check("duplicate usernames rejected",call("config.previewImport",{"path":str(source)},True).get("error") is not None)
        current=call("config.get")["config"]
        check("output folders inside data follow relocation",Path(current["shop"]["output_dir"]).is_relative_to(moved) and all(Path(x).is_relative_to(moved) for x in current["gallery"]["roots"]))
        job("storage.move",{"data_dir":str(new_cache),"cache_dir":str(sandbox/"cross-cache")},True)
        check("data cannot replace former cache",Path(call("storage.info")["data_dir"])==moved)
        job("storage.move",{"data_dir":str(sandbox/"cross-data"),"cache_dir":str(moved/"cross-cache")},True)
        check("moving cache cannot overlap former data",Path(call("storage.info")["cache_dir"])==new_cache)
        link=sandbox/"linked-parent";outside=sandbox/"ordinary-parent";outside.mkdir()
        link_result=subprocess.run(["cmd","/c","mklink","/J",str(link),str(outside)],capture_output=True)
        if link_result.returncode:raise RuntimeError("Could not create directory junction fixture")
        try:
            job("storage.move",{"data_dir":str(link/"new-data"),"cache_dir":str(new_cache)},True)
            check("linked ancestors rejected before writing",not(outside/"new-data").exists())
        finally:os.rmdir(link)
        safe=sandbox/"without-secrets.json";call("config.export",{"path":str(safe),"includeSecrets":False})
        text=safe.read_text(encoding="utf-8")
        check("default-safe export strips all credentials",all(x not in text for x in ["fixture-password","shop-fixture-secret","fixture-ai-key","fixture-gitee-token"]))
        print(f"{sum(results)}/{len(results)} checks passed")
        return 0 if all(results) else 1
    finally:be.close()

if __name__=="__main__":raise SystemExit(main())
