# ST-16 安装包构建与版本更新指南

面向「应用发布新版本后，如何重新产出可分发的 Windows 安装包并接入在线更新」。
基础用法见 [README.md](README.md)。

---

## 0. 何时需要重新构建安装包

| 变更内容 | 是否需重新构建 | 说明 |
|---|---|---|
| 应用代码 / 依赖变化 | 是 | 走完整流程（§2） |
| 仅 `AppFramework.iss` / `[Run]` 参数 / 品牌资源变化 | 是，但可 `-SkipPublish` | 复用上次 `publish\`，只重跑 ISCC |
| 素材（驱动 / Python whl）变化 | 是，但可 `-SkipPublish` | 素材在编译期打包进 Setup.exe |
| 仅版本号（`appsettings.json`）变化 | 是 | 影响 `AppVersion` 与产物命名；版本/发布时间现由 build-installer.ps1 自动注入（见 §2 步骤 1） |
| 版本分支的模块/硬件裁剪 | **否** | 属应用内功能（ST-12），不改安装器；但需按目标分支归档安装包（§3） |

---

## 1. 前置条件（一次性）

1. **.NET 10 SDK**（本机验证为 `10.0.401`）。
2. **Inno Setup 6**，且 `ISCC.exe` 可被定位，三选一：
   - 把 Inno 安装目录（如 `C:\Program Files (x86)\Inno Setup 6`）加入 `PATH`；或
   - 保持默认安装（脚本会查注册表卸载键与 `Program Files\Inno Setup 6`）；或
   - 无需手动，脚本自动探测。
3. **简体中文语言包（可选）**：官方 Inno 6 **不自带** `ChineseSimplified.isl`（需从 Inno Translations 页下载）。构建脚本会自动探测两处位置：Inno 安装目录的 `Languages\ChineseSimplified.isl`，或仓库副本 `client\installer\Languages\ChineseSimplified.isl`；**命中则注入中文向导，皆无则自动回退内建英文（编译不再因此中断）**。想要中文向导：把 isl（UTF-8 with BOM）放进上述任一处后重建。
4. **素材目录** `other\驱动`（位于**仓库根**，与 `client`、`docs` 同级；已被 `.gitignore` 排除，不入库）。构建脚本默认回退路径即 `client\installer\..\..\other\驱动`。

---

## 2. 标准构建流程（版本更新）

### 步骤 1：版本号与发布时间（无需手工编辑）
源码 [`client/AppFramework/appsettings.json`](../AppFramework/appsettings.json) 的 `AppInfo` 节保持开发占位（`Version 1.0.0` / 固定 `UpdateTime`），**发布包内的实际值由 `build-installer.ps1` §2b 自动覆盖发布目录副本**：

- `AppInfo.Version` ← GitVersion 四段产品版本（可 `-Version` 显式覆盖）；
- `AppInfo.UpdateTime` ← 打包当天 `yyyy-MM-dd`（闪屏"发布时间"随之更新；热修重打包可用 `-BuildDate yyyy-MM-dd` 保留原发布日期）。

源码不写回，构建不产生脏工作区；包内 `AppInfo.Version` / 程序集版本 / 安装包文件名三者同源，应用「关于/检查更新」与闪屏读的都是注入后的同一副本。

### 步骤 2：执行构建
在 `client\installer\` 目录：

```powershell
# 默认分支
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1

