# ST-16 客户端 Windows 安装程序

Inno Setup 6 工程，产出框架应用的单文件安装包 `Setup-{branch}-{version}.exe`：
自包含应用主体（含 .NET 运行时）+ 可选驱动/Python/工具组件按序安装、已装检测跳过、修复（`/repair`）幂等、失败中断与日志。

> 版本分支切换**不在**安装器内（属 ST-12 应用内功能）。安装器只负责「装 / 修 / 卸」。

## 1. 文件

| 文件 | 职责 |
|---|---|
| `AppFramework.iss` | 主 Inno 脚本（ISPP 参数化：`MyAppVersion`/`MyAppBranch`/`PublishDir`/`MediaRoot`） |
| `scripts/install_python_packages.ps1` | 顺序离线 `pip` 安装 whl + `-I` 隔离模式 import 自检 + 写状态文件 |
| `build-installer.ps1` | 读版本 → 自包含发布 → gmm 单源校验 → 向导位图 → ISCC 编译 → 产包并打印 sha256 |
| `assets/make-wizard-bitmaps.ps1` | 用主蓝体系生成向导位图（缺图时 `.iss` 回退 Inno 默认，不阻断构建） |
| `assets/`、`Output/`、`publish/`、`media/` | 构建产物/中间目录（已在 `.gitignore` 忽略；`assets/Setup.ico` 为可选安装器图标，缺省走系统默认）。`Output/` 下按**产品身份键**分目录：`Output/{productKey}/` 存该产品的包与两份清单（`full` 与 `full-lic` 是两个产品，互不覆盖），`Output/media/` 各产品共用 |

## 2. 前置条件

- .NET 10 SDK（用于自包含发布）。
- Inno Setup 6 + `ISCC.exe`。中文向导需 `ChineseSimplified.isl`（官方不自带）；构建脚本自动探测 Inno `Languages\` 或仓库 `installer\Languages\`，命中则中文、皆无则回退英文（不中断编译）。
- 素材目录 `other/驱动`（外部，不入库）：见 §4。

## 3. 构建

```powershell
# 默认不带授权（发行默认产品线 = {family}）；-MediaRoot 缺省时从仓库根 ..\..\other\驱动 取素材
powershell -NoProfile -ExecutionPolicy Bypass -File build-installer.ps1 -Branch full
```

产物：`Output/{productKey}/Setup-{productKey}-{version}.exe`（每个产品一个子目录，打包只清理自己目录内的旧包，不会删除其它产品的产物）；脚本末尾打印 **sha256**，上传服务端时作为 `X-Content-Sha256` 头（对接 ST-12 下载校验）。

> `productKey` = 产品身份键（§产品身份键一节）：不带授权 = `{family}`（默认），带授权 = `{family}-lic`。

> 版本更新后如何重构建、组件/静默安装、修复与故障排查——详见 [RELEASE-GUIDE.md](RELEASE-GUIDE.md)。

### 3.1 软件授权开关（`-LicenseGuard`）与公钥注入

安装包与增量包都接受 `-LicenseGuard <bool>`，**默认 `$false`（不带授权）**——默认命令的产物名与路径与历史一致：

```powershell
# 默认：不带授权（物理裁剪：Services/View\Licensing 目录不参与编译，产物仍落 Output\full\）
powershell -NoProfile -ExecutionPolicy Bypass -File build-installer.ps1 -Branch full

# 带授权：必须显式开，且要求可用的签发公钥（产物落 Output\full-lic\）
powershell -NoProfile -ExecutionPolicy Bypass -File build-installer.ps1 -Branch full -LicenseGuard $true -LicensePublicKeyFile ..\..\server\keys\license-public-key.txt
powershell -NoProfile -ExecutionPolicy Bypass -File build-update-package.ps1 -Branch full -LicenseGuard $true -LicensePublicKeyFile ..\..\server\keys\license-public-key.txt
```

- **公钥找不到就打包失败**（无公钥的包永远 `Unmanaged`，等于悄发了一个不生效的授权模块）。公钥获取途径：
  服务器 `sudo ./deploy.sh --info` 的【软件授权】段，或 `server/deploy/gen-license-key.ps1`。确实要出“有授权代码但无公钥”的包，
  显式加 `-AllowKeylessLicense`（清单记 `licenseKey=none` 并红字警告）。
- **全量与增量必须同值**（`-LicenseGuard` / `-LicensePublicKeyFile`）：不同值时，整包安装的设备带授权、
  增量更新后文件集又被改成另一种形态，现场表现为“授权时有时无”。
- 两个脚本都在 publish 后断言：`$false` → 发布目录必须有 `license-guard.disabled` 标记；`$true` → 必须没有，
  且 `AppFramework.Communication.Server.dll` 内含公钥前 24 字符（按 UTF-16 字节搜）。命令行传错或 `-SkipPublish` 复用了
  另一形态的旧产物会直接报错。
- 清单同步记 `licenseGuard` / `licenseKey` / `licensePublicKeySha256`，与服务端【软件授权】的 `SHA256:` 指纹对照即可确认两端同钥。

## 4. 产品身份键（`family` / `productKey`）

带授权与不带授权是**两种独立软件**，不是同一个产品的两种构建选项：

| | 不带授权 | 带授权 |
|---|---|---|
| `productKey`（安装目录 / ARP 键后缀 / 更新分支名 / 互斥量） | `{family}`（`full`/`torque`/`hipot`） | `{family}-lic` |
| 每用户配置（含 `license.bin`） | `%LocalAppData%\AppFramework\full\Config` | `…\full-lic\Config` |
| ARP 条目 | `AppFramework_{GUID}_full` | `…_full-lic` |
| 检查更新 / 全量覆盖安装 | 分支 `full` | 分支 `full-lic` |
| 备份应用 | 仅同分支 | 仅同分支 |
| 账号 / 角色 / 登录设置 | `%LocalAppData%\AppFramework\System` | 同左（**共用，刻意**） |

- `family` 仍只决定编译期模块/硬件裁剪、清单 `families`、离线 `media/`，**绝不把 `-lic` 混进家族判断**。
- 变体随包固化：写入内嵌 `AF-MANIFEST`（`family` / `licenseGuard` / `productKey`）与 `{app}\VersionBranch.json`
  （`currentBranch = productKey`），向导里只让用户选 `full/torque/hipot`，**不允许选授权/不授权**。
- 静默安装新增 `/LICENSEGUARD=1|0`（缺省按包内变体；与包内冲突时以包内为准并记日志），`/FAMILY=` 只接家族三值。
- 站点服务器连接（可选）：`/SERVERCONFIG="D:\secure\ServerProvisioning.json"`，缺省读 Setup 同目录
  `ServerProvisioning.json`。安装器只把显式字段合并进**当前用户**的 `ServerConnection.json`
  （每用户 ACL 隔离，写后收紧 ACL），AppKey/ApiKey 必须成对；文件含 API Key，禁止入库/入包/入日志。
- 两个变体**不可互相替代**：跨变体安装时安装器视为“未安装”（不会提示修复/升级），也不会写对方的目录与侧载；
  要换产品必须卸载重装。发布矩阵因此从 3 条产品线扩到最多 6 条，版本号与全量/增量必须**按产品线成对**。

## 5. 素材目录约定（`other/驱动`）

```
other/驱动/
|- C2A4采集卡/  1_Mini Bus Setup V1.2.5.exe · 2_npcap-1.87.exe · MiniEcatLib.dll
|- USB转485/    CH341SER.EXE
|- 扫码枪/      IDMVS_Win_CN_STD_5.1.0_260716.exe
|- ADB/         platform-tools.zip（包内顶层 platform-tools/，解压摊平到 {app}\adb）
|- Python运行环境/  1_python-3.13.7-amd64.exe · 2_包/*.whl ·（3_程序/gmm_helper.py 仅校验）
|- WPS文档工具/ WPS_Setup_12358.exe
```
- 每类子文件夹内 `N_` 前缀 = 该类内安装顺序，映射为安装步骤的**显式条目顺序**（不靠文件名自动排序）；
  例如 C2A4 必须是 `1_Mini Bus` 装完后再人工拉起 `2_npcap`。
- `MiniEcatLib.dll` 拷到 `{app}` 根目录（绑定必选 `app` 组件，保证应用启动依赖）。
- `3_程序/gmm_helper.py` **不由安装器部署**（应用 `PythonScripts` 为唯一事实源），仅由构建脚本比对哈希。

## 6. 驱动与额外安装包：人工拉起为默认策略

> **策略**：所有驱动与额外安装包默认**拉起厂商向导、由现场人员按顺序人工点完**，不优先试静默参数。
> 很多厂商 exe 不支持静默（或参数因版本而异），强推参数只会得到「退出码 0 但驱动没装上」的假成功，
> 比失败更难排查。已在现场确认支持参数化的才允许带 `args`。
>
> 实现位置：Native 引导器读 `scripts/components.manifest.json` 的步骤级 `manual: true`（引擎据此强制可见窗口、
> 不重定向输出、无超时等待，并在日志提示“请在弹出窗口中人工完成”）；归档的 Inno 方案在 `legacy\AppFramework.iss`
> 的 `[Run]` 里以“不加 Parameters”表达同一语义。两边必须同步改。

| 素材 | 安装方式 | 已装检测 | 备注 |
|---|---|---|---|
| `1_Mini Bus Setup V1.2.5.exe` | **人工**（`manual`） | 卸载键含 `Mini Bus` | C2A4 采集卡驱动包，无可用静默参数 |
| `2_npcap-1.87.exe` | **人工**（`manual`） | 服务 `NPCAP` 或 `{sys}\npcap.dll` | 原带 `/S`，现场验证会失败 → 改为在 Mini Bus 装完后人工拉起（顺序由 steps 保证） |
| `CH341SER.EXE` | **人工**（`manual`） | 卸载键含 `CH341` | WCH 自制对话框（点“安装/确定”），`/S` 未验证 → 不走静默 |
| `IDMVS_Win_CN_STD_5.1.0_260716.exe` | **人工**（`manual`） | 卸载键含 `IDMVS` | 扫码枪厂商安装向导 |
| `platform-tools.zip` | **自动解压**（`ExtractZip`） | 文件 `{app}\adb\adb.exe` | ADB 绿色工具（免安装、无卸载键）；解压摊平到 `{app}\adb`，由应用 `AdbExecutableLocator` 首选探测 |
| `1_python-3.13.7-amd64.exe` | 静默 `/quiet InstallAllUsers=1 …` | 注册表 `PythonCore\3.13` | **有意例外**：官方安装器确定支持，且 `InstallAllUsers=1` 不可省——人工向导默认装成 per-user，写不到 HKLM，后续离线包与应用侧探测会失效 |
| `WPS_Setup_12358.exe` | **人工**（`manual`） | 卸载键含 `WPS` | 大体积，默认仅自定义勾选 |

静默运行（`/VERYSILENT`）碰到 `manual` 步仍会弹出厂商向导并等人点完（日志会明确告警）；
真要无人值守，就只选 `app` 组件，驱动事后手工装。

## 7. 已装检测与修复

- **修复模式**：命令行含 `/REPAIR` → `IsRepairMode=True`，驱动/Python/工具的 `[Run]` `Check` 一律返回 False（跳过），仅重拷应用文件与 `MiniEcatLib.dll`。
- **首装/升级跳过**：各组件 `Check` 用注册表卸载键 `DisplayName` 模糊匹配 / 服务存在 / 关键文件判定，已装则不重复安装。
- 注册表读取走 `HKLM64`（`ArchitecturesInstallIn64BitMode=x64compatible`）。

## 8. 更新检查 ↔ 安装程序联动（T12）

- 应用「检查更新」→ ST-12 `UpdateClient.DownloadInstallerAsync` 按当前分支下载对应 `Setup-{branch}-{version}.exe` 并校验 `X-Content-Sha256`。
- 拉起安装：`.iss` 设 `CloseApplications=yes`+`RestartApplications=no` 处理文件占用；应用侧以 `/SP- /VERYSILENT /NORESTART /SUPPRESSMSGBOXES` 静默拉起后主动退出（改点在 ST-12 `VersionUpdateViewModel`）。
- **沿用已装组件**：同 `AppId` 升级默认继承卸载注册表已存的 `Components`；如需显式指定，拉起时传 `/COMPONENTS="app,drv_c2a4,py"`。
- 安装后临时包清理由 ST-12 侧负责（`{TempDirectory}`）。

## 9. UI 品牌化与边界

- 应用与安装器默认使用系统图标（旧公司图标已移除）；新图标就绪后在应用 csproj 配置 `ApplicationIcon` 并提供 `assets/Setup.ico` 即可。另含 `WizardStyle=modern`、主蓝 `#125FD8`/强调 `#0C3E8C` 向导位图、简体中文文案、组件选择页与素材分类同词。
- **边界**：Inno 向导为原生 Win32，按钮/进度条配色与控件样式**不可**深度重绘，且**不随应用内 8 套主题换肤**。如需 100% HandyControl 保真，另做 WPF 引导器（二期备选，本期不做）。

## 10. 风险与自测

- 驱动无静默参数/位数不符 → 交互兜底 + 64 位模式；只读介质/权限失败 → 退出码/状态文件留日志 + 提示。
- Python 顺序错乱防护 → `install_python_packages.ps1` 固定顺序数组 + 逐包 `$LASTEXITCODE` 即中断 + `--no-index` 全离线 + 收尾 `python -I -c "import numpy, sklearn"` 自检（结果写 `{tmp}\install_python.status`，安装器 `[Code]` 读取并告警）。
- 三路径验收：干净 VM 安装 / 重复安装进入修复 / 未勾组件不装 + 卸载清理应用文件。
- 日志：Inno 原生 `Setup Log *.txt` + `[Code]` 写 `{app}\installer.log`。
