; Plain Frame - Native WinUI 3 Windows 11 x64 Installer (NSIS 3)
Unicode True

!ifndef APP_VERSION
  !define APP_VERSION "0.2.0"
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
!define APP_REG_KEY "Software\Plain Frame"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\PlainFrame"
!define PROGID "PlainFrame.Media"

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
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro RegisterExt EXT
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\SupportedTypes" ".${EXT}" ""
  WriteRegStr HKCU "Software\Classes\.${EXT}\OpenWithProgids" "${PROGID}" ""
!macroend

!macro UnregisterExt EXT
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
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\icon.ico" 0
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\icon.ico" 0
  CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\icon.ico" 0

  ; Apps & Features Uninstall entry
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\icon.ico"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" "$0"

  ; Non-intrusive Windows "Open With" media registration (HKCU only)
  WriteRegStr HKCU "Software\Classes\${PROGID}" "" "Plain Frame Media"
  WriteRegStr HKCU "Software\Classes\${PROGID}\DefaultIcon" "" "$INSTDIR\icon.ico,0"
  WriteRegStr HKCU "Software\Classes\${PROGID}\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'

  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}" "FriendlyAppName" "${APP_NAME}"
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\DefaultIcon" "" "$INSTDIR\icon.ico,0"
  WriteRegStr HKCU "Software\Classes\Applications\${APP_EXE}\shell\open\command" "" '"$INSTDIR\${APP_EXE}" "%1"'

  ; Video formats
  !insertmacro RegisterExt "mkv"
  !insertmacro RegisterExt "mp4"
  !insertmacro RegisterExt "m4v"
  !insertmacro RegisterExt "mov"
  !insertmacro RegisterExt "avi"
  !insertmacro RegisterExt "wmv"
  !insertmacro RegisterExt "webm"
  !insertmacro RegisterExt "flv"
  !insertmacro RegisterExt "ts"
  !insertmacro RegisterExt "m2ts"
  !insertmacro RegisterExt "mts"
  !insertmacro RegisterExt "mpg"
  !insertmacro RegisterExt "mpeg"
  !insertmacro RegisterExt "vob"
  !insertmacro RegisterExt "rmvb"
  !insertmacro RegisterExt "3gp"
  !insertmacro RegisterExt "ogv"

  ; Audio formats
  !insertmacro RegisterExt "mp3"
  !insertmacro RegisterExt "flac"
  !insertmacro RegisterExt "m4a"
  !insertmacro RegisterExt "aac"
  !insertmacro RegisterExt "wav"
  !insertmacro RegisterExt "ogg"
  !insertmacro RegisterExt "opus"
  !insertmacro RegisterExt "wma"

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
  DeleteRegKey HKCU "${UNINST_KEY}"
  DeleteRegKey HKCU "${APP_REG_KEY}"
  DeleteRegKey HKCU "Software\Classes\${PROGID}"
  DeleteRegKey HKCU "Software\Classes\Applications\${APP_EXE}"

  !insertmacro UnregisterExt "mkv"
  !insertmacro UnregisterExt "mp4"
  !insertmacro UnregisterExt "m4v"
  !insertmacro UnregisterExt "mov"
  !insertmacro UnregisterExt "avi"
  !insertmacro UnregisterExt "wmv"
  !insertmacro UnregisterExt "webm"
  !insertmacro UnregisterExt "flv"
  !insertmacro UnregisterExt "ts"
  !insertmacro UnregisterExt "m2ts"
  !insertmacro UnregisterExt "mts"
  !insertmacro UnregisterExt "mpg"
  !insertmacro UnregisterExt "mpeg"
  !insertmacro UnregisterExt "vob"
  !insertmacro UnregisterExt "rmvb"
  !insertmacro UnregisterExt "3gp"
  !insertmacro UnregisterExt "ogv"
  !insertmacro UnregisterExt "mp3"
  !insertmacro UnregisterExt "flac"
  !insertmacro UnregisterExt "m4a"
  !insertmacro UnregisterExt "aac"
  !insertmacro UnregisterExt "wav"
  !insertmacro UnregisterExt "ogg"
  !insertmacro UnregisterExt "opus"
  !insertmacro UnregisterExt "wma"

  System::Call 'shell32.dll::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'

  ; Remove installed files
  RMDir /r "$INSTDIR"
SectionEnd