# 指定分支与素材根
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 -Branch lineA -MediaRoot "D:\media\驱动"
```

脚本依次（Native 主线）：读版本 → `dotnet publish`（自包含 win-x64，按分支裁剪）→ gmm 单源哈希校验 → 生成向导位图 → 把发布产物压成 `app.zip` 作为资源内嵌 → 单文件压缩发布引导器 → 产 `Output\{productKey}\Setup-{productKey}-{version}.exe`。

> **体积构成（避免误判「zip 未生效」）**：应用发布约 272 MB → `app.zip` 约 110 MB（安装时由 `PayloadExtractor` 流式解压）；引导器自包含 WPF 运行时未压缩约 159 MB，开启 `-p:EnableCompressionInSingleFile=true` 后约 68 MB。故 Setup 约 178 MB。若关闭单文件压缩，Setup 会涨到约 269 MB，恰好接近发布产物体积。

### 步骤 3：取产物与 sha256
产物：`client\installer\Output\{productKey}\Setup-{productKey}-{version}.exe`（旁车 `build-manifest.json` / `components.manifest.json` 同目录）。
其中 `productKey` 是产品身份键：不带授权 = `{family}`，带授权 = `{family}-lic`（见 §3）。
增量包（`build-update-package.ps1`）的旁车清单叫 `update-build-manifest.json`——与全量清单刻意不同名，
同分支先全量后增量时两者共存互不覆盖（历史曾同名，导致增量清单覆盖掉 Setup 的 `fileName`/`sha256`）。
脚本末尾**黄色打印的 sha256** 必须记录——它是步骤 4 上传的完整性头。

> 发布说明随包生成：两个构建脚本都接受 `-Description`，缺省自动生成「产品名 + 版本 + 安装包/增量包（productKey）」。
> 说明写入内嵌清单、`build-manifest.json` / `update-build-manifest.json`，新平台上传时直接读取并在草稿阶段展示，
> 上传弹窗不再提供手填说明（上传人可能不是打包人，手填易与包内事实不一致）。

> **内嵌构建清单格式**（服务端「自动识别上传」的事实源，写在产物 VERSIONINFO `Comments`）：
> `AF-MANIFEST/1|version=…|branch=…|publishTime=…|gitVersion=…|gitCommit=…|modules=…|hardware=…|family=…|licenseGuard=…|productKey=…|licenseKey=…|runtimeIdentifier=win-x64|description=…`
> 竖线分段、`key=value`；`modules`/`hardware` 取本分支族在 `scripts\components.manifest.json` 里的
> `moduleIds`/`hardwareIds`（值内用逗号），`full` 族两值为空串 = 全加载。
> 后四段（`family`/`licenseGuard`/`productKey`/`licenseKey`）为产品变体事实源：`branch` 与 `productKey` 相等
> （带授权时都是 `{family}-lic`），`family` 永远是不带后缀的家族；安装器启动时读它决定本包是哪个产品。
> 末尾 `runtimeIdentifier` / `description` 供新平台登记直接读取：运行时不再由上传人手选，说明落入版本
> `notes` 并可在草稿阶段修正。`-Description` 缺省按「产品名 + 版本 + 安装包/增量包 + productKey」生成，
> 说明里的竖线与换行会被压平，最长 4000 字符。
> 服务端据此在**分支不存在时自动建分支**，上传无需先到 Web 手工建分支；旧包不带这些段时按「无清单信息」
> 登记（说明里会标注需人工核对）。改动格式必须同步服务端 `InstallerBuildManifest.TryParse`。

### 步骤 4：接入在线更新（对接 ST-04 / ST-12）
1. 上传 `Setup-*.exe` 到服务端文件存储，写 `versions` 表：`(branch, version, release_notes, installer_path)`。
2. 配置下载响应头 `X-Content-Sha256 = 步骤3 的 sha256`（ST-12 `UpdateClient` 下载后按此校验，不符即删除并提示重下）。
3. 客户端「检查更新」按**当前分支**（`VersionBranchSettings.CurrentBranch`）拉取更高版本 → 下载（进度条右侧可**取消**，取消后删残留包、可人工重试）→ 校验 → **拉起安装**（同 `AppId` 自动继承上次已装组件；驱动类组件未装时会弹厂商向导需人工点完）→ 应用退出释放文件锁 → 安装完成。
4. 下载落盘名取服务端 `Content-Disposition` 里的**上传原文件名**（`installer_path` 末段，含 `.exe`）：只有拿到扩展名，Shell 才能直接拉起安装器。

---

## 3. 分支与安装包归档

- 一个产品一套安装包：`-Branch` 决定 `family`，产物名与服务端 `installer_path` 分组跟**产品身份键** `productKey` 走
  （`Setup-{productKey}-{version}.exe`，`productKey` = `{family}` 或 `{family}-lic`）。
- **产物按产品分目录存放**（`Output\full\`、`Output\full-lic\`、`Output\torque\`…）：构建前的旧包清理只作用于本次
  `productKey` 的子目录，打其中一个产品不会删掉另一个产品已生成的包。
  `Output\media\` 例外：驱动/Python/WPS 素材与分支无关（700+ MB），各产品共用一份，不随产品目录重复。
- **分支裁剪本身在应用内**（ST-12 版本分支页写本地裁剪配置），安装器不感知分支功能差异；不同家族只是
  **打包时纳入的模块/硬件集合**或**素材**不同，故按 `family` 归档包即可。
- **授权变体是独立产品**（方案 §15）：`-LicenseGuard $true` 产出 `{family}-lic`，它有自己的安装目录
  （`…\AppFramework\{productKey}`）、每用户配置（含 `license.bin`）、ARP 条目与更新通道；与 `{family}` 可同机并存、
  互不覆盖、各自升级。发布矩阵 = 家族数（现 4 个：full/torque/hipot/servopress）× 两变体 = **最多 8 条产品线、16 个包**（每线全量+增量），
  **版本号、全量包、增量包必须按产品线成对一致**（漏发一条只会让该产品线停更，不会串到别的线）。
- 两个变体**不可互相替代**：跨变体安装时安装器视为“未安装”，不会写对方的目录与侧载；要换产品必须卸载重装。

---

## 4. 增量构建（未改应用代码）

只改了 `.iss`、`[Run]` 参数、品牌资源或素材时，跳过耗时的发布：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 -SkipPublish
```

