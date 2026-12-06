Unicode true
RequestExecutionLevel user
SetCompressor zlib

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"

!ifndef AppBinary
  !define AppBinary "..\..\workflow-desk-package\WorkflowDesk.exe"
!endif
!ifndef WebViewBootstrapper
  !define WebViewBootstrapper "..\..\workflow-desk-install-tools\MicrosoftEdgeWebview2Setup.exe"
!endif
!ifndef SetupOutput
  !define SetupOutput "..\..\workflow-desk-install-package\WorkflowDesk-Setup.exe"
!endif
!define AppName "AI 创作台"
!define AppVersion "1.7.1"
!define InstallKey "Software\WorkflowDesk"
!define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\WorkflowDesk"
!define RuntimeKey "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"

Name "${AppName}"
OutFile "${SetupOutput}"
InstallDir "$LOCALAPPDATA\Programs\WorkflowDesk"
InstallDirRegKey HKCU "${InstallKey}" "InstallDir"
ShowInstDetails show
BrandingText "${AppName}"
VIProductVersion "1.7.1.0"
VIAddVersionKey /LANG=2052 "FileDescription" "AI 创作台 Windows 安装程序"
VIAddVersionKey /LANG=2052 "ProductName" "${AppName}"
VIAddVersionKey /LANG=2052 "FileVersion" "${AppVersion}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${AppVersion}"

!define MUI_ICON "..\Guangxu.ico"
!define MUI_UNICON "..\Guangxu.ico"
!define MUI_WELCOMEPAGE_TITLE "安装 AI 创作台"
!define MUI_WELCOMEPAGE_TEXT "安装后，AI 创作台会识别本机的 ComfyUI 安装、工作流、模型、素材和产物目录。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\WorkflowDesk.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 AI 创作台并识别本机内容"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Function .onInit
  SetShellVarContext current
  SetRegView 64
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "AI 创作台需要 64 位 Windows 10 或更新的版本。" /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
FunctionEnd

Function FindWebView2
  StrCpy $2 0
  SetRegView 64
  ReadRegStr $0 HKCU "${RuntimeKey}" "pv"
  ReadRegStr $1 HKLM "${RuntimeKey}" "pv"
  ${If} $0 != ""
  ${AndIf} $0 != "0.0.0.0"
    StrCpy $2 1
  ${EndIf}
  ${If} $1 != ""
  ${AndIf} $1 != "0.0.0.0"
    StrCpy $2 1
  ${EndIf}
  SetRegView 32
  ReadRegStr $0 HKLM "${RuntimeKey}" "pv"
  ReadRegStr $1 HKCU "${RuntimeKey}" "pv"
  SetRegView 64
  ${If} $0 != ""
  ${AndIf} $0 != "0.0.0.0"
    StrCpy $2 1
  ${EndIf}
  ${If} $1 != ""
  ${AndIf} $1 != "0.0.0.0"
    StrCpy $2 1
  ${EndIf}
FunctionEnd

Section "AI 创作台和开始菜单快捷方式"
  SectionIn RO
  Call FindWebView2
  ${If} $2 == 0
    DetailPrint "正在安装 Microsoft WebView2"
    InitPluginsDir
    SetOutPath "$PLUGINSDIR"
    File /oname=MicrosoftEdgeWebview2Setup.exe "${WebViewBootstrapper}"
    ExecWait '"$PLUGINSDIR\MicrosoftEdgeWebview2Setup.exe" /silent /install' $0
    Call FindWebView2
    ${If} $2 == 0
      MessageBox MB_ICONSTOP "未能安装 WebView2。请确认能连接 Microsoft 后重试。" /SD IDOK
      SetErrorLevel 3
      Quit
    ${EndIf}
  ${EndIf}
  ReadRegStr $3 HKCU "${UninstallKey}" "DisplayName"
  ReadRegStr $4 HKCU "${InstallKey}" "InstallDir"
  ReadRegDWORD $5 HKCU "${InstallKey}" "DesktopShortcut"
  SetOutPath "$INSTDIR"
  ClearErrors
  File /oname=WorkflowDesk.exe "${AppBinary}"
  IfErrors 0 installed
    MessageBox MB_ICONSTOP "无法写入 AI 创作台。若旧版正在运行，请先从托盘退出。" /SD IDOK
    SetErrorLevel 4
    Quit
  installed:
  File /oname=Guangxu.ico "..\Guangxu.ico"
  ${If} $3 == "流程台"
  ${OrIf} $3 == "光序台"
    ${If} $4 == $INSTDIR
      Delete "$SMPROGRAMS\$3\$3.lnk"
      RMDir "$SMPROGRAMS\$3"
      ${If} $5 == 1
        Delete "$DESKTOP\$3（已安装）.lnk"
        CreateShortcut "$DESKTOP\AI 创作台（已安装）.lnk" "$INSTDIR\WorkflowDesk.exe" "" "$INSTDIR\Guangxu.ico" 0
      ${EndIf}
    ${EndIf}
  ${EndIf}
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKCU "${InstallKey}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UninstallKey}" "DisplayName" "${AppName}"
  WriteRegStr HKCU "${UninstallKey}" "Publisher" "AI 创作台"
  WriteRegStr HKCU "${UninstallKey}" "DisplayVersion" "${AppVersion}"
  WriteRegStr HKCU "${UninstallKey}" "DisplayIcon" "$INSTDIR\Guangxu.ico"
  WriteRegStr HKCU "${UninstallKey}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UninstallKey}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UninstallKey}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UninstallKey}" "NoModify" 1
  WriteRegDWORD HKCU "${UninstallKey}" "NoRepair" 1
  CreateDirectory "$SMPROGRAMS\AI 创作台"
  CreateShortcut "$SMPROGRAMS\AI 创作台\AI 创作台.lnk" "$INSTDIR\WorkflowDesk.exe" "" "$INSTDIR\Guangxu.ico" 0
SectionEnd

Section /o "桌面快捷方式"
  SetOutPath "$INSTDIR"
  CreateShortcut "$DESKTOP\AI 创作台（已安装）.lnk" "$INSTDIR\WorkflowDesk.exe" "" "$INSTDIR\Guangxu.ico" 0
  WriteRegDWORD HKCU "${InstallKey}" "DesktopShortcut" 1
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 64
  ClearErrors
  Delete "$INSTDIR\WorkflowDesk.exe"
  IfFileExists "$INSTDIR\WorkflowDesk.exe" still_running uninstalled
  still_running:
    MessageBox MB_ICONSTOP "请先从通知区域退出 AI 创作台，再卸载。" /SD IDOK
    SetErrorLevel 4
    Quit
  uninstalled:
  Delete "$SMPROGRAMS\AI 创作台\AI 创作台.lnk"
  RMDir "$SMPROGRAMS\AI 创作台"
  ReadRegDWORD $0 HKCU "${InstallKey}" "DesktopShortcut"
  ${If} $0 == 1
    Delete "$DESKTOP\AI 创作台（已安装）.lnk"
  ${EndIf}
  DeleteRegValue HKCU "${InstallKey}" "DesktopShortcut"
  DeleteRegKey HKCU "${UninstallKey}"
  DeleteRegValue HKCU "${InstallKey}" "InstallDir"
  DeleteRegKey /ifempty HKCU "${InstallKey}"
  Delete "$INSTDIR\Guangxu.ico"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
