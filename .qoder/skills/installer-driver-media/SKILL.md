---
name: installer-driver-media
description: 为 AppFramework 安装器新增/更新驱动或绿色工具组件（components.manifest.json 组件与步骤、media-manifest.json 素材登记、C# 步骤实现、测试、文档），并把驱动媒体打包成 media-*.zip 登记到平台的驱动媒体库。Use when adding an installer driver/component, editing components.manifest.json or media-manifest.json, running pack-media.ps1, or uploading/registering driver media via build-platform-package.ps1 -Kind media.
---

# 安装器驱动与平台驱动媒体

仓库根：`C:\Users\winadmin\workspace\project\appframework-client-base`（下文路径均相对它）。
平台仓库：`C:\Users\winadmin\workspace\project\appframework-platform`（以 `docs/integration/02-versions.md` §12 为准）。

## 0. 事实源与铁律

- 组件/步骤/家族只改 [components.manifest.json](client/installer/scripts/components.manifest.json)，**不为此改 C#**。它编译期内嵌，分支裁剪时用 `-p:InstallerManifestPath` 覆盖。
- [media-manifest.json](client/installer/media-manifest.json) 是构建输入白名单：`build-installer.ps1` 会把素材根整份拷进 `Output\media` 并逐文件校验 **缺失/大小/sha256/清单外多文件**，任一不符即 throw。换素材必须同步 `size` 与 `sha256`。
- 素材根 `other/驱动` 是 gitignore 的，**驱动二进制不入库**；分发走平台驱动媒体。
- 已归档的 `client/installer/legacy/AppFramework.iss` 不维护（Native 引导器为主线）。

## 1. 新增一个驱动组件（改动点清单）

1. **素材**：放到 `other/驱动/<分类>/<文件>`；计算大小与 sha256。
2. **media-manifest.json**：追加条目
   ```json
   {
     "path": "分类/文件名",
     "size": 123,
     "sha256": "…",
     "component": "drv_xxx",
     "source": { "kind": "vendor|upstream|pypi|repo", "hint": "来源说明", "uri": "可选" },
     "artifactPath": "drivers/xxx/文件名"
   }
   ```
3. **components.manifest.json · components**：`{ "id": "drv_xxx", "label": "中文名", "inFull": true }`。
4. **families[].recommendedComponents**：只加到真正需要它的家族（对照该家族 `hardwareIds`）。
   护栏：`hipot`/`resistance` 不得推荐任何 `drv_*`（`InstallFamiliesTests` 断言）。
5. **steps[]**：`component` 即勾选门禁；**组件内安装顺序 = steps 数组序**。
   - 厂商安装包：`type: "RunExe"`，默认 `"manual": true` 且**不带 `args`**（未验证的 `/S` 会造成「退出码 0 但没装上」）。只有已验证支持静默的才允许带参数，并加进 `DriverInstallPolicyTests.SilentExemptStepIds`。
   - 绿色工具 zip：`type: "ExtractZip"`，如
     ```json
     { "id": "extract_xxx", "type": "ExtractZip", "component": "drv_xxx",
       "displayName": "正在解压 ……", "source": "media/分类/tool.zip",
       "target": "{app}\\xxx", "stripFirstDirectory": true }
     ```
   - 有官方安装器的组件可配 `detection`（`UninstallEntry`/`FileExists` 等）实现已装跳过；修复模式引擎自动跳过非 `app` 组件。
6. **测试**：
   - `InstallFamiliesTests`：家族推荐、步骤结构（type/component/source/target/strip）。
   - `DriverInstallPolicyTests`：RunExe 人工策略。
   - 新步骤类型参考 `tests/AppFramework.Installer.Tests/ExtractZipStepTests.cs`（解压、摊平、zip-slip、越界、缺媒体告警跳过）。
7. **文档**：`client/installer/README.md` §5 素材目录、§6 驱动表；`RELEASE-GUIDE.md` 组件名与人工安装说明。

## 2. 新增步骤类型（仅当现有类型不够）

按顺序改：
1. `bootstrapper/Models/InstallManifest.cs` 的 `StepDef` 加字段（带 `[JsonPropertyName]`）。
2. `bootstrapper/Engine/Steps/InstallSteps.cs` 实现 `IInstallStep`（`HandlesType`），失败抛 `InstallStepException`；目标路径必须限制在 `{app}` 内，zip 类要防 zip-slip；逐文件写入 `ctx.InstalledFiles`（卸载按清单清理）并通过 `ctx.StepSubProgress` 回报进度。
3. `bootstrapper/Engine/InstallEngine.cs`：注册实现；若步骤依赖 `media/`，加入 `RequiresMedia`（缺介质时告警跳过而非硬失败）。`MediaRelativeRefs` 已覆盖 `exe/script/packagesDir/source` 四键。
4. [scripts/steps-media-index.ps1](client/installer/scripts/steps-media-index.ps1) 扫描同一四键，自动把 `source: media/…` 纳入 `pack-media` 与全量包 `mediaRequirements`，通常无需改。
5. 补单测与文档。

## 3. 本地打包与校验

```powershell
cd client\installer
powershell -NoProfile -ExecutionPolicy Bypass -File pack-media.ps1 `
  -MediaRoot "..\..\other\驱动" -Only drv_xxx
