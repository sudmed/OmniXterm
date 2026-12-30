#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{8A3949D2-74D1-4B61-A57A-9C358F9E7D41}
AppName=OmniXterm
AppVersion={#MyAppVersion}
AppPublisher=OmniXterm
DefaultDirName={autopf}\OmniXterm
DefaultGroupName=OmniXterm
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=OmniXterm-Setup-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "portable.marker"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\OmniXterm"; Filename: "{app}\OmniXterm.exe"
Name: "{autodesktop}\OmniXterm"; Filename: "{app}\OmniXterm.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OmniXterm.exe"; Description: "{cm:LaunchProgram,OmniXterm}"; Flags: nowait postinstall skipifsilent
