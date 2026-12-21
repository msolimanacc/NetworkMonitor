; NetworkMonitor CLI NSIS Installer (x64)
; Build with:
;   makensis -DVERSION=0.1.0 -DBIN_DIR=... -DASSETS_DIR=... -DSCRIPTS_DIR=... -DOUT_FILE=... installer-cli.nsi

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
  !define OUT_FILE "../../dist/windows/cli/NetworkMonitor-CLI-Setup-${VERSION}-x64.exe"
!endif

!define APP_FULL_NAME "NetworkMonitor CLI"
!define APP_PUBLISHER "NetworkMonitor Project"
!define APP_URL "https://github.com/msolimanacc/NetworkMonitor"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\NetworkMonitorCLI"
!define INSTALL_REG_KEY "Software\NetworkMonitor\CLI"

!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"

Unicode True
Name "${APP_FULL_NAME} ${VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$PROGRAMFILES64\NetworkMonitor CLI"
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

Section "NetworkMonitor CLI" SecMain
  SectionIn RO

  SetOutPath "$INSTDIR"

  ; Install headless CLI and daemon binaries
  File "${BIN_DIR}\netmon-cli.exe"
  File "${BIN_DIR}\netmon-daemon.exe"

  ; Install service management scripts and icon
  File "${SCRIPTS_DIR}\install-service.ps1"
  File "${SCRIPTS_DIR}\uninstall-service.ps1"
  File "${ASSETS_DIR}\networkmonitor.ico"

  ; Safely append $INSTDIR to Machine PATH (preserves REG_EXPAND_SZ and >1024-char PATH)
  InitPluginsDir
  FileOpen $0 "$PLUGINSDIR\netmon-path.ps1" w
  FileWrite $0 "param([string]$$Action, [string]$$Target)$\r$\n"
  FileWrite $0 "$$t = $$Target.TrimEnd('\')$\r$\n"
  FileWrite $0 "$$k = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager\Environment', $$true)$\r$\n"
  FileWrite $0 "$$cur = [string]$$k.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)$\r$\n"
  FileWrite $0 "$$parts = @($$cur -split ';' | Where-Object { $$_ -ne '' })$\r$\n"
  FileWrite $0 "if ($$Action -eq 'add') {$\r$\n"
  FileWrite $0 "  if (-not ($$parts | Where-Object { $$_.TrimEnd('\') -ieq $$t })) { $$parts += $$t }$\r$\n"
  FileWrite $0 "} else {$\r$\n"
  FileWrite $0 "  $$parts = @($$parts | Where-Object { $$_.TrimEnd('\') -ine $$t })$\r$\n"
  FileWrite $0 "}$\r$\n"
  FileWrite $0 "$$k.SetValue('Path', ($$parts -join ';'), [Microsoft.Win32.RegistryValueKind]::ExpandString)$\r$\n"
  FileWrite $0 "$$k.Close()$\r$\n"
  FileWrite $0 "$$sig = '[DllImport($\"user32.dll$\", SetLastError=true, CharSet=CharSet.Auto)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);'$\r$\n"
  FileWrite $0 "$$type = Add-Type -MemberDefinition $$sig -Name Win32Env -Namespace NetMon -PassThru$\r$\n"
  FileWrite $0 "$$res = [UIntPtr]::Zero$\r$\n"
  FileWrite $0 "[void]$$type::SendMessageTimeout([IntPtr]0xffff, 0x001A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$$res)$\r$\n"
  FileClose $0
  nsExec::ExecToLog 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\netmon-path.ps1" -Action add -Target "$INSTDIR"'

  ; Create uninstaller
  WriteUninstaller "$INSTDIR\Uninstall.exe"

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

  ; Safely remove $INSTDIR from Machine PATH without corrupting other entries
  InitPluginsDir
  FileOpen $0 "$PLUGINSDIR\netmon-path.ps1" w
  FileWrite $0 "param([string]$$Action, [string]$$Target)$\r$\n"
  FileWrite $0 "$$t = $$Target.TrimEnd('\')$\r$\n"
  FileWrite $0 "$$k = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\Session Manager\Environment', $$true)$\r$\n"
  FileWrite $0 "$$cur = [string]$$k.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)$\r$\n"
  FileWrite $0 "$$parts = @($$cur -split ';' | Where-Object { $$_ -ne '' -and $$_.TrimEnd('\') -ine $$t })$\r$\n"
  FileWrite $0 "$$k.SetValue('Path', ($$parts -join ';'), [Microsoft.Win32.RegistryValueKind]::ExpandString)$\r$\n"
  FileWrite $0 "$$k.Close()$\r$\n"
  FileWrite $0 "$$sig = '[DllImport($\"user32.dll$\", SetLastError=true, CharSet=CharSet.Auto)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);'$\r$\n"
  FileWrite $0 "$$type = Add-Type -MemberDefinition $$sig -Name Win32Env -Namespace NetMon -PassThru$\r$\n"
  FileWrite $0 "$$res = [UIntPtr]::Zero$\r$\n"
  FileWrite $0 "[void]$$type::SendMessageTimeout([IntPtr]0xffff, 0x001A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$$res)$\r$\n"
  FileClose $0
  nsExec::ExecToLog 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\netmon-path.ps1" -Action remove -Target "$INSTDIR"'

  ; Remove installed files
  Delete "$INSTDIR\netmon-cli.exe"
  Delete "$INSTDIR\netmon-daemon.exe"
  Delete "$INSTDIR\install-service.ps1"
  Delete "$INSTDIR\uninstall-service.ps1"
  Delete "$INSTDIR\networkmonitor.ico"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  ; Remove registry keys
  DeleteRegKey HKLM "${UNINSTALL_KEY}"
  DeleteRegKey HKLM "${INSTALL_REG_KEY}"
SectionEnd
