#define MyAppName "YMB Schedule Builder"
#define MyAppVersion "3.0.0"
#define MyAppPublisher "yumebi"
#define MyAppExeName "ScheduleBuilder.exe"
#define PublishDir "..\src\ScheduleBuilder\bin\Release\net11.0-windows\win-x64\publish"

[Setup]
AppId={{5D95BC29-75AA-4DEC-BB53-C96236D0580A}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=ScheduleBuilder-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\ScheduleBuilder\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
LicenseFile=..\LICENSE

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIconDesc}"; GroupDescription: "{cm:AdditionalIconsGroup}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
// v2(Electron 版)は同じ場所に入っていて、後からアンインストールすると v3 の本体まで消える。先に外してもらう。
function HasOldVersion(Root: Integer): Boolean;
var
  Keys: TArrayOfString;
  I: Integer;
  Name: String;
begin
  Result := False;
  if not RegGetSubkeyNames(Root, 'Software\Microsoft\Windows\CurrentVersion\Uninstall', Keys) then
    Exit;
  for I := 0 to GetArrayLength(Keys) - 1 do
    if RegQueryStringValue(Root, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + Keys[I], 'DisplayName', Name) then
      if Pos('YMB Schedule Builder 2.', Name) = 1 then
      begin
        Result := True;
        Exit;
      end;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if HasOldVersion(HKCU) or HasOldVersion(HKLM) then
  begin
    SuppressibleMsgBox('古い版（v2）の YMB Schedule Builder が入っています。' + #13#10 +
      '先に Windows の「設定」→「アプリ」で v2 をアンインストールしてから、もう一度実行してください。' + #13#10 + #13#10 +
      '保存した内容・テンプレートは、アンインストールしても残ります。', mbInformation, MB_OK, IDOK);
    Result := False;
  end;
end;

[CustomMessages]
japanese.DesktopIconDesc=デスクトップにアイコンを作成する
japanese.AdditionalIconsGroup=追加のアイコン:

english.DesktopIconDesc=Create a desktop icon
english.AdditionalIconsGroup=Additional icons:
