"""Build one trusted backend assembly and sign a host-specific .dxn update."""
import argparse
import base64
import json
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def encode(data):
    return base64.b64encode(data).decode("ascii")


def build(name, version, private, out):
    host=json.loads((ROOT/"version.json").read_text(encoding="utf-8"))["version"]
    if not re.fullmatch("[a-z]+",name) or not re.fullmatch(r"[0-9]{1,5}(\.[0-9]{1,5}){2}",version):
        raise ValueError("无效模块或版本")
    if tuple(map(int,version.split("."))) <= tuple(map(int,host.split("."))):
        raise ValueError("原生更新版本应高于当前内置版本")
    project=ROOT/"src/Native"/name/("DxTool."+name+".csproj")
    if not project.exists():
        raise ValueError("找不到官方模块")
    with tempfile.TemporaryDirectory() as d:
        subprocess.run(["dotnet","build",str(project),"-c","Release","--artifacts-path",d,
                        "-p:DxPluginVersion="+version],cwd=ROOT,check=True)
        dll=Path(d)/"bin"/("DxTool."+name)/"release"/("DxTool."+name+".dll")
        raw=json.dumps(dict(key=name,host=host,version=version,assembly=encode(dll.read_bytes())),
                       separators=(",",":")).encode()
        sig=Path(d)/"sig"
        subprocess.run(["openssl","dgst","-sha256","-sign",str(private),"-out",str(sig)],input=raw,check=True)
        subprocess.run(["openssl","dgst","-sha256","-verify",str(ROOT/"market/native.pub"),
                        "-signature",str(sig)],input=raw,check=True)
        out.mkdir(exist_ok=True,parents=True)
        target=out/f"{name}-{host}-{version}.dxn"
        with target.open("x",encoding="utf-8") as f:
            json.dump(dict(payload=encode(raw),signature=encode(sig.read_bytes())),f)
        print(target)


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    cli.add_argument("name")
    cli.add_argument("version")
    cli.add_argument("--key",type=Path,required=True)
    cli.add_argument("--out",type=Path,default=ROOT/".work/native")
    args=cli.parse_args()
    build(args.name,args.version,args.key,args.out)
