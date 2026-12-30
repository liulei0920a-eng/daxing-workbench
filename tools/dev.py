"""Cross-platform, isolated framework checks. Run with Python 3.9+ and .NET 10."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
import version


MAC_DOTNET_ROOTS = (
    "/usr/local/share/dotnet",
    "/opt/homebrew/share/dotnet",
    "/opt/homebrew/opt/dotnet@10/libexec",
    "/opt/homebrew/opt/dotnet/libexec",
    "/usr/local/opt/dotnet@10/libexec",
    "/usr/local/opt/dotnet/libexec",
    "/opt/homebrew/bin",
    "/usr/local/bin",
)


def has_dotnet10(dotnet):
    sdk_dir = Path(dotnet).parent / "sdk"
    if not sdk_dir.is_dir():
        return False
    return any(entry.is_dir() and entry.name.split(".", 1)[0] == "10"
               for entry in sdk_dir.iterdir())


def find_dotnet(require_sdk10=False):
    name = "dotnet.exe" if os.name == "nt" else "dotnet"
    roots = [os.environ.get("DOTNET_ROOT", ""),
             str(Path.home() / ".dotnet"),
             str(Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft/dotnet")
             if os.environ.get("LOCALAPPDATA") else ""]
    candidates = []
    for root in roots:
        if root:
            candidate = Path(root) / name
            if candidate.is_file():
                candidates.append(candidate.resolve())
    found = shutil.which("dotnet")
    if found:
        candidates.append(Path(found).resolve())
    if sys.platform == "darwin":
        for root in MAC_DOTNET_ROOTS:
            candidate = Path(root) / name
            if candidate.is_file():
                candidates.append(candidate.resolve())
    if not candidates:
        raise RuntimeError(".NET 10 SDK is required (PATH or DOTNET_ROOT)")
    for candidate in candidates:
        if has_dotnet10(candidate):
            return str(candidate)
    if require_sdk10:
        raise RuntimeError("A .NET 10 SDK is required; found only other SDKs or runtimes")
    return str(candidates[0])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["build", "test", "probe", "plugin-check", "sync-rpc", "verify-release", "run"])
    parser.add_argument("--work", type=Path, default=Path(os.environ.get("DXB_WORK", ROOT / ".work")))
    parser.add_argument("--configuration", choices=["Debug", "Release"], default="Debug")
    parser.add_argument("--manifest", type=Path)
    parser.add_argument("--expect", default="tasks.RunningCount==0")
    args = parser.parse_args()
    work = args.work.expanduser().resolve()
    work.mkdir(parents=True, exist_ok=True)
    dotnet = find_dotnet()
    artifacts = work / "artifacts"
    config = args.configuration.lower()
    core = artifacts / "bin/DxCore" / config / ("DxCore.exe" if os.name == "nt" else "DxCore")
    app = artifacts / "bin/DxWorkbench.App" / config / ("DxWorkbench.exe" if os.name == "nt" else "DxWorkbench")
    env = dict(os.environ, DOTNET_ROOT=str(Path(dotnet).parent), DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DXB_WORK=str(work), DXB_SOURCE_DIR=str(ROOT), DXB_SCHEDULER_TEST="1")

    def run(command, capture=False, timeout=300):
        print("$ " + " ".join(map(str, command)), flush=True)
        result = subprocess.run(list(map(str, command)), cwd=ROOT, env=env, check=True,
                                capture_output=capture, text=True, encoding="utf-8", timeout=timeout)
        return result.stdout if capture else ""

    with tempfile.TemporaryDirectory(prefix="dx-check-", dir=work) as sandbox:
        env.update(DXB_DATA_DIR=str(Path(sandbox) / "data"), DXB_CACHE_DIR=str(Path(sandbox) / "cache"), APPDATA=sandbox)
        if args.action in ("test","probe","sync-rpc","plugin-check"):
            env["DXB_TEST_FULL"] = "1"
        if args.action == "plugin-check":
            env["DXB_DEV_PLUGINS"] = "1"
        options = ["--artifacts-path", artifacts, "-c", args.configuration, "--nologo"]
        if args.action == "build":
            run([dotnet, "build", ROOT / "DxWorkbench.slnx", *options, "-v", "minimal"])
        elif args.action == "test":
            run([dotnet, "test", ROOT / "DxWorkbench.slnx", *options, "-v", "minimal"])
            run([sys.executable, ROOT / "tools/client_smoke.py", "--exe", core])
            run([sys.executable, "-m", "unittest", "discover", "-s", str(ROOT / "tests/python"), "-v"])
        elif args.action == "run":
            if not app.is_file() or not core.is_file(): raise RuntimeError("Run dev.py build first")
            env.update(DXB_BACKEND=str(core), DXB_DATA_DIR=str(work / "dev-data"), DXB_CACHE_DIR=str(work / "dev-cache"))
            run([app], timeout=None)
        elif args.action == "probe":
            if not app.is_file() or not core.is_file():
                raise RuntimeError("Run dev.py build first with the same --work and --configuration")
            env["DXB_BACKEND"] = str(core)
            run([sys.executable, ROOT / "tools/ui_tree.py", "--check", "--out", work / "ui-tree.json"])
            run([sys.executable, ROOT / "tools/ui_verify.py", "--exe", app, "--out", work / "ui-probe.json", "--expect", args.expect])
            probe = json.loads((work / "ui-probe.json").read_text(encoding="utf-8"))
            if probe.get("error") or {p["key"] for p in probe["pages"]} != {"workspace","imagebatch","gallery","shop","ai","xiumi","docs","plugin-pages","tasks","update"}:
                raise RuntimeError("Expected all built-in and marketplace pages")
            schema = json.loads(run([core, "--mode", "schema"], capture=True))
            if schema["total"] != schema["typed"] or schema["total"] < 114:
                raise RuntimeError("Incomplete RPC registration")
            print(f"RPC: {schema['total']} registered; {schema['concreteResponses']} concrete responses; {schema['genericResponses']} generic")
        elif args.action == "sync-rpc":
            schema_path = work / "schema.json"
            schema_path.write_text(run([core, "--mode", "schema"], capture=True), encoding="utf-8")
            run([sys.executable, ROOT / "tools/gen_rpc_proxy.py", "--schema", schema_path])
            run([sys.executable, ROOT / "tools/gen_api_doc.py", "--schema", schema_path])
        elif args.action == "plugin-check":
            if not core.is_file():
                raise RuntimeError("Run dev.py build first")
            plugin_out = work / "plugin-artifacts"
            run([dotnet, "build", ROOT / "plugins-samples/hello-dx/HelloPlugin.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxCorePath=" + str(core.with_name("DxRuntime.dll")), "-v", "minimal", "--nologo"])
            run([dotnet, "build", ROOT / "skills/daxing-plugin-dev/native-template/MyPlugin.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxRuntimePath=" + str(core.with_name("DxRuntime.dll")), "-v", "minimal", "--nologo"])
            ui_contracts = artifacts / "bin/DxWorkbench.UiContracts" / args.configuration / "DxWorkbench.UiContracts.dll"
            if not ui_contracts.is_file():
                raise RuntimeError(f"UI contracts did not build: {ui_contracts}")
            run([dotnet, "build", ROOT / "plugins-samples/hello-ui/HelloUi.Backend.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxRuntimePath=" + str(core.with_name("DxRuntime.dll")), "-v", "minimal", "--nologo"])
            run([dotnet, "build", ROOT / "plugins-samples/hello-ui/HelloUi.Ui.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxUiContractsPath=" + str(ui_contracts), "-v", "minimal", "--nologo"])
            run([dotnet, "build", ROOT / "skills/daxing-plugin-dev/ui-template/MyUi.Backend.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxRuntimePath=" + str(core.with_name("DxRuntime.dll")), "-v", "minimal", "--nologo"])
            run([dotnet, "build", ROOT / "skills/daxing-plugin-dev/ui-template/MyUi.Ui.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxUiContractsPath=" + str(ui_contracts), "-v", "minimal", "--nologo"])
            run([dotnet, "build", ROOT / "plugins-samples/hello-worker/HelloWorker.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxRuntimePath=" + str(core.with_name("DxRuntime.dll")), "-v", "minimal", "--nologo"])
            run([dotnet, "build", ROOT / "skills/daxing-plugin-dev/worker-template/MyWorker.csproj",
                 "--artifacts-path", plugin_out, "-c", args.configuration,
                 "-p:DxRuntimePath=" + str(core.with_name("DxRuntime.dll")), "-v", "minimal", "--nologo"])
            template_dll = plugin_out / "bin/MyPlugin" / config / "MyPlugin.dll"
            assert template_dll.is_file(), f"native template did not build: {template_dll}"
            worker_template = plugin_out / "bin/MyWorker" / config / "MyWorker.dll"
            assert worker_template.is_file(), f"worker template did not build: {worker_template}"
            worker_dll = plugin_out / "bin/HelloWorker" / config / "HelloWorker.dll"
            assert worker_dll.is_file(), f"hello-worker did not build: {worker_dll}"
            for name in ("MyUi.Backend.dll", "MyUi.Ui.dll"):
                assert (plugin_out / "bin" / Path(name).stem / config / name).is_file(), f"ui template did not build: {name}"
            for name in ("HelloUi.Backend.dll", "HelloUi.Ui.dll"):
                assert (plugin_out / "bin" / Path(name).stem / config / name).is_file(), f"hello-ui did not build: {name}"
            target = Path(env["DXB_DATA_DIR"]) / "plugins/hello-dx"
            target.mkdir(parents=True)
            shutil.copy2(plugin_out / "bin/HelloPlugin" / config / "HelloPlugin.dll", target)
            shutil.copy2(ROOT / "plugins-samples/hello-dx/plugin.json", target)
            ui_target = Path(env["DXB_DATA_DIR"]) / "plugins/hello-ui"
            ui_target.mkdir(parents=True)
            shutil.copy2(plugin_out / "bin/HelloUi.Backend" / config / "HelloUi.Backend.dll", ui_target)
            shutil.copy2(plugin_out / "bin/HelloUi.Ui" / config / "HelloUi.Ui.dll", ui_target)
            shutil.copy2(ROOT / "plugins-samples/hello-ui/plugin.json", ui_target)
            worker_target = Path(env["DXB_DATA_DIR"]) / "plugins/hello-worker"
            worker_target.mkdir(parents=True)
            shutil.copy2(worker_dll, worker_target)
            shutil.copy2(ROOT / "plugins-samples/hello-worker/plugin.json", worker_target)
            def call(method, params):
                return json.loads(run([core, "--mode", "call", "--method", method, "--params", json.dumps(params)], capture=True))["result"]
            assert call("hello.echo", {"text": "Agent"})["echo"] == "Agent"
            assert call("sys.plugins", {})["failed"] == 0
            assert call("plugin.pages", {})["count"] == 3
            assert call("hello-ui.echo", {"text": "UI Agent"})["echo"] == "UI Agent"
            ui_list = call("plugin.uiList", {})
            assert ui_list["count"] == 1 and ui_list["plugins"][0]["name"] == "hello-ui"
            assert ui_list["plugins"][0]["uiAssembly"] == "HelloUi.Ui.dll"
            assert call("hello.work", {"steps": 3})["completed"] == 3
            worker_echo = call("hello-worker.echo", {"text": "Worker Agent"})
            assert worker_echo["echo"] == "Worker Agent" and worker_echo["plugin"] == "hello-worker"
            assert worker_echo["hasRead"] is True and worker_echo["hasWrite"] is False
            worker_list = call("hello-worker.list", {})
            assert "total" in worker_list
            assert call("hello-worker.work", {"steps": 3})["completed"] == 3
            audit = Path(env["DXB_DATA_DIR"]) / "plugin-audit.jsonl"
            assert audit.is_file() and "business.list" in audit.read_text(encoding="utf-8")
            # Check the real frontend RPC job lifecycle against the sample plugins.
            env["DXB_TEST_WORKER"] = "1"
            run([sys.executable, ROOT / "tools/client_smoke.py", "--exe", core, "--plugin-data", env["DXB_DATA_DIR"]])
            run([sys.executable, ROOT / "tools/market_smoke.py", core])
            sample = work / "installer-check.dxplugin.json"
            sample.write_text(json.dumps({
                "id": "mytest.installer", "name": "安装脚本回归", "version": "1.0.0",
                "author": "测试", "category": "文本", "description": "验证 install_plugin.py 导入个人插件。",
                "api": 1, "action": "text.count", "permission": "text.input", "limit": 0,
            }, ensure_ascii=False), encoding="utf-8")
            run([sys.executable, ROOT / "skills/daxing-plugin-dev/install_plugin.py",
                 str(sample), "--core", str(core)])
            personal = Path(env["DXB_DATA_DIR"]) / "extensions/personal"
            assert personal.is_dir() and list(personal.glob("*.json")), "install_plugin.py did not create a personal plugin"
            print("Plugin RPC, form/table/steps, native template, installer CLI and long-job completion verified")
        elif args.action == "verify-release":
            if args.manifest is None:
                raise RuntimeError("--manifest <release-manifest.json> is required")
            run([sys.executable, ROOT / "tools/release_manifest.py", "--manifest", args.manifest])
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (RuntimeError, subprocess.SubprocessError, OSError, AssertionError) as error:
        print(f"Check failed: {error}", file=sys.stderr)
        raise SystemExit(1)
