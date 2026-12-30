Unicode true
RequestExecutionLevel user
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "WinVer.nsh"
!include "x64.nsh"
!ifdef QA_BUILD
 !define APP_NAME "大星网络工作台（安装测试）"
 !define REG_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DailyCheckin-QA"
!else
 !define APP_NAME "大星网络工作台"
 !define REG_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DailyCheckin"
!endif
Name "${APP_NAME}"
OutFile "${OUTPUT_EXE}"
InstallDir "$LOCALAPPDATA\Programs\DailyCheckin"
InstallDirRegKey HKCU "${REG_KEY}" "InstallLocation"
BrandingText "大星网络"
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=2052 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=2052 "FileDescription" "大星网络工作台安装程序"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "大星网络"
!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "欢迎安装 ${APP_NAME}"
!define MUI_WELCOMEPAGE_TEXT "安装程序将引导你完成工作台的安装。$\r$\n$\r$\n你可以选择安装位置和桌面快捷方式。首次安装需联网准备运行组件；已有兼容组件时会自动复用。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\DxWorkbench.exe"
!define MUI_FINISHPAGE_RUN_TEXT "启动工作台"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
Var MenuDir
Var DesktopDir

Function .onInit
 ${IfNot} ${RunningX64}
  MessageBox MB_ICONSTOP "此程序需要 64 位 Windows 10 或更新版本。"
  Abort
 ${EndIf}
 ${IfNot} ${AtLeastWin10}
  MessageBox MB_ICONSTOP "此程序需要 Windows 10 或更新版本。"
  Abort
 ${EndIf}
 SetShellVarContext current
 !ifdef QA_BUILD
  StrCpy $MenuDir "$TEMP\DailyCheckin-QA-Shell\StartMenu"
  StrCpy $DesktopDir "$TEMP\DailyCheckin-QA-Shell\Desktop"
 !else
  StrCpy $MenuDir "$SMPROGRAMS"
  StrCpy $DesktopDir "$DESKTOP"
 !endif
FunctionEnd

Section "工作台程序（必选）" MainSection
 SectionIn RO
 AddSize ${ENV_SIZE_KB}
 InitPluginsDir
 SetOutPath "$PLUGINSDIR"
 File "${SETUP_SOURCE}\prepare_environment.ps1"
 File "${SETUP_SOURCE}\record_install.ps1"
 File "${GENERATED_DIR}\environment-manifest.json"
 DetailPrint "检查安装位置并准备运行组件…"
 nsExec::ExecToLog '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\prepare_environment.ps1" -Destination "$INSTDIR" -WorkDir "$PLUGINSDIR\environment" -Manifest "$PLUGINSDIR\environment-manifest.json" -OfflineDir "$EXEDIR"'
 Pop $0
 StrCmp $0 "0" env_ready
 MessageBox MB_ICONSTOP "未能准备安装。请查看安装详情，检查网络或关闭正在运行的工作台后重试。"
 Abort
 env_ready:
 IfFileExists "$PLUGINSDIR\environment\DailyCheckin\env_info.json" 0 env_copied
 CreateDirectory "$INSTDIR"
 CopyFiles /SILENT "$PLUGINSDIR\environment\DailyCheckin\*.*" "$INSTDIR"
 IfErrors 0 env_copied
 MessageBox MB_ICONSTOP "无法写入运行组件，请检查安装目录的权限与空间。"
 Abort
 env_copied:
 SetOutPath "$INSTDIR"
 File /oname=_uninstall_record.ps1 "${SETUP_SOURCE}\record_install.ps1"
 !include "${GENERATED_DIR}\payload.nsh"
 nsExec::ExecToLog '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\record_install.ps1" -Target "$INSTDIR"'
 Pop $0
 StrCmp $0 "0" record_ok
 MessageBox MB_ICONSTOP "无法保存安装位置，请检查用户目录权限后重试。"
 Abort
 record_ok:
 WriteUninstaller "$INSTDIR\Uninstall.exe"
 CreateDirectory "$MenuDir"
 CreateShortCut "$MenuDir\${APP_NAME}.lnk" "$INSTDIR\DxWorkbench.exe"
 WriteRegStr HKCU "${REG_KEY}" "DisplayName" "${APP_NAME}"
 WriteRegStr HKCU "${REG_KEY}" "DisplayVersion" "${APP_VERSION}"
 WriteRegStr HKCU "${REG_KEY}" "Publisher" "大星网络"
 WriteRegStr HKCU "${REG_KEY}" "InstallLocation" "$INSTDIR"
 WriteRegStr HKCU "${REG_KEY}" "DisplayIcon" "$INSTDIR\DxWorkbench.exe"
 WriteRegStr HKCU "${REG_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
 WriteRegDWORD HKCU "${REG_KEY}" "NoModify" 1
 WriteRegDWORD HKCU "${REG_KEY}" "NoRepair" 1
 WriteRegStr HKCU "${REG_KEY}" "URLInfoAbout" "https://gitee.com/ldaxing/daxing-workbench/releases"
SectionEnd

Section "创建桌面快捷方式" DesktopSection
 CreateDirectory "$DesktopDir"
 CreateShortCut "$DesktopDir\${APP_NAME}.lnk" "$INSTDIR\DxWorkbench.exe"
SectionEnd

Function un.onInit
 SetShellVarContext current
 !ifdef QA_BUILD
  StrCpy $MenuDir "$TEMP\DailyCheckin-QA-Shell\StartMenu"
  StrCpy $DesktopDir "$TEMP\DailyCheckin-QA-Shell\Desktop"
 !else
  StrCpy $MenuDir "$SMPROGRAMS"
  StrCpy $DesktopDir "$DESKTOP"
 !endif
FunctionEnd

Section "Uninstall"
 nsExec::ExecToLog '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\_uninstall_record.ps1" -Target "$INSTDIR" -CheckOnly'
 Pop $0
 StrCmp $0 "0" uninstall_ready
 MessageBox MB_ICONSTOP "请先关闭工作台和正在运行的任务后重试卸载。"
 Abort
 uninstall_ready:
 ReadRegStr $0 HKCU "${REG_KEY}" "InstallLocation"
 StrCmp $0 "$INSTDIR" 0 skip_registration
 DeleteRegKey HKCU "${REG_KEY}"
 Delete "$MenuDir\${APP_NAME}.lnk"
 !ifdef QA_BUILD
  RMDir "$MenuDir"
 !endif
 Delete "$DesktopDir\${APP_NAME}.lnk"
 skip_registration:
 nsExec::ExecToLog '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\_uninstall_record.ps1" -Target "$INSTDIR" -Remove'
 Pop $0
 !include "${GENERATED_DIR}\uninstall-files.nsh"
 Delete "$INSTDIR\_uninstall_record.ps1"
 Delete "$INSTDIR\Uninstall.exe"
 RMDir "$INSTDIR"
SectionEnd