前提：`client\installer\publish\` 里仍是目标版本的发布输出。改了应用代码却 `-SkipPublish` 会打进旧程序，务必整版构建。

### 4.1 软件授权开关（`-LicenseGuard`，默认 `$false`）与公钥注入

安装包与增量包都接受 `-LicenseGuard <bool>`：`false`（**默认**）时物理裁剪授权功能（`Services\Licensing` /
`View\Licensing` 不参与编译，发布目录写 `license-guard.disabled` 标记）；`true` 时带授权校验，并要求可用的签发公钥。

```powershell
# 默认：不带授权（产物 Output\full\，与历史同名同路径）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 -Branch full

# 带授权：必须显式开且给公钥（产物 Output\full-lic\）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 -Branch full -LicenseGuard $true `
  -LicensePublicKeyFile ..\..\server\keys\license-public-key.txt
```

- **公钥**：`-LicensePublicKeyFile` 缺省按序找 `server\keys\license-public-key.txt` → `client\installer\license-public-key.txt`；
  找不到就**打包失败**（无公钥的包永远 `Unmanaged`），确实要出这种包加 `-AllowKeylessLicense`（清单 `licenseKey=none` + 红字警告）。
  公钥获取：服务器 `sudo ./deploy.sh --info` 的【软件授权】段，或 `server\deploy\gen-license-key.ps1`。
- **同一产品线的全量与增量包必须同值**（`-LicenseGuard` 与 `-LicensePublicKeyFile`）。不同值时，整包安装的设备带授权、
  增量更新后又变成裁剪版，现场表现为“授权时有时无”。两份清单（`build-manifest.json` / `update-build-manifest.json`）
  均记录 `licenseGuard` / `licenseKey` / `licensePublicKeySha256`，便于发布前核对与服务端【软件授权】指纹对照。
- 两个脚本在 publish 后都断言：`$false` → 标记文件必须存在；`$true` → 必须不存在且 `AppFramework.Communication.Server.dll`
  内含公钥片段。命令行传错、或 `-SkipPublish` 复用了另一形态的旧产物，会直接报错（不会静默产出混型包）。

---

## 5. 组件与静默安装（现场部署可选项）

```powershell
# 仅装应用（现场已备驱动/Python）
Setup-default-1.0.1.exe /COMPONENTS="app" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR="D:\AppFramework"

