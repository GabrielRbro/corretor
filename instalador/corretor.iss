; Instalador do Corretor, feito com o Inno Setup 6.
;   iscc /DVersao=0.8.0 /DOrigem=..\publicado instalador\corretor.iss
; Instala só para o usuário atual, sem pedir administrador. Assim o programa também consegue se atualizar sozinho.

#ifndef Versao
  #define Versao "0.0.0"
#endif
#ifndef Origem
  #define Origem "..\publicado"
#endif

[Setup]
; Nunca mude o AppId: é por ele que o Windows sabe que uma versão nova substitui a antiga
AppId={{7C1E1B0E-6C0B-4E0B-9B57-2F0C6A3D5E11}
AppName=Corretor
AppVersion={#Versao}
AppVerName=Corretor {#Versao}
AppPublisher=GabrielRbro
AppPublisherURL=https://github.com/GabrielRbro/corretor
DefaultDirName={localappdata}\Programs\Corretor
PrivilegesRequired=lowest
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible
MinVersion=10.0
OutputDir=..
OutputBaseFilename=Corretor-Instalador
SetupIconFile=..\src\Corretor.App\corretor.ico
UninstallDisplayIcon={app}\Corretor.exe
UninstallDisplayName=Corretor
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "iniciar"; Description: "Abrir junto com o Windows"
Name: "desktop"; Description: "Criar atalho na área de trabalho"; Flags: unchecked

[Files]
Source: "{#Origem}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Corretor"; Filename: "{app}\Corretor.exe"
Name: "{autodesktop}\Corretor"; Filename: "{app}\Corretor.exe"; Tasks: desktop

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Corretor"; ValueData: """{app}\Corretor.exe"" --minimizado"; Tasks: iniciar
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Corretor"; Flags: deletevalue; Tasks: not iniciar

[Run]
Filename: "{app}\Corretor.exe"; Description: "Abrir o Corretor agora"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; O que as atualizações automáticas podem ter acrescentado
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{localappdata}\Corretor"

[Code]
procedure FecharCorretor;
var
  Codigo: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Corretor.exe', '', SW_HIDE, ewWaitUntilTerminated, Codigo);
  Sleep(700);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  { Também fecha uma cópia antiga aberta de outra pasta }
  FecharCorretor;
  Result := '';
end;

function InitializeUninstall: Boolean;
begin
  FecharCorretor;
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Corretor');
  if SuppressibleMsgBox('Apagar também o seu dicionário, os atalhos de texto e o que o Corretor aprendeu?' + #13#10#13#10 +
     'Escolha Não se pretende instalar de novo.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
    DelTree(ExpandConstant('{userappdata}\Corretor'), True, True, True);
end;
