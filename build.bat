@echo off
REM 打包「大星网络工作台」：Avalonia 界面 + .NET 内核 DxCore（1.9.18 起无 Python 内核）
REM 产物默认在 D:\DxBuild\dist\DxWorkbench（见 tools\workdir.py），不占 C 盘
REM 具体流程在 tools\build.py，这里只是双击入口。
setlocal
cd /d "%~dp0"

set "PY=%~dp0.venv\Scripts\python.exe"
if not exist "%PY%" set "PY=python"

"%PY%" tools\build.py %*
if errorlevel 1 (
    echo.
    echo [失败] 见上面的报错
    pause
    exit /b 1
)

echo.
echo === 构建完成（产物路径见下）===
"%PY%" tools\workdir.py
echo 打代码包：  python tools\make_release.py
echo 打环境包：  python tools\make_env.py
echo 清理产物：  python tools\clean_build.py --all
pause
endlocal