# 应用 + 采集卡驱动 + Python
Setup-default-1.0.1.exe /COMPONENTS="app,drv_c2a4,py" /VERYSILENT /NORESTART

# 记忆/复用一次安装的选择（含组件）
Setup-default-1.0.1.exe /SAVEINF="af.ini"
Setup-default-1.0.1.exe /LOADINF="af.ini" /VERYSILENT

# 站点级服务器连接（AppKey/ApiKey/端点；文件需 ACL 保护，切不可入库/入包）
Setup-default-1.0.1.exe /VERYSILENT /SERVERCONFIG="D:\secure\ServerProvisioning.json"
```
组件名：`app`、`drv_c2a4`、`drv_usb485`、`drv_scanner`、`drv_adb`、`py`、`tool_wps`。
不带 `/COMPONENTS` 时按向导选择；升级未显式指定时 Inno 依同 `AppId` 继承上次组件集合。
`/SERVERCONFIG` 缺省读 Setup 同目录 `ServerProvisioning.json`；只合并显式字段到当前 Windows 用户的
`%LocalAppData%\AppFramework\{productKey}\Config\ServerConnection.json`（AppKey/ApiKey 必须成对）。

> ⚠ **驱动与额外安装包默认人工安装**（见 README 第 5 节）：Mini Bus、npcap、CH341、IDMVS、WPS 都是拉起厂商
> 向导等人点完（npcap 必须在 Mini Bus 装完之后）。**ADB 例外**：`drv_adb` 的 `ExtractZip` 步骤自动解压
> `platform-tools.zip` 到 `{app}\adb`，无向导、可静默完成。因此上面的 `/VERYSILENT` 示例只在驱动**已装**（已装检测会跳过）
> 或故意无人值守时真正静默：勾选了未装的驱动组件时，即使 `/VERYSILENT` 仍会弹向导并阻塞等待。
> 要真正的无人值守，用 `/COMPONENTS="app"` 只装应用，驱动事后人工装（或先用交互模式装一轮驱动）。

### 5.1 媒体安装顺序：`media/media-order.json`（af-media-order/1）

平台「下载完整包」合成的 zip = `Setup-*.exe` + 所选媒体（`media/**`）+ `media/media-order.json`
（各媒体组件 `installOrder`/`packageOrder` 的聚合清单）。引导器与脚本的顺序口径：

- **媒体步次序只信清单**：`media-order.json` 在位时，同一组件内的媒体步按其 `installOrder`（step id 序列）
  重排执行（如 `mini_bus` → `npcap`）；清单缺失/协议不认识/JSON 损坏 → 回退 `components.manifest.json`
  steps 串行序（旧「exe 同级整份 media 目录」用法行为不变），只记告警不中断。
- **文件名 `1_`/`2_` 前缀仅人读**：不参与任何排序或判定，改前缀不破坏安装（但改路径会断 steps 引用）。
- **缺介质按步逐文件判定**：组合完整包可以只携带部分媒体组件；某步引用的 `media/…` 文件不在 →
  记「缺少安装介质，已跳过（点名缺失路径）」并继续，不会把没装当已装，也不会硬失败中断。
- **Python wheel 序走清单 `packageOrder`**：`pack-media.ps1` 打包 `py` 组件时从 `2_包\包安装顺序.txt`
  固化 wheel 次序进 `af-media.json`，平台组合时透传进 `media-order.json`；`install_python_packages.ps1`
  只认该字段，无清单回退内置固定序。`包安装顺序.txt` 自 M5 起降级为人类备注（仍是打包期的顺序出处，改序要重打 py 媒体包）。
- **纯 exe 在线更新链路不受影响**：更新只拉 `Setup-*.exe`，从不拉媒体。

改驱动顺序 = 改 `components.manifest.json` steps 序（或媒体清单）→ `pack-media.ps1 -Only 组件` 重打 →
平台登记并激活新媒体包；老完整包不受影响（组合缓存按媒体 sha 组合键，天然新旧并存）。

---

## 6. 修复与卸载

- **修复**：控制面板「程序和功能」→ AppFramework → **更改** →（或命令行 `Setup-*.exe /REPAIR`）。仅重拷应用文件与 `MiniEcatLib.dll`，**跳过**已装驱动/Python。
- **卸载**：卸载器仅清应用自身文件；第三方驱动/WPS 由各自厂商卸载器处理。

---

## 7. 故障排查

| 现象 | 原因 / 处置 |
|---|---|
| `未找到 ISCC.exe` | 未装 Inno 6 或未进 PATH：安装后重试或把其目录加 `PATH` |
| 向导是英文而非中文 | 未检测到 `ChineseSimplified.isl`（官方不自带）：下载后放入 Inno `Languages\` 或仓库 `installer\Languages\` 后重建；脚本会打印「语言文件=中文」确认命中 |
| PowerShell 里中文报「意外的标记 / 字符串缺少终止符」 | 脚本非 UTF-8 **BOM**：Windows PowerShell 5.1 需 BOM，本仓库脚本已带 BOM，编辑时勿丢 |
| `素材根不存在：...other\驱动` | 素材不在默认回退路径：用 `-MediaRoot` 指绝对路径 |
| `gmm_helper.py 与素材不一致` 告警 | 应用 `PythonScripts\gmm_helper.py` 为权威部署源，素材 `3_程序` 仅比对；如确需同步请更新**应用内**脚本后重建 |
| 装完应用起不来 | 检查是否误用 `-SkipPublish` 打了旧版；或发布未自包含（本脚本默认 `--self-contained true`） |
| Python 组件装完应用仍探测不到 | 确认 `py` 组件安装段 `InstallAllUsers=1 PrependPath=1` 生效；看 `{app}\installer.log` 与 `{%TEMP}\Setup Log *.txt` |
| 日志「缺少安装介质，已跳过」或驱动次序与预期不符 | 前者是该步引用的 `media/…` 文件确实不在（组合完整包可只带部分组件，告警点名缺失路径），补齐后重跑勾上该组件即可；次序只认 `media/media-order.json`（§5.1），确认媒体包是重打并激活后的新版 |
| 升级时文件被占用报错 | 关闭正在运行的应用，或依赖 `AppMutex`+`CloseApplications` 提示；确认互斥体名 `{ProcessName}-<AppGuid>-<productKey>` 未随 `AppGuid` 变更而失配（两变体互斥量不同，故可并存） |

---

## 8. 安装器自检清单（发布前）

- [ ] 版本/发布时间由 `build-installer.ps1` 自动注入（GitVersion → `AppInfo.Version`，打包当天 → `UpdateTime`），与服务端 `versions` 登记一致；如需偏离缺省用 `-Version` / `-BuildDate` 覆盖
- [ ] `build-installer.ps1` 通过，产物 `Output\{productKey}\Setup-{productKey}-{version}.exe` 生成（`productKey` = `{family}` 或 `{family}-lic`）
- [ ] 带授权版：内嵌清单 `licensePublicKeySha256` 与服务端 `sudo ./deploy.sh --info` 的 `SHA256:` 指纹一致
- [ ] 每个产品线的全量包与增量包**同 productKey、同版本、同 `-LicenseGuard` 值**
- [ ] 记录并上传 sha256（= 服务端 `X-Content-Sha256`）
- [ ] 干净 VM 三路径抽验：安装（勾驱动/Python）→ 应用启动 + `MiniEcatLib.dll` 在根 + `import sklearn` OK → 修复不误重装 → 卸载清应用文件
- [ ] 驱动静默参数矩阵（README §5）已按真机探测回填 `AppFramework.iss [Run]`
