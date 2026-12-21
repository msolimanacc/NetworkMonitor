; NetworkMonitor Desktop NSIS Installer (x64)
; Build with:
;   makensis -DVERSION=0.1.0 -DBIN_DIR=... -DASSETS_DIR=... -DSCRIPTS_DIR=... -DOUT_FILE=... installer-desktop.nsi

!ifndef VERSION
  !define VERSION "0.1.0"
!endif
!ifndef BIN_DIR
  !define BIN_DIR "../../agent-rust/target/x86_64-pc-windows-gnu/release"
!endif
!ifndef ASSETS_DIR
  !define ASSETS_DIR "../assets"
!endif
!ifndef SCRIPTS_DIR
  !define SCRIPTS_DIR "."
!endif
!ifndef OUT_FILE
  !define OUT_FILE "../../dist/windows/desktop/NetworkMonitor-Desktop-Setup-${VERSION}-x64.exe"
!endif

!define APP_NAME "NetworkMonitor"
!define APP_FULL_NAME "NetworkMonitor Desktop"
!define APP_PUBLISHER "NetworkMonitor Project"
!define APP_URL "https://github.com/msolimanacc/NetworkMonitor"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\NetworkMonitorDesktop"
!define INSTALL_REG_KEY "Software\NetworkMonitor\Desktop"

!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"

Unicode True
Name "${APP_FULL_NAME} ${VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$PROGRAMFILES64\NetworkMonitor"
InstallDirRegKey HKLM "${INSTALL_REG_KEY}" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUninstDetails show

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP_FULL_NAME}"
VIAddVersionKey "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey "FileDescription" "${APP_FULL_NAME} Installer"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "PolyForm Noncommercial 1.0.0 (Personal Use Only)"

; MUI2 Configuration
!define MUI_ABORTWARNING
!define MUI_ICON "${ASSETS_DIR}\networkmonitor.ico"
!define MUI_UNICON "${ASSETS_DIR}\networkmonitor.ico"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\netmon-ui.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch ${APP_NAME}"
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Function .onInit
  ${If} ${RunningX64}
    SetRegView 64
  ${Else}
    MessageBox MB_ICONSTOP "${APP_FULL_NAME} requires 64-bit Windows (x64)."
    Abort
  ${EndIf}
  SetShellVarContext all
FunctionEnd

Function un.onInit
  ${If} ${RunningX64}
    SetRegView 64
  ${EndIf}
  SetShellVarContext all
FunctionEnd

Section "NetworkMonitor Desktop" SecMain
  SectionIn RO

  SetOutPath "$INSTDIR"

  ; Install desktop UI, daemon, and CLI binaries
  File "${BIN_DIR}\netmon-ui.exe"
  File "${BIN_DIR}\netmon-daemon.exe"
  File "${BIN_DIR}\netmon-cli.exe"

  ; Install service management scripts and application icon
  File "${SCRIPTS_DIR}\install-service.ps1"
  File "${SCRIPTS_DIR}\uninstall-service.ps1"
  File "${ASSETS_DIR}\networkmonitor.ico"

  ; Create uninstaller
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Start Menu shortcuts
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\netmon-ui.exe" "" "$INSTDIR\networkmonitor.ico" 0
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\networkmonitor.ico" 0

  ; Desktop shortcut
  CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\netmon-ui.exe" "" "$INSTDIR\networkmonitor.ico" 0

  ; Persist install location and Add/Remove Programs metadata
  WriteRegStr HKLM "${INSTALL_REG_KEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${INSTALL_REG_KEY}" "Version" "${VERSION}"

  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayName" "${APP_FULL_NAME}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "URLInfoAbout" "${APP_URL}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\networkmonitor.ico"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  ; Stop and remove background daemon service/task and roll back firewall rules safely
  IfFileExists "$INSTDIR\uninstall-service.ps1" 0 +2
    nsExec::ExecToLog 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$INSTDIR\uninstall-service.ps1" -InstallDir "$INSTDIR" -RollbackFirewall'

  ; Remove shortcuts
  Delete "$DESKTOP\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"

  ; Remove installed files
  Delete "$INSTDIR\netmon-ui.exe"
  Delete "$INSTDIR\netmon-daemon.exe"
  Delete "$INSTDIR\netmon-cli.exe"
  Delete "$INSTDIR\install-service.ps1"
  Delete "$INSTDIR\uninstall-service.ps1"
  Delete "$INSTDIR\networkmonitor.ico"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  ; Remove registry keys
  DeleteRegKey HKLM "${UNINSTALL_KEY}"
  DeleteRegKey HKLM "${INSTALL_REG_KEY}"
SectionEnd
