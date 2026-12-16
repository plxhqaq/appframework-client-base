; ============================================================================
;  【归档 · 仅用于回退 · 只修不增】ST-16 客户端 Windows 安装程序 —— Inno Setup 主脚本
;        安装主线已切自研 WPF 引导器（build-installer.ps1 默认 -Engine Native，执行计划 G2-11 / R4）；
;        本 .iss 仅供 -Engine Inno 回退保留，现位于 installer/legacy/；任何组件/[Run] 变更只在 Native 轨做。
;        含中文，务必以 UTF-8 with BOM 保存（K6 例外，勿去 BOM）。
;  说明：框架应用主体（自包含发布）+ 可选驱动/Python/工具组件的按序安装、
;        已装检测跳过、修复（/repair）幂等、失败中断与日志。
;        版本分支切换不在此（属 ST-12 应用内）。
;
;  构建：由 build-installer.ps1 调用 ISCC 编译，注入以下 ISPP 宏（缺省用本文件内默认值）：
;        MyAppVersion  版本号（取自 appsettings AppInfo.Version）
;        MyAppBranch   分支名（用于产物命名，对齐服务端 versions.installer_path）
;        PublishDir    dotnet 自包含发布输出目录（绝对路径）
;        MediaRoot     素材根（other/驱动 的绝对路径）
;  编码：本文件含中文，务必以 UTF-8 with BOM 保存，Inno 6 方能正确显示组件文案。
; ============================================================================

#define MyAppName "AppFramework"
#define MyAppPublisher "AppFramework"
#define MyAppURL ""
#define MyAppExeName "AppFramework.exe"

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MyAppBranch
  #define MyAppBranch "default"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#ifndef MediaRoot
  #define MediaRoot "..\media"
#endif
; 产物目录：由 build-installer.ps1 传 Output\{branch}\（各分支独立保存，互不覆盖）
#ifndef OutDir
  #define OutDir "Output"
#endif