# 产物：Output\media-packages\media-drv_xxx.zip
```

- 打包是确定性的（固定时间戳、Store 不压缩），同输入字节一致；末尾打印 sha256。
- zip 结构：`af-media.json`（schema `af-media/1`、`componentId`、`files[{path,sha256,sizeBytes}]`、`installOrder`、可选 `packageOrder`）+ `media/**`。
- **坑**：`pack-media.ps1` 优先用 `Output\media` 作媒体根；新素材未进 Output 时务必显式 `-MediaRoot`（否则会报引用缺失）。`-Only` 只能指定 steps 中确有 `media/` 引用的组件——先改清单再打包。
- 打包后核对：`componentId` 与组件 id 一致、`installOrder` 含该组件的 step id、zip 内只有 `media/` 下的文件。

## 4. 上传/登记到平台（驱动媒体）

平台（本环境）：管理台 `http://10.1.17.221:80`，API `http://10.1.17.221:18888`。
**口令、JWT 签名密钥、许可证私钥一律不进仓库/文档/日志**；口令走环境变量。

```powershell
$env:AF_PLATFORM_PASSWORD = '<现场输入>'
powershell -NoProfile -ExecutionPolicy Bypass -File build-platform-package.ps1 `
  -Kind media -SkipBuild -MediaComponents drv_xxx `
  -MediaPackagesDir "Output\media-packages" `
  -ServerUrl "http://10.1.17.221:18888" `
  -AppKey "<平台应用键>" -Username "admin"
```

脚本流程：登录 `/api/v1/admin/auth/login` → 切应用上下文 `/api/v1/admin/auth/context` → 申请票据 `POST /api/v1/admin/versions/uploads` → `PUT` 直传 → 登记 `POST /api/v1/admin/versions/media`（`mediaKey=componentId`、`sha256`、`sizeBytes`、`fileName`）。

服务端规则（详见平台仓 `docs/integration/02-versions.md` §12）：
- `mediaKey` 缺省取 `af-media.json.componentId`，小写，`^[a-z][a-z0-9_-]{1,63}$`；同一 `(mediaKey, version)` 只允许一份内容，同 sha 幂等复用。
- 首次登记自动启用；之后同键版本默认停用，`activate` 切换启用位（启用位只影响管理台完整包默认勾选）。
- 登记时服务端解压复核：声明文件必须存在且 sha/size 一致；清单外文件、路径越界、加密/符号链接 → `231` 拒绝。
- 错误码：`210` 内容未落盘/大小不符；`230` 同键同版本异内容；`231` 清单非法。

上传前先确认可达（返回 401/404 即网络通，`000` 为不可达）：

```bash
curl -s -m 5 -o /dev/null -w "%{http_code}\n" http://10.1.17.221:18888/api/v1/admin/versions/media
```

上传后复核：管理台「版本 → 驱动媒体」或 `GET /api/v1/admin/versions/media?activeOnly=true`（带登录 + context 后的 Bearer），确认目标 `mediaKey` 存在且 `isActive=true`，`sha256/sizeBytes/fileCount` 与本地包一致。

`-DryRun` 只打印将发的请求（不登录），用于核对参数。

## 5. 验证与收尾

```powershell
cd <repo>\client
dotnet test tests\AppFramework.Installer.Tests\AppFramework.Installer.Tests.csproj --disable-build-servers
dotnet build-server shutdown
powershell -NoProfile -ExecutionPolicy Bypass -File tools\check-repo-hygiene.ps1
```

- 安装器清单/步骤改动必须跑安装器测试全套（不止新用例）。
- hygiene 基线（撰写时 17 项）为既有违规；确认自己没有新增，不要顺手「修复」基线项。
- `client/**` 文本按仓库约定 CRLF 无 BOM；不要引入 BOM 或裸 LF。`other/`、`Output/` 产物不入库。
- 完整包下次构建会自动把新组件写进 `mediaRequirements`；在线更新链路只拉 `Setup-*.exe`，不拉媒体。

## 6. 常见故障

| 现象 | 处置 |
|---|---|
| 构建报「素材根存在清单外文件」 | 素材多放了未登记文件：登记进 media-manifest 或移出素材根 |
| 打包报「引用缺失」 | 素材路径与 steps 的 `media/…` 不一致，或误用了 `Output\media` 作根 |
| 平台 `231` | `af-media.json` 与 zip 内容不一致 / 路径不在 `media/` 下 / 多出未声明文件 |
| 平台 `210` | 直传未成功或 sha/size 不符：重跑上传，不要只重跑登记 |
| 平台 `230` | 同 `(mediaKey, version)` 内容变了：换 version 或先停用/删除旧行 |
| 现场日志「缺少安装介质，已跳过」 | 组合包未包含该媒体组件，或 steps 引用的 `media/` 文件不在；补齐后重跑勾选该组件 |
| 向导没有新组件 | 清单未重新构建/未裁剪进包；`components.manifest.json` 组件 id 拼写与 steps `component` 不一致 |

## 7. 参考实现

- 绿色工具解压：ADB → `drv_adb` + `extract_adb`（`ExtractZip` + `stripFirstDirectory`，解压到 `{app}\adb`，应用侧 `AdbExecutableLocator` 首选探测 `adb\adb.exe`）。
- 厂商安装器：`drv_c2a4`（mini_bus → npcap 顺序）、`drv_usb485`、`drv_scanner`、`tool_wps` 均为 `RunExe manual:true`。
- 静默例外：`py` 的 `python_runtime`（官方 `/quiet InstallAllUsers=1 …`）。
