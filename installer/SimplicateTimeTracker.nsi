Unicode true
RequestExecutionLevel user
SetCompressor lzma

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "WinVer.nsh"
!include "x64.nsh"

!define TRACKER_NAME "Simplicate Time Tracker"
!define TRACKER_DIR "SimplicateTimeTracker"
!define TRACKER_PUBLISHER "Djim Schaap"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${TRACKER_DIR}"

Name "${TRACKER_NAME}"
OutFile "${TRACKER_INSTALLER}"
InstallDir "$LOCALAPPDATA\Programs\${TRACKER_DIR}"
InstallDirRegKey HKCU "${UNINSTALL_KEY}" "InstallLocation"
VIProductVersion "${TRACKER_VERSION}.0"
VIAddVersionKey "ProductName" "${TRACKER_NAME}"
VIAddVersionKey "CompanyName" "${TRACKER_PUBLISHER}"
VIAddVersionKey "FileDescription" "${TRACKER_NAME} Setup"
VIAddVersionKey "FileVersion" "${TRACKER_VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 Djim Schaap"

!define MUI_ICON "..\Tracker.ico"
!define MUI_UNICON "..\Tracker.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\SimplicateTimeTracker.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro RequireClosedTracker
  System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "Local\Simplicate.TimeTracker.App") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONEXCLAMATION "Quit Simplicate Time Tracker from the Windows notification area, then run Setup again." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
!macroend

Function .onInit
  SetShellVarContext current
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "Simplicate Time Tracker requires Windows 10 or later." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
FunctionEnd

Section "${TRACKER_NAME}"
  !insertmacro RequireClosedTracker
  ClearErrors
  SetOutPath "$INSTDIR"
  ${If} ${IsNativeAMD64}
    File "/oname=SimplicateTimeTracker.exe" "${TRACKER_BINARY}"
  ${Else}
    File "/oname=SimplicateTimeTracker.exe" "${TRACKER_X86_BINARY}"
  ${EndIf}
  File "/oname=LICENSE.txt" "..\LICENSE"
  File "..\Quickstart.txt"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\${TRACKER_NAME}.lnk" "$INSTDIR\SimplicateTimeTracker.exe"
  CreateDirectory "$SMPROGRAMS"
  CreateShortcut "$SMPROGRAMS\${TRACKER_NAME}.lnk" "$INSTDIR\SimplicateTimeTracker.exe"

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${TRACKER_NAME}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${TRACKER_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "${TRACKER_PUBLISHER}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\SimplicateTimeTracker.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1

  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONSTOP "Setup could not finish installing Simplicate Time Tracker." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
SectionEnd

Section "Uninstall"
  !insertmacro RequireClosedTracker
  SetShellVarContext current
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "${TRACKER_DIR}"
  ${If} $0 == '"$INSTDIR\SimplicateTimeTracker.exe" --startup'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "${TRACKER_DIR}"
  ${EndIf}
  Delete "$SMPROGRAMS\${TRACKER_NAME}.lnk"
  Delete "$DESKTOP\${TRACKER_NAME}.lnk"
  Delete "$INSTDIR\SimplicateTimeTracker.exe"
  Delete "$INSTDIR\Quickstart.txt"
  Delete "$INSTDIR\LICENSE.txt"
  Delete "$INSTDIR\Uninstall.exe"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  RMDir "$INSTDIR"
SectionEnd
