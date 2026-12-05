---
name: appframework-installer-release
description: 构建 AppFramework 客户端 Windows 包并按新平台 af-package/1 协议发布。覆盖全量 Setup-{productKey}-{version}.exe、增量 Update-*.zip、-SkipPublish 重打包、素材根校验与 fetch-media.ps1、分支裁剪断言、按 -LicenseGuard 出「不带授权 / 带授权」两条独立产品线、签发公钥指纹对账，以及 build-platform-package.ps1 的 af-package.json 生成/注入与上传。旧服务端与 publish-manifest.ps1 已停用，仅作历史归档。当用户要求出安装包、重打安装包、生成带授权包、生成增量更新包、上传版本到新平台、或包被平台识别为「旧版协议」需要排错时使用。
---

# AppFramework 安装包与发布链

> **发布目标只有新平台（appframework-platform）。** 旧服务端已停用，`publish-manifest.ps1` 仅作历史归档，不再用于发版。所有要登记到平台的包都必须带 `af-package/1` 清单：全量用旁挂 `af-package.json`，增量把 `af-package.json` 注入 zip 根。直接上传 `build-update-package.ps1` 的原生产物，平台会显示「旧版协议」。

所有安装器脚本位于 `client/installer/`，命令一律在该目录执行。

## 前置检查（每次开工前）

```powershell
cd client/installer
dotnet tool restore      # GitVersion 是构建的硬依赖，未还原会直接失败
```

| 依赖 | 要求 | 说明 |
|---|---|---|
| .NET SDK | `global.json` 锁定 10.0.401 | 用 `dotnet --version` 核对 |
| git | 完整历史、非浅克隆 | `resolve-gitversion.ps1` 拒绝 shallow clone |
| 素材根 | 默认 `other/驱动`（仓库根，不入库） | 缺文件/哈希不符/多出清单外文件都会 throw；增量包不需要素材根 |
| Inno Setup 6 | 仅 `-Engine Inno` 回退方案需要 | 主线 Native 引擎不需要 ISCC |
| 签发公钥 | 仅 `-LicenseGuard $true` 需要 | `server/keys/license-public-key.txt`（不入库，换机需重放）或 `-LicensePublicKeyFile`；缺失即失败 |

素材不齐先跑 `fetch-media.ps1`（幂等，已存在且哈希匹配会跳过）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\fetch-media.ps1
# 内网制品库： -RepoBase https://art.internal/af-installer  或环境变量 APPFRAMEWORK_MEDIA_REPO
```

厂商随附件（MiniEcatLib.dll、驱动套件、WPS、IDMVS）无公开 URL，必须是人工放入素材根或制品库；脚本会以非零退出并打印清单。

## 产品身份与双变体（先确定 productKey）

`productKey` 决定安装目录、每用户配置目录、ARP 键、单实例互斥量、更新分支与产物目录。**带授权与不带授权是两种独立软件**：可同机并存、各自升级、互不覆盖（系统库共用）。

| `-Branch` | `-LicenseGuard` | productKey | 产物目录 | 默认安装到 |
|---|---|---|---|---|
| `full` | `$false`（默认） | `full` | `Output\full\` | `%ProgramFiles%\AppFramework\full` |
| `full` | `$true` | `full-lic` | `Output\full-lic\` | `%ProgramFiles%\AppFramework\full-lic` |
| `torque` / `hipot` / `servopress` / `resistance` / `motor` | 同理 | `{family}` / `{family}-lic` | `Output\{productKey}\` | 同 pattern |

- `-Branch` 只管编译期裁剪（当前 family：`full/torque/hipot/servopress/resistance/motor`，合法值动态取自 `scripts/components.manifest.json` 的 `families`）；`-LicenseGuard` 只管授权能力与产品身份，两者不正交也不互换。
- 完整发布矩阵 = 全部 family × 不带/带授权 × 全量/增量；当前 6 family 即 **24 个包**（历史 4 family 时为 16）。同一次发版整矩阵用同一 `-Version`。
- 不显式写 `-LicenseGuard $true` 就永远出不带授权包（发行默认）。
- 同一次发版的所有产品线用同一个 `-Version`，避免版本漂移。
- 服务端版本线按 `branch = productKey` 区分：`full` 与 `full-lic` 是两条互不相干的线。

## 先判断要构建哪一种

| 变更内容 | 做法 |
|---|---|
| 应用代码 / 依赖变化 | 全量构建（不要 `-SkipPublish`） |
| 仅 `.iss`、组件清单、品牌资源、素材变化 | 全量脚本 + `-SkipPublish`（复用上次 `publish/`） |
| 已装客户端在线升级 | 增量更新包 `build-platform-package.ps1 -Kind incremental`（内部调旧脚本后注入 `af-package.json`） |
| 版本分支（full/torque/hipot/servopress/resistance/motor）差异 | 不需要改安装器：`-Branch` 决定编译期裁剪与内嵌清单 |
| 带不带软件授权（两种独立软件） | 加/不加 `-LicenseGuard $true`，产物与安装目录自动分开，代码无需分支判断 |

## 全量安装包

```powershell
# 默认 full 全功能，不带授权（发行默认）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1