[Setup]
; 注意：AppId 是唯一标识本产品安装的 GUID，一经发布严禁修改（否则升级/修复无法识别为同一产品）。
AppId={{7C2E9A15-4B7D-4F0A-9C6E-1D3A5B7E9F02}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
DefaultDirName={autopf}\{#MyAppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
; 驱动/Python 均需管理员权限
PrivilegesRequired=admin
; 素材均为 64 位；卸载键走 64 位注册表视图
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; 品牌化：可选安装器图标 + 现代向导样式（见 T11）。资源缺失时回退 Inno 默认，不阻断构建。
WizardStyle=modern
#if FileExists(AddBackslash(SourcePath) + "assets\Setup.ico")
  SetupIconFile=assets\Setup.ico
#endif
#if FileExists(AddBackslash(SourcePath) + "assets\Wizard.bmp")
  WizardImageFile=assets\Wizard.bmp
#endif
#if FileExists(AddBackslash(SourcePath) + "assets\WizSmall.bmp")
  WizardSmallImageFile=assets\WizSmall.bmp
#endif
DisableWelcomePage=no
; 升级联动：应用运行中提示关闭并释放文件锁（见 T12）。
; AppMutex 与应用单实例互斥体同名（App.xaml.cs: {ProcessName}-{AppGuid}，进程名 AppFramework）。
AppMutex=AppFramework-aeda19cb-0a92-8f77-837e-472dc4a69648
CloseApplications=yes
RestartApplications=no
; 输出
OutputDir={#OutDir}
OutputBaseFilename=Setup-{#MyAppBranch}-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
; 日志：Inno 原生日志 + [Code] 另写 {app}\installer.log
SetupLogging=yes
; 允许命令行 /SAVEINF /LOADINF 记忆组件选择
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}

[Languages]
; 中文向导依赖语言包；构建脚本探测到（Inno 目录内或 installer\Languages\ 副本）才注入
; LangZhFile，缺失则仅保留内建英文，避免编译中断。
#ifdef LangZhFile
Name: "chinesesimplified"; MessagesFile: "{#LangZhFile}"
#endif
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Types]
Name: "custom"; Description: "自定义安装"; Flags: iscustom
Name: "full"; Description: "典型安装（应用 + 全部驱动 + Python）"
Name: "compact"; Description: "仅应用主体（现场已备驱动/Python）"

[Components]
Name: "app"; Description: "框架应用（必选）"; Types: full compact custom; Flags: fixed
Name: "drv_c2a4"; Description: "C2A4 采集卡驱动（Mini Bus + npcap）"; Types: full custom
Name: "drv_usb485"; Description: "USB 转 485 驱动（CH341）"; Types: full custom
Name: "drv_scanner"; Description: "扫码枪驱动（IDMVS）"; Types: full custom
Name: "py"; Description: "Python 运行环境 + 离线包"; Types: full custom
Name: "tool_wps"; Description: "WPS 文档工具（可选，体积较大）"; Types: custom

[Files]
; —— 应用主体（自包含发布输出，含 .NET 运行时与 PythonScripts；打包进 Setup.exe）——
Source: "{#PublishDir}\*"; DestDir: "{app}"; Components: app; Flags: recursesubdirs createallsubdirs ignoreversion
; —— 私有 dll：拷到应用根目录（应用启动依赖，故绑定必选 app，即使未勾采集卡驱动）——
Source: "{#MediaRoot}\C2A4采集卡\MiniEcatLib.dll"; DestDir: "{app}"; Components: app; Flags: ignoreversion
; —— 素材打包进 Setup.exe，安装时先解压到 {tmp} 再由 [Run] 按序执行，装完删除（不进 {app}）——
Source: "{#MediaRoot}\C2A4采集卡\*"; DestDir: "{tmp}\drivers\c2a4"; Components: drv_c2a4; Flags: recursesubdirs deleteafterinstall
Source: "{#MediaRoot}\USB转485\*"; DestDir: "{tmp}\drivers\usb485"; Components: drv_usb485; Flags: recursesubdirs deleteafterinstall
Source: "{#MediaRoot}\扫码枪\*"; DestDir: "{tmp}\drivers\scanner"; Components: drv_scanner; Flags: recursesubdirs deleteafterinstall
Source: "{#MediaRoot}\Python运行环境\1_python-3.13.7-amd64.exe"; DestDir: "{tmp}\python"; Components: py; Flags: deleteafterinstall
Source: "{#MediaRoot}\Python运行环境\2_包\*"; DestDir: "{tmp}\packages"; Components: py; Flags: recursesubdirs deleteafterinstall
Source: "{#MediaRoot}\WPS文档工具\*"; DestDir: "{tmp}\tools\wps"; Components: tool_wps; Flags: recursesubdirs deleteafterinstall
; —— Python 包安装脚本（随介质携带，装完删除）——
Source: "scripts\install_python_packages.ps1"; DestDir: "{tmp}\scripts"; Components: py; Flags: deleteafterinstall

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Components: app
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Components: app

[Run]
; 顺序即安装顺序（Inno 按 [Run] 书写顺序执行，不依赖文件名自动排序）。
; 每条 Check 判断：对应组件已勾选 且 尚未安装 且 非修复模式 → 才执行。
; 驱动与额外安装包一律人工拉起向导（不加 Parameters、不加 runhidden）：很多厂商 exe 不支持静默，
; 强推参数只会得“退出码 0 但驱动没装上”的假成功。已验证支持参数化的例外仅 Python（/quiet）。

; —— C2A4 采集卡：1_Mini Bus → 2_npcap（类内 N_ 前缀映射为条目次序；npcap 必须等 Mini Bus 装完）——
Filename: "{tmp}\drivers\c2a4\1_Mini Bus Setup V1.2.5.exe"; StatusMsg: "请在弹出的向导中手动完成 C2A4 Mini Bus 驱动安装…"; Check: NeedC2A4; Components: drv_c2a4
Filename: "{tmp}\drivers\c2a4\2_npcap-1.87.exe" ; StatusMsg: "请在弹出的向导中手动完成 npcap 安装…"; Check: NeedNpcap; Components: drv_c2a4

; —— USB 转 485（CH341）——
Filename: "{tmp}\drivers\usb485\CH341SER.EXE"; StatusMsg: "请在弹出的向导中手动完成 USB 转 485（CH341）驱动安装…"; Check: NeedCh341; Components: drv_usb485

; —— 扫码枪（IDMVS）——
Filename: "{tmp}\drivers\scanner\IDMVS_Win_CN_STD_5.1.0_260716.exe"; StatusMsg: "正在安装扫码枪驱动…"; Check: NeedIdmvs; Components: drv_scanner

; —— Python 运行环境：全用户静默装并写注册表/PATH（供应用探测）——
Filename: "{tmp}\python\1_python-3.13.7-amd64.exe"; Parameters: "/quiet InstallAllUsers=1 PrependPath=1 Include_launcher=1 Include_test=0"; StatusMsg: "正在安装 Python 3.13.7…"; Check: NeedPython; Components: py
; —— Python 离线包：顺序 pip + import 自检（结果写 {tmp}\install_python.status，由 [Code] 校验并告警）——
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{tmp}\scripts\install_python_packages.ps1"" -PackagesDir ""{tmp}\packages"" -StatusFile ""{tmp}\install_python.status"""; StatusMsg: "正在安装 Python 离线包…"; Check: NeedPythonPackages; Flags: runhidden; Components: py

; —— WPS 文档工具（可选）——
Filename: "{tmp}\tools\wps\WPS_Setup_12358.exe"; StatusMsg: "正在安装 WPS 文档工具…"; Check: NeedWps; Components: tool_wps

; —— 完成页可选启动应用 ——
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent; Components: app

[UninstallDelete]
; 仅清应用自身运行期产物（第三方驱动/WPS 卸载留给各厂商卸载程序）
Type: filesandordirs; Name: "{app}\logs"
Type: files; Name: "{app}\installer.log"

[Code]
const
  InstallerLogFile = 'installer.log';
  PythonUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';
  NpcapRegKey = 'SYSTEM\CurrentControlSet\Services\npcap';

var
  InstallLogPath: String;

// —— 日志：写 {app}\installer.log（带时间戳），并同步到 Inno 原生日志 ——
procedure LogEx(Msg: String);
var
  Line: String;
begin
  Line := Format('[%s] %s', [GetDateTimeString('yyyy/mm/dd#hh:nn:ss', '#', '#'), Msg]);
  Log(Line);
  if InstallLogPath <> '' then
  begin
    if FileExists(InstallLogPath) then
      SaveStringToFile(InstallLogPath, Line + #13#10, True)
    else
      SaveStringToFile(InstallLogPath, Line + #13#10, False);
  end;
end;

// 布尔转字符串（Inno Pascal Script 无 BoolToStr 内建）
function B2S(B: Boolean): String;
begin
  if B then Result := 'True' else Result := 'False';
end;

// —— 修复模式检测（兼容写法：命令行尾串含 /REPAIR 即视为维护-修复模式）——
// 修复时重新复制应用文件与 dll，但跳过驱动/Python/工具的安装步骤。
function IsRepairMode: Boolean;
var
  Tail: String;
begin
  Tail := GetCmdTail;
  Result := (Pos('/REPAIR', Tail) > 0) or (Pos('/repair', Tail) > 0);
end;

// —— 组件勾选判断 ——
function CompSelected(const Name: String): Boolean;
begin
  Result := WizardIsComponentSelected(Name);
end;

// —— 已装检测（注册表卸载键按 DisplayName 模糊匹配 / 关键文件 / 服务）——
// 手写大写转换（Inno Pascal Script 无 Upper/Uppercase 内建）
function ToUpper(const S: String): String;
var
  I: Integer;
  C: Char;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    C := S[I];
    if (C >= 'a') and (C <= 'z') then
      C := Chr(Ord(C) - 32);
    Result := Result + C;
  end;
end;

function IsUninstallEntryPresent(const DisplayNameFragment: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  DisplayName: String;
begin
  Result := False;
  if not RegGetSubkeyNames(HKLM64, PythonUninstallKey, Names) then
    Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    if RegQueryStringValue(HKLM64, PythonUninstallKey + '\' + Names[I], 'DisplayName', DisplayName) then
    begin
      if Pos(ToUpper(DisplayNameFragment), ToUpper(DisplayName)) > 0 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsPythonInstalled: Boolean;
var
  InstallPath: String;
begin
  // 复用应用探测：HKLM64 PythonCore\3.13\InstallPath
  Result := RegQueryStringValue(HKLM64, 'SOFTWARE\Python\PythonCore\3.13\InstallPath', '', InstallPath)
         or RegQueryStringValue(HKLM64, 'SOFTWARE\Python\PythonCore\3.13-32\InstallPath', '', InstallPath);
  if not Result then
    Result := FileExists(ExpandConstant('C:\Python313\python.exe'));
end;

function IsNpcapInstalled: Boolean;
begin
  Result := (RegKeyExists(HKLM64, NpcapRegKey) or RegKeyExists(HKLM, NpcapRegKey))
         or FileExists(ExpandConstant('{sys}\npcap.dll'));
end;

function NeedC2A4: Boolean;
begin
  Result := CompSelected('drv_c2a4') and (not IsRepairMode)
        and (not IsUninstallEntryPresent('Mini Bus'));
  LogEx(Format('NeedC2A4=%s', [B2S(Result)]));
end;

function NeedNpcap: Boolean;
begin
  Result := CompSelected('drv_c2a4') and (not IsRepairMode) and (not IsNpcapInstalled);
  LogEx(Format('NeedNpcap=%s', [B2S(Result)]));
end;

function NeedCh341: Boolean;
begin
  Result := CompSelected('drv_usb485') and (not IsRepairMode)
        and (not IsUninstallEntryPresent('CH341'));
  LogEx(Format('NeedCh341=%s', [B2S(Result)]));
end;

function NeedIdmvs: Boolean;
begin
  Result := CompSelected('drv_scanner') and (not IsRepairMode)
        and (not IsUninstallEntryPresent('IDMVS'));
  LogEx(Format('NeedIdmvs=%s', [B2S(Result)]));
end;

function NeedPython: Boolean;
begin
  Result := CompSelected('py') and (not IsRepairMode) and (not IsPythonInstalled);
  LogEx(Format('NeedPython=%s', [B2S(Result)]));
end;

// Python 解释器已装但离线包可能未装：修复模式外均按序跑（ps1 内部按 import 自检幂等）
function NeedPythonPackages: Boolean;
begin
  Result := CompSelected('py') and (not IsRepairMode);
  LogEx(Format('NeedPythonPackages=%s', [B2S(Result)]));
end;

function NeedWps: Boolean;
begin
  Result := CompSelected('tool_wps') and (not IsRepairMode)
        and (not IsUninstallEntryPresent('WPS'));
  LogEx(Format('NeedWps=%s', [B2S(Result)]));
end;

function InitializeSetup: Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  LogEx(Format('=== 安装开始 模式=%s 版本=%s ===', [B2S(IsRepairMode), '{#MyAppVersion}']));
end;

// 读取 Python 包安装脚本的状态文件；失败仅告警并留日志（不回滚已装应用/驱动，见 README 边界说明）
procedure CheckPythonStatus;
var
  StatusPath, Content: String;
  Raw: AnsiString;
begin
  if not CompSelected('py') then
    Exit;
  StatusPath := ExpandConstant('{tmp}\install_python.status');
  if not FileExists(StatusPath) then
  begin
    LogEx('警告：未找到 Python 包安装状态文件，请检查 install_python_packages.ps1 是否执行');
    Exit;
  end;
  if LoadStringFromFile(StatusPath, Raw) then
  begin
    Content := Trim(Raw);
    if Pos('OK', Content) = 1 then
      LogEx('Python 离线包安装并 import 自检通过')
    else
    begin
      LogEx('错误：Python 离线包安装失败 -> ' + Content);
      MsgBox(Format('Python 离线包安装失败：%s%s请查看 installer.log 后重试。', [Content, #13#10]),
        mbError, MB_OK);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    // 应用文件已复制到 {app}，此后日志落到 {app}\installer.log
    InstallLogPath := ExpandConstant('{app}\' + InstallerLogFile);
    LogEx(Format('已复制应用文件；组件：%s', [
      WizardSelectedComponents(False)]));
  end;
  if CurStep = ssDone then
  begin
    LogEx('=== 安装流程结束 ===');
    // Python 离线包安装结果校验：ps1 会写 {tmp}\install_python.status（OK / FAIL:原因）
    CheckPythonStatus;
  end;
end;
