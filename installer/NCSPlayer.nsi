!cd "${__FILEDIR__}\.."

!include "MUI2.nsh"

!ifndef APP_VERSION
  !define APP_VERSION "1.0.2"
!endif

Name "NCS Player"
Caption "NCS Player ${APP_VERSION} Setup"
OutFile "artifacts\NCSPlayer-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\NCS Player"
InstallDirRegKey HKCU "Software\NCS Player" "InstallDir"
RequestExecutionLevel user
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUnInstDetails show

!define MUI_ABORTWARNING
!define MUI_ICON "ncs-player.ico"
!define MUI_UNICON "ncs-player.ico"
!define MUI_WELCOMEPAGE_TITLE "Welcome to NCS Player ${APP_VERSION} Setup"
!define MUI_FINISHPAGE_RUN "$INSTDIR\NCSPlayer.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch NCS Player"

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey /LANG=${LANG_ENGLISH} "ProductName" "NCS Player"
VIAddVersionKey /LANG=${LANG_ENGLISH} "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=${LANG_ENGLISH} "FileDescription" "NCS Player Setup"
VIAddVersionKey /LANG=${LANG_ENGLISH} "CompanyName" "NCS"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

Section "NCS Player" SEC_APP
  SectionIn RO
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File /r "artifacts\NCSPlayer-win-x64\*.*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\NCS Player"
  CreateShortcut "$SMPROGRAMS\NCS Player\NCS Player.lnk" "$INSTDIR\NCSPlayer.exe" "" "$INSTDIR\NCSPlayer.exe"
  CreateShortcut "$SMPROGRAMS\NCS Player\Uninstall NCS Player.lnk" "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "Software\NCS Player" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player" "DisplayName" "NCS Player"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player" "DisplayIcon" "$INSTDIR\NCSPlayer.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player" "NoRepair" 1
SectionEnd

Section /o "Create a desktop shortcut" SEC_DESKTOP
  SetShellVarContext current
  CreateShortcut "$DESKTOP\NCS Player.lnk" "$INSTDIR\NCSPlayer.exe" "" "$INSTDIR\NCSPlayer.exe"
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  Delete "$DESKTOP\NCS Player.lnk"
  Delete "$SMPROGRAMS\NCS Player\NCS Player.lnk"
  Delete "$SMPROGRAMS\NCS Player\Uninstall NCS Player.lnk"
  RMDir "$SMPROGRAMS\NCS Player"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\NCS Player"
  DeleteRegKey HKCU "Software\NCS Player"
  RMDir /r "$INSTDIR"
SectionEnd
