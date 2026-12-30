"""一条命令打出完整的发布目录：界面 + .NET 内核 + 环境层。

    python tools/build.py                # 全量构建
    python tools/build.py --frontend     # 只重编界面（改 XAML 时用）
    python tools/build.py --core         # 只编 .NET 内核
    python tools/build.py --verify       # 只校验已有产物
    python tools/build.py --clean        # 构建成功后清掉中间产物（保留 dist/ 与 src/**/obj）

1.9.18 起没有 Python 内核了：环境层只剩两件运行时依赖 —— Playwright 的 node 驱动
（从 Microsoft.Playwright 的 NuGet 包里取，版本天然对齐）和验证码模型
（仓库里的 assets/ddddocr/common_old.onnx）。

想快就别删 src/**/obj（几十 MB，却是 dotnet 增量编译的缓存），
clean_build.py 默认已保留，只有 --deep 才清。

产物（默认不在 C 盘，路径见 tools/workdir.py；可用 DXB_WORK 覆盖）：

    D:\\DxBuild\\dist\\DxWorkbench\\
        DxWorkbench.exe        界面（自包含 win-x64 发布，运行时/Avalonia DLL 平铺在发布目录）
        DxCore.exe             .NET 内核（自包含单文件 82MB，含 ONNX/Playwright/SkiaSharp）
        _internal/             环境层：playwright 的 node 驱动 + 验证码模型（约 95MB）
    其余顶层 dll        环境层：界面依赖的 .NET / Avalonia 运行时（约 100MB）
        build_info.json        版本号（更新器校验用）
        get_env.ps1            缺环境层时手动拉一次（安装包会自动处理）

PublishTrimmed 能把 82MB 降到 56MB，但会裁掉 System.Text.Json 的反射元数据，
Playwright / OCR 全部报 NotSupportedException。v1.8.0 已实测确认不可用。

校验不过直接退出码 1，不产出「能装但跑不起来」的包。
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import version  # noqa: E402
import workdir  # noqa: E402
import layers  # noqa: E402

# 产物一律落在 workdir（默认 D 盘），C 盘只留源码
BUILD = workdir.BUILD
DIST = workdir.DIST
FRONT_SRC = ROOT / "src" / "DxWorkbench.App"
FRONT_OUT = workdir.FRONT_OUT
CORE_OUT = workdir.CORE_OUT

FRONTEND_EXE = "DxWorkbench.exe"
CORE_EXE = "DxCore.exe"
# 环境层：1.9.18 起只有这两件（见文件头）。路径必须和 Captcha.cs / Browser.cs 对齐。
ENV_NODE_REL = Path("_internal") / "playwright" / "driver" / ("node.exe" if os.name == "nt" else "node")
ENV_MODEL_REL = Path("_internal") / "ddddocr" / "common_old.onnx"
MODEL_ASSET_DEFAULT = ROOT / "assets" / "ddddocr" / "common_old.onnx"


def model_asset() -> Path:
    """公开源码快照不包含来源待核的 OCR 资产；可用 DXB_OCR_MODEL 指定外部路径。"""
    override = os.environ.get("DXB_OCR_MODEL")
    return Path(override) if override else MODEL_ASSET_DEFAULT


def log(msg: str) -> None:
    print(msg, flush=True)


def find_dotnet() -> str:
    env = os.environ.get("DOTNET_ROOT")
    cands = []
    if env:
        cands.append(Path(env) / "dotnet.exe")
    local = os.environ.get("LOCALAPPDATA")
    if local:
        cands.append(Path(local) / "Microsoft" / "dotnet" / "dotnet.exe")
    for c in cands:
        if c.is_file():
            return str(c)
    found = shutil.which("dotnet")
    if found:
        return found
    sys.exit("找不到 dotnet SDK：请安装 .NET 10 SDK，或设置 DOTNET_ROOT")


def run(cmd, cwd=None, env=None) -> None:
    log("$ " + " ".join(str(c) for c in cmd))
    r = subprocess.run([str(c) for c in cmd], cwd=str(cwd or ROOT), env=env)
    if r.returncode != 0:
        sys.exit(f"命令失败（退出码 {r.returncode}）：{cmd[0]}")


def build_frontend() -> None:
    dotnet = find_dotnet()
    env = {**os.environ, "DOTNET_ROOT": str(Path(dotnet).parent),
           "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
           "DOTNET_NOLOGO": "1"}
    if FRONT_OUT.exists():
        shutil.rmtree(FRONT_OUT)
    log("=== 1/3 编译界面（dotnet publish，自包含 win-x64）===")
    run([dotnet, "publish", FRONT_SRC / "DxWorkbench.App.csproj",
         "-c", "Release", "-r", "win-x64", "--self-contained", "true",
         "-p:PublishSingleFile=false", "-p:DebugType=none",
         "-o", FRONT_OUT], env=env)


def build_core() -> None:
    """编译 .NET 内核：自包含单文件，用户机器不用装 .NET 运行时。

    ONNX Runtime 的 native / Playwright / SkiaSharp 都打进这一个 exe；
    OCR 模型仍留在环境包（_internal/ddddocr），不重复塞进代码包。
    """
    dotnet = find_dotnet()
    env = {**os.environ, "DOTNET_ROOT": str(Path(dotnet).parent),
           "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
           "DOTNET_NOLOGO": "1"}
    if CORE_OUT.exists():
        shutil.rmtree(CORE_OUT)
    log("=== 2/3 编译 .NET 内核（自包含单文件 win-x64）===")
    run([dotnet, "publish", ROOT / "src" / "DxCore" / "DxCore.csproj",
         "-c", "Release", "-r", "win-x64", "--self-contained", "true",
         "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
         "-p:EnableCompressionInSingleFile=true", "-p:DebugType=none",
         "-o", CORE_OUT], env=env)
    if not (CORE_OUT / CORE_EXE).exists():
        sys.exit(f"内核产物缺少 {CORE_EXE}")


def find_playwright_node() -> Path:
    """Playwright 的 node 驱动：取 NuGet 缓存里与 Microsoft.Playwright 同版本的那份。

    以前直接用 Python 环境里的 node.exe（96MB，还跟 .NET 驱动的版本对不上），
    现在用 NuGet 包自带的（82MB，版本天然一致），顺便少 14MB。
    """
    root = Path(os.environ.get("NUGET_PACKAGES")
                or Path.home() / ".nuget" / "packages") / "microsoft.playwright"
    if not root.is_dir():
        sys.exit(f"找不到 Playwright 的 NuGet 包：{root}（先 dotnet restore）")
    rid = "win32_x64" if os.name == "nt" else "linux-x64"
    cands = sorted(root.glob(f"*/.playwright/node/{rid}/node*"),
                   key=lambda p: [int(x) for x in p.parts[-4].split(".") if x.isdigit()] or [0])
    cands = [p for p in cands if p.is_file() and p.suffix in ("", ".exe")]
    if not cands:
        sys.exit(f"{root} 里没有 {rid} 的 node（试过 {root}/*/.playwright/node/{rid}/）")
    return cands[-1]


def stage_env_layer() -> None:
    """把环境层铺进发布目录：node 驱动 + 验证码模型。

    这两个文件不在代码包里（每次发版不变，放环境包更省流量），
    但发布目录必须带着它们，否则本地跑起来浏览器和验证码都用不了。
    """
    log("  -- 环境层（node 驱动 + 验证码模型）--")
    global MODEL_ASSET
    MODEL_ASSET = model_asset()
    node = find_playwright_node()
    dst = DIST / ENV_NODE_REL
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(node, dst)
    log(f"  node    {node} → {ENV_NODE_REL}（{node.stat().st_size / 1048576:.0f}MB）")

    if not MODEL_ASSET.is_file():
        sys.exit(f"缺少验证码模型 {MODEL_ASSET}。公开源码快照不附带该模型，请从合法来源获取后放到该路径，或设置环境变量 DXB_OCR_MODEL 指向模型文件。")
    m = DIST / ENV_MODEL_REL
    m.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(MODEL_ASSET, m)
    log(f"  model   {MODEL_ASSET.name} → {ENV_MODEL_REL}（{MODEL_ASSET.stat().st_size / 1048576:.1f}MB）")


def assemble() -> None:
    log("=== 3/3 组装发布目录 ===")
    if DIST.parent.exists():
        shutil.rmtree(DIST.parent)
    DIST.mkdir(parents=True)
    front_files = list(FRONT_OUT.iterdir())
    if not front_files:
        sys.exit("界面产物是空的，dotnet publish 没跑成功")
    for p in front_files:
        dst = DIST / p.name
        if p.is_dir():
            shutil.copytree(p, dst)
        else:
            shutil.copy2(p, dst)
    # .NET 内核是单文件，但 publish 还会带 .lib / playwright.ps1 这些不需要的东西
    core = CORE_OUT / CORE_EXE
    if not core.exists():
        sys.exit(f"缺少 {CORE_EXE}：先跑 build_core()")
    shutil.copy2(core, DIST / CORE_EXE)
    driver = CORE_OUT / ".playwright" / "package"
    if not (driver / "cli.js").exists():
        sys.exit("缺少 .NET Playwright JS 驱动")
    shutil.copytree(driver, DIST / ".playwright" / "package", dirs_exist_ok=True)
    # 内置提示词模板随代码包走；用户目录的同名模板会覆盖它
    prompts = ROOT / "src" / "DxCore" / "Ai" / "prompts"
    if prompts.is_dir():
        shutil.copytree(prompts, DIST / "prompts", dirs_exist_ok=True)

    stage_env_layer()
    for name in ("get_env.ps1",):
        src = ROOT / "release" / name
        if src.exists():
            shutil.copy2(src, DIST / name)
    (DIST / "build_info.json").write_text(
        json.dumps({"version": version.APP_VERSION, "build": version.APP_BUILD,
                    "name": version.APP_NAME, "ui": "avalonia",
                    "core": "dotnet",
                    # 声明本版代码需要哪个版本的环境包（见 tools/layers.py）
                    "env": version.ENV_VERSION},
                   ensure_ascii=False, indent=2),
        encoding="utf-8")

    # 完整产物也要带环境标记，否则直接运行会显示「未知（老安装）」，
    # 下一次更新还会把已安装的环境当成缺失而重复下载。
    env_files = [p for p in DIST.rglob("*") if p.is_file()
                 and p.name != layers.ENV_INFO and not layers.is_code(p.relative_to(DIST))]
    (DIST / layers.ENV_INFO).write_text(
        json.dumps({"env": version.ENV_VERSION, "files": len(env_files),
                    "bytes": sum(p.stat().st_size for p in env_files),
                    "app": version.APP_NAME},
                   ensure_ascii=False, indent=2), encoding="utf-8")


def verify_update_script() -> str:
    """替换脚本必须纯 ASCII：它要交给 powershell -File 跑，中文注释会直接报错。

    这条守卫是血的教训：1.6.15 的替换脚本里留了中文注释，
    结果那一版的用户根本没法给自己生成升级脚本（UnicodeEncodeError），
    而且要等到别人点升级时才暴露。所以构建时就拦。
    """
    exe = CORE_OUT / CORE_EXE
    if not exe.is_file():
        return f"没有内核 {exe}，没法导出替换脚本"
    ps1 = Path(os.environ.get("TEMP") or ".") / "dx_applyscript_check.ps1"
    try:
        r = subprocess.run([str(exe), "--mode", "applyscript", "--out", str(ps1)],
                           capture_output=True, text=True, encoding="utf-8",
                           errors="replace", timeout=120)
    except Exception as e:
        return f"导出替换脚本失败：{type(e).__name__}: {e}"
    if r.returncode != 0 or not ps1.is_file():
        return "导出替换脚本失败：" + (r.stdout or r.stderr or "").strip()[:300]
    # 内核写盘前已经按 ASCII 编过；这里再确认一次，顺便挡住「文件被别的工具改回 UTF-8」
    try:
        ps1.read_text(encoding="ascii")
    except UnicodeDecodeError as e:
        return f"替换脚本含非 ASCII 字符（多半是中文注释）：{e}"
    return _check_ps1_syntax(ps1)


def _check_ps1_syntax(ps1) -> str:
    """让 PowerShell 自己解析一遍替换脚本，语法错就在构建阶段拦下。

    v1.6.23 的脚本里有一行裸写的 `$env:SystemRoot\\System32\\cmd.exe`，
    PowerShell 把整段当成一个变量名 → ParserError → 整个脚本一行都不执行，
    而用户端的表现只是「点安装没反应」，没有任何报错线索。
    ASCII 守卫查不出这种问题，只有真解析一次才能发现。
    """
    # 直接按系统目录拼 PowerShell 路径（以前借 updater.PS_EXE，那份代码已随 Python 内核下线）
    ps = str(Path(os.environ.get("SystemRoot") or r"C:\Windows") /
             "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe")
    if not Path(ps).is_file():
        return ""  # 没有 PowerShell 的机器上跳过，不阻断构建
    code = (
        "$t=[System.IO.File]::ReadAllText('%s');"
        "$e=$null;"
        "$null=[System.Management.Automation.Language.Parser]::ParseInput($t,[ref]$null,[ref]$e);"
        "if($e -and $e.Count -gt 0){"
        " Write-Output ('line ' + $e[0].Extent.StartLineNumber + ': ' + $e[0].Extent.Text);"
        " Write-Output $e[0].Message; exit 1 }"
    ) % ps1.as_posix()
    try:
        # PowerShell 的报错是本地代码页（GBK）输出的，按 utf-8 解码会直接抛异常
        r = subprocess.run([ps, "-NoProfile", "-NonInteractive", "-Command", code],
                           capture_output=True, text=True, encoding="mbcs",
                           errors="replace", timeout=60)
    except Exception as e:
        return f"替换脚本语法检查没跑起来：{type(e).__name__}: {e}"
    if r.returncode != 0:
        return "替换脚本有 PowerShell 语法错误：" + (r.stdout or r.stderr).strip()[:300]
    return ""


def verify() -> list:
    log("=== 校验发布目录 ===")
    problems = []
    if (DIST / FRONTEND_EXE).exists() is False:
        problems.append(f"缺少界面程序 {FRONTEND_EXE}")
    if (DIST / CORE_EXE).exists() is False:
        problems.append(f"缺少 .NET 内核 {CORE_EXE}")
    if (DIST / "DxRuntime.dll").exists() is False:
        problems.append("缺少原生插件开发契约 DxRuntime.dll")
    if (DIST / "DxWorkbench.UiContracts.dll").exists() is False:
        problems.append("缺少原生 UI 插件开发契约 DxWorkbench.UiContracts.dll")
    for rel in (ENV_NODE_REL, ENV_MODEL_REL):
        if not (DIST / rel).is_file():
            problems.append(f"缺少环境层文件 {rel.as_posix()}（浏览器/验证码会不可用）")
    for rel in (".playwright/package/cli.js", "_internal/playwright/driver/node.exe"):
        if not (DIST / rel).is_file():
            problems.append(f"缺少浏览器驱动 {rel}")
    if not (DIST / "_internal").is_dir():
        problems.append("缺少目录 _internal")
    info = DIST / "build_info.json"
    if not info.exists():
        problems.append("缺少 build_info.json")
    else:
        try:
            built = json.loads(info.read_text(encoding="utf-8"))
            if built.get("version") != version.APP_VERSION:
                problems.append(f"build_info 版本 {built.get('version')} ≠ {version.APP_VERSION}")
            if built.get("env") != version.ENV_VERSION:
                problems.append(f"build_info 环境版本 {built.get('env')} ≠ {version.ENV_VERSION}")
        except Exception as e:
            problems.append(f"build_info.json 解析失败：{e}")

    env_info = DIST / layers.ENV_INFO
    try:
        marker = json.loads(env_info.read_text(encoding="utf-8"))
        if marker.get("env") != version.ENV_VERSION:
            problems.append(f"env_info 环境版本 {marker.get('env')} ≠ {version.ENV_VERSION}")
    except Exception as e:
        problems.append(f"env_info.json 缺失或无法解析：{e}")

    script_problem = verify_update_script()
    if script_problem:
        problems.append(script_problem)
    else:
        log("  [OK] 替换脚本纯 ASCII，无 Python 依赖")

    files = [p for p in DIST.rglob("*") if p.is_file()]
    total = sum(p.stat().st_size for p in files)
    log(f"  文件 {len(files)} 个，解压后 {total / 1048576:.1f}MB")
    for p in sorted(DIST.iterdir())[:12]:
        mark = "/" if p.is_dir() else ""
        log(f"    {p.name}{mark}")
    if problems:
        for p in problems:
            log("  [X] " + p)
    else:
        log(f"  [OK] 结构完整，版本 v{version.APP_VERSION}，界面={FRONTEND_EXE}")
    return problems


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--frontend", action="store_true", help="只编界面")
    ap.add_argument("--core", action="store_true", help="只编 .NET 内核")
    ap.add_argument("--verify", action="store_true", help="只校验")
    ap.add_argument("--clean", action="store_true",
                    help="成功后清掉中间产物（src/**/bin、build/），保留 dist/ 与 src/**/obj")
    args = ap.parse_args()

    log(f"产物目录：{workdir.WORK}（剩余 {workdir.free_gb(workdir.WORK):.1f}GB）")
    free = workdir.free_gb(workdir.WORK)
    if 0 <= free < 6:
        log(f"[!] 空间只剩 {free:.1f}GB，构建可能中途失败；先跑 tools/clean_build.py")

    t0 = time.time()
    if args.verify:
        return 1 if verify() else 0
    only = args.frontend or args.core
    if args.frontend or not only:
        build_frontend()
    if args.core or not only:
        build_core()
    assemble()
    problems = verify()
    log(f"用时 {time.time() - t0:.0f}s")
    if not problems and args.clean:
        import clean_build
        log("=== 清理中间产物（保留 dist）===")
        clean_build.clean(include_dist=False)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