# 专用分支 + 固定版本/发布日期（离线机、回滚、热修重打包）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 `
  -Branch torque -Version 1.0.0.123 -BuildDate 2026-10-21

# 带授权（独立产品 {family}-lic）
# 关键：bool 参数不能走 -File。PS5.1 把 -File 的值全当字符串，$true / 1 / True 都会报
#       "Cannot convert System.String to System.Boolean"。改用 -Command，或在会话内直接调用。
# 公钥缺省按 server\keys\ → client\installer\ 自动找，也可 -LicensePublicKeyFile 显式指。
powershell -NoProfile -ExecutionPolicy Bypass -Command "& './build-installer.ps1' -Branch full -LicenseGuard `$true"
# 会话内直接调用（少一层进程，最省事）：
#   Set-ExecutionPolicy -Scope Process Bypass -Force
#   & .\build-installer.ps1 -Branch full -LicenseGuard $true

# 仅重跑打包（确认未改应用代码）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 -Branch hipot -SkipPublish
```

关键行为：

- 版本由 `client/tools/resolve-gitversion.ps1` 自动解析为四段 `major.minor.patch.提交数`；`-Version` 只是覆盖，必须四段纯数字且每段 ≤ 65535。
- 源码 `client/AppFramework/appsettings.json` 保持 `1.0.0` 开发占位，脚本只覆盖发布目录副本；构建不产生脏工作区。
- `-Branch` 同时决定：`dotnet publish` 的 `-p:BranchFamily`（物理裁剪）、内嵌构建清单的 modules/hardware。合法值动态取自 `scripts/components.manifest.json` 的 `families`，旧值 `default` 映射到 `full`。
- `-LicenseGuard $true` 追加 `-p:LicenseGuard=true`，productKey 变 `{family}-lic`，产物与版本线独立；缺公钥直接失败（这是刻意的：没有公钥的授权包在客户端永远 Unmanaged），确需过渡联调才加 `-AllowKeylessLicense`。
- 产物目录按产品身份隔离：`Output\{productKey}\`。构建前只清理本产品目录的 `Setup-*.exe`，不会删除其它产品线的包。`Output\media` 共用素材（仅纯离线自取用；平台分发链路的媒体走 pack-media 分包 + 组合完整包，Setup 不含媒体）。
- 媒体安装次序**只信清单**：平台组合完整包内的 `media/media-order.json`（`af-media-order/1`）定媒体步序与 wheel 序（`packageOrder`）；`1_`/`2_` 文件名前缀仅人读，不参与任何判定；无清单回退 `components.manifest.json` steps 串行序。缺介质按步逐文件告警跳过。详见 `appframework-media-pack` skill 与 `RELEASE-GUIDE.md` §5.1。
- 新分支/新组件只改 `scripts/components.manifest.json`，不要改 C# 或脚本内的分支判断。

产物：

```
Output\{productKey}\Setup-{productKey}-{version}.exe   # 引导器单文件（内嵌 app.zip 载荷）
Output\{productKey}\build-manifest.json                # version/branch/productKey/family/licenseGuard/sha256...
Output\{productKey}\components.manifest.json           # 本 family 裁剪后的组件清单（现场可覆盖调参）
```

脚本末尾会黄色打印 `sha256`，上传服务端时作为 `X-Content-Sha256`。

## 增量更新包（新平台优先）

```powershell
# 新平台推荐：调用旧增量脚本构建，然后把 af-package.json 注入 zip 根（不发网络请求）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind incremental -Branch motor

