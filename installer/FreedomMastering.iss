; Freedom Mastering — Windows Installer Script (Inno Setup 6)
[Setup]
AppName=Freedom Mastering
AppVersion=1.0.0
AppPublisher=Freedom Mastering
DefaultDirName={autopf}\Freedom Mastering
DefaultGroupName=Freedom Mastering
OutputDir=..\dist\installer
OutputBaseFilename=FreedomMastering-Setup-1.0.0-win-x64
SetupIconFile=..\src\Assets\app.ico
UninstallDisplayIcon={app}\FreedomMastering.exe
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
ChangesAssociations=yes
WizardStyle=modern

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Crear acceso directo en el Escritorio"; GroupDescription: "Accesos directos:"

[Files]
Source: "..\dist\win-x64\FreedomMastering.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Freedom Mastering"; Filename: "{app}\FreedomMastering.exe"
Name: "{autodesktop}\Freedom Mastering"; Filename: "{app}\FreedomMastering.exe"; Tasks: desktopicon

[Registry]
Root: HKA; Subkey: "Software\Classes\.fmsession"; ValueType: string; ValueName: ""; ValueData: "FreedomMasteringSession"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\FreedomMasteringSession"; ValueType: string; ValueName: ""; ValueData: "Freedom Mastering Session"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\FreedomMasteringSession\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\FreedomMastering.exe"" ""%1"""

[Run]
Filename: "{app}\FreedomMastering.exe"; Description: "Abrir Freedom Mastering"; Flags: nowait postinstall skipifsilent
