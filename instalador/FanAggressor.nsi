; Instalador do Fan Aggressor (NSIS 3, Unicode)
; Gerar:  makensis instalador/FanAggressor.nsi   (com FanAggressor.exe já compilado em fontes\)
Unicode true
SetCompressor /SOLID lzma
RequestExecutionLevel admin

!define APP      "Fan Aggressor"
!define EXE      "FanAggressor.exe"
!define VERSION  "1.4.4"
!define PUBLISHER "Leandro Neiss Camargo"
!define URL      "https://github.com/LeandroNeiss/fan-aggressor-phn16-72"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\FanAggressor"
!define MUTEX    "Local\FanAggressorWindows-hardware"

Name "${APP} ${VERSION}"
OutFile "FanAggressor-${VERSION}-Instalador.exe"
InstallDir "$PROGRAMFILES64\${APP}"
InstallDirRegKey HKLM "${UNINSTKEY}" "InstallLocation"
BrandingText "${APP} ${VERSION}"

VIProductVersion "${VERSION}.0"
VIAddVersionKey /LANG=1046 "ProductName" "${APP}"
VIAddVersionKey /LANG=1046 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=1046 "FileDescription" "Instalador do ${APP}"
VIAddVersionKey /LANG=1046 "FileVersion" "${VERSION}.0"
VIAddVersionKey /LANG=1046 "ProductVersion" "${VERSION}"
VIAddVersionKey /LANG=1046 "LegalCopyright" "Copyright (c) 2026 Fred AC e ${PUBLISHER} - MIT"

!include "MUI2.nsh"
!include "x64.nsh"

!define MUI_ICON "..\fontes\fan.ico"
!define MUI_UNICON "..\fontes\fan.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "Este assistente instala o ${APP} ${VERSION}, controle de ventoinhas e perfil de energia para o Acer Predator Helios Neo 16 (PHN16-72).$\r$\n$\r$\nSe o ${APP} estiver aberto, feche-o pelo ícone da bandeja (botão direito → Fechar) antes de continuar."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Abrir o ${APP} agora"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\LEIA-ME.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Ver o LEIA-ME"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "PortugueseBR"

; Espera o usuário fechar o Fan Aggressor (o mutex existe enquanto ele está aberto).
!macro WaitAppClosed
  ${Do}
    System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "${MUTEX}") p .r0'
    ${If} $0 P= 0
      ${ExitDo}
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "O ${APP} está aberto.$\r$\n$\r$\nFeche-o pelo ícone da bandeja (botão direito → Fechar Fan Aggressor) e clique em Repetir. Ele devolve as ventoinhas ao automático da Acer ao fechar." /SD IDCANCEL IDRETRY +2
    Abort
  ${Loop}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "O ${APP} requer o Windows de 64 bits."
    Abort
  ${EndIf}
  SetRegView 64
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

Section "${APP} (obrigatório)" SecMain
  SectionIn RO
  !insertmacro WaitAppClosed
  SetOutPath "$INSTDIR"
  SetOverwrite on
  File "..\fontes\${EXE}"
  File "..\LEIA-ME.txt"
  File "..\LICENSE"
  WriteUninstaller "$INSTDIR\Desinstalar.exe"

  CreateShortCut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0 SW_SHOWNORMAL "" "Controle de ventoinhas Acer Predator"

  WriteRegStr   HKLM "${UNINSTKEY}" "DisplayName" "${APP}"
  WriteRegStr   HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr   HKLM "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr   HKLM "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\${EXE},0"
  WriteRegStr   HKLM "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr   HKLM "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Desinstalar.exe"'
  WriteRegStr   HKLM "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Desinstalar.exe" /S'
  WriteRegStr   HKLM "${UNINSTKEY}" "URLInfoAbout" "${URL}"
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoRepair" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "EstimatedSize" 600
SectionEnd

Section "Atalho na área de trabalho" SecDesktop
  CreateShortCut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}" "" "$INSTDIR\${EXE}" 0
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "Programa, LEIA-ME, licença e atalho no menu Iniciar."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Cria um atalho do ${APP} na área de trabalho."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
  !insertmacro WaitAppClosed
  ; Remove a tarefa "Iniciar com o Windows", se o usuário tiver ativado.
  ExecWait '"$INSTDIR\${EXE}" --remove-autostart'
  Delete "$INSTDIR\${EXE}"
  Delete "$INSTDIR\LEIA-ME.txt"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\Desinstalar.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APP}.lnk"
  Delete "$DESKTOP\${APP}.lnk"
  DeleteRegKey HKLM "${UNINSTKEY}"
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "Apagar também as configurações e o histórico de temperaturas?$\r$\n($LOCALAPPDATA\FanAggressorWindows)" /SD IDNO IDNO keep
    RMDir /r "$LOCALAPPDATA\FanAggressorWindows"
  keep:
SectionEnd