# 带授权：参数必须与全量包逐项一致（-Branch / -LicenseGuard / 公钥同源）；bool 不能走 -File
powershell -NoProfile -ExecutionPolicy Bypass -Command "& './build-platform-package.ps1' -Kind incremental -Branch motor -LicenseGuard `$true"
# 复用上次 update-publish：追加 -SkipPublish

# 已用旧脚本产出 zip，只补清单（必须传同一 -Version；zip 被重写、sha 刷新）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind incremental -Branch motor -Version 1.0.0.21 -SkipBuild
```

产物与全量并存、互不覆盖：

```
Output\{productKey}\Update-{productKey}-{version}.zip   # app/ 前缀文件 + manifest.json + build-info.json + af-package.json
Output\{productKey}\update-build-manifest.json          # updateZip / updateSha256 / fileCount / platformManifest
```

- **平台就绪铁律**：增量 zip 根必须有 `af-package.json`（`schema=af-package/1`）。`build-update-package.ps1` 单跑只产 `manifest.json` + `build-info.json`，平台会回退识别为「旧版协议」；应先过 `build-platform-package.ps1`，或对已有 zip 跑 `-Kind incremental -SkipBuild`。
- 注入后 zip 字节变化，`update-build-manifest.json` 的 `updateSha256` 会重算；上传务必用重算后的 sha，不要沿用旧脚本打印的值。
- 增量包不带旁挂文件；`af-package.json` 只在 zip 内。全量才是 `Output\{productKey}\af-package.json` 旁挂。
- **铁律**：增量包与全量包必须同 productKey、同版本、同 `-LicenseGuard`。不同值时现场表现为「整包装的带授权，更新后授权消失 / 反而要求授权」。
- 增量包不依赖素材根，只依赖 SDK 与代码。
- 增量包内含**全量文件**，目的是让服务端按需单文件下发，不是让客户端整包下载。
- 增量清单刻意不叫 `build-manifest.json`：同名会覆盖全量清单。zip 内 `manifest.json` 是逐文件 sha256 清单，`build-info.json` 是 `AF-UPDATE-PACKAGE/1` 识别信息；新平台优先读 `af-package.json`，旧清单保留不动。

## 授权公钥对账（`-LicenseGuard $true` 必做）

当前部署环境（`http://10.1.17.221`，取自服务端部署清单的【授权签发】，2026-11-19 重新部署换钥）：

| 项 | 值 |
|---|---|
| keyId | `lk-0913a6a0aa22562d` |
| 公钥指纹 / 公钥 sha256 | `SHA256:0913a6a0aa22562d4701544ef5c9b813f53b84da2784d62b510288bb838a1b98`（**DER 字节**全量 sha256，keyId 取其前 16 位） |
| 构建清单 `licensePublicKeySha256` | `2fcd74a3e6e7ced4fa8b3c63f094b87460fbaa1180cce4a53113d55f714f643d`（**SPKI 文本**归一化后 sha256，脚本与 `--info` 口径不同，按本表对） |
| 自动试用 / 宽限 | 30 天 / 14 天 |
| 管理入口 | `http://10.1.17.221/licenses`（发放/续期/吊销/恢复、离线授权码） |

- 公钥全文（公钥可公开；换钥后整段替换本行，并重打所有产品线）：

```
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEG9zzkpMwbanj/ItPJn4G55xafS1r6TROltuo6cUn1txQn8wB3G7+7iUcPI1llfPqvxvxzl87TTMZgNJlazH+YQ==
```

