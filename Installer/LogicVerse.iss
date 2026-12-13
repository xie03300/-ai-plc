; LogicVerse 逻域(TIA Portal V15.1~V21)安装脚本 —— Inno Setup 6
; 构建前先在 Release 下编译界面工程,详见同目录 构建安装包.ps1
;
; 注意:不打包 Siemens.Engineering.dll(西门子授权不允许再分发),
;       程序运行时自动从本机 TIA Portal 的 PublicAPI 目录加载。

#define AppName "LogicVerse 逻域"
#define AppVersion "3.2.4"
#define AppPublisher "LogicVerse"
#define AppExe "LogicVerse.exe"
#define SourceDir "..\Ui\bin\Release\net48"

[Setup]
AppId={{7C2F5A18-9B44-4E71-B35D-2A6C8F0D4E52}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\LogicVerse
DisableProgramGroupPage=yes
OutputDir=output
OutputBaseFilename=LogicVerse-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
SetupIconFile=..\Ui\Assets\app.ico
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\{#AppExe}.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\pdfium.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "配置环境.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "清理环境.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "首次使用说明.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"

[UninstallRun]
; 卸载时清掉本程序在 Openness 白名单里留下的条目(组成员身份保留,重装可直接复用)
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\清理环境.ps1"""; \
  Flags: runhidden; RunOnceId: "CleanLogicVerseWhitelist"

[Run]
; 加入权限组/登记白名单放在 [Code] 的 CurStepChanged 里做,这样可以检查退出码并提示用户
Filename: "{app}\{#AppExe}"; Description: "立即启动 {#AppName}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\首次使用说明.txt"; Description: "查看首次使用说明"; Flags: postinstall shellexec skipifsilent unchecked

[Code]
function IsDotNet48Installed(): Boolean;
var
  Release: Cardinal;
begin
  Result :=
    RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 528040);
end;

function InitializeSetup(): Boolean;
begin
  Result := IsDotNet48Installed();
  if not Result then
    MsgBox('本程序需要 Microsoft .NET Framework 4.8。' + #13#10 +
           'Windows 10/11 一般已自带;如果缺少,请先安装 .NET Framework 4.8 再运行本安装程序。',
           mbCriticalError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Params: String;
begin
  if CurStep = ssPostInstall then
  begin
    // 安装时自动把当前账户加入 Siemens TIA Openness 组,并登记 Openness 白名单。
    // 放在代码里是为了检查退出码:失败时明确提示用户去「AI 安装」页一键修复。
    Params := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{app}\配置环境.ps1') +
              '" -ExePath "' + ExpandConstant('{app}\{#AppExe}') + '" -Quiet';
    if (not Exec('powershell.exe', Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode))
       or (ResultCode <> 0) then
    begin
      // 静默安装时不能弹窗,否则会卡住无人值守安装
      if not WizardSilent then
        MsgBox('Openness 权限没有自动配置成功(可能本机未安装博途,或当前账户权限不足)。' + #13#10 +
               '不影响安装完成;启动软件后可打开「AI 安装」页,点「一键自动修复(推荐)」再试。',
               mbInformation, MB_OK);
    end;
  end;
end;
