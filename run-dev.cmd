@echo off
setlocal
cd /d "%~dp0"
if not defined DXB_PYTHON set "DXB_PYTHON=python"
"%DXB_PYTHON%" tools\dev.py build
if errorlevel 1 exit /b %errorlevel%
"%DXB_PYTHON%" tools\dev.py run
exit /b %errorlevel%