- 打包机落盘（新机器/换机器必做；文件**不入库**，脚本按 `server\keys\` → `client\installer\` 顺序自动找，也可 `-LicensePublicKeyFile` 直接指）：

```powershell
New-Item -ItemType Directory -Force ..\..\server\keys | Out-Null
$key = 'MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEG9zzkpMwbanj/ItPJn4G55xafS1r6TROltuo6cUn1txQn8wB3G7+7iUcPI1llfPqvxvxzl87TTMZgNJlazH+YQ=='
[IO.File]::WriteAllText("$PWD\..\..\server\keys\license-public-key.txt", $key, [Text.UTF8Encoding]::new($false))
# 自检（必须原样输出构建清单口径的 sha256，否则用错钥，授权永远校验失败）
$t = (Get-Content ..\..\server\keys\license-public-key.txt -Raw -Encoding UTF8) -replace '[\r\n;]+', ',' -replace '^[\s,]+|[\s,]+$', ''
$h = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($t))
([BitConverter]::ToString($h)).Replace('-','').ToLower()
# 期望：2fcd74a3e6e7ced4fa8b3c63f094b87460fbaa1180cce4a53113d55f714f643d
```

- 脚本按 `[\r\n;]+ → ,` 归一化并去首尾空白后再算 sha256（构建清单口径 = SPKI 文本 sha256）；服务端 `--info` 给的「公钥 sha256」是 **DER 字节** sha256，两者口径不同，对账以上表两行为准。BOM、CRLF、多余空行都不影响文本口径。
- 打完包核对（不一致 = 用了另一把公钥，现场表现为授权永远校验失败）：

```powershell
(Get-Content .\Output\full-lic\build-manifest.json -Raw | ConvertFrom-Json) |
  Select-Object productKey,licenseGuard,licenseKey,licensePublicKeySha256
# 期望：productKey=full-lic、licenseGuard=True、licenseKey=configured、
#       licensePublicKeySha256=2fcd74a3...（上表那把，文本口径）
```

- 服务端换钥（重新生成）后：更新本记录的指纹，并**重打所有产品线**——公钥是编译期注入的，旧包不会自动跟随。
- 服务端取当前值：`sudo ./server/deploy/deploy.sh --info | sed -n '/【软件授权】/,/【运维】/p'`。

## 发布到新平台（唯一发布链）

旧服务端已停用；`publish-manifest.ps1` 只作历史归档，不要再用于发版。统一用
`build-platform-package.ps1`：`-Kind full|incremental|media`，`-Branch` 是 family，
`-LicenseGuard $true` 出 `{family}-lic`，`-ServerUrl http://10.1.17.221:18888`，
`-AppKey appframework-client`，加 `-Publish` 才发布（否则只登记草稿）。
全量旁挂 `af-package.json` 含 `mediaRequirements`（steps 的 media/ 引用按组件聚合，
与 pack-media.ps1 同源 `scripts\steps-media-index.ps1`），供平台「下载完整包」组合校验。

```powershell
# 口令走环境变量，避免进命令行历史
$env:AF_PLATFORM_PASSWORD = '***'

# 全量：构建 + 旁挂 af-package.json + 上传并发布
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind full -Branch motor -ServerUrl http://10.1.17.221:18888 `
  -AppKey appframework-client -Username admin -Publish

# 已构建全量：只补清单 + 上传（改协议/渠道/说明时不必重编译）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind full -Branch motor -SkipBuild -ServerUrl http://10.1.17.221:18888 `
  -AppKey appframework-client -Username admin -Publish

# 增量：构建 + 注入 af-package.json + 上传（登记后等待摄取）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind incremental -Branch motor -ServerUrl http://10.1.17.221:18888 `
  -AppKey appframework-client -Username admin -Publish

# 已有增量 zip：只注入清单 + 上传（必须传同一 -Version）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind incremental -Branch motor -Version 1.0.0.21 -SkipBuild `
  -ServerUrl http://10.1.17.221:18888 -AppKey appframework-client -Username admin -Publish
```

```powershell
# 驱动媒体直传（一条命令）：默认先跑 pack-media.ps1 分包，再逐份 票据→直传→登记
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind media -ServerUrl http://10.1.17.221:18888 `
  -AppKey appframework-client -Username admin

# 复用已有分包补传 / 只传部分组件（逗号分隔；-DryRun 只枚举不发请求）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind media -SkipBuild -MediaComponents drv_c2a4,py -DryRun `
  -ServerUrl http://10.1.17.221:18888 -AppKey appframework-client -Username admin
