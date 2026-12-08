; rip-installer.iss — Rip 安装器（Inno Setup 7）
; 编译：见 tools/build-installer.ps1（ISCC.exe rip-installer.iss）
; 源目录是自包含发布产物（Rip.exe + .NET 运行时 + ffmpeg.exe + version.txt），装完不依赖 DOTNET_ROOT。

#define MyAppName "Rip"
#define MyAppExeName "Rip.exe"
#define MyAppVersion "v6955.48"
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
; WebView2 官方 Evergreen 引导器（1.8MB）：仅当系统缺失 WebView2 时才静默执行（在线补装运行时）。
; 不捆绑 294MB 独立安装器——Win10/11 绝大多数自带 WebView2，为小概率分支让安装包翻倍不值。
Source: "D:\Projects\miliu-windows\tools\MicrosoftEdgeWebView2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Code]
// WebView2 运行时是否已装：查 EdgeUpdate Clients 固定 GUID（HKLM 32/64 视图 + HKCU）
// 注意：[Code] 区的 Pascal 字符串不做 {{ 转义，GUID 用单花括号原样匹配注册表键名
function WebView2Installed(): Boolean;
begin
  Result :=
    RegKeyExists(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') or
    RegKeyExists(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') or
    RegKeyExists(HKCU, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}');
end;

[Run]
; WebView2 缺失则先静默补装运行时（引导器在线取包，约 1-2 分钟），再启动 Rip；[Run] 按顺序执行
Filename: "{tmp}\MicrosoftEdgeWebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "正在安装 WebView2 运行时（一次性，约 1-2 分钟）…"; Check: not WebView2Installed()
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
