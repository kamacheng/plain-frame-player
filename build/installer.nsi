; Plain Frame - Native WinUI 3 Windows 11 x64 Installer (NSIS 3)
Unicode True

!ifndef APP_VERSION
  !define APP_VERSION "0.2.1"
!endif
!ifndef ROOT_DIR
  !define ROOT_DIR ".."
!endif
!ifndef PUBLISH_DIR
  !define PUBLISH_DIR "..\dist\publish"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "..\dist\PlainFrame-${APP_VERSION}-setup.exe"
!endif

!define APP_NAME "Plain Frame"
!define APP_EXE "PlainFrame.exe"
!define APP_BIN "app\PlainFrame.exe"
!define APP_ICON "app\icon.ico"
!define APP_REG_KEY "Software\Plain Frame"
!define CAP_KEY "Software\Plain Frame\Capabilities"
!define REG_APP_NAME "PlainFrame"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\PlainFrame"
!define PROGID "PlainFrame.Video"

!include "MUI2.nsh"
!include "FileFunc.nsh"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "${OUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\Plain Frame"
InstallDirRegKey HKCU "${APP_REG_KEY}" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ShowInstDetails nevershow
ShowUninstDetails nevershow

; Version metadata on installer executable
VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${APP_NAME}"
VIAddVersionKey "FileDescription" "${APP_NAME} Setup"
VIAddVersionKey "FileVersion" "${APP_VERSION}"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "LegalCopyright" "MIT License"

; Modern UI configuration
!define MUI_ABORTWARNING
!define MUI_ICON "${ROOT_DIR}\build\icon.ico"
!define MUI_UNICON "${ROOT_DIR}\build\icon.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_BIN}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro RegisterVideoExt EXT
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\SupportedTypes" ".${EXT}" ""
  WriteRegStr HKCU "Software\Classes\.${EXT}\OpenWithProgids" "${PROGID}" ""
  WriteRegStr HKCU "${CAP_KEY}\FileAssociations" ".${EXT}" "${PROGID}"
!macroend

!macro UnregisterVideoExt EXT
  DeleteRegValue HKCU "Software\Classes\.${EXT}\OpenWithProgids" "${PROGID}"
!macroend

Section "Install"
  SetOutPath "$INSTDIR"

  ; Copy all self-contained WinUI 3 + libmpv binaries
  File /r "${PUBLISH_DIR}\*.*"

  ; Save install directory & create uninstaller
  WriteRegStr HKCU "${APP_REG_KEY}" "InstallDir" "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  ; Shortcuts
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_BIN}" "" "$INSTDIR\${APP_ICON}" 0
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\${APP_ICON}" 0
  CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_BIN}" "" "$INSTDIR\${APP_ICON}" 0

  ; Apps & Features Uninstall entry
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${APP_ICON}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" "$0"

  ; Non-intrusive Windows 11 Default Apps & "Open With" registration for major video formats (HKCU only)
  WriteRegStr HKCU "Software\Classes\${PROGID}" "" "Plain Frame Video"
  WriteRegStr HKCU "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\${APP_ICON},0"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\${APP_BIN}" "%1"'

  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}" "FriendlyAppName" "${APP_NAME}"
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\DefaultIcon" "" "$INSTDIR\${APP_ICON},0"
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\shell\open\command" "" '"$INSTDIR\${APP_BIN}" "%1"'

  WriteRegStr HKCU "${CAP_KEY}" "ApplicationName" "${APP_NAME}"
  WriteRegStr HKCU "${CAP_KEY}" "ApplicationDescription" "Minimal monochrome frosted-glass local video player"
  WriteRegStr HKCU "${CAP_KEY}" "ApplicationIcon" "$INSTDIR\${APP_ICON},0"
  WriteRegStr HKCU "Software\RegisteredApplications" "${REG_APP_NAME}" "${CAP_KEY}"

  ; Major video formats
  !insertmacro RegisterVideoExt "mp4"
  !insertmacro RegisterVideoExt "mkv"
  !insertmacro RegisterVideoExt "mov"
  !insertmacro RegisterVideoExt "avi"
  !insertmacro RegisterVideoExt "webm"
  !insertmacro RegisterVideoExt "wmv"
  !insertmacro RegisterVideoExt "m4v"
  !insertmacro RegisterVideoExt "flv"
  !insertmacro RegisterVideoExt "ts"
  !insertmacro RegisterVideoExt "m2ts"
  !insertmacro RegisterVideoExt "mts"
  !insertmacro RegisterVideoExt "mpg"
  !insertmacro RegisterVideoExt "mpeg"
  !insertmacro RegisterVideoExt "rmvb"
  !insertmacro RegisterVideoExt "3gp"
  !insertmacro RegisterVideoExt "vob"
  !insertmacro RegisterVideoExt "ogv"

  ; Notify Shell of file association updates (SHCNE_ASSOCCHANGED)
  System::Call 'shell32.dll::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd

Section "Uninstall"
  ; Remove shortcuts
  Delete "$DESKTOP\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"

  ; Remove registry entries
  DeleteRegValue HKCU "Software\RegisteredApplications" "${REG_APP_NAME}"
  DeleteRegKey HKCU "${UNINST_KEY}"
  DeleteRegKey HKCU "${APP_REG_KEY}"
  DeleteRegKey HKCU "Software\Classes\${PROGID}"
  DeleteRegKey HKCU "Software\Classes\Applications\${APP_EXE}"

  !insertmacro UnregisterVideoExt "mp4"
  !insertmacro UnregisterVideoExt "mkv"
  !insertmacro UnregisterVideoExt "mov"
  !insertmacro UnregisterVideoExt "avi"
  !insertmacro UnregisterVideoExt "webm"
  !insertmacro UnregisterVideoExt "wmv"
  !insertmacro UnregisterVideoExt "m4v"
  !insertmacro UnregisterVideoExt "flv"
  !insertmacro UnregisterVideoExt "ts"
  !insertmacro UnregisterVideoExt "m2ts"
  !insertmacro UnregisterVideoExt "mts"
  !insertmacro UnregisterVideoExt "mpg"
  !insertmacro UnregisterVideoExt "mpeg"
  !insertmacro UnregisterVideoExt "rmvb"
  !insertmacro UnregisterVideoExt "3gp"
  !insertmacro UnregisterVideoExt "vob"
  !insertmacro UnregisterVideoExt "ogv"

  System::Call 'shell32.dll::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'

  ; Remove installed files
  RMDir /r "$INSTDIR"
SectionEnd