```

- 手工在管理台上传：全量 Setup **必须同时选旁挂 `af-package.json`**（界面显示「旁挂 JSON」）；只传 exe 会回退到 PE 内嵌的 `AF-MANIFEST/1`，显示「旧版协议」。增量只传 zip，但 zip 根必须已含 `af-package.json`。
- 平台显示「旧版协议」= 没有读到 `af-package/1`，不是网络/权限问题。先查全量旁挂是否随包上传、增量 zip 根是否已注入，再查 `update-build-manifest.json` 是否有 `platformManifest=af-package.json`。
- 登记默认是草稿且对客户端不可见；`-Publish` 才发布。`-DryRun` 仍会构建/补清单，只是不发网络请求。
- `-Branch` 是 family；带授权时脚本内部把 productKey 变 `{family}-lic`，渠道键也随之为 `{productKey}`。`Output\` 下多产品目录共存不会混用，但媒体构建仍按 productKey 隔离。
- 上传前脚本自动校验四段版本、文件名模板与本地 sha256；任一不符即拒绝。增量 zip 注入后 sha 变化，以脚本重算的 `updateSha256` 为准。
- 已有 JWT 用 `-Token` 跳过登录；否则 `-Username` + `-Password`/`AF_PLATFORM_PASSWORD`。内网 https 自签证书加 `-Insecure`。

## 发布矩阵整版出包（当前 24 包，可完全不上传）

发布矩阵 = 全部 family（当前 `full/torque/hipot/servopress/resistance/motor`）× 不带/带授权 × 全量/增量 = **24 个产物**（历史 4 family 为 16）。编排要点：

- **必须串行**：`publish\` 与 `update-publish\` 不随 productKey 隔离，并行构建互相覆盖。
- **同版本一次解析**：先跑 `..\tools\resolve-gitversion.ps1` 拿 `productVersion`，把同一个 `-Version` 传给全部构建（当前 24 包；构建期间提交数变了会漂版本）；`resolve-gitversion.ps1` 的 cwd 必须在仓库内（如 `client\installer`），否则报「不是 git 仓库」。
- **每条产品线都走平台包装脚本**（内部再调旧脚本并补清单），不要单跑老脚本后直接上传：
  `build-platform-package.ps1 -Kind full|incremental -Branch <family> -Version 1.0.0.N`。不带 `-ServerUrl` 就只构建、不发网络请求。
- **bool 走子进程 `-Command`**：`powershell -Command "…& '.\build-platform-package.ps1' -Branch torque -Version 1.0.0.N -LicenseGuard `$true"`，不要用 `-File` 传 bool。
- **旧脚本只是底层**：`build-installer.ps1`/`build-update-package.ps1` 只出自检用的 `build-manifest.json`/`update-build-manifest.json`，不含 `af-package/1`。若因历史原因复用了它们的产物，必须对每条产品线补跑：

```powershell
# 补旁挂 af-package.json（full）+ 把 af-package.json 注入 Update zip（incremental）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 -Kind full        -Branch full -Version 1.0.0.N -SkipBuild
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 -Kind incremental -Branch full -Version 1.0.0.N -SkipBuild
# 带授权线同样两条（bool 仍走 -Command）
```

- **残留坑**：`Output\{productKey}\af-package.json` 不会被老脚本刷新——旧文件（老版本、无 `mediaRequirements`）残留在旁会直接被平台按旧协议登记；补清单步骤会整体重写它，跑完核对 `version` 等于本次矩阵版本且 `mediaRequirements` 非空。
- 增量 zip 注入后 zip 字节变化，`update-build-manifest.json` 的 `updateSha256` 以补清单脚本的重算为准，不要沿用矩阵阶段打印的 sha。

## 构建期硬失败速查

| 报错关键字 | 原因 / 处置 |
|---|---|
| `素材根不存在` | 默认找仓库根 `other/驱动`；用 `-MediaRoot` 指绝对路径 |
| `素材缺失` / `sha256 不符` / `清单外文件` | `media-manifest.json` 是唯一事实源：补齐、重取或同步更新清单（附来源与哈希） |
| `未找到 MiniEcatLib.dll` | C2A4 采集卡目录缺文件；D8 要求失败，不得绕过 |
| `gmm_helper.py 与素材不一致` | 应用 `PythonScripts/gmm_helper.py` 是唯一部署源，素材 `3_程序` 仅比对；先改应用内脚本再同步素材 |
| `分支裁剪断言失败` | `-p:BranchFamily` 未生效或 publish 目录串件；检查 csproj 条件引用与三处 `#if` 同步 |
| `安装包内嵌构建清单校验失败` | 引导器 `BuildManifestDoc`→Description→VERSIONINFO 链路断；不要手工改产物 |
| `未找到 ISCC.exe` / `ChineseSimplified.isl` | 仅 `-Engine Inno` 路径；装 Inno 6 或把 isl 放进 `client/installer/Languages/` |
| `带授权打包必须提供签发公钥` | `-LicenseGuard $true` 但没找到公钥；按上面「授权公钥对账」放 `server/keys/license-public-key.txt` 或用 `-LicensePublicKeyFile`，不要用 `-AllowKeylessLicense` 掩盖 |
| `媒体分包目录不存在` / `未找到组件 'x' 的分包` | `-Kind media` 缺 `Output\media-packages\media-{cid}.zip`；去掉 `-SkipBuild` 让脚本先跑 pack-media.ps1，或单独重打该组件 |
| `签发公钥文件为空` / `未找到 …\AppFramework.Server.Shared.dll` | 公钥文件是空文件，或 `-SkipPublish` 复用了不含该 dll 的旧 `publish/`；删 `publish/` 重新 publish |
| `licensePublicKeySha256` 与服务端 `--info` 不一致 | 打包机放了另一把公钥（换过钥/拷贝错文件）；换回同一把并重打，否则现场授权恒失败 |
| `Cannot convert … System.String to System.Boolean`（参数 `LicenseGuard`） | 用 `-File` 传了 bool：PS5.1 下 `$true`/`1`/`True` 全绑不上（与错误提示“accept numbers”相反）。改 `-Command "& './build-installer.ps1' … -LicenseGuard $true"`，或会话内 `& .\build-installer.ps1 -LicenseGuard $true` |
| 平台包详情显示「旧版协议」 | 平台没读到 `af-package/1`：全量检查上传时是否附带旁挂 `af-package.json`，增量检查 zip 根是否已注入；补跑 `build-platform-package.ps1 -Kind ... -SkipBuild` 后按新 sha 重新上传 |
| `update-build-manifest.json` 无 `platformManifest` | zip 仍是旧脚本原生产物；注入成功后该字段应为 `af-package.json` |
| `dotnet publish 失败` / `更新器构建失败` | 先单独跑失败的命令看完整输出；不要用 `-SkipPublish` 掩盖 |

