; Imagenz NSIS Installer Script
; NaroTech Studio | Windows 11 (x64)

!include "MUI2.nsh"
!include "FileFunc.nsh"

!define APP_NAME "Imagenz"
!define APP_COMPANY "NaroTech Studio"
!define APP_VERSION "26.12.26"
!define APP_EXE "Imagenz.exe"
!define SOURCE_DIR "..\build\publish-win-x64"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\NaroTech_Imagenz"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "..\Release\Setup\Imagenz-Setup.exe"
InstallDir "$PROGRAMFILES64\NaroTech Studio\Imagenz"
InstallDirRegKey HKLM "Software\NaroTech Studio\Imagenz" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
Unicode true

; Version metadata
VIProductVersion "26.12.26.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${APP_COMPANY}"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 ${APP_COMPANY}"
VIAddVersionKey "FileDescription" "${APP_NAME} Setup Installer"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"

; UI Styling
!define MUI_ICON "Imagenz.ico"
!define MUI_UNICON "Imagenz.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION LaunchNonElevated
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APP_NAME}"

Function LaunchNonElevated
    ; Launch via explorer.exe so Imagenz runs as standard user (not Admin),
    ; ensuring File Explorer drag-and-drop works normally (Windows UIPI).
    Exec '"$WINDIR\explorer.exe" "$INSTDIR\${APP_EXE}"'
FunctionEnd

; Installer Pages
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

; Uninstaller Pages
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Section "${APP_NAME} (Required)" SecCore
    SectionIn RO
    SetOutPath "$INSTDIR"

    ; Close any running instance cleanly so in-app updates can overwrite locked binaries
    DetailPrint "Closing running ${APP_NAME} instances..."
    nsExec::Exec 'taskkill /F /IM ${APP_EXE}'
    Sleep 500

    ; Install payload
    DetailPrint "Installing ${APP_NAME} ${APP_VERSION}..."
    File /r "${SOURCE_DIR}\*.*"

    ; Registry install path & Add/Remove Programs
    WriteRegStr HKLM "Software\NaroTech Studio\Imagenz" "InstallDir" "$INSTDIR"
    WriteRegStr HKLM "Software\NaroTech Studio\Imagenz" "Version" "${APP_VERSION}"

    WriteUninstaller "$INSTDIR\Uninstall.exe"

    WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayName" "${APP_NAME}"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "Publisher" "${APP_COMPANY}"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
    WriteRegStr HKLM "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoRepair" 1

    ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
    IntFmt $0 "0x%08X" $0
    WriteRegDWORD HKLM "${UNINSTALL_KEY}" "EstimatedSize" "$0"

    ; Start Menu shortcuts
    CreateDirectory "$SMPROGRAMS\${APP_NAME}"
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe"
SectionEnd

Section "Desktop Shortcut" SecDesktop
    CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

Section "Associate .imagenz Project Files" SecAssoc
    WriteRegStr HKCR ".imagenz" "" "NaroTech.Imagenz.Project"
    WriteRegStr HKCR "NaroTech.Imagenz.Project" "" "Imagenz Project File"
    WriteRegStr HKCR "NaroTech.Imagenz.Project\DefaultIcon" "" "$INSTDIR\${APP_EXE},0"
    WriteRegStr HKCR "NaroTech.Imagenz.Project\shell\open\command" "" "$\"$INSTDIR\${APP_EXE}$\" $\"%1$\""
    System::Call 'shell32.dll::SHChangeNotify(i, i, i, i) v (0x08000000, 0, 0, 0)'
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
    !insertmacro MUI_DESCRIPTION_TEXT ${SecCore} "Core Imagenz application, graphics engine, and self-contained Windows runtime."
    !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Create a shortcut to Imagenz on the Windows desktop."
    !insertmacro MUI_DESCRIPTION_TEXT ${SecAssoc} "Open .imagenz project files directly in Imagenz when double-clicked."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
    Delete "$DESKTOP\${APP_NAME}.lnk"
    RMDir /r "$SMPROGRAMS\${APP_NAME}"

    DeleteRegKey HKCR ".imagenz"
    DeleteRegKey HKCR "NaroTech.Imagenz.Project"
    DeleteRegKey HKLM "Software\NaroTech Studio\Imagenz"
    DeleteRegKey HKLM "${UNINSTALL_KEY}"

    RMDir /r "$INSTDIR"
    System::Call 'shell32.dll::SHChangeNotify(i, i, i, i) v (0x08000000, 0, 0, 0)'
SectionEnd
