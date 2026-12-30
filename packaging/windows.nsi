; Installs for the current user, so no administrator is needed. With MODIFY it becomes the small program behind the Modify
; button of Windows, which only adds or removes the readers.
; Without questions: /S, and /READERS=0 to leave the readers out.
Unicode true
!include MUI2.nsh
!include FileFunc.nsh
!include Sections.nsh
Name "OpenFieldHub"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\OpenFieldHub"
; The key keeps the name from before 3.0, so that an update finds the earlier install and its folder.
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DeviceFileRepository"
InstallDirRegKey HKCU "${KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
!define MUI_ICON "../src/DeviceRepo.Desktop/Assets/icon.ico"
!define MUI_UNICON "../src/DeviceRepo.Desktop/Assets/icon.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\OpenFieldHub.exe"
!define MUI_COMPONENTSPAGE_TEXT_TOP "Manuals can be read in the app itself, or in the programs that Windows uses for them. You can change this later: in the settings of the app, or with Modify under Installed apps."
!insertmacro MUI_PAGE_COMPONENTS
!ifndef MODIFY
!insertmacro MUI_PAGE_DIRECTORY
!endif
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!ifndef MODIFY
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!endif
!insertmacro MUI_LANGUAGE "English"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "OpenFieldHub"
VIAddVersionKey "FileDescription" "OpenFieldHub setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright 2026 TheLooneyLab"

!macro WaitFor name
  retry_${name}:
  IfFileExists "$INSTDIR\${name}.exe" 0 done_${name}
  ClearErrors
  FileOpen $0 "$INSTDIR\${name}.exe" a
  IfErrors 0 closed_${name}
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "The app is running. Close it, then choose Retry." /SD IDCANCEL IDRETRY retry_${name}
  Abort
  closed_${name}:
  FileClose $0
  done_${name}:
!macroend
; A file that is in use cannot be replaced, so a running copy has to be closed first. The second name is the one up to 2.x.
!macro CloseApp un
Function ${un}CloseApp
  !insertmacro WaitFor "OpenFieldHub"
  !insertmacro WaitFor "DeviceFileRepository"
FunctionEnd
!macroend
!insertmacro CloseApp ""
; Exactly the files that were installed, in case the folder holds others.
!macro RemoveReaders
  Delete "$INSTDIR\readers\pdfium.dll"
  Delete "$INSTDIR\readers\LICENSE-pdfium.txt"
  RMDir "$INSTDIR\readers"
!macroend

!ifndef MODIFY
!insertmacro CloseApp "un."

Section "OpenFieldHub"
  SectionIn RO
  Call CloseApp
  SetOutPath "$INSTDIR"
  File /r "${SOURCE}/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  ; The program had another name up to 2.x.
  Delete "$INSTDIR\DeviceFileRepository.exe"
  Delete "$INSTDIR\DeviceFileRepository.dll"
  Delete "$INSTDIR\DeviceFileRepository.deps.json"
  Delete "$INSTDIR\DeviceFileRepository.runtimeconfig.json"
  Delete "$SMPROGRAMS\Device File Repository.lnk"
  CreateShortCut "$SMPROGRAMS\OpenFieldHub.lnk" "$INSTDIR\OpenFieldHub.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "OpenFieldHub"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\OpenFieldHub.exe"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${KEY}" "NoModify" 0
  WriteRegStr HKCU "${KEY}" "ModifyPath" '"$INSTDIR\Modify.exe"'
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
SectionEnd
!endif

Section "Built-in readers (PDF, Markdown, text)" SecReaders
SectionEnd

; Runs whether or not the readers are ticked, because taking the tick away removes them.
Section "-Readers"
  !ifdef MODIFY
    Call CloseApp
  !endif
  !insertmacro RemoveReaders
  ${If} ${SectionIsSelected} ${SecReaders}
    SetOutPath "$INSTDIR\readers"
    File /r "${READERS}/*"
    SetOutPath "$INSTDIR"
    WriteRegDWORD HKCU "${KEY}" "Readers" 1
  ${Else}
    WriteRegDWORD HKCU "${KEY}" "Readers" 0
  ${EndIf}
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecReaders} "Shows PDF, Markdown and text documents in the app. Without it they open in the programs that Windows uses. About 8 MB."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; Starts from the choice of the last time.
Function .onInit
  !ifdef MODIFY
    StrCpy $INSTDIR "$EXEDIR"
  !endif
  ReadRegDWORD $0 HKCU "${KEY}" "Readers"
  ${IfNot} ${Errors}
  ${AndIf} $0 == 0
    !insertmacro UnselectSection ${SecReaders}
  ${EndIf}
  ${GetParameters} $1
  ClearErrors
  ${GetOptions} $1 "/READERS=" $0
  ${IfNot} ${Errors}
    ${If} $0 == 0
      !insertmacro UnselectSection ${SecReaders}
    ${Else}
      !insertmacro SelectSection ${SecReaders}
    ${EndIf}
  ${EndIf}
FunctionEnd

!ifndef MODIFY
; The library is kept in another folder and is not removed.
Section "Uninstall"
  Call un.CloseApp
  !include "${SOURCE}/../files.nsh"
  !insertmacro RemoveReaders
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\OpenFieldHub.lnk"
  DeleteRegKey HKCU "${KEY}"
SectionEnd
!endif
