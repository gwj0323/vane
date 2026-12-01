; Vane 风翎 安装包（Inno Setup 6）
; 构建：tools\build_installer.ps1（先 dotnet publish 到 publish\release，再调用 ISCC）

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define AppName "Vane 风翎"
#define AppExe "Vane.exe"
#define StartupTaskName "Vane 风翎 开机启动"

[Setup]
AppId={{8C2F4E61-3B7A-4D25-9E0C-6A1F5B7D9E42}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=gwj0323
AppPublisherURL=https://github.com/gwj0323/vane
AppSupportURL=https://github.com/gwj0323/vane/issues
AppUpdatesURL=https://github.com/gwj0323/vane/releases
DefaultDirName={autopf}\Vane
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=Vane-Setup-{#AppVersion}
SetupIconFile=..\src\OpenGCC.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; 程序本身需要管理员权限（读传感器、写风扇和 RGB），装到 Program Files
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=yes

[Languages]
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加选项："

[Files]
Source: "..\publish\release\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "立即运行 {#AppName}"; Flags: nowait postinstall skipifsilent shellexec

[UninstallRun]
; 先退出托盘里的 Vane，再删除开机启动任务（设置里开过才有，没有也不报错）
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden; RunOnceId: "KillVane"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#StartupTaskName}"" /F"; Flags: runhidden; RunOnceId: "RemoveStartupTask"

[Code]
// 覆盖安装前退出正在运行的 Vane（它常驻托盘，文件被占用会导致安装失败）
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
