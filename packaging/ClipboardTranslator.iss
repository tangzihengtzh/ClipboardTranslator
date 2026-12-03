[Setup]
AppId=tangzihengtzh.ClipboardTranslator
AppName=ClipboardTranslator
AppVersion={#AppVersion}
AppPublisher=tangzihengtzh
DefaultDirName={localappdata}\Programs\ClipboardTranslator
DefaultGroupName=ClipboardTranslator
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\ClipboardTranslator.exe
OutputBaseFilename=ClipboardTranslator-Setup-win-x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
PrivilegesRequired=lowest
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ClipboardTranslator"; Filename: "{app}\ClipboardTranslator.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\ClipboardTranslator.exe"; Description: "{cm:LaunchProgram,ClipboardTranslator}"; Flags: nowait postinstall skipifsilent unchecked

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, Command: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if RegQueryStringValue(HKCU, RunKey, 'ClipboardTranslator', Command) then
    if CompareText(Command, '"' + ExpandConstant('{app}\ClipboardTranslator.exe') + '"') = 0 then
      RegDeleteValue(HKCU, RunKey, 'ClipboardTranslator');
end;
