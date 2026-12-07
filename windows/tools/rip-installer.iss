; rip-installer.iss — Rip 安装器（Inno Setup 7）
; 编译：见 tools/build-installer.ps1（ISCC.exe rip-installer.iss）
; 源目录是自包含发布产物（Rip.exe + .NET 运行时 + ffmpeg.exe + version.txt），装完不依赖 DOTNET_ROOT。

#define MyAppName "Rip"
#define MyAppExeName "Rip.exe"
#define MyAppVersion "v5196.48"
#define MyAppPublisher "3168586690ziv"
#define MyAppURL "https://github.com/3168586690ziv/miliu"
#define SourceDir "D:\Projects\miliu-windows\build\publish\win-x64"
#define IconFile "D:\Projects\miliu-windows\Miliu\Assets\rip.ico"

[Setup]
AppId={{8B4A1F2C-6D3E-4A5B-9C7D-2E1F0A3B4C5D}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequiredOverridesAllowed=dialog
DisableProgramGroupPage=yes
OutputDir=D:\Projects\miliu-windows\build\installer
OutputBaseFilename=Rip-Setup-{#MyAppVersion}
SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