## 发布前自检

- [ ] `dotnet tool restore` 已执行，版本为四段且整矩阵（全部 family × 授权变体）全部同 `-Version`
- [ ] 构建日志末尾有 `sha256`，且与 `build-manifest.json` 一致
- [ ] `Output\{productKey}\` 内 Setup、`build-manifest.json`、`components.manifest.json` 三者同源
- [ ] 带授权包：`licenseGuard=true`、`licenseKey=configured`、`licensePublicKeySha256` 与服务端 `--info` 逐字符一致
- [ ] 增量包与全量包同 productKey、同版本、同 `-LicenseGuard`（否则现场授权时有时无）
- [ ] 走新平台登记的产物：每条产品线都过 `build-platform-package.ps1 -SkipBuild`（不带 `-ServerUrl` = 只补清单），确认 `af-package.json` 版本为本次矩阵版本、`mediaRequirements` 非空、Update zip 内已注入清单
- [ ] 需要在线更新时，增量 zip 与 `update-build-manifest.json` 同时产出
- [ ] 上传前用 `build-platform-package.ps1 ... -DryRun` 核对分支/版本/文件/清单
- [ ] 构建产物只留在 gitignore 的 `publish/`、`update-publish/`、`Output/`、`bootstrapper/payload/`，不提交

## 详细资料

- 内嵌清单格式与清单字段、素材目录约定、分支裁剪断言文件清单、Native/Inno 体积构成与回退差异：见 [reference.md](reference.md)
- 面向现场的完整流程（组件、静默安装、修复、故障排查）：`client/installer/README.md`、`client/installer/RELEASE-GUIDE.md`
