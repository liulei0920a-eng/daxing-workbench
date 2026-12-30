#!/usr/bin/env python3
"""把个人插件 JSON 或本地原生插件包安装到本机大星网络工作台。

用法（在解压后的 Skill 目录运行，Python 3.9+，只用标准库）：
  python install_plugin.py --check-core
  python install_plugin.py mytools.profit.dxplugin.json
  python install_plugin.py --native my-native-tool.dxn --confirm

脚本只调用本机 DxCore 的公开 RPC（--mode call）：
  plugin.inspectLocal / plugin.importLocal
  plugin.inspectLocalNative / plugin.importLocalNative

不会直接改写 extensions/、plugins/ 或 business 数据文件，也不会自行结束工作台进程。
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path


class HostError(RuntimeError):
    pass


def find_core(explicit=None):
    candidates = []
    if explicit:
        candidates.append(Path(explicit).expanduser())
    env = os.environ.get("DXB_CORE")
    if env:
        candidates.append(Path(env).expanduser())
    if os.name == "nt":
        try:
            import winreg  # type: ignore
            with winreg.OpenKey(
                winreg.HKEY_CURRENT_USER,
                r"Software\Microsoft\Windows\CurrentVersion\Uninstall\DailyCheckin",
            ) as key:
                location, _ = winreg.QueryValueEx(key, "InstallLocation")
                if location:
                    candidates.append(Path(location) / "DxCore.exe")
        except OSError:
            pass
        local = os.environ.get("LOCALAPPDATA")
        if local:
            candidates.append(Path(local) / "Programs" / "DailyCheckin" / "DxCore.exe")
        candidates.append(Path("D:/Apps/DailyCheckin/DxCore.exe"))
        for folder in os.environ.get("PATH", "").split(os.pathsep):
            if folder:
                candidates.append(Path(folder) / "DxCore.exe")
    elif sys.platform == "darwin":
        candidates.extend([
            Path("/Applications/大星网络工作台.app/Contents/MacOS/backend/DxCore"),
            Path.home() / "Applications/大星网络工作台.app/Contents/MacOS/backend/DxCore",
        ])
    found = shutil.which("DxCore")
    if found:
        candidates.append(Path(found))

    for candidate in candidates:
        path = candidate
        if path.is_dir():
            path = path / ("DxCore.exe" if os.name == "nt" else "DxCore")
        if path.is_file():
            return path.resolve()
    raise FileNotFoundError(
        "找不到本机 DxCore。请先安装大星网络工作台，或用 --core <DxCore路径> / 环境变量 DXB_CORE 指定。"
    )


def call(core, method, params):
    with tempfile.TemporaryDirectory(prefix="dx-plugin-install-") as directory:
        params_path = Path(directory) / "params.json"
        params_path.write_text(json.dumps(params, ensure_ascii=False), encoding="utf-8")
        result = subprocess.run(
            [str(core), "--mode", "call", "--method", method, "--params", "@" + str(params_path)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
        )
    stdout = result.stdout.strip()
    if stdout:
        try:
            response = json.loads(stdout)
        except json.JSONDecodeError:
            response = None
    else:
        response = None
    if response is None:
        detail = (result.stderr or stdout or "").strip()
        raise HostError("%s 调用失败（退出码 %s）：%s" % (method, result.returncode, detail[:800]))
    if not response.get("ok"):
        error = response.get("error") or {}
        message = error.get("message") or "宿主返回错误"
        code = error.get("code")
        raise HostError("%s%s" % (message, "（%s）" % code if code else ""))
    if result.returncode != 0:
        raise HostError("%s 退出码异常：%s" % (method, result.returncode))
    return response.get("result")


def read_declarative(path):
    raw = path.read_bytes()
    if not raw:
        raise ValueError("插件文件为空：" + str(path))
    return raw.decode("utf-8-sig")


def print_summary(summary):
    if not summary:
        return
    for line in str(summary).splitlines():
        line = line.strip()
        if line:
            print("  " + line)


def install_declarative(core, path):
    text = read_declarative(path)
    preview = call(core, "plugin.inspectLocal", {"json": text})
    package = preview.get("package") or {}
    print("个人插件预览：%s v%s（%s）" % (
        package.get("name", "未命名"), package.get("version", "?"), package.get("id", "?")))
    print_summary(preview.get("summary"))
    print("摘要：" + str(preview.get("digest", "")))
    try:
        call(core, "plugin.importLocal", {"json": text, "digest": preview.get("digest")})
    except HostError as error:
        if "相同内容已经安装" in str(error) or "已安装相同" in str(error):
            print("相同内容的个人插件已经安装，无需重复导入：%s" % package.get("id", path.stem))
            return 0
        raise
    print("已安装个人插件：%s v%s（%s）" % (
        package.get("name", "未命名"), package.get("version", "?"), package.get("id", "?")))
    print("请重启或启动工作台后查看新插件（命令行导入不会热加载到已打开的窗口）。")
    return 0


def install_native(core, path, confirmed):
    full_path = path.resolve()
    if not full_path.is_file():
        raise FileNotFoundError("找不到原生插件包：" + str(full_path))
    preview = call(core, "plugin.inspectLocalNative", {"path": str(full_path)})
    print("原生插件预览：%s v%s" % (preview.get("name", "?"), preview.get("version", "?")))
    print("  程序集：%s" % preview.get("assembly", "?"))
    print("  权限：%s" % "、".join(preview.get("permissions") or []))
    print_summary(preview.get("summary"))
    print("摘要：" + str(preview.get("digest", "")))
    if not confirmed:
        print("未安装：原生插件需要用户确认权限和风险。请用户明确同意后，加 --confirm 重新运行。")
        return 3
    result = call(core, "plugin.importLocalNative", {
        "path": str(full_path),
        "digest": preview.get("digest"),
        "confirmed": True,
    })
    message = ""
    if isinstance(result, dict):
        message = result.get("message") or ""
    print("已安装原生插件：%s v%s" % (preview.get("name", "?"), preview.get("version", "?")))
    if message:
        print("  " + message)
    print("需要重启工作台后生效。若插件文件被修改，宿主会按信任清单拒绝加载，需要重新导入确认。")
    return 0


def main(argv=None):
    parser = argparse.ArgumentParser(description="调用本机 DxCore 安装大星工作台个人插件或本地原生插件")
    parser.add_argument("plugin", nargs="?", help="个人插件 JSON 文件（.dxplugin.json / .json）")
    parser.add_argument("--native", metavar="PACKAGE", help="本地原生插件包（.dxn / .zip）")
    parser.add_argument("--confirm", action="store_true", help="确认原生插件的权限与风险后安装（必须经用户明确同意）")
    parser.add_argument("--core", help="DxCore.exe / DxCore 路径（默认自动查找本机安装位置）")
    parser.add_argument("--check-core", action="store_true", help="只显示找到的 DxCore 与版本")
    args = parser.parse_args(argv)
    try:
        core = find_core(args.core)
        if args.check_core:
            print("DxCore：" + str(core))
            result = subprocess.run(
                [str(core), "--mode", "version"],
                capture_output=True, text=True, encoding="utf-8", errors="replace",
            )
            output = (result.stdout or result.stderr or "").strip()
            line = output.splitlines()[-1] if output else ""
            try:
                info = json.loads(line)
                print("版本：%s（构建 %s，协议 %s）" % (
                    info.get("version", "?"), info.get("build", "?"), info.get("protocol", "?")))
            except Exception:
                print("版本：" + (line or "未返回"))
            return 0
        if bool(args.plugin) == bool(args.native):
            parser.error("请选择一个个人插件 JSON 文件，或使用 --native <包>")
        if args.confirm and not args.native:
            parser.error("--confirm 只能和 --native 一起使用")
        if args.native:
            return install_native(core, Path(args.native), args.confirm)
        return install_declarative(core, Path(args.plugin))
    except (FileNotFoundError, HostError, ValueError, OSError) as error:
        print("安装失败：" + str(error), file=sys.stderr)
        return 2 if isinstance(error, FileNotFoundError) and "DxCore" in str(error) else 1


if __name__ == "__main__":
    sys.exit(main())