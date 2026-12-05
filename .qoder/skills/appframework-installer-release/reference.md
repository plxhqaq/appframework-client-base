# 安装器脚本参考

## 脚本与参数

### resolve-gitversion.ps1（client/tools）

| 参数 | 说明 |
|---|---|
| `-Version X.Y.Z.N` | 显式覆盖，跳过 GitVersion，只校验四段与 ≤65535 |
| `-OutputJson <file>` | 另存 JSON：`productVersion/gitVersion/gitBranch/gitCommit/versionSource` |

stdout 固定五行 `Key=Value`：`ProductVersion`、`GitVersion`、`GitBranch`、`GitCommit`、`VersionSource`。
浅克隆、无 `.git`、GitVersion 失败均非零退出。首次使用需 `dotnet tool restore`。

### build-installer.ps1

| 参数 | 默认 | 说明 |
|---|---|---|
| `-MediaRoot` | `../../other/驱动` | 素材根绝对路径 |
| `-Configuration` | `Release` | `Debug`/`Release` |
| `-SkipPublish` | 关 | 复用 `publish/`，只重跑打包；改了应用代码禁用 |
| `-Version` | GitVersion | 四段纯数字，离线/回滚/整矩阵复用同一版本（当前全矩阵 24 包） |
| `-BuildDate` | 当天 | `yyyy-MM-dd`，写入 `AppInfo.UpdateTime`；热修保留原日期 |
| `-Branch` | `full` | 合法值来自 `scripts/components.manifest.json` 的 `families`；`default`→`full` |
| `-Engine` | `Native` | `Inno` = 归档回退（调 ISCC 编译 `legacy/AppFramework.iss`） |
| `-LicenseGuard` | `$false` | `$true` = 带授权，productKey 变 `{family}-lic`，产物独立；`$false` = 物理裁剪 + `license-guard.disabled` 标记。**PS5.1 的 `-File` 无法给 bool 参数传值**（`$true`/`1`/`True` 均报 String→Boolean 转换失败），必须 `-Command "& './build-installer.ps1' … -LicenseGuard $true"` 或在会话内直接调用 |
| `-LicensePublicKeyFile` | 自动查找 | 缺省顺序：`server/keys/license-public-key.txt` → `client/installer/license-public-key.txt`；`-LicenseGuard $true` 时找不到即 throw |
| `-AllowKeylessLicense` | 关 | 显式放行“带授权但无内置公钥”（清单 `licenseKey=none`，客户端恒 Unmanaged），仅联调用 |

执行顺序：解析版本 → 分支校验 → 产品身份（productKey）与产物目录 → 公钥解析/注入 → 素材清单 sha256 校验 → `dotnet publish`（win-x64 self-contained，`-p:BranchFamily`、`-p:LicenseGuard`）→ `appsettings.json` 版本/发布时间覆盖 → 公钥落地断言（dll 内按 UTF-16 搜前 24 字符）→ gmm_helper 单源校验 → 分支裁剪断言 → 品牌资源 → 编译（Native：构建更新器 → 打 `app.zip` → 单文件发布引导器 → 内嵌清单断言；Inno：定位 ISCC → 语言包 → 编译）→ 产包 + sha256 → `build-manifest.json`。

### build-update-package.ps1

| 参数 | 默认 | 说明 |
|---|---|---|
| `-Configuration` | `Release` | |
| `-Branch` | `full` | 同全量脚本的 family 校验 |
| `-Version` | GitVersion | 四段 |
| `-BuildDate` | 当天 | |
| `-SkipPublish` | 关 | 复用 `update-publish/` |
| `-LicenseGuard` / `-LicensePublicKeyFile` / `-AllowKeylessLicense` | 同全量 | **必须与全量包同值**，否则增量更新后授权状态会翻转 |

发布参数与全量脚本一致（`--self-contained true`、`-p:BranchFamily`、`-p:LicenseGuard`），保证两边文件集可逐文件比较。随后并入更新器、枚举全文件清单写 `manifest.json`、写 `build-info.json`、打包 `Update-{productKey}-{version}.zip`（不与全量包互相覆盖）。

### build-platform-package.ps1（新平台唯一发布入口）

> 旧服务端已停用，本脚本是新平台发布链的主入口。它负责调用旧构建脚本、生成/注入 `af-package/1` 清单，并「票据 → 直传 → 登记」。

| 参数 | 默认 | 说明 |
|---|---|---|
| `-Kind` | `full` | `full` = Setup；`incremental` = Update zip；`media` = 驱动媒体分包直传 |
| `-Branch` | `full` | family（`full/torque/hipot/servopress/resistance/motor`，取自 components.manifest.json） |
| `-Version` | GitVersion | 四段；整矩阵同版本；补清单时必须与已构建产物同版本 |
| `-LicenseGuard` | `$false` | `$true` = `{family}-lic` 独立产品线；bool 不能走 `-File`，用 `-Command` |
| `-SkipBuild` | 关 | 复用已有 Setup/Update/媒体分包，只补清单（和上传） |
| `-SkipPublish` | 关 | 传给旧脚本，复用上次 `publish/` 或 `update-publish/` |
| `-ServerUrl` | 空 | 空 = 只构建/补清单，不发网络请求；新平台示例 `http://10.1.17.221:18888` |
| `-AppKey` | 空 | 版本模块的应用上下文，客户端包用 `appframework-client` |
| `-Username` / `-Password` | — | 口令可读 `AF_PLATFORM_PASSWORD` |
| `-Token` | — | 已有访问令牌时跳过登录 |
| `-ChannelKey` | = productKey | 发布渠道键，默认保证与文件名模板一致 |
| `-Target` | `win-x64` | 必须显式具体 RID；缺省会落 any，跨平台误发 |
| `-Publish` | 关 | 登记后立即发布；缺省只登记草稿，客户端不可见 |
| `-DryRun` | 关 | 仍构建/补清单，只打印上传与登记请求，不发网络请求 |
| `-WaitSeconds` | 180 | 增量登记后等待摄取完成；0 = 不等待 |

清单落点：

- **全量**：`Output\{productKey}\af-package.json` 旁挂，不改 PE `Comments`（引导器仍按 `AF-MANIFEST/1` 自检）。管理台手工上传时 Setup 必须同时选这份旁挂；只传 exe 会按 PE 清单显示「旧版协议」。
- **增量**：`af-package.json` 注入 `Output\{productKey}\Update-{productKey}-{version}.zip` 根，不产旁挂。注入后 zip 字节变化，`update-build-manifest.json` 的 `updateSha256` 重算，`platformManifest=af-package.json`。
- 平台识别优先级：`af-package.json` → 旧 `build-info.json`/`manifest.json` → `updater-info.json`。前两者都缺失时界面显示「旧版协议」。

### publish-manifest.ps1（旧服务端，已停用）

> 仅保留历史/离线参考，不再用于发版。

| 参数 | 默认 | 说明 |
|---|---|---|
| `-ServerUrl` | `http://localhost:5000` | 不含 `/api` |
| `-ManifestPath` | 按 `-Branch` 推导 | `Output\{productKey}\build-manifest.json` |
| `-Branch` | 自动 | 这里指 productKey（可 `full-lic`）；多产品目录共存时必须给 |
| `-Username` / `-Password` | — | 密码可读 `AF_PUBLISH_PASSWORD` |
| `-Token` | — | 已有 JWT 时跳过登录 |
| `-ReleaseNotes` | 自动 | 缺省拼 GitVersion/commit/buildTime |
| `-EnabledModuleIds` / `-EnabledHardwareIds` | 清单 family | JSON 数组或逗号分隔 |
| `-SkipHashCheck` | 关 | 仅在确认清单与文件同源时 |
| `-TimeoutSeconds` | 1800 | 大包/慢链路调大 |
| `-Insecure` | 关 | 自签证书/内网 https |
| `-WhatIf` | 关 | 只打印，不发请求 |

上传端点为 `POST /api/admin/versions/upload`（multipart）。脚本刻意不用 `SupportsShouldProcess`，避免 `-WhatIf` 传染到 `Get-Item`/`Get-FileHash` 导致空引用。

### fetch-media.ps1

| 参数 | 说明 |
|---|---|
| `-MediaRoot` | 默认 `../../other/驱动` |
| `-RepoBase` | 内部制品库根；缺省读 `APPFRAMEWORK_MEDIA_REPO` |
| `-Force` | 强制重下 |

优先级：制品库 `artifactPath` → 清单 `source.uri`（公开上游）。下载后一律按 sha256 校验，不符即删；厂商件无公开 URL 时打印人工指引并以非零退出。

## 内嵌构建清单

安装包 VERSIONINFO `Comments` 写入单行清单，是引导器自检与旧服务端的识别来源。新平台优先 `af-package/1`；此串只在没有旁挂/包内清单时兜底，因此只上传全量 exe 而不带旁挂会显示「旧版协议」：

```
AF-MANIFEST/1|version=<四段>|branch=<productKey>|publishTime=<yyyy-MM-dd>|gitVersion=<FullSemVer>|gitCommit=<短sha>|modules=<逗号分隔>|hardware=<逗号分隔>|family=<family>|licenseGuard=<true|false>|productKey=<productKey>|licenseKey=<configured|none>|runtimeIdentifier=win-x64|description=<发布说明>
```

- `branch` 存的是 **productKey**（`full` 或 `full-lic`）；`family` 才是裁剪家族。旧字段位次不变，新字段一律追加在尾部（服务端解析器向后兼容）。
- `runtimeIdentifier` / `description` 供新平台登记直接读取运行时与发布说明；`description` 由 `-Description` 覆盖，缺省按产品名/版本自动生成，竖线与换行会压平，最长 4000 字符。
- 字段值不含竖线/换行；`modules`/`hardware` 取本 family 的 Id 集合，full 为空串（服务端语义：空集合 = 全加载）。
- 改动格式必须同步服务端 `InstallerBuildManifest.TryParse/Parse`。
- MSBuild 命令行里的逗号需转义为 `%2C`（否则 `MSB1006`），MSBuild 解析后仍是原串；构建末尾会用未转义原串逐字符断言。

## af-package/1 清单（新平台）

```json
{
  "schema": "af-package/1",
  "kind": "full | incremental",
  "channelKey": "<productKey>",
  "version": "1.0.0.21",
  "runtimeIdentifier": "win-x64",
  "publishTime": "2026-12-02",
  "gitVersion": "1.0.0-21",
  "gitCommit": "<short-sha>",
  "entryPoint": "AppFramework.exe",
  "modules": [],
  "hardware": [],
  "mediaRequirements": [],
  "files": [{ "path": "...", "size": 123, "sha256": "..." }]
}
```

- `full`：`modules`/`hardware` 为空数组 = 全加载；`mediaRequirements` 按 steps 的 `media/` 引用聚合，供完整包组合校验。
- `incremental`：`files` 是逐文件清单，服务端据此按需下发；`channelKey` 必须与目标版本渠道一致。
- 只改包装脚本/协议时用 `-SkipBuild` 补清单；不要手写清单或改 PE `Comments`。

## build-manifest.json 主要字段

| 字段 | 含义 |
|---|---|
| `version` / `productVersion` | 四段产品版本 |
| `branch` | 产品身份键 productKey（不是 git 分支，也不是裁剪家族） |
| `family` | 安装器裁剪家族（当前 full/torque/hipot/servopress/resistance/motor） |
| `productKey` | 安装目录名 / ARP 键后缀 / 互斥量后缀 / 更新分支名 |
| `licenseGuard` | 本包是否带授权校验（false = 物理裁剪） |
| `licenseKey` | 内置签发公钥状态：`configured` / `none` |
| `licensePublicKeySha256` | 注入 dll 的公钥串的 sha256（与服务端 `--info` 同口径） |
| `engine` / `configuration` | Native/Inno、Debug/Release |
| `gitVersion` / `gitBranch` / `gitCommit` | 追溯用；`gitBranch` 是 git 分支名 |
| `buildTime` / `sdkVersion` | UTC 构建时间、SDK 版本 |
| `fileName` / `sha256` / `sizeMB` | 安装包物理文件与哈希 |
| `runtimeIdentifier` / `description` | 目标运行时与发布说明（新平台登记直接读取） |
| `embeddedManifest` | 内嵌清单原串 |
| `modules` / `hardware` | 本 family 携带的 Id 数组（空 = 全加载） |
| `mediaRoot` / `installerSubDir` | 素材根、产物相对目录 |

## 素材目录约定（other/驱动）

```
C2A4采集卡/     1_Mini Bus Setup V1.2.5.exe · 2_npcap-1.87.exe · MiniEcatLib.dll
USB转485/       CH341SER.EXE
扫码枪/         IDMVS_STD_4.1.0_240124.exe
Python运行环境/ 1_python-3.13.7-amd64.exe · 2_包/*.whl · 3_程序/gmm_helper.py（仅校验）
WPS文档工具/    WPS_Setup_12358.exe
```

- 同类内安装顺序**不靠文件名**：`1_`/`2_` 前缀仅人读；平台组合完整包以 `media/media-order.json`（`af-media-order/1`，含媒体 `installOrder` 与 `py` 的 `packageOrder`）为唯一事实源，无清单回退 `scripts/components.manifest.json` steps 串行序。媒体分包与上传见 `appframework-media-pack` skill。
- `MiniEcatLib.dll` 由构建脚本拷入发布根，随载荷装到 `{app}` 根。
- `gmm_helper.py` 不由安装器部署；应用 `PythonScripts/` 是唯一部署源，素材副本只做哈希比对。
- `media-manifest.json` 同时约束「清单内必须存在」和「素材根不得有清单外文件」。

## 分支裁剪断言（压缩前）

| family | 必存 | 禁存 |
|---|---|---|
| `torque` | `AppFramework.Module.TorqueTest.UI.dll`、`AppFramework.Module.VirtualPosition.UI.dll`、`AppFramework.Hardware.DataAcquisition.C2A4.dll`、`AppFramework.Hardware.DataAcquisition.FY072.dll`、`AppFramework.Hardware.PLC.Modbus.dll` | `AppFramework.Module.HipotTest.UI.dll`、`AppFramework.Hardware.Instrument.TH9110.dll` |
| `hipot` | 同上禁存列 | 同上必存列 |
| `full` | 全部 | 无 |

断言与 csproj 的 `BranchFamily` 条件引用、`HardwarePlugins`/`DeviceFunctionWindows` 的 `#if` 三处同步；任何一处漏改都在这里失败，而不是到现场才发现。

`{family}-lic` 没有单独的断言表：**先剥 `-lic` 得到 family** 再套上表，同一 productKey 的两个变体文件集一致，差别只在 `#if LICENSE_GUARD` 的授权代码与公钥常量。

## Native 主线与 Inno 回退

| 项 | Native（默认） | Inno（`-Engine Inno`） |
|---|---|---|
| 产物 | 自研 WPF 引导器单文件 exe，内嵌 `app.zip` | `legacy/AppFramework.iss` 编译 |
| 额外依赖 | 无 | Inno Setup 6 + `ChineseSimplified.isl` |
| 组件/步骤事实源 | `scripts/components.manifest.json`（组装时内嵌 + 旁车） | `.iss` 的 `[Components]/[Run]`，两边需同步 |
| 体积构成 | 应用发布约 272 MB → `app.zip` 约 110 MB；引导器自包含运行时压缩后约 68 MB；Setup 约 178 MB | — |
| 静默行为 | `manual` 步骤强制可见窗口、无超时等待 | `[Run]` 不加 `Parameters` 表达人工语义 |

组件 Id 与 family 约定见 `scripts/components.manifest.json`；`tool_wps` 仅自定义勾选（`customOnly`），`app` 固定必选。分支裁剪本身由 `scripts/trim-manifest.ps1 -ManifestPath ... -Branch ... -OutputPath ...` 完成，可单独运行复现；裁剪结果既内嵌进引导器，也作为 `Output\{productKey}\components.manifest.json` 旁车。

## 授权与产品身份（§15）

- **两种独立软件**：`{family}`（默认）与 `{family}-lic` 各自拥有安装目录、每用户配置目录、ARP 键、互斥量、更新分支、备份归属；系统库（账号/角色/登录设置）全局共用。
- **裁剪两面**：`-p:LicenseGuard=false` 不编译授权视图/服务并写 `license-guard.disabled` 标记；`true` 注入公钥常量、保留授权链路。
- **公钥归一化**：脚本把公钥文本 `[\r\n;]+ → ,` 并去首尾空白/逗号后才算 sha256 与注入，因此与服务端 `--info` 的「公钥 sha256」可直接逐字符比。
- **公钥落地断言**：publish 后按 UTF-16 在 `AppFramework.Server.Shared.dll` 里搜公钥前 24 字符；搜不到只告警（权威兜底是客户端启动对账）。
- **当前部署公钥**（`http://10.1.17.221`，2026-11-19 换钥）：keyId `lk-0913a6a0aa22562d`，指纹 `SHA256:0913a6a0aa22562d4701544ef5c9b813f53b84da2784d62b510288bb838a1b98`（DER 字节口径），构建清单文本口径 sha256 `2fcd74a3e6e7ced4fa8b3c63f094b87460fbaa1180cce4a53113d55f714f643d`，全文 `MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEG9zzkpMwbanj/ItPJn4G55xafS1r6TROltuo6cUn1txQn8wB3G7+7iUcPI1llfPqvxvxzl87TTMZgNJlazH+YQ==`（P-256 SPKI base64，124 字符，公钥可公开）；自动试用 30 天 / 宽限 14 天；管理入口 `/licenses`。
- **公钥落盘**：`server/keys/license-public-key.txt`（被 `.gitignore` 忽略，不入库；换打包机需重新放），缺省找不到才退到 `client/installer/license-public-key.txt`。服务端 `--info` 默认不打印全文，需全文时加 `--show-secrets`（同段落还有 Jwt 密钥，勿整段外传）。换钥后必须更新此处并重打所有产品线。

## 产物与清理边界

- 构建中间目录：`publish/`、`update-publish/`、`updater-publish/`、`bootstrapper/bin`、`bootstrapper/payload/app.zip`（打包后即删）。
- 最终产物：`Output\{productKey}\`、`Output\media\`。
- 上述目录已在 `.gitignore` 中，不得提交；调试用临时文件（日志、探针包）在任务结束前删除。
- 安装包拉起安装时应用侧使用 `/SP- /VERYSILENT /NORESTART /SUPPRESSMSGBOXES`；勾选了未安装的驱动组件时仍会弹厂商向导，属预期。
