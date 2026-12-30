"""Build Windows installation wizard. Requires NSIS 3, verified dist and environment manifest.
python tools/make_installer.py --nsis C:\\tools\\NSIS\\makensis.exe --manifest environment-manifest.json --archives environment-downloads
--qa uses a separate output folder and isolated registry/shortcuts.
"""
import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import layers
import version
import workdir

def q(value):
    return str(value).replace("$", "$$").replace('"', '$\\"')

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument("--nsis", default=shutil.which("makensis") or "")
    ap.add_argument("--manifest", type=Path, default=workdir.ROOT/"release/setup/environment-manifest.json")
    ap.add_argument("--archives", type=Path, required=True)
    ap.add_argument("--qa", action="store_true")
    ap.add_argument("--defer-signing", action="store_true", help="签名机将对完整发行文件单独签名")
    args=ap.parse_args()
    if not Path(args.nsis).is_file(): ap.error("NSIS 3 compiler not found; specify --nsis")
    dist=workdir.DIST
    info=json.loads((dist/"build_info.json").read_text(encoding="utf-8"))
    if info["version"]!=version.APP_VERSION: ap.error("dist version differs from source")
    manifest=json.loads(args.manifest.read_text(encoding="utf-8"))
    if manifest["env"]!=version.ENV_VERSION: ap.error("environment version differs from source")
    files=set(); env_bytes=0
    for asset in manifest["files"]:
        # --qa 允许空地址：自测时把环境分卷放在 Setup.exe 旁边走离线安装，
        # 正式包必须已由 publish_env.py 回填地址，否则装完下不到环境。
        if not asset.get("url") and not args.qa: ap.error("environment manifest has empty url; run tools/publish_env.py first: "+asset.get("name","?"))
        archive=args.archives/asset["name"]
        with archive.open("rb") as fh: digest=hashlib.file_digest(fh,"sha256").hexdigest()
        if archive.stat().st_size!=asset["size"] or digest!=asset["sha256"]:
            ap.error("environment archive failed SHA256 verification: "+asset["name"])
        with zipfile.ZipFile(archive) as z:
            for entry in z.infolist():
                rel=Path(entry.filename)
                if rel.name.lower() in {"common_old.onnx", "charset_old.json"}:
                    ap.error("public runtime archive contains private OCR assets")
                if not rel.parts or rel.parts[0]!="DailyCheckin" or ".." in rel.parts: ap.error("unsafe archive path")
                if not entry.is_dir():
                    files.add(Path(*rel.parts[1:])); env_bytes+=entry.file_size
    payload=[p for p in sorted(dist.rglob("*")) if p.is_file() and layers.is_code(p.relative_to(dist))]
    required={"DxCore.exe","DxWorkbench.exe","DxWorkbench.dll","DxRuntime.dll","DxWorkbench.UiContracts.dll","build_info.json"}
    if not required.issubset(p.name for p in payload): ap.error("missing application payload")
    out=(workdir.BUILD/"installer-qa") if args.qa else workdir.REL_OUT
    out.mkdir(parents=True,exist_ok=True)
    gen=workdir.BUILD/("installer-qa-generated" if args.qa else "installer-generated")
    gen.mkdir(parents=True,exist_ok=True)
    shutil.copy2(args.manifest,gen/"environment-manifest.json")
    payload_commands=[]
    for p in payload:
        parent=p.relative_to(dist).parent
        target="$INSTDIR" if str(parent)=="." else "$INSTDIR\\"+q(parent)
        payload_commands += ['SetOutPath "'+target+'"', 'File "'+q(p)+'"']
    payload_commands.append('SetOutPath "$INSTDIR"')
    (gen/"payload.nsh").write_text("\n".join(payload_commands)+"\n",encoding="utf-8-sig")
    files.update(p.relative_to(dist) for p in payload)
    dirs=set()
    for rel in files: dirs.update(p for p in rel.parents if str(p)!=".")
    commands=['Delete "$INSTDIR\\'+q(p)+'"' for p in sorted(files)]
    commands+=['RMDir "$INSTDIR\\'+q(p)+'"' for p in sorted(dirs,key=lambda x:len(x.parts),reverse=True)]
    (gen/"uninstall-files.nsh").write_text("\n".join(commands)+"\n",encoding="utf-8-sig")
    icon=next(iter(workdir.ROOT.glob("**/app.ico")),None)
    if not icon: icon=next(iter(workdir.ROOT.glob("**/*.ico")),None)
    if not icon: ap.error("app icon missing")
    exe=out/f"DailyCheckin-{version.APP_VERSION}-Setup.exe"
    setup=workdir.ROOT/"release"/"setup"
    cmd=[str(args.nsis),"/V3",f"/DAPP_VERSION={version.APP_VERSION}",f"/DOUTPUT_EXE={exe}",
         f"/DAPP_ICON={icon}",f"/DSETUP_SOURCE={setup}",f"/DGENERATED_DIR={gen}",
         f"/DENV_SIZE_KB={(env_bytes+1023)//1024}"]
    if args.qa: cmd.append("/DQA_BUILD")
    cmd.append(str(setup/"DailyCheckin.nsi"))
    env={**os.environ,"NSISDIR":str(Path(args.nsis).parent)}
    subprocess.run(cmd,check=True,env=env)
    if exe.stat().st_size>100*1024*1024: raise RuntimeError("installer exceeds Gitee attachment limit")
    if not args.qa:
        import release_manifest
        release_manifest.record(dist, out, "windows", "win-x64", sign=not args.defer_signing)
    print(f"Installer: {exe} ({exe.stat().st_size/1048576:.1f} MiB)",flush=True)
    with exe.open("rb") as fh: print("SHA256:",hashlib.file_digest(fh,"sha256").hexdigest())

if __name__=="__main__": main()
