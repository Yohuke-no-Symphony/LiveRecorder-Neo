Unicode true
!include MUI2.nsh
!include LogicLib.nsh
!include x64.nsh

!define PRODUCT "Yohuke Live Recorder"
!define APP "Yohuke.LiveRecorder.Standalone.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Yohuke.LiveRecorder.Standalone"
!define WEBVIEW_KEY "Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
Name "${PRODUCT} ${PRODUCT_VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\Yohuke Live Recorder"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor zlib
VIProductVersion "${FILE_VERSION}"
VIAddVersionKey /LANG=1033 "ProductName" "${PRODUCT}"
VIAddVersionKey /LANG=1033 "FileDescription" "Yohuke Live Recorder Setup"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Yohuke no Symphony"
VIAddVersionKey /LANG=1033 "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey /LANG=1033 "FileVersion" "${FILE_VERSION}"
!define MUI_ABORTWARNING
!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP}"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"
LangString NeedX64 ${LANG_SIMPCHINESE} "此安装程序需要 64 位 Windows。"
LangString NeedX64 ${LANG_ENGLISH} "This installer requires 64-bit Windows."
LangString CloseApp ${LANG_SIMPCHINESE} "请退出 Yohuke Live Recorder，再运行安装或卸载程序。"
LangString CloseApp ${LANG_ENGLISH} "Quit Yohuke Live Recorder before installing or uninstalling."
LangString RuntimeFailed ${LANG_SIMPCHINESE} "Microsoft WebView2 离线安装未成功。请检查安装权限后重试。"
LangString RuntimeFailed ${LANG_ENGLISH} "Microsoft WebView2 could not be installed. Check install permissions and try again."
LangString UpgradeFailed ${LANG_SIMPCHINESE} "移除旧版本失败。请关闭正在使用应用文件的程序后重试。"
LangString UpgradeFailed ${LANG_ENGLISH} "The previous version could not be removed. Close programs using its files and retry."

Function .onInit
    ${IfNot} ${RunningX64}
        MessageBox MB_OK|MB_ICONSTOP "$(NeedX64)" /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
    SetRegView 64
FunctionEnd

Function DetectWebView
    SetRegView 32
    ReadRegStr $0 HKLM "${WEBVIEW_KEY}" "pv"
    SetRegView 64
    ${If} $0 == ""
    ${OrIf} $0 == "0.0.0.0"
        ReadRegStr $0 HKCU "${WEBVIEW_KEY}" "pv"
    ${EndIf}
FunctionEnd

!macro CheckClosed DIRECTORY
    ${If} ${FileExists} "${DIRECTORY}\${APP}"
        ClearErrors
        FileOpen $1 "${DIRECTORY}\${APP}" a
        ${If} ${Errors}
            MessageBox MB_OK|MB_ICONSTOP "$(CloseApp)" /SD IDOK
            SetErrorLevel 1
            Abort
        ${EndIf}
        FileClose $1
    ${EndIf}
!macroend

Section "Yohuke Live Recorder"
    !insertmacro CheckClosed "$INSTDIR"
    Call DetectWebView
    ${If} $0 == ""
    ${OrIf} $0 == "0.0.0.0"
        InitPluginsDir
        SetOutPath "$PLUGINSDIR"
        File "/oname=WebView2RuntimeInstaller.exe" "${WEBVIEW_INSTALLER}"
        ExecWait '"$PLUGINSDIR\WebView2RuntimeInstaller.exe" /silent /install' $1
        Call DetectWebView
        ${If} $0 == ""
        ${OrIf} $0 == "0.0.0.0"
            MessageBox MB_OK|MB_ICONSTOP "$(RuntimeFailed)" /SD IDOK
            SetErrorLevel 1
            Abort
        ${EndIf}
    ${EndIf}
    ReadRegStr $2 HKCU "${UNINSTALL_KEY}" "InstallLocation"
    ${If} $2 != ""
    ${AndIf} ${FileExists} "$2\Uninstall.exe"
        !insertmacro CheckClosed "$2"
        ClearErrors
        ExecWait '"$2\Uninstall.exe" /S _?=$2' $1
        ${If} ${Errors}
        ${OrIf} $1 != 0
            MessageBox MB_OK|MB_ICONSTOP "$(UpgradeFailed)" /SD IDOK
            SetErrorLevel 1
            Abort
        ${EndIf}
        Delete "$2\Uninstall.exe"
        RMDir "$2"
    ${EndIf}
    SetOutPath "$INSTDIR"
    ClearErrors
    File /r "${PAYLOAD}/*"
    ${If} ${Errors}
        SetErrorLevel 1
        Abort
    ${EndIf}
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateShortcut "$SMPROGRAMS\${PRODUCT}.lnk" "$INSTDIR\${APP}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${PRODUCT}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Yohuke no Symphony"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP}"
    WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section Uninstall
    SetRegView 64
    !insertmacro CheckClosed "$INSTDIR"
    !include "${UNINSTALL_FILES}"
    Delete "$SMPROGRAMS\${PRODUCT}.lnk"
    DeleteRegKey HKCU "${UNINSTALL_KEY}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"
SectionEnd
