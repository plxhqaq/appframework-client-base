# 电容/电阻四模块现场开发指南（无网络环境）

> 适用模块：`InternalResistance`（内腔电阻）、`InsulationResistance`（绝缘电阻）、`Capacitance`（电容）、`EcgResistance`（ECG 电阻）
> 目标：在**现场无网络**条件下完成四模块的主逻辑、PLC 通讯与交互、仪表功能、UI 页面、MES 中转站校验/上传的改造，并能自己打出 `resistance` 分支安装包。
> 编写日期：2026-12-08（第二版：四模块独立性改造完成）。仓库：`appframework-client-base`。下文路径均相对仓库根，**符号名优先于行号**，改前先按类名/方法名搜索。

**本版最重要的变化**

1. 共享内核 `AppFramework.Module.ResistanceTest`、`AppFramework.Module.ResistanceTest.UI` 及其测试工程**已物理删除**。
2. 电容、绝缘、ECG 各自拥有完整的 `逻辑工程 + .UI 工程 + 测试工程`，四个工站**完全独立**，改一个不会影响其他模块。
3. 档案段中的「跨模块超集字段」已裁剪：电容只保留 LCR 字段，ECG 只保留公共字段，绝缘保留 Keithley/TH2690 字段。现场不会再看到「改了不生效」的占位参数。
4. 仪表引擎、PLC 握手、地址权限表、上传绑定、开工校验、重测限制均按**单模块**落地，不再有共享实现需要同步。

---

## 目录

- [0. 怎么用这份文档](#0-怎么用这份文档)
- [1. 全景速查](#1-全景速查)
- [2. 现场须知：闸门与已知限制](#2-现场须知闸门与已知限制)
- [3. 模块主逻辑修改](#3-模块主逻辑修改)
- [4. PLC 通讯接入与交互修改](#4-plc-通讯接入与交互修改)
- [5. 仪表功能修改](#5-仪表功能修改)
- [6. UI 页面修改](#6-ui-页面修改)
- [7. MES 中转站校验与上传](#7-mes-中转站校验与上传)
- [8. 现场打安装包（离线）](#8-现场打安装包离线)
- [9. 优化建议（按出发前 / 现场 / 回来后分级）](#9-优化建议按出发前--现场--回来后分级)
- [10. 现场调试最短路径与故障速查](#10-现场调试最短路径与故障速查)
- [11. 附录](#11-附录)

---

## 0. 怎么用这份文档

| 你要做的事 | 直接跳到 |
| --- | --- |
| 先看这四个模块到底是什么、各自独立的边界在哪 | [§1](#1-全景速查) |
| 现场一开机就报错 / 测不了 | [§2](#2-现场须知闸门与已知限制)、[§10 故障速查](#10-现场调试最短路径与故障速查) |
| 改测试流程、判定、重测、档案字段 | [§3](#3-模块主逻辑修改) |
| 改 PLC 地址、握手、条码、加子站 | [§4](#4-plc-通讯接入与交互修改) |
| 加仪表命令、改量程、改解析、换仪表 | [§5](#5-仪表功能修改) |
| 改工位主页 / 调试面板 / 档案编辑器 / 工位设置面板 | [§6](#6-ui-页面修改) |
| 改 MES 校验、放行、上传字段 | [§7](#7-mes-中转站校验与上传) |
| 现场编译、打包、替换 DLL | [§8](#8-现场打安装包离线) |
| 出发前想把坑填掉 | [§9](#9-优化建议按出发前--现场--回来后分级) |

**通用约定**

- 仓库根 = `appframework-client-base/`，客户端代码全在 `client/` 下。
- 构建与测试**必须分成两条独立命令**执行；构建带 `--disable-build-servers`，构建后执行 `dotnet build-server shutdown`。
- 客户端 `docs/*.md` 为 **LF、无 BOM**；手写 `.cs` / `.xaml` 为 **CRLF、无 BOM**。新建/改写文件后跑格式门（`client/tools/check-repo-hygiene.ps1`）。
- 现场改动落在**对应模块自己的工程**：逻辑改 `AppFramework.Module.{M}`，界面改 `AppFramework.Module.{M}.UI`。不存在需要「三个模块一起改」的共享层了。

---

## 1. 全景速查

### 1.1 四个模块的身份

| 模块 | ModuleId | Order | 仪表（TypeId） | 逻辑工程 | UI 工程 |
| --- | --- | --- | --- | --- | --- |
| 内腔电阻 | `InternalResistance` | 3 | `TH2518A30` | `client/AppFramework.Module.InternalResistance` | `client/AppFramework.Module.InternalResistance.UI` |
| 绝缘电阻 | `InsulationResistance` | 4 | `Keithley2602` / `TH2690`（档案内可切换） | `client/AppFramework.Module.InsulationResistance` | `client/AppFramework.Module.InsulationResistance.UI` |
| 电容 | `Capacitance` | 5 | `LcrSerial` | `client/AppFramework.Module.Capacitance` | `client/AppFramework.Module.Capacitance.UI` |
| ECG 电阻 | `EcgResistance` | 6 | `TH2518A30` | `client/AppFramework.Module.EcgResistance` | `client/AppFramework.Module.EcgResistance.UI` |

- 模块定义：`Models/{M}Definition.cs`（`Instance` 含默认档案与仪表种类），UI 入口：`{M}ModuleDescriptor.cs`（`[TestModule("{ModuleId}", Order = …)]`）。
- 测试工程：`client/tests/AppFramework.Module.{M}.Tests`。
- 模块发现走输出目录扫描 `AppFramework.Module.*.UI.dll`；逻辑工程由 `.UI` 工程引用，不会单独出现在宿主输出。

### 1.2 单模块标准目录（三个新模块同一命名模式）

以 `{M}` = `Capacitance` / `InsulationResistance` / `EcgResistance` 为例：

```
client/AppFramework.Module.{M}/
  {M}Context.cs                     待机轮询、握手对账、设备解析、安全锁存
  {M}States.cs                      Wait / Testing 状态机
  Models/
    {M}Definition.cs                模块身份、默认档案、仪表白名单
    {M}ProfileSection.cs            档案段（每模块自己的字段）
    {M}SectionValidator.cs          通用结构校验
    {M}Results.cs                   运行结果 / 读数模型
    {M}StationSection.cs            工位段（条码长度、子站）
    {M}StationSectionSerializer.cs  工位段序列化（PascalCase）
  Protocol/
    {M}PlcHandshake.cs              整字协议（地址常量 + 读写）
    {M}PlcAddressTables.cs          按工位发布 PLC 地址权限表
    IPlcWordAccess.cs               整字访问抽象
  Testing/
    I{M}Engine.cs                   引擎接口 + InstrumentCommandAdapter + EngineSupport
    {M}SubStationRunner.cs          子站执行、NG 重试、安全释放
    {M}ResultComposer.cs            结果合成
    <具体引擎与解析器>               见 §5.2

client/AppFramework.Module.{M}.UI/
  {M}ModuleDescriptor.cs
  {M}ModuleResourceDictionary.xaml
  ViewModels/  {M}StationViewModel / {M}SubStationCardViewModel / {M}DebugPanelViewModel
               {M}ProfileSectionEditorViewModel / {M}StationSettingsPanelViewModel
  Views/       与 ViewModel 一一对应

client/tests/AppFramework.Module.{M}.Tests/
  状态机 / 子站执行 / 引擎 / 仪表协调器 / PLC 地址格式 / 通道显示 / 引擎专属解析
```

> 绝缘电阻多一个 `Testing/InsulationResistanceEngineDispatcher.cs`（在 Keithley / TH2690 两引擎间选择）、`Testing/IInsulationSafetyFixture.cs`、`Testing/Th2690MeasurementParser.cs` 与 `Models/Th2690ProfileSettings.cs`。

### 1.3 「改什么 → 改哪里」总表

| 需求 | 电容 / 绝缘 / ECG（各模块内同名文件） | 内阻（历史独立实现） |
| --- | --- | --- |
| 测试主流程 | `{M}States.cs` → `{M}TestingState.ExecuteAsync` / `CompleteAsync` | `States/TestingState.cs` |
| 待机轮询 / 条码 / 入队 | `{M}Context.cs`（`PollIdleAsync` / `ReconcileSideAsync`） | `InternalResistanceContext.cs` |
| PLC 地址表 | `Protocol/{M}PlcHandshake.cs`（地址常量在文件头） | `Protocol/InternalResistanceAddressTable.cs` |
| PLC 握手读写 | `Protocol/{M}PlcHandshake.cs` | `Protocol/InternalResistancePlcHandshake.cs` |
| 仪表命令 / 解析 | 各模块 `Testing/` 下引擎与解析器（见 §5.2） | `Instrument/Th2518A30Commands.cs` + `Th2518A30ResponseParser.cs` |
| 子站执行 / NG 重测 | `Testing/{M}SubStationRunner.cs` | `Testing/InternalResistanceSubStationRunner.cs` |
| 结果合成 | `Testing/{M}ResultComposer.cs` | `Testing/InternalResistanceResultComposer.cs` |
| 档案段字段 | `Models/{M}ProfileSection.cs` | `Models/InternalResistanceProfileSection.cs` |
| 工位段字段 | `Models/{M}StationSection.cs` | `Models/InternalResistanceStationSection.cs` |
| 配置校验 | `Models/{M}SectionValidator.cs` + 引擎 `ValidateProfile` | `Models/InternalResistanceSectionValidator.cs` |
| 工位主页 UI | `{M}.UI/ViewModels|Views/{M}Station*` | `InternalResistance.UI/.../InternalResistanceStation*` |
| 调试面板 | `{M}.UI/ViewModels|Views/{M}DebugPanel*` | `InternalResistance.UI/.../InternalResistanceDebugPanel*` |
| 档案编辑器 | `{M}.UI/ViewModels|Views/{M}ProfileSectionEditor*` | 逻辑工程 `Setting/` + `.UI` View |
| 工位设置面板 | `{M}.UI/ViewModels|Views/{M}StationSettingsPanel*` | 逻辑工程 `Setting/` + `.UI` View |
| DI 注册 | `Extensions/ServiceCollectionExtensions.cs`（`Add{M}System`） | `Extensions/ServiceCollectionExtensions.cs` |

**独立性结论（现场务必记住）**

1. 四个模块各自持有状态机、上下文、协议、引擎、UI、测试；**没有任何一个文件被两个模块共用**。
2. 同一台 TH2518A-30 在 ECG 与内阻各有一份命令表/解析器；两份的**一致性由 `client/tests/AppFramework.Module.EcgResistance.Tests/Th2518A30CommandParityTests.cs` 护栏**（它引用内阻模块做对照）。改任一侧都要跑这个测试。
3. 绝缘电阻的「两台仪表」不是跨模块共享：Keithley 与 TH2690 两个引擎都在绝缘模块内，由 `InsulationResistanceEngineDispatcher` 按档案 `EngineKind` 选择。

---

## 2. 现场须知：闸门与已知限制

> 以下不是「待办清单」，而是**当前代码的真实行为**。标 🔴 的会直接导致测不了，现场必须先确认处置。

### B1 🔴 绝缘电阻（Keithley 2602）没有生产安全夹具 → 永远拒绝加压

- `Testing/IInsulationSafetyFixture.cs` 只有接口与测试假实现，没有任何生产实现或 DI 注册。
- 两道拦截都会命中：`{M}SubStationRunner` 的「未配置真实安全夹具，禁止加压测试」与 `Keithley2602InsulationEngine.RunAsync` 内的 fail-closed。
- **现场口径**：现场不使用 Keithley 时保持现状；若启用，必须实现真实夹具适配（联锁确认 / 连接 / 断开放电，**不得用软件延时代替硬件放电**），不要为了跑通把 `RequiresSafetyFixture` 改成 false。

### B2 🟠 绝缘电阻（TH2690）测量链路已实现，但回包格式待实机确认

- 加压命令不在通用白名单内，只能经 `Th2690Device.ExecuteMeasurementAsync` 的受控序列下发；任何退出路径都用独立超时做安全停止。
- 安全停止未全部生效时锁存安全故障并阻断 PLC 结果就绪。
- **仍未确认**：`FETCH:ALL_S?` 回包分隔符、无效值标记、时间戳是否随单次测量更新。见 [§5.2.3](#523-th2690-测量链路实现现状2026-12-07-落地)。

### B3 🔴 电容 LCR 的频率 / 电压 / 测量功能只校验、不下发

- `Testing/LcrSerialEngine.cs` 校验 `FrequencyHz` / `AcVoltage` / `MeasurementFunction`，但 `RunAsync` 实际只发：`SetupCommands` → `CHAN{通道号}` → `*TRG` → `QueryCommand`。
- 仪表不会因为档案里改了频率/电压/功能而改变；必须由现场把对应 SCPI 手写进 `SetupCommands`（或在引擎里补下发）。
- 通道选择 `CHAN{n}` 与触发 `*TRG` 是**硬编码**；解析器只认带电容单位后缀的数值。
- **处置**：出发前确认现场 LCR 型号的「通道选择 + 触发 + 频率/电压/功能设置 + 查询」四条命令，写进默认档案的 `SetupCommands` / `QueryCommand`，并按实机响应校准解析器（见 [§9](#9-优化建议按出发前--现场--回来后分级) P0）。

### B4 ✅ 改 PLC 参数后不再使用已释放的旧客户端

- 三个新模块的 `{M}Context` 都实现了 `RefreshPlcBinding` / `RebindPlc`，`EnsureDevices` 每次按绑定名对齐注册表里的当前实例；PLC 实例被替换或移除会立即换绑/置空，换绑时清空轮询退避。
- 现场改 PLC 参数、走设置页保存触发硬件热重载后，**不再需要重启客户端**。
- 注意：手改 JSON 只刷新配置缓存，不会创建/连接/重绑设备；必须走设置页保存。

### B5 ✅ 开工检查只跑本模块声明的端点

- 三个模块都通过 `ScopedPreTestValidation.Create(provider, definition.ModuleId)` 构造校验器，只执行 `IntegrationBindings` 里声明的 MesRelay 开工检查；不再额外跑 MES 直连过漏站。
- 未声明端点 → 不做外部校验；声明了却没有校验实现 → 恒拒绝（fail-closed）。

### B6 ✅ 上传失败可回溯；开工检查/重测限制被拒不再落库、不再上传

- 上传失败一律记日志，并按接口配置接入框架级「上传失败缓存重发」（见 [§7.5](#75-上传失败缓存重发框架能力2026-12-07-落地)）。
- **已改**：开工检查/重测限制被拒时，不再合成测试结果——**不落库、不上传**，只回写 PLC NG（`ResultWord=2`，允许时再写 `AckResultReady=1`）并弹窗报警。拒绝不再产生「一次 NG 测试」的数据。
- 断网导致开工检查不可达也属拒绝：该 SN 不会出现在 MES/本地，PLC 侧拿到 NG；恢复网络后需 PLC 重新发起该轮。

### 附带：PLC 地址权限表已按工位发布

- 三个模块描述符都覆盖 `AddressTableFactory`（`{M}PlcAddressTables.Create`），由工位上下文在 PLC 解析/换绑时按**模块内按 PLC 工位号写死的地址块基址映射**（工位 1 → 300、工位 2 → 500，0 或越界回落首个有效映射）发布。
- 工位尚未装配时功能页显示「无声明地址」；装配后即可在 PLC 功能页读写/验证寄存器。

### 档案字段裁剪对照（升级后旧档案会缺字段）

| 模块 | 当前档案段字段 | 已删除的误导字段 |
| --- | --- | --- |
| 电容 | 公共（`ChannelCount` / `Channels` / `TriggerTimeoutMs` / `Compensation`）+ LCR（`FrequencyHz` / `AcVoltage` / `MeasurementFunction` / `SetupCommands` / `QueryCommand`） | Keithley / TH2690 / 安全夹具相关 |
| ECG | 公共字段 | LCR / Keithley / TH2690 / 引擎选择 |
| 绝缘 | 公共 + Keithley（`TestVoltage` / `CurrentLimitA` / … / `SerialChannel`）+ `Th2690` 子对象 + `EngineKind` | LCR 字段 |

> 反序列化对缺失字段用默认值，**旧档案不会崩**；但旧档案里残留的已删除字段会被忽略。现场建议升级后逐工位过一遍档案编辑器并重新保存。

---

## 3. 模块主逻辑修改

### 3.1 执行链路（四模块同构）

```
PLC 启动请求（DM+1 bit0）
  → {M}Context.PollIdleAsync（待机轮询，由 StandbyPollMonitor 每 100ms 调）
      读 DM+1 / DM+10 → 读条码 DM+20 → 写 AckTesting=2 → 入队 → FireEvent(Start)
  → {M}TestingState.ExecuteAsync
      逐子站：取条码 → MES 开工检查 → 解析仪器 → Runner.RunAsync（按档案 NgRetryCount 在测试内重测，结束后才返回）
      → CompleteAsync：写结果字 DM+13 → 写 AckResultReady=1 → 合成结果 → PublishSubStationCompleted
      （开工检查/重测限制被拒：只写结果字 DM+13=NG（允许时再写 Ack=1）→ 弹窗 → 直接返回，不合成结果）
  → 工位 VM OnSubStationCompleted → 落库 → 上传
  → finally：FireEvent(Reset) 回 Wait
```

关键点：

- **待机本身不轮询**。`Wait` 状态的 `ExecuteAsync` 是空的；轮询由编排层 `StandbyPollMonitor`（默认 100ms，并发 2）调 `IStationRuntime.PollIdleAsync` 完成。
- **没有扫码状态**。四个模块 `IsScanAwaitingState` 恒 false、抢占取码三方法全是空实现。条码来自 PLC 条码区，扫码枪只是「PLC 条码为空时的兜底」，且**必须把枪的取码模式配成 `IdentifySwitch`，配成 `FirstIdle` 会静默丢码**。
- **支持手动启动（无 PLC 台架调试）**。主页顶栏「手动条码 + 开始测试」按钮：填条码点「开始测试」，把同一手动条码写进全部启用子站并入队，直接触发 Start，不依赖 PLC 请求、也不写 PLC；开工检查/重测限制/仪器连接校验照常生效。手动条码仍兼作 PLC 条码为空时的兜底。
- 配置非法 / 仪器未连接 → **逐子站回 NG，绝不触发仪器**；开工检查/重测限制拒绝 → **只回写 PLC NG 并弹窗，不落库、不上传**（见 B6）。

### 3.2 改测试流程

| 步骤 | 位置 |
| --- | --- |
| 主循环 | `{M}States.cs` → `{M}TestingState.ExecuteAsync` |
| 单子站收尾 | `{M}TestingState.CompleteAsync`（顺序：**先回写 PLC，再发布结果**；订阅者异常不得吞掉 PLC 结果） |
| 子站执行 | `Testing/{M}SubStationRunner.cs` |
| 配置下发 | 各 Engine 的 `RunAsync` 内部（每次尝试重新准备/释放） |

**改流程时的硬约束**

1. `CompleteAsync` 里 **PLC 回写必须先于结果发布**，且 PLC 回写失败只报错、不得中断下一子站——否则 PLC 永远等不到结果。
2. 异常路径必须仍然走 `ReconcilePlcAcknowledgementsAsync()`（有界 2s），停机期间也要对账。
3. 取消（`OperationCanceledException`）逐层 rethrow，不要吞成 NG。
4. 绝缘模块的安全语义：取消/异常/释放失败时必须 `BlockResultReady`，**安全未确认前不得给 PLC 发「结果就绪」**；释放失败会把结果从 OK 强制改为 Invalid。
5. 开工检查/重测限制拒绝（`rejectKind != null`）：写完 PLC NG 后**必须早退**，不得 `SetCurrentResult` / `PublishSubStationCompleted`——否则拒绝会变成一条落库并上传的 NG 记录。

### 3.3 改判定 / 补偿 / 重测

| 项 | 位置 | 现状 |
| --- | --- | --- |
| 上下限判定 | 各模块 `I{M}Engine.cs` 的 `{M}EngineSupport.InRange` | **闭区间** `lower <= v <= upper`；限值为 null 时该侧不设限 |
| 补偿 | 各模块 `{M}EngineSupport.Compensate` | 电容 / 绝缘：`raw + profile.Compensation + channel.Compensation`；ECG：先 `Math.Abs(raw)` 再按同一公式 |
| NG 重测 | `{M}SubStationRunner` | 次数取档案 `profile.NgRetryCount`（0–10，默认 2）；`maximumAttempts = Clamp(profile.NgRetryCount,0,10)+1`；**只有 `Outcome == Ng && SafetyConfirmed && !IsSafetyFaulted` 才继续重测**；重测全部结束才返回最终结果并进入落库/PLC/上传；通讯异常返回 `Invalid` **不重试**。软件设置里的框架全局重测限制是独立的开工前上传重测拦截，两者不互相替代 |
| 结果项 | `{M}ResultComposer.Compose` | `ItemName = "{子站名}-{通道Label}"`、`IsJudged = true`、`SortNumber = ChannelId`、`NodeId = "RT_{ModuleId}_{子站名}_CH{通道号}"` |
| 单位 | `{M}Definition.Unit`（电容 `F`、电阻 `Ω`） | 内阻为硬编码 `"Ω"`（`InternalResistanceResultComposer.cs`） |
| 安全故障锁存 | `{M}SubStationRunner.IsSafetyFaulted` / `ResetSafetyFaultAsync` | 绝缘与电容的引擎声明 `LatchesSafetyFault` 时生效；锁存后后续测试直接拒绝，需安全恢复后才解除 |

**现场常见诉求**

- **要采样次数 / 采样间隔**：目前没有通用的「采样次数」参数。Keithley 每通道只采 1 次、ECG 只 TRIG 1 次、内阻只有 NG 重测。采样间隔只有 Keithley 的 `SoakSeconds` / `SampleOffsetSeconds` 可配。需要新增字段 + 循环（见 [§3.4](#34-新增档案字段完整清单)）。
- **要开区间判定**：改对应模块 `EngineSupport.InRange` 的比较符（每模块各改一次，互不影响）。
- **要 Invalid 也重试**：改重测条件，注意安全语义（绝缘不得在安全未确认时重测）。

### 3.4 新增档案字段完整清单

以任一模块为例（把 `{M}` 换成目标模块）：

1. **模型**：`client/AppFramework.Module.{M}/Models/{M}ProfileSection.cs` 加属性 + `[ConfigRange]`（范围/小数位/步进写在这里，UI 会反射读取）。绝缘的 TH2690 专用参数加在 `Models/Th2690ProfileSettings.cs`。
2. **校验**：
   - 通用结构：`Models/{M}SectionValidator.ValidateProfile`（键名形如 `RT_Err_xxx`）。
   - 引擎业务：对应 Engine 的 `ValidateProfile`（电容 `LcrSerialEngine`；Keithley `Keithley2602InsulationEngine`；TH2690 `Th2690InsulationEngine`；ECG `EcgResistanceEngine` 目前返回空）。
3. **UI VM**：`{M}.UI/ViewModels/{M}ProfileSectionEditorViewModel.cs` 加绑定属性（setter 里钳制 + `SetSection`）+ 在 `Load()` 里 `Raise(nameof(...))`。
4. **UI View**：`{M}.UI/Views/{M}ProfileSectionEditorView.xaml` 加输入控件（数值用 `hc:NumericUpDown`，推荐 `{utils:ConfigRange}` 反射范围，不要写死上下限）。
5. **默认值**：`Models/{M}Definition.cs` 的 `Instance`（或 `CreateProfile`）。
6. **实际下发**：在对应 Engine 的 `RunAsync` 里加命令；只加字段不下发 = 现场以为生效了其实没生效（这正是 B3 的坑）。
7. **i18n**：新增 `RT_Err_*` / 字段名等键要同步中英文 resx。
8. **序列化**：档案段走 `ProfileJson`（**camelCase**、忽略 null、判别器 `moduleId`）；**未注册 `JsonStringEnumConverter`，枚举落盘为数字**——新增枚举成员时不要插入到中间改变已有数值。
9. **测试**：在 `client/tests/AppFramework.Module.{M}.Tests` 补最小用例（至少校验 + 一条命令/结果断言）。

> 工位段（`ModuleSectionJson`）是 **PascalCase**（`{M}StationSectionSerializer` 无命名策略），与档案段不同，别搞混。

---

## 4. PLC 通讯接入与交互修改

### 4.1 四个模块的 PLC 约束

- 能力白名单：`AllowedPlcTypeIds = { KeyenceMc, ModbusTcp, ModbusRtu }`（四个描述符一致）。
- **地址串按 PLC 类型生成**：`PlcAddressFormat.Word(plcTypeId, addressStart, offset)`
  （`client/AppFramework.Hardware.PLC/Abstractions/PlcAddressFormat.cs`）——
  基恩士 `DM{起始+偏移}`，Modbus 纯数字 `{起始+偏移}`。
  握手类不再自己拼地址，统一经 `IPlcWordAccess.Word(...)`；模块代码里**不得再出现 `DM` 字面量**。
- 全部**不使用采集器**（`AllowedCollectorTypeIds` 空集 → 工位设置页不显示采集器行）。
- `PlcStationNumber` 对四个模块**无效**（地址 = 起始 + 偏移，站号不参与计算），但编排层仍在传——现场改工位号不会改地址，别误判。
  Modbus 的**站号**由 PLC 实例自己的 `Station` 连接参数决定，与工位号无关。

**Modbus 特有的现场注意事项**

- 条码区按**请求的字符数**读取（两个 Modbus 客户端都实现了 `IPlcStringReader`），
  但**字序与字节序必须按仪表实际配置**：TCP 默认 `CDAB` + 字符串反转 `true`，RTU 默认 `CDAB` + 反转 `false`（与各自老程序一致）。
  设置页有 `字符串长度 / 32 位字序 / 字符串字节序反转` 三个参数（TCP 另有 `心跳地址`）。
- 条码读出来乱码 → 先怀疑字序/字节序，再怀疑起始地址。
- Modbus 没有位寻址语义：请求字/复位位仍在同一个 16 位字里按掩码解析（bit0 启动 / bit1 复位），
  现场 PLC 侧必须把这两个标志放在同一个保持寄存器里。
- `resistance` 安装包已带上 Modbus TCP/RTU 插件（csproj 条件组、`HardwarePlugins` 的 `#if`、
  `components.manifest.json` 与两个打包脚本的裁剪断言已同步）。

### 4.2 地址表（四模块逐字相同）

块宽 **32 字**（`BlockWords = 32`，各模块校验器里）。地址 = `PlcStationMap` 解析出的基址 + 偏移（工位 1 基址 300、工位 2 基址 500，0 或越界回落首个有效映射）；
**基恩士带 `DM` 前缀，Modbus 为纯数字**（下表示例按基恩士写法）。

| 寄存器 | 偏移 | 示例（AddressStart=300） | 类型 | 方向 | 含义 |
| --- | --- | --- | --- | --- | --- |
| StartRequest | +1 bit0 | DM301.0 | bit | PLC → 上位机 | 请求启动（掩码 `0b01`） |
| ResetRequest | +1 bit1 | DM301.1 | bit | PLC → 上位机 | 请求复位（掩码 `0b10`） |
| AckWord | +10 | DM310 | ushort | 上位机 → PLC | `0`=Idle / `1`=ResultReady / `2`=Testing |
| ResultWord | +13 | DM313 | ushort | 上位机 → PLC | `1`=OK / `2`=NG |
| Barcode | +20 | DM320 | string(24) | PLC → 上位机 | 条码区，上限 24 字符 |

定义位置：各模块 `Protocol/{M}PlcHandshake.cs` 头部的 `{M}AddressTable` 常量类；权限表在 `Protocol/{M}PlcAddressTables.cs`。

**校验规则**：工位段仅校验条码长度（1–24）、至少一个启用子站、子站名非空且不重复。地址块基址与内部心跳地址由模块 `Protocol/{M}PlcStationMap.cs` 按 PLC 工位号映射写死（工位 1/2，0 或越界回落首个有效映射），不再开放设置；通道窗口（首通道/本侧通道数）已删除，模块使用档案内全部启用通道与物理通道范围 1–16。

> ⚠️ 条码上限两边不一致：模块侧 `BarcodeLength` 上限 24 字符（=12 字），Keyence 驱动侧上限 32 字（`KeyenceMcPlcClient.cs`）。把条码长度调大可能撞 `ArgumentOutOfRangeException`。

### 4.3 握手时序（完整一轮）

1. 轮询读 `DM+1` 与 `DM+10`（两次独立读）。
2. 首次请求（`StartRequest && !hasAck && !IsBusy && !IsResultReady && 状态==Wait`）→ 读条码 `DM+20`，长度取工位段 `BarcodeLength`。
3. 条码为空 → 取主页手动输入 → 仍空且 `TimestampFallbackWhenBarcodeEmpty` → 用 `yyyyMMddHHmmssfff` 时间戳。
4. 写 `AckTesting = 2`，记账并入队，`FireEvent(Start)`。
5. 测完写 `ResultWord = 1/2` → 写 `AckResultReady = 1` → 记账为待复位。
6. PLC 拉低启动请求或置复位位 → 对账写 `AckIdle = 0` + `ResultWord = 0` 并遗忘台账。

**异常路径**

- 条码读不到（且不允许时间戳兜底）→ 需安全确认的模块 `BlockResultReady`，立即回 NG，报「已阻断 PLC 结果就绪 / 已回写 NG」。
- 复位请求（bit1）→ 立即收敛为 `AckIdle` + 结果 0。
- 已应答但启动请求撤销 → 回 `AckIdle` 并遗忘。
- 轮询失败 → 该子站 1s 退避（`PollBackoff`），同消息去重上报。
- 清理类 IO 一律 `BoundedAsync` 2s。

### 4.4 改地址 / 改握手 / 加子站

| 需求 | 做法 |
| --- | --- |
| 改偏移或取值 | 改该模块 `Protocol/{M}PlcHandshake.cs` 的地址常量（只影响本模块） |
| 改握手顺序 / 条码清洗 | 改 `{M}PlcHandshake.cs` 的 `ReadAsync` / `WriteAckAsync` / `ReadBarcodeAsync`；恢复路径在 `{M}Context.ReconcileSideAsync` |
| 改 PLC 工位号映射（地址块基址/内部心跳） | 改模块 `Protocol/{M}PlcStationMap.cs` 内写死的映射（当前工位 1 基址 300、工位 2 基址 500，心跳读写地址为空即关闭；0 或越界回落首个有效映射） |
| 换 PLC 型号 | 已内置 `KeyenceMc` / `ModbusTcp` / `ModbusRtu`；换其他协议需新增 PLC 插件，并在 `PlcAddressFormat.Word` 里补地址串写法、把类型加进 `AllowedPlcTypeIds` |
| 加 PLC 调试能力 | 地址表已按工位发布；新增地址点在 `{M}PlcAddressTables.Publish` 里追加即可 |

### 4.5 现场加/改一台 PLC 的完整步骤

1. **硬件设置 → PLC**：新增实例。`Name` 全局唯一，`TypeId` 选 `KeyenceMc` / `ModbusTcp` / `ModbusRtu`，
   按类型填连接参数（基恩士：IP/端口 5000/心跳地址如 `DM0`；Modbus TCP：IP/端口 502/站号/心跳地址/字符串长度/字序/字节序；
   Modbus RTU：串口参数/站号/心跳地址/字符串长度/字序/字节序），勾 `AutoStart`（`AutoReconnect` 默认 **false**）。
2. **硬件设置 → 工位**：给工位选该 PLC 名 + 仪器名。
3. **工位模块面板**：配 `BarcodeLength`(1–24) / `TimestampFallbackWhenBarcodeEmpty`（内阻仅 `BarcodeLength`）。地址块基址与心跳由模块 `{M}PlcStationMap.cs` 按 PLC 工位号映射写死。NG 重测次数在档案设置中配置（0–10），测试内 NG 自动重测直到 OK 或次数用尽；软件设置里的框架全局重测限制是独立的开工前上传重测拦截。
4. **保存**（必须经设置页保存才会触发硬件热重载；**手改 JSON 只会刷新配置缓存，不会创建/连接/重绑设备**）。
5. 改 PLC 连接参数后**不需要重启**（B4 已修）；但保存后请确认 PLC 设备功能窗状态恢复在线。
6. 工位数量 / 工位名 / 测试类型变化 → 仍需要重启客户端。
7. 心跳与报警节奏在 `HardwareWatchdog.json`，不进设置页，**重启生效**。

**待机轮询压力**：默认 100ms 一轮，每子站 2 次读 + 每轮对账再读，2 子站约 40–80 次/秒，全部串行挤在同一个 `SemaphoreSlim(1,1)` 上。现场建议把 `SoftwareSettings.StandbyPollIntervalMs` 调到 200–300ms。

### 4.6 与 PLC 的心跳（两层，别混）

现场说「心跳」通常指两件不同的事，配错了会互相干扰：

**第 1 层：硬件链路心跳（框架看门狗，判断链路是否半开）**

- 每台 PLC 实例在硬件设置里配「心跳地址」：基恩士默认 `DM0`，Modbus TCP 默认 `100`（数字地址）。
- `HardwareReconnectService` 周期探测：基恩士**只读**该地址判成功；Modbus 客户端支持「写槽 `HeartbeatWriteAddress` 后双向心跳（先递增值喂狗再读回确认）」，但**写槽目前不在设置页暴露**（代码已支持，需扩展插件描述符才能配），现场默认就是只读探测。
- 节奏在配置目录 `HardwareWatchdog.json`（**不进设置页，改后重启生效**）：
  `TickIntervalMs=1000`、`HeartbeatEveryTicks=5`（≈每 5 秒探一次已连接设备）、
  `HeartbeatFailThreshold=3`（≈15 秒容错后判失联）、`ProbeTimeoutMs=2000`、
  `BackoffBaseSeconds=1` / `BackoffMaxSeconds=60`（重连指数退避）、`HardwareParallelism=3`（探测并发）。
- 心跳地址**不要落在工位地址块（32 字）里**，避免和 `+1 / +10 / +13 / +20` 撞车。改地址走设置页保存（热重载，无需重启）。

**第 2 层：工位握手心跳（模块级，一轮请求/应答）**

即 [§4.3](#43-握手时序完整一轮) 的时序：`DM+1 bit0` 启动 → `DM+10=2`（Testing）→ 测完 `DM+13=1/2` 再 `DM+10=1`（ResultReady）→ PLC 拉低请求或置 `DM+1 bit1` 复位 → `DM+10=0` + `DM+13=0`。它同时承担「上位机活着并在处理本工位」的语义。

**老程序（内阻 TH2518A-30）对照**（`AppFrameworkCS/other/.../TH2518A-30/TH2518A_30_PLC.cs`）：

| 动作 | 老程序 | 现模块 |
| --- | --- | --- |
| 启动请求 | `DM+1.0` | 同 |
| 应答位 | `DM+10.1` | 同（`AckResultReady` 位/字） |
| 开始测试 | 写 `DM+10=2` | 同（`AckTesting`） |
| 结果 | `DM+13=1/2` 后 `DM+10=1` | 同（先结果字再 `AckResultReady`） |
| 复位 | 写 `DM+10=0`；复位完成清 `DM+10=0`、`DM+13=0` | 同（`ReconcileSideAsync` 对账） |
| 扫描周期 | `appsettings` 的 `ScanInterval=400ms`，一轮里先执行命令再 `ReadPLCData()` | `StandbyPollMonitor` 默认 100ms（`StandbyPollIntervalMs`，建议 200–300）；读请求/取条码/写应答在 `PollIdleAsync`，结果回写在 `TestingState.CompleteAsync` |

> 老程序还有一层通用回显握手（`PLCHeadTask`），现模块提供独立的**工站内部 PLC 心跳**（读回显地址/写心跳地址/周期 1000ms/超时 3000ms 均按 PLC 工位号写死在模块 `{M}PlcStationMap.cs` 中，当前读/写地址为空即关闭；写入递增序号并读非零回显，超时暂停接单、收到回显自动恢复），与硬件链路心跳互不干扰。校验失败路径还会在 `+14` 字 bit0 置 1（读改写保留其他位；不落库不上传），复位/正常启动时清除。

**怎么改**

| 想改 | 改哪里 |
| --- | --- |
| 链路心跳地址 | 硬件设置 → PLC → 心跳地址（基恩士 `DM0` / Modbus 数字地址）；保存即热重载 |
| 心跳节奏 / 失联阈值 / 重连退避 | `HardwareWatchdog.json`；改后重启 |
| 握手偏移（+1/+10/+13/+14/+20） | 各模块 `Protocol/{M}PlcHandshake.cs` 的 `{M}AddressTable` 常量（三个模块**各自独立**，要逐个确认） |
| 工站内部心跳（读回显/写心跳地址、周期、超时） | 模块 `Protocol/{M}PlcStationMap.cs` 按 PLC 工位号写死（当前读/写地址为空即关闭，周期 1000ms / 超时 3000ms）；工位设置面板不再暴露这些字段 |
| 握手位 / 取值语义（启动/复位同字位掩码、Ack 0/1/2、结果 1/2） | `{M}PlcHandshake.cs` + `{M}Context.PollIdleAsync` / `ReconcileSideAsync`；保持「先回写结果再发布」硬约束 |
| 待机轮询频率 | `SoftwareSettings.StandbyPollIntervalMs`（现场 200–300 推荐） |

**验证步骤**

1. PLC 功能页按地址权限表读写心跳地址与 `DM+1 / DM+10`，确认值随 PLC 变化（读不到先怀疑地址/字序，不是心跳逻辑）。
2. 拔网线：看 `Hardware` 源日志「心跳失败」累计 → 3 次判失联 → 按退避重连；恢复网线后自动在线。
3. PLC 发一轮启动：`DM+10` 变 `2`；测完 `DM+13=1/2`、`DM+10=1`；PLC 复位后两者清 `0`。
4. **手动启动不写 PLC**（无 PLC 台架用），不要用手动启动去验证握手心跳。

---

## 5. 仪表功能修改

### 5.1 抽象层与命令闸

- `IInstrumentDevice`（`client/AppFramework.Hardware/Instrument/IInstrumentDevice.cs`）：`QueryAsync` / `SendAsync` / `DataReceived` 事件。命令文本**不含结束符**（传输层追加）；响应已去结束符；未连接抛 `InvalidOperationException`，响应超时抛 `TimeoutException`。
- `IInstrumentHeartbeatControl.SuppressHeartbeat()`：测试忙期挂起心跳，避免误判失联。
- `InstrumentCommandCoordinator`：**按仪器实例隔离闸**——同一台仪表串行，不同仪表可并行；整个逻辑命令期间持闸并挂起心跳。
- 注册链路：静态清单 `client/AppFramework/Composition/HardwarePlugins.cs`（`#if BRANCH_FULL || BRANCH_RESISTANCE`）→ `BranchComposition` 裁剪 → `App.xaml.cs` 注册 → `HardwareBootstrapService.CreateInstrumentDevice` 创建 → 模块按 TypeId 白名单解析。
- **解析陷阱**：`InstrumentDeviceResolver.Resolve` 在绑定名匹配失败时**记 Warn 后回落同类型第一台**。现场绑错名字会拿到另一台同型仪表。

**闸争用现状**

| 入口 | 闸等待超时 |
| --- | --- |
| 自动化测试（子站执行 + NG 重测 + Prepare/Run/Release） | **无超时 → 无限等** |
| 电阻家族调试面板 | 10s（另加命令 10s、冷却 2s） |
| 各仪表设备功能窗控制台 | 无超时 |

→ 测试跑起来时调试面板基本不可用（10s 必超时）；反之若调试面板先占闸，自动化测试会无限等待。

### 5.2 四台仪表与引擎速查

| 仪表 | 传输 | 终止符/分帧 | 连接参数 | 引擎实现（2026-12-08 位置） | 现场可用的调试入口 |
| --- | --- | --- | --- | --- | --- |
| `LcrSerial`（电容） | 串口 | 写 `CRLF`；**CR 或 LF 任一分帧**；回显过滤 `OrdinalIgnoreCase` | 端口/波特率/数据位/停止位/校验/流控 + 3 个超时 | `client/AppFramework.Module.Capacitance/Testing/LcrSerialEngine.cs` + `LcrResponseParser.cs` | 设备功能窗控制台（**有 RawTraffic**） |
| `Keithley2602`（绝缘） | 串口 | 同上（传输层是 LCR 的逐行拷贝） | 同上（`ResponseTimeoutMs` 默认 5000） | `.../AppFramework.Module.InsulationResistance/Testing/Keithley2602InsulationEngine.cs` | 控制台（有 RawTraffic） |
| `TH2690`（绝缘） | 串口 **或** LAN | 写 `LF`；**仅 LF 分帧**；回显过滤 **大小写敏感**；**查询超时会主动拆链** | `Mode`(Com/Lan) + 端口/波特率（白名单 9600/38400/57600/115200）或 IP/端口 | `.../AppFramework.Module.InsulationResistance/Testing/Th2690InsulationEngine.cs` + `Th2690MeasurementParser.cs` | 只读诊断页（预置查询命令；自由命令禁用） |
| `TH2518A30`（ECG + 内阻） | TCP | 写 `LF`；仅 LF 分帧；**写入无超时**；**无行长上限**；读循环异常**完全静默** | 仅 IP / 端口 / 连接超时 / 响应超时（默认 30s），**无 `Validate()`** | ECG：`.../AppFramework.Module.EcgResistance/Testing/EcgResistanceEngine.cs` + `Th2518A30Protocol.cs`；内阻：`.../AppFramework.Module.InternalResistance/Instrument/Th2518A30Commands.cs` + `Th2518A30ResponseParser.cs` | 控制台（TH2518 传输层已补 Trace，控制台可看 `[TX]/[RX]`） |

**四个引擎的现状要点**

- **LCR**：`SetupCommands` → `CHAN{n}` → `*TRG` → `QueryCommand`；`FrequencyHz`/`AcVoltage`/`MeasurementFunction` 只校验不下发（B3）；调试用 `offCommand()` 用 `Environment.NewLine` 拼多行命令（仅调试命令，不走档案校验）。
- **Keithley**：`Keithley2602Commands` 集中表（文件头注明「现场调整拼写只改这里」）；**测试电压硬编码 5V**（引擎 + 模型 `[ConfigRange(5,5)]` + 编辑器 setter 三处联动）；`Configure()` 用 `Environment.NewLine` 拼 8 行 TSP 作为一条 `SendAsync`；关输出命令模块侧 `smua.output = smua.OUTPUT_OFF` 与驱动侧 `smua.source.output=smua.OUTPUT_OFF` **拼写不一致**（都合法但排查易误判）。
- **TH2690**：`ValidateProfile` 已完整（单通道强制、源量程与电压联动、`SourceRange==2` 与 `HighImpedance` 互斥、触发超时 ≥ 两延时之和 + 1s）；测量链路已实现（B2）。
- **ECG**：硬编码 `COMP:MODE ABS` 与 `SYST:MEASMODE SCAN`；**逐个复位全部 16 路**；取 `Math.Abs(raw)` 丢符号；`attempts` 硬编码为 1；`ValidateProfile` 返回空。
- **内阻**：无任何量程/速度下发命令（仪器保持现场当前设置，量程异常只能在仪表面板手工设）；每次 TRIG 原始响应写 `AppLogger.Info`；TRIG 无响应时 **rethrow** 而非继续重试。

### 5.2.1 TH2690 手册核对速查（实现测量序列用）

来源：`C:\Users\winadmin\workspace\project\docs\TH2690使用说明书.pdf`（V1.8@2026.09，140 页）。命令结束符 **LF**。

| 用途 | 命令 | 手册章节 |
| --- | --- | --- |
| 型号 | `*IDN?` | 5.6.2 |
| 功能选择 | `FUNC:FUNC RES` / `FUNC:FUNC?` | 5.6.4.1 |
| 电压源开关 | `FUNC:SRC ON\|OFF` / `FUNC:SRC?` | 5.6.4.2 |
| 电流表开关 | `FUNC:AMMET ON\|OFF` / `FUNC:AMMET?` | 5.6.4.3 |
| 清零 | `FUNC:ZERO ON\|OFF` / `FUNC:ZERO?` | 5.6.4.4 |
| 打开 / 关闭测试 | `FUNC:RUN` / `FUNC:STOP` | 5.6.4.5 / 5.6.4.6 |
| 自动返回 | `FUNC:AUTORETURN ON\|OFF` / `FUNC:AUTORETURN?` | 5.6.4.7 |
| 高阻量程 | `RES:RANGE 1..11` / `RES:RANGE?` | 5.6.7.1 |
| 测试速度 | `RES:SPEED FAST\|MID\|SLOW` / `RES:SPEED?` | 5.6.7.2 |
| 高阻计算模式 | `RES:COMP VM\|VS` / `RES:COMP?` | 5.6.7.6 |
| 电压源量程 | `SRC:RANGE 1\|2\|3` / `SRC:RANGE?` | 5.6.9.1 |
| 电压源输出值 | `SRC:VALUE <float>` / `SRC:VALUE?` | 5.6.9.2 |
| 源关闭状态 | `SRC:OFFS HIGHZ\|NORMAL\|ZERO` / `SRC:OFFS?` | 5.6.9.3 |
| 接地模式 | `SRC:GND CCOM\|FLOAT` / `SRC:GND?` | 5.6.9.4 |
| 限流电阻 | `SRC:RES HIGH\|ZERO` / `SRC:RES?`（HIGH = 20MΩ） | 5.6.9.5 |
| 测试模式 | `SYS:MEAS:MODE SING\|CONT` / `SYS:MEAS:MODE?` | 5.6.15.5 |
| 触发延时 | `SYS:TRIG:DELAY <秒>` / `?` | 5.6.15.6 |
| 触发间隔 | `SYS:TRIG:SPACE <秒>` / `?` | 5.6.15.7 |
| 源启动延时 | `SYS:SOUR:DELAY <秒>` / `?` | 5.6.15.8 |
| 量程切换速度 | `SYS:RANGE:SPEED STAND\|QUICK` / `?` | 5.6.15.9 |
| 联锁开关 | `SYS:INTERLOCK ON\|OFF` / `?` | 5.6.15.12 |
| 错误处理模式 | `SYS:HANDERROR ON\|OFF` / `?` | 5.6.15.14 |
| 取数 | `FETCH:RES?` / `FETCH:VOLT?` / `FETCH:CURR?` / `FETCH:ALL?` / `FETCH:ALL_S?` | 5.6.17 |
| 清错误码 | `HAND:ERROR` | 5.6.17.12 |

**取值语义**

- `RES:RANGE`：1=自动，2=100TΩ，3=10TΩ，4=1TΩ，5=100GΩ，6=10GΩ，7=1GΩ，8=100MΩ，9=10MΩ，10=1MΩ，11=手动。
- `SRC:RANGE`：1=−20~20V，2=0~1000V，3=−1000~0V（负压不在本期）。
- `FETCH:ALL_S?`（TH2690）**10 字段顺序**：1 电压、2 电流、3 电量、4 高阻、5 时间日期、6 电压源设定值、7 MATH、8 温度、9 湿度、10 错误码。`FETCH:ALL?` 是前 9 个。
- 自动返回（`FUNC:AUTORETURN ON`）是 **13 字段**（多出电压表/电流表/静电计量程），**不能与 `FETCH:ALL_S?` 共用解析器**。
- U 盘 CSV 样例显示：数值用科学计数、**电阻以 Ω 为单位且无单位后缀**、无效值显示 `--.--`。
- 错误码非 0 表示有错，需 `HAND:ERROR` 清除；**不得自动清错后把同一测量当合格**。

**量程与电压联动（手册表 4-3）**

- 1MΩ~100GΩ 档：电压源 20V，电流量程 200uA~2nA。
- 1TΩ~100TΩ 档：电压源 200V，电流量程 2nA~20pA。
- 手动档：电流自动或锁定，电压手动设定。
- → **不能同时放任「自动量程」和「档案指定电压」而不实机验证**。

**安全（手册 4.7 安装联锁电路）**

- 联锁开关：打开 = 输出大于 20V 时需短接联锁端子；关闭 = 无需短接。
- **施加超过 ±21V 必须把联锁端子接入联锁电路**；联锁端子断开时仪器无法施加超过 ±21V。
- 联锁闭合时电压源高端与低端间可能高达 ±1000V。
- `FUNC:STOP` 只停测试，**不等于关源**，必须单独 `FUNC:SRC OFF`。

**手册未给出、必须实机确认的三件事**

1. `FETCH:*?` 的**实际回包格式**（字段分隔符、是否带单位后缀、`--.--` 是否出现在 SCPI 回包里）。
2. **新样本判据**：手册只说 FETCH 查询「当前值」，未证明每次查询都产生新样本；当前用 `FETCH:TIME?` 前后对比作为判据。
3. **超量程表示**（OVERFLOW / `--.--` / 特定大数）——不得把超量程自动判为合格。

### 5.2.2 TH2518A-30 老程序核对结论（已核对，未发现迁移错误）

内阻模块的 TH2518 命令表来自现场正在使用的设备软件。已与老程序
`AppFrameworkCS\other\EquipmentHostComputer\EquipmentHostComputer.Drive\TH2518A-30\TH2518_SCPI.cs`
逐条比对：

- **9 条命令字符串逐字符一致**：`*IDN?`、`TRIG`、`DISP:PAGE MEAS`、`DISP:PAGE?`、`COMP:STAT ON`、
  `COMP:STAT?`、`COMP:MODE {ATOL|PTOL|ABS}`、`SYST:MEASMODE {SCAN|SEQ}`、`SYST:MEASMODE?`、
  `CHAN{n}:STAT {ON|OFF}`、`CHAN{n}:RES:{mode}:{UPP|LOW} {value}`。
- **解析规则完全吻合**：`;` 分段、`,` 分字段、`CH` 前缀去 2 字符、状态位 `+01` 判 OK、
  取绝对值后加通道补偿。
- **传输约定一致**：TCP 端口 8000、命令结束符 LF。
- **不下发量程/速度与老程序实际行为一致**（老程序里 `FUNC:RANG` / `APER` / `APER:AVER` 等只有定义、
  无调用点），不是迁移遗漏。

**工作区内没有 TH2518 手册**，以下三条**无法用手册判定**，现场需用调试面板自由命令框实测：

| 项 | 现状 | 老程序依据 |
| --- | --- | --- |
| `SYST:MEASMODE SCAN` **写入** | ECG 每次测试都会下发 | 老程序**从未写入**，只在读回时判断 `== "SCAN"` |
| `SYST:MEASMODE SEQ` | 内阻在 `ForceScanMode=false` 时下发 | 老程序里**完全查不到** |
| `CHAN{n}:RES:{mode}:LOW {value}` **写入** | 新客户端用 `LOW` + `double` + `0.###` | 老程序写用 `:Low`（混合大小写）、形参 `int`，且**该写入被注释掉从未执行** |

**老程序在用、新客户端缺失的两条**（功能缺口，非抄错）：

- `COMP:RES:{mode}:UPP/Low` —— 老程序**非扫描（SEQ）路径**用它下发全局比较器上下限；新客户端两版命令表都没有。
- `FUNC:ADJ:EXE` —— 老程序设置页「ADJ 校准」按钮在用。

> 结论：**内阻命令表没有迁移出错**。ECG 与内阻两份命令表/解析器由
> `client/tests/AppFramework.Module.EcgResistance.Tests/Th2518A30CommandParityTests.cs` 护栏比对，
> 改一处必须同步另一处。

### 5.2.3 TH2690 测量链路实现现状（2026-12-07 落地）

**分层与安全边界**

- 加压命令 `FUNC:SRC ON` / `FUNC:AMMET ON` / `FUNC:RUN` **不在通用命令白名单内**——
  `Th2690Commands.ValidateSend` 一律拒绝，调试页与自由命令**无法加压**。
- 只能经 `Th2690Device.ExecuteMeasurementAsync(Th2690MeasurementRequest)` 的受控序列下发，
  序列固定为：源必须处于关闭态 → 下发配置（源仍关闭）→ 读回 `SRC:VALUE?` 校验 →
  联锁校验 → `FETCH:TIME?` 取前置时间 → 加压触发 → 稳定等待（期间**不发任何命令**，
  因为传输层查询超时会主动拆链）→ `FETCH:ALL_S?` 取数 → `FETCH:TIME?` 取后置时间 →
  **finally 用独立超时做安全停止**。
- 安全停止未全部生效时抛异常，引擎返回 `SafetyConfirmed=false`，执行器锁存安全故障并阻断 PLC 结果就绪。
- 稳定等待 = `SYS:TRIG:DELAY + SYS:SOUR:DELAY`，**不下发命令**，避免拆链。
- 联锁一律发 `SYS:INTERLOCK ON`；源量程为 2（0~1000V）时档案必须勾选「已确认接入联锁电路」，
  否则校验失败、禁止加压（`RT_Err_Th2690Interlock`）。

**配置命令（源关闭态下发，通用白名单放行）**

`FUNC:FUNC RES`、`SYS:MEAS:MODE SING`、`FUNC:AUTORETURN OFF`、`FUNC:ZERO OFF`、`SYS:INTERLOCK ON`、
`SRC:GND`、`SRC:RES`、`SRC:OFFS`、`SRC:RANGE`、`SRC:VALUE`、`RES:RANGE`、`RES:SPEED`、`RES:COMP`、
`SYS:TRIG:DELAY`、`SYS:SOUR:DELAY`。参数取值由白名单按前缀 + 取值范围校验。

**解析（`client/AppFramework.Module.InsulationResistance/Testing/Th2690MeasurementParser.cs`）**

- 按手册 10 字段顺序：第 4 个是高阻（Ω），第 10 个是错误码。
- **只按逗号切分**；拿不到 10 段、数值非法、错误码非数字一律判失败（fail-closed）。
  刻意不做空白回退——时间日期字段本身含空格，按空白切会静默错位取到别的字段。
- `--.--` / `OVERFLOW` / `OVER` / `INF` / `NaN` 视为**无有效读数**，判 Invalid，**不得判为合格**。
- 错误码非 0 → Invalid，并提示需 `HAND:ERROR` 清除后由人工确认；**不自动清错后把同一测量当合格**。
- **新样本判据**：取数前后各读一次 `FETCH:TIME?`，时间戳未变化即判「疑似未产生新样本」→ Invalid。
  若实机发现时间戳不随测量更新，需改判据（原始前后值会写进设备日志）。

**现场必须确认的三件事**（手册未给回包样例）

1. `FETCH:ALL_S?` 的**实际分隔符**（当前按逗号）。
2. **无效值/超量程**在 SCPI 回包里的表示（当前按 `--.--` 等标记）。
3. **时间戳是否随单次测量更新**（当前作为新样本判据）。

抓法：跑一次测量后看设备日志里的
`TH2690 measurement captured; timeBefore=... timeAfter=... raw=...`（`Th2690Device` 会打原始回包）。

**相关测试**

- `client/tests/AppFramework.Module.InsulationResistance.Tests/Th2690MeasurementParserTests.cs`（解析 fail-closed）
- `client/tests/AppFramework.Hardware.Instrument.Serial.Tests/Th2690MeasurementSequenceTests.cs`
  （命令顺序、源未关/读回不符/联锁未开时拒绝加压、末尾必为安全停止、通用 Send 仍拒绝加压命令）
- `client/tests/AppFramework.Module.InsulationResistance.Tests/Th2690InsulationEngineTests.cs`（引擎生命周期与安全释放）

### 5.3 现场改动场景

**A. 加一条命令**

| 仪表 | 必改文件（均在对应模块内） |
| --- | --- |
| LCR | `AppFramework.Module.Capacitance/Testing/LcrSerialEngine.cs`（`GetDebugCommands()` 或 `RunAsync` 序列） |
| Keithley | `AppFramework.Module.InsulationResistance/Testing/Keithley2602InsulationEngine.cs` 的 `Keithley2602Commands` + `GetDebugCommands()` |
| TH2690 | ① **必须先加进** `client/AppFramework.Hardware.Instrument.TH2690/Th2690Commands.cs` 的白名单（不加直接 `ArgumentException`）；② `Th2690InsulationEngine.GetDebugCommands()`；③ 可选：诊断页 VM/View |
| TH2518（ECG） | `AppFramework.Module.EcgResistance/Testing/Th2518A30Protocol.cs` + `EcgResistanceEngine.cs` |
| TH2518（内阻） | `AppFramework.Module.InternalResistance/Instrument/Th2518A30Commands.cs` + `Testing/InternalResistanceSubStationRunner.cs` |

> ⚠️ **TH2518 的命令表和解析器有两份**（ECG 一份、内阻一份），改命令**必须同步两处**并跑 `Th2518A30CommandParityTests`。

**B. 加可配参数（量程 / 采样次数 / 容差 / 超时）**

1. 模型加属性 + `[ConfigRange]`（`{M}ProfileSection.cs`；TH2690 加 `Th2690ProfileSettings.cs`）。
2. 对应 Engine 的 `ValidateProfile`。
3. 编辑器 VM 属性 + `Load()` 的 `Raise`。
4. 编辑器 View。
5. `{M}Definition.cs` 默认值。
6. **在 `RunAsync` / `PrepareAsync` 里真正下发**（只加字段不下发 = 假生效）。

**C. 改解析 / 判定**

| 目标 | 位置 |
| --- | --- |
| 电容单位/正则 | `AppFramework.Module.Capacitance/Testing/LcrResponseParser.cs` |
| Keithley 采样对解析 | `Keithley2602InsulationEngine.cs`（`SamplePair` 正则 + `TryParseSample`） |
| Keithley 电压容差/限流/最小可报告电流 | 同上 `RunAsync` 内三道校验 |
| TH2518 状态位判定（`"+01"`） | ECG：`Th2518A30Protocol.cs`；内阻：`Th2518A30ResponseParser.cs` |
| TH2518 限值格式化精度 | 两份命令表的 `ChannelLimit`（`"0.###"` = **仅 3 位小数**，毫欧级限值会被舍） |

**D. 换仪表型号**

1. 同型不同台 → 只改硬件设置页配置，不改代码。
2. 同族不同型号（命令不同）→ 改该模块命令表 + 解析器；若终止符/分帧不同，还要改对应 `*Transport.cs`。
3. 全新 TypeId → `HardwareDeviceTypes` 加常量 → 新驱动工程（Options / Transport / Device / Plugin）→ `HardwarePlugins.cs` 追加 → `DeviceFunctionWindows.cs` 追加功能窗 → 目标模块 `Capabilities.AllowedInstrumentTypeIds` → 该模块的引擎枚举/分发（绝缘改 `InsulationResistanceEngineKind` + `Dispatcher`）→ 新 Engine → 描述符 `ContributeServices()`。**只动目标模块，不影响其他工站。**

**E. 现场抓原始报文**

- LCR / Keithley / TH2690：设备功能窗有 `RawTraffic` 面板。
- TH2518：传输层已补 Trace（设备日志 + 控制台 `[TX]/[RX]`）；ECG / 内阻引擎也会把 TRIG 原始响应写 `AppLogger.Info`。

### 5.4 现场调试面板

- 三个新模块各自有调试面板：`{M}.UI/ViewModels/{M}DebugPanelViewModel.cs` + `Views/{M}DebugPanelView.xaml`。
- 预置命令来自 `Engine.GetDebugCommands()`；绝缘按 `EngineKind` 取当前引擎的命令并在切换时刷新。
- **TH2690 引擎下禁用自由命令输入**（`CanEditFreeCommand == false`）；已预置查询命令可用，但加压类命令仍被 `Th2690Commands.ValidateSend` 拒绝。
- 面板与自动化测试**共用同一把仪器闸**；面板有 10s 闸等待 + 10s 命令超时 + 2s 冷却。

---

## 6. UI 页面修改

### 6.1 UI 贡献契约

模块通过描述符向宿主贡献四类 UI（每个模块都有自己的实现，**不存在共享页面**）：

| 贡献 | 描述符成员 | 模块内类型 |
| --- | --- | --- |
| 工位主页 | `StationViewModelType` + `CreateStationViewModel` | `{M}StationViewModel` / `{M}StationView` |
| 设备调试卡 | `SupportsDeviceDebug` + `CreateDeviceDebugPanel` | `{M}DebugPanelViewModel` / `{M}DebugPanelView` |
| 档案段编辑器 | `ProfileSectionEditor` | `{M}ProfileSectionEditorViewModel` / `{M}ProfileSectionEditorView` |
| 工位设置面板 | `StationSettingsPanel` + `CreateStationSettingsPanel` | `{M}StationSettingsPanelViewModel` / `{M}StationSettingsPanelView` |
| 隐式模板 | `ResourceDictionaryUri` | `{M}ModuleResourceDictionary.xaml`（4 条隐式 `DataTemplate`） |

宿主侧：主页 VM 由 `client/AppFramework/Services/StationViewModelFactory.cs` 创建（模块自定义优先）；模块 UI 资源字典由宿主合并。

> 改页面只改目标模块的 `.UI` 工程；不会影响其他工站。

### 6.2 四类页面各改哪里

| 页面 | 位置（`{M}` = Capacitance / InsulationResistance / EcgResistance） |
| --- | --- |
| 工位主页：卡片集合、列数、状态、手动条码 | `{M}.UI/ViewModels/{M}StationViewModel.cs` + `Views/{M}StationView.xaml` |
| 子站卡片 / 通道行 | `{M}SubStationCardViewModel.cs` / 通道读数行 VM |
| 调试面板 | `{M}DebugPanelViewModel.cs` + `Views/{M}DebugPanelView.xaml` |
| 档案编辑器 | `{M}ProfileSectionEditorViewModel.cs` + `Views/{M}ProfileSectionEditorView.xaml` |
| 工位设置面板 | `{M}StationSettingsPanelViewModel.cs` + `Views/{M}StationSettingsPanelView.xaml` |

内阻同理，替换为 `InternalResistance*`（其编辑器/设置面板 VM 在逻辑工程 `Setting/` 下）。

**主页行为要点**

- 卡片按 `StationSettings.SubStations.Where(Enabled)` 生成；**子站集合变更需要重装工位才生效**。
- `CardColumns`：`Cards.Count <= 1 ? 1 : 2`（1 个子站铺满）。
- 手动条码 setter 直接写 `SetPendingBarcode`（PLC 条码为空时的兜底）；顶栏「开始测试」按钮绑定 `StartCommand`，把当前手动条码写进全部启用子站并手动启动（无 PLC 台架调试），条码为空或测试中禁用。开工检查/重测限制/仪器校验照常生效。
- `OnSubStationCompleted` 在状态机线程收结果 → **切 UI 线程刷卡片** → 跟踪保存/上传任务。
- 落库与上传在 VM 里（`SaveAndUploadAsync`）：`if (saveResult.DatabaseSaved && assembler != null && dispatcher != null)` 才上传；落库失败进 Spool（只补数据库，不补 MES）。

### 6.3 布局规范硬约束

改任何 XAML 前先读 `docs/wpf-ui-layout-spec.md`。要点：

- 设置页**没有标题页头**：有页签用 `SettingsTabControlStyle` / `SettingsTabItemStyle` / `SettingsPageContentStyle`；无页签用 `SettingsPageShell`。
- 分组一律用 `ui:SettingsCard`，**正文必须写在 `<ui:SettingsCard.Body>` 槽位**（直接写子元素会替换掉整个卡片外壳）。
- 卡片底部操作用 `ui:CardFooterActions`：破坏性操作在 `Danger`（左），常规在 `Actions`（右）。
- 工位卡用 `controls:StationCard`，**正文是直接子元素**（不要用 `Body` 槽位，否则 `x:Name` 报 MC3093）。
- 扫码输入用 `ui:ScanCodeControl`（它只统一视觉，不接管分发与校验）。
- 状态文本用 `ResultStateText*Style`；前景色用 `Dark*` 变体。
- **不新增颜色键、不写死字号/间距/十六进制色**；样式只引用 `App.xaml` 既有键。
- 护栏测试：`UiLayoutConventionTests`；XAML 绑定检查：`client/tools/check-xaml-bindings.ps1`。

### 6.4 国际化

- 资源在 `client/AppFramework.Resources/Internationalization/Language/LanguageResource.resx` 与 `.en-US.resx`，**中英文键集合必须一致**。
- 三个新模块共用 `RT_*` / `RT_Err_*` 前缀（历史键名保留，不再代表「共享内核」）；内阻使用 `IR_*` / `IR_Err_*`。
- 模块显示名键：`MOD_Capacitance` / `MOD_InsulationResistance` / `MOD_EcgResistance` / `MOD_InternalResistance`。
- 编辑器要订阅 `LanguageManager.PropertyChanged` 并在切换时 `RaisePropertyChanged`，否则切语言不刷新。
- 曾踩过的坑：XAML 里写 `Text="{Binding [ModuleTitleKey]}"` 是拿**字面量**去查资源，不是 VM 属性值——必须用 `{Binding ModuleTitle}`。

---

## 7. MES 中转站校验与上传

### 7.1 绑定与配置

四个模块统一声明（每个模块各自一份，不是共享代码）：

```csharp
IntegrationBindings = [new(IntegrationEndpointIds.MesRelay,
    IntegrationUse.PreTestValidation | IntegrationUse.ResultUpload, UploadExclusive: true)];
UploadContribution => MesRelayOnlyUploadContribution.Instance;
```

- `UploadExclusive: true` 的含义：该模块上传**只发绑定端点映射到的通道**（`MesRelay` → `MESRelay`），MES 直连 / IoT / DataSend / MQTT 一律被白名单排除（`client/AppFramework.Module/UploadRouter.cs`）。
- 配置页：**连接设置**（外部接口已并入，不再有独立页面）→ MES 中转站分区。
- 配置文件：`%LocalAppData%\AppFramework\{branch}\Config\MesRelayApi.json`（**改完热更新生效，不用重启**）。
- `UploadUrl` 是**四个模块共用**的 Base URL，客户端追加 `/UploadData/StartworkCheck` 与 `/UploadData/Finishwork`。
- 按模块行（`TypeEndpoints`）：`ModuleId` / `Enabled` / `StartworkCheckEnabled` / `FinishworkEnabled` / `LineCode` / `WorkStationCode` / `TimeoutSeconds`(1–300)。
- 顶层字段等价于**内阻专用**；另三个模块查 `TypeEndpoints` 精确匹配 `ModuleId`；**空/未知 ModuleId → `Enabled=false`，绝不跨模块回退**。
- `WorkStationCode` 留空 → 回退成 ModuleId。
- 工位码查重对**全部四个模块（含已禁用）**生效（`MesRelayApiSettings.cs`），一处配错会连带阻断其它模块。

### 7.2 开工检查（校验）链路

触发点**不是扫码工步，而是 Testing 状态里每个子站开测前**：

```
逐子站：取条码（PLC → 手动 → 时间戳兜底）
  → ScopedPreTestValidation.ValidateAsync(request{ StationNumber="{n}#工位", StationName, SerialNumber, ModuleId })
  → 通过才解析仪器；拒绝 → 只回写 PLC NG（允许时再写 Ack=1）并弹窗，**不合成结果、不落库、不上传**
```

请求体：`{ "lineCode", "workStationCode", "sn" }`
响应体：`{ "httpStatusCode", "isSuccess", "backResult": { "startCode", "ngType", "ngTypeDesc" }, "errorMsg", "exceptionMsg" }`

判定（`client/AppFramework/Services/Integration/MesRelayStartworkCheckValidator.cs`）：

| 情况 | 结果 |
| --- | --- |
| 该模块 `!Enabled \|\| !StartworkCheckEnabled` | **Permit（这就是离线放行开关）** |
| 配置读取失败 / 工位码重复 / URL 空 / URL 非法 | `MES_STARTWORK_CONFIG_ERROR` 拒绝 |
| 网络不通 / 超时 / HTTP 非 2xx / 解析失败 | `MES_STARTWORK_UNREACHABLE` 拒绝 |
| `isSuccess != true` / 缺 `startCode` | `MES_STARTWORK_INVALID_RESPONSE` 拒绝 |
| `startCode != 10` | `MES_STARTWORK_NG_{ngType}_{startCode}` 拒绝（**NG 也是拒绝**） |
| `startCode == 10` | Permit |

流水线语义（`client/AppFramework.Module/Integration/PreTestValidationPipeline.cs`）：**fail-closed**——异常 / 超时 / 无结论一律拒绝；单校验器超时 **30s（硬编码，不可配）**。

> ⚠️ **双重超时**：`TimeoutSeconds` 配 > 30 时，流水线会先于 HTTP 超时（报 `VALIDATOR_TIMEOUT`），用户配的 300 秒**永远不生效**。

### 7.3 完工上传链路与字段映射

```
子站完工 → PublishSubStationCompleted → 工位 VM OnSubStationCompleted
  → 落库（SaveAsync）→ 成功才上传
  → UploadPlanProvider.Build → ResultUploadPayloadAssembler.Assemble → ResultUploadDispatcher.DispatchAsync
  → MesRelayResultUploadChannel → MesRelayTestUploadMapper → POST /UploadData/Finishwork
```

**全局总开关**：`SoftwareSettings.EnableResultUpload`（**默认 false**）为 false 时全部通道不上传。

**Finishwork 请求体**

```json
{ "lineCode":"…", "workStationCode":"…", "sn":"…",
  "workStationResult": 10 | 20,
  "checkDetailList":[ { "itemCode","itemName","itemValue","itemResult",
                        "itemTime","upperLimit","lowerLimit","standardValue" } ] }
```

| MES 字段 | 来源 | 说明 |
| --- | --- | --- |
| `lineCode` / `workStationCode` | 配置（空则回填） | |
| `sn` | 子站条码 | |
| `workStationResult` | `payload.OverallOk` | **OK=10 / NG=20** |
| `itemCode` / `itemName` | `"{子站名}-{通道Label}"` | **无稳定编码**，改档案标签就改了 itemCode |
| `itemValue` | `item.Value`，`G17` 格式 | **单位不进 payload**（电容 `F` / 电阻 `Ω` 在 MES 侧无法区分量纲） |
| `itemResult` | `item.IsOk` | **OK=10 / NG=20**；**只发 `IsJudged` 的项** |
| `itemTime` | `payload.FinishedAt` | 整批同一时间，逐项时间丢失 |
| `upperLimit` / `lowerLimit` | `MaxValue` / `MinValue` | `G17` |
| `standardValue` | **恒为上下限中点** | `TestItemResult` 没有 `StandardValue`，装配器也不填 → MES 收到的是编造值 |
| `isOk`（总/明细） | **恒 null，不出现在 JSON** | |

**上传失败**：记 Error 日志 + 按接口配置接入重发（见 §7.5）。

### 7.4 新增上传字段

| 场景 | 要改的文件 |
| --- | --- |
| 把已有规范字段（如 `Unit`、`Remark`）加进 MES 明细 | `client/AppFramework.Communication.Upload/Mappers/MesRelayTestUploadMapper.cs`（+ 需要新 JSON 名时改 `client/AppFramework.Communication.WebApi/MesRelay/Models/MesRelayTestUploadRequest.cs`） |
| 加规范模型里没有的字段（`RawValue` / `Attempts` / `SafetyConfirmed` / 单位） | ① `client/AppFramework.Data.Processing/Models/GraphExecutionResult.cs` 的 `TestItemResult`（或各模块 Composer）；② `client/AppFramework.Communication.Upload/Models/TestResultUploadPayload.cs` 的 `UploadTestItem`；③ `ResultUploadPayloadAssembler.cs`（全量映射 + 编排投影映射两处）；④ `client/AppFramework.Service/Upload/UploadPlan.cs` 的 `UploadItemProjection`；⑤ Mapper + Request |
| 只让某模块发特定项/常量项 | 该模块描述符换用自己的 `IModuleUploadContribution`，用 `UploadChannelPlan.Items` / `ExtraItems` / `Header`（注意 `UploadItemProjection.From` **不搬 `StandardValue`**，要显式构造） |
| 加头部字段（工单号、操作员） | `UploadHeaderProjection` + 模块 Contribution + `MesRelayFinishworkRequest` + Mapper |
| 改单位 | 改目标模块 `{M}Definition.Unit`；内阻改 `InternalResistanceResultComposer.cs`（硬编码 `"Ω"`） |

### 7.5 上传失败缓存重发（框架能力，2026-12-07 落地）

这是**框架级**引擎，是否接入由各上传接口自己的设置决定——**连接设置的通用页没有全局入口**。

**契约**

- `client/AppFramework.Communication.Upload/IResultUploadChannelWithOutcome.cs`：
  在既有 `UploadAsync`（不抛异常、失败只记日志）之外，额外提供
  `TryUploadAsync` 返回 `UploadAttemptOutcome { Success | Retryable | Rejected }`。
  **未实现该接口的通道行为完全不变。**
- `client/AppFramework.Communication.Upload/IUploadRetryChannel.cs`：接入声明。
  通道实现后暴露 `RetryPolicy { Enabled, CacheDirectory }`，两项都从**接口自己的配置文件**读取；
  未实现该接口的通道不会被重发引擎接管。
- 调度器 `ResultUploadDispatcher`：失败一律记日志；`Retryable` 且 `RetryPolicy.Enabled`
  时把**整个载荷**写入重发队列；`Rejected`（业务明确拒绝 / 4xx）**不重试**，
  避免对同一报文无限重放。汇总日志会正确统计失败。

**已接入的接口**（各自设置卡内的「启用磁盘缓存」+「缓存文件夹」）

| 通道 | 配置文件 | 开关 / 文件夹字段 | 文件夹默认值 |
| --- | --- | --- | --- |
| MES 过站上报 SendValues | `MesApi.json` | `SendValuesEnableDiskCache` / `SendValuesCacheDirectory` | `MesSendValueCache` |
| MES 测试结果 TestUpload | `MesApi.json` | `TestUploadEnableDiskCache` / `TestUploadCacheDirectory` | `MesUploadTestCache` |
| MES 中转站 UploadData | `MesRelayApi.json` | `EnableDiskCache` / `CacheDirectory` | `MesRelayCache` |
| IoT 测试结果 | `IoTApi.json` | `DataCollectEnableDiskCache` / `DataCollectCacheDirectory` | `IoTDataCollectCache` |
| 数采 | `DataSendApi.json` | `DataSendEnableDiskCache` / `DataSendCacheDirectory` | `DataSendCache` |
| MQTT | `MqttApi.json` | 自带原生缓存，不经过本引擎 | `MqttCache` |

**引擎固定参数**（不提供设置入口）：扫描周期 30 秒，单条最多尝试 10 次；
最终失败（转入死信）始终弹粘滞告警卡片（key `UPLOAD|{通道}|{SN}`）。

**存储**：`{AppRoot}\UploadRetry\{缓存文件夹}\pending\{channelId}\*.json`，一条一个文件，写临时文件后原子替换；
死信在 `{AppRoot}\UploadRetry\{缓存文件夹}\dead\{channelId}\`。
刻意**不用** Temp 目录（卸载清理会丢待发数据），也**不用**整文件重写的 JSONL（中途崩溃会丢整批）。
修改缓存文件夹后，旧文件夹里的待发记录仍会被扫描并继续重发。

**后台服务**：`UploadRetryService`（`App.xaml.cs` 启动时 `Start()`）
按周期扫描所有缓存文件夹下的到期记录 → 反序列化载荷 → 调通道 `TryUploadAsync` →
成功即删；可重试失败累加次数并推迟；超过上限或被拒绝则转死信并抛告警卡片。

**已知边界（务必知悉）**

- **没有服务端幂等键**：响应丢失/超时后重发可能造成重复上报。同一结果在进程内只入队一次（幂等键 = 通道+模块+条码+完成时间）。
- **与 Spool 是两条独立链路**：数据库入库失败进 Spool 且当次完全不上传；Spool 补传成功后**不会**触发上传派发。
- 进程退出时「发送失败 → 落盘」之间仍可能丢数据（派发在部分工位是 fire-and-forget）。

### 7.6 无网络时的行为与离线放行开关

| 目的 | 操作 | 效果 |
| --- | --- | --- |
| **只关校验（离线生产最常用）** | 连接设置 → MES 中转站 → 关该模块「开工检查」 | 校验直接 Permit，**上传保留** |
| 整个模块不接 MES | 关该模块「启用」 | 校验放行 + 上传直接 return |
| 全局不传任何通道 | 连接设置 → 通用 → 关「测试结果上传」 | 6 个通道全关 |
| 缩短断网等待 | `TimeoutSeconds` 调到 1–5（**>30 无效**，见 7.2） | |
| 免改代码临时放行 | 直接编辑 `MesRelayApi.json`，热更新生效 | |

**注意副作用**

- 关掉某模块的「启用/开工检查」后，`MesRelayStartworkCheckValidator.IsEnabled` 仍可能为 true（只要其它模块开着），流水线不会跳过但 `ValidateAsync` 会 Permit——语义正确，只是多一次配置读取。
- `IsEnabled` 里 `catch { return true; }`：配置系统任何异常都会让流水线**执行**该校验器，随后返回 `MES_STARTWORK_CONFIG_ERROR` 拒绝 → **配置损坏 = 全线停机**。
- 断网 + `TimestampFallbackWhenBarcodeEmpty` 开启时，会生成假条码（时间戳）并被 MES 拒。
- 四个模块**都没有本地档案条码规则校验**，MES 开工检查是唯一闸门。

---

## 8. 现场打安装包（离线）

### 8.1 出发前准备清单（在有网环境逐项验证）

| # | 准备项 | 为什么 | 验证命令 |
| --- | --- | --- | --- |
| 1 | .NET SDK **10.0.4xx** | `global.json` 要求 `10.0.401` + `rollForward: latestFeature` | `dotnet --version` |
| 2 | **NuGet 全局缓存预热** | `nuget.config` 用 `<clear/>` 只留 nuget.org + 本地源，包版本由 `Directory.Packages.props` 钉死 | `dotnet restore client/AppFramework.sln`（有网跑一次，把 `~/.nuget/packages` 整个拷走） |
| 3 | **同级 `appframework-platform` 仓库的 `artifacts/packages`** | `nuget.config` 里是**相对路径**源（`../appframework-platform/artifacts/packages`），解析基准是 `nuget.config` 所在目录 | `ls ../appframework-platform/artifacts/packages` |
| 4 | **自包含运行时包** | 打包用 `--self-contained true -r win-x64` | `ls ~/.nuget/packages \| grep -i "runtime.win-x64"`；⚠️ `microsoft.netcore.app.host.win-x64` 若只有 8.x，**10.0.x 需现场补下**（这是最易漏的一项） |
| 5 | `dotnet tool restore`（`gitversion.tool 6.8.2`） | 打包硬依赖 | 仓库根执行 `dotnet tool restore`；**离线兜底：给打包脚本传 `-Version` 完全绕过 git/gitversion** |
| 6 | **驱动素材根 `other/驱动`（约 1.1 GB）** | `.gitignore` 忽略 `other/`，**不入库**；全量包构建强制校验 | `ls -R other/驱动`，逐文件核对 `client/installer/media-manifest.json` |
| 7 | 完整 git 历史（非浅克隆） | GitVersion 需要 | `git rev-parse --is-shallow-repository` → `false`；⚠️ **离线建议直接用 `-Version`** |
| 8 | PowerShell 5.1 + 脚本 BOM | 脚本必须 UTF-8 **with BOM**，否则中文报「意外的标记」 | |
| 9 | 签发公钥（仅带授权包） | `client/installer/license-public-key.txt` 已在库内 | 全量授权包命令与指纹对账见 [§8.2](#82-现场构建与打包命令resistance-独立包)；发布前与部署机 `--info` 对账 |

> ⚠️ **素材校验是双向的**：清单内文件缺失 / 大小 / sha256 不符 → throw；**素材根出现清单外文件也 throw**。别把 `other/驱动-archive` 混进去。

### 8.2 现场构建与打包命令（resistance 独立包）

**版本号规则**：`Major.Minor.Patch.CommitsSinceVersionSource`（`client/tools/resolve-gitversion.ps1`）。本仓无 tag → 形如 `1.0.0.<提交数>`。**离线强烈建议用 `-Version` 显式指定**，脚本会走覆盖模式、完全不碰 git。

```powershell
# 1) 构建（与测试分开两条命令）
dotnet build client/AppFramework.sln -c Release -p:BranchFamily=resistance --disable-build-servers

# 2) 相关测试（单独执行；三个模块各一条）
dotnet test client/tests/AppFramework.Module.Capacitance.Tests/AppFramework.Module.Capacitance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Module.InsulationResistance.Tests/AppFramework.Module.InsulationResistance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Module.EcgResistance.Tests/AppFramework.Module.EcgResistance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Module.InternalResistance.Tests/AppFramework.Module.InternalResistance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Client.Tests/AppFramework.Client.Tests.csproj -c Release --disable-build-servers

# 3) 收尾清理 CLI 侧 .NET Host（不要误杀 VS 常驻 MSBuild 节点）
dotnet build-server shutdown
```

```powershell
# 4) 打全量包（工作目录必须是 client\installer）
cd client\installer
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1 `
  -Branch resistance -Version 1.0.0.99 -BuildDate 2026-12-08 `
  -MediaRoot "D:\media\驱动"
```

产物：

```
client\installer\Output\resistance\Setup-resistance-1.0.0.99.exe
client\installer\Output\resistance\build-manifest.json
client\installer\Output\resistance\components.manifest.json
```

**全量授权包**（独立产品线 `{family}-lic`，与不带授权包并存、互不替代；命令在 `client\installer` 下执行）：

```powershell
# 5) 打全量授权包（-LicenseGuard 是 bool：必须走 -Command；走 -File 会报 Cannot convert String to Boolean）
powershell -NoProfile -ExecutionPolicy Bypass -Command "& './build-installer.ps1' -Branch resistance -Version 1.0.0.99 -BuildDate 2026-12-08 -MediaRoot 'D:\media\驱动' -LicenseGuard $true"

# 公钥不在默认位置时显式指定（默认按序找 server\keys\license-public-key.txt → client\installer\license-public-key.txt）
powershell -NoProfile -ExecutionPolicy Bypass -Command "& './build-installer.ps1' -Branch resistance -Version 1.0.0.99 -BuildDate 2026-12-08 -MediaRoot 'D:\media\驱动' -LicenseGuard $true -LicensePublicKeyFile 'D:\keys\license-public-key.txt'"
```

产物（注意目录名与文件名都带 `-lic`，不会覆盖不带授权包）：

```
client\installer\Output\resistance-lic\Setup-resistance-lic-1.0.0.99.exe
client\installer\Output\resistance-lic\build-manifest.json
client\installer\Output\resistance-lic\components.manifest.json
```

关键点：

- 打包日志会打印 `签发公钥=<路径>（sha256=<指纹>）`；把该指纹与部署机 `sudo ./deploy.sh --info` 的【软件授权】小节对账，**不一致说明带错了公钥**（客户端会全部显示未授权）。
- `build-manifest.json` 里 `licenseGuard=true`、`licenseKey=configured`、`licensePublicKeySha256=<指纹>`，可作事后核对依据；`licenseKey=none` 说明用了 `-AllowKeylessLicense`，**现场不要发这种包**。
- **同一产品线的全量与增量必须同 `-LicenseGuard`、同公钥、同版本**。带授权增量：`build-platform-package.ps1 -Kind incremental -Branch resistance -Version 1.0.0.99 -LicenseGuard $true`（或旧脚本 `build-update-package.ps1 ... -LicenseGuard $true`）。
- 要直接发新平台，用 `build-platform-package.ps1` 更省事（它内部按变量调用旧脚本，规避 `-File` 的 bool 绑定限制）：

```powershell
# 构建带授权全量包并上传登记（口令走环境变量，避免进命令行历史）
$env:AF_PLATFORM_PASSWORD = '***'
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind full -Branch resistance -Version 1.0.0.99 -LicenseGuard $true `
  -ServerUrl http://10.1.17.221:18888 -AppKey appframework-client -Username admin -Publish
```

> ⚠️ `-SkipPublish` 复用 `publish\` / `update-publish\`：**上一形态（授权/非授权）的遗留产物会触发授权裁剪断言失败**；换形态打包前先删对应 `publish\` 或 `update-publish\`。两条产品线安装目录/配置目录/更新分支完全隔离，**不能拿一种包去升级另一种**。

**增量包**（新平台唯一发布入口，不给 `-ServerUrl` 就不发网络请求）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-platform-package.ps1 `
  -Kind incremental -Branch resistance -Version 1.0.0.99
```

> ⚠️ 旧脚本 `build-update-package.ps1` 只产 `manifest.json` + `build-info.json`，平台会判「旧版协议」；要发新平台必须走 `build-platform-package.ps1`。

**`-SkipPublish`**：复用 `client\installer\publish\`（全量）或 `update-publish\`（增量）。**改了应用代码却加 `-SkipPublish` 会打进旧程序**。另：`-SkipPublish` 复用另一 `-LicenseGuard` 形态的旧产物会直接报断言失败。

### 8.3 离线构建的确定性失败场景

| 报错 | 原因 | 处置 |
| --- | --- | --- |
| `素材根不存在：…other\驱动` | 未传 `-MediaRoot` 或路径不对 | 传绝对路径 |
| `素材缺失` / `大小不符` / `sha256 不符` / `素材根存在清单外文件` | 素材与 `media-manifest.json` 不一致 | 补齐 / 重取 / 删多余文件 |
| `版本解析失败：当前目录不是 git 仓库` / `GitVersion 执行失败` | 无 git 或工具未还原 | 加 `-Version 1.0.0.N` |
| `分支裁剪断言失败：resistance 包缺少 xxx` | family 与 csproj 条件引用不匹配 | 确认 `-p:BranchFamily=resistance` |
| `授权裁剪断言失败` | `-SkipPublish` 复用了另一形态的 `publish/` | 删 `publish/` 重跑 |
| `带授权打包必须提供签发公钥` | 找不到公钥文件 | 放 `client\installer\license-public-key.txt` 或传 `-LicensePublicKeyFile` |
| `Cannot convert … System.String to System.Boolean` | **bool 参数不能走 `-File`** | 改用 `-Command "& './build-installer.ps1' -LicenseGuard $true"` |

`resistance` 包的裁剪断言要求包含（`client/installer/build-installer.ps1`）：
`AppFramework.Module.Capacitance.dll` / `AppFramework.Module.Capacitance.UI.dll`、
`AppFramework.Module.InsulationResistance.dll` / `AppFramework.Module.InsulationResistance.UI.dll`、
`AppFramework.Module.EcgResistance.dll` / `AppFramework.Module.EcgResistance.UI.dll`、
`AppFramework.Module.InternalResistance.UI.dll`，以及 Keyence MC / TH2518A30 / Keithley2602 / TH2690 / LcrSerial 及其 `.UI`。
**共享内核 `ResistanceTest(.UI).dll` 已删除，不再出现在断言里；若再看到它说明打到了旧产物。**

`resistance` family 的安装器清单（`client/installer/scripts/components.manifest.json`）：
`moduleIds = [InternalResistance, InsulationResistance, Capacitance, EcgResistance]`，
`hardwareIds = [KeyenceMc, TH2518A30, Keithley2602, TH2690, LcrSerial, ScanUsb, ScanSerial, ScanEthernetClient, ScanEthernetServer]`。

### 8.4 现场快速迭代

| 方案 | 适用 | 风险 |
| --- | --- | --- |
| **A. 直接替换模块 DLL** | 只改某个模块的代码/UI | 依赖 DLL 版本不一致、`deps.json` 不匹配 |
| **B. 重打增量包** | 需要留档/分发 | 需完整 `dotnet publish` |
| **C. `-SkipPublish` 重打包** | 只改组件清单/品牌/素材 | 改了代码会打进旧程序 |
| **D. 调试模式直跑** | 现场边改边验 | 不经过安装器；`LicenseGuard` 默认 true |

**方案 A 做法**（模块发现走 `AppContext.BaseDirectory` 目录扫描，是权威清单）：

```powershell
dotnet build client\AppFramework.Module.Capacitance.UI\AppFramework.Module.Capacitance.UI.csproj `
  -c Release -p:ProductVersion=1.0.0.99
Copy-Item client\AppFramework.Module.Capacitance\bin\Release\net10.0-windows\AppFramework.Module.Capacitance.dll `
  "%ProgramFiles%\AppFramework\resistance\" -Force
Copy-Item client\AppFramework.Module.Capacitance.UI\bin\Release\net10.0-windows10.0.19041.0\AppFramework.Module.Capacitance.UI.dll `
  "%ProgramFiles%\AppFramework\resistance\" -Force
```

注意事项：

1. **逻辑工程与 `.UI` 工程一起换**：`.UI` 引用本模块的逻辑工程，只换 UI 会与旧内核类型不匹配。绝缘的逻辑工程还依赖 `AppFramework.Hardware.Instrument.TH2690`。
2. **显式传与现场包相同的 `-p:ProductVersion`**（不传会掉回 `1.0.0`）。
3. **保持 `-p:LicenseGuard` 与现场包一致**（默认 true）。
4. **绝不替换 `AppFramework.dll`**（身份/配置目录/授权证据位置都可能变）。
5. 不要在 `publish/` 目录里手改（会破坏裁剪与授权断言）。

**方案 D**：`dotnet run --project client\AppFramework\AppFramework.csproj -c Debug`（默认 `BranchFamily=full`，四个模块都在；模块可见性由输出目录里的 `AppFramework.Module.*.UI.dll` 决定）。

### 8.5 授权两条线

- **不带授权（默认）**：`build-installer.ps1 -Branch resistance` → `productKey = resistance`，物理裁剪 `Services\Licensing\**` / `View\Licensing\**`，发布目录写 `license-guard.disabled` 标记。
- **带授权**：`-LicenseGuard $true`（**必须走 `-Command`，不能走 `-File`**）→ `productKey = resistance-lic`；公钥查找顺序 `server\keys\license-public-key.txt` → `client\installer\license-public-key.txt`。完整命令与指纹对账见 [§8.2](#82-现场构建与打包命令resistance-独立包)「全量授权包」。
- 两条线是**两种独立软件**（独立安装目录/配置目录/ARP/更新分支/互斥量），不可互相替代。
- **同一产品线的全量与增量必须同 `-LicenseGuard` + 同公钥 + 同版本**。

---

## 9. 优化建议（按出发前 / 现场 / 回来后分级）

### P0 — 出发前必做（否则现场会卡住或误判）

| # | 项 | 位置 | 为什么 | 状态 |
| --- | --- | --- | --- | --- |
| 1 | 四模块内核独立化 | 三个新逻辑/UI/测试工程 | 消除「改一处三个模块一起变」的误导与回归面 | ✅ 已完成（共享内核已删除） |
| 2 | 档案超集字段裁剪 | `{M}ProfileSection.cs` | 防止现场改「不生效的占位参数」 | ✅ 已完成 |
| 3 | 决定绝缘电阻走哪台仪表并补齐前置 | B1 / B2 | Keithley 无夹具；TH2690 回包格式待实机确认 | ✅ 已定 TH2690 并实现；⚠️ 回包格式待现场确认 |
| 4 | 校验链路改走按绑定过滤 | `ScopedPreTestValidation` | 否则打开 MES 直连过漏站会双倍阻断（B5） | ✅ 已修 |
| 5 | 上传失败可见化 | `MesRelayResultUploadChannel` + 重发引擎 | 断网期间结果永久丢失且操作员无感（B6） | ✅ 已修 |
| 6 | 给 TH2518 控制台补 Trace / 原始报文 | TH2518 传输层 + 控制台 | 现场抓不到原始报文 | ✅ 已做 |
| 7 | 给四模块补 `AddressTableFactory` | 各描述符 + `{M}PlcAddressTables` | 解锁 PLC 功能页读写寄存器 | ✅ 已做（由上下文按实际子站地址发布） |
| 8 | 消除 TH2518 两份实现的漂移风险 | ECG / 内阻命令表 | 改一处漏一处是必然的 | ✅ 已加 `Th2518A30CommandParityTests` 护栏 |
| 9 | 补 LCR 的频率/电压/功能下发 | `LcrSerialEngine.RunAsync` | 现在这三个字段只校验不下发（B3） | ⬜ 未做（需现场型号命令） |
| 10 | 确认 LCR 型号的四条命令并写进默认档案 | `CapacitanceDefinition.Instance` | 通道选择与触发目前硬编码 | ⬜ 待现场确认 |

### P1 — 现场按需（看当天遇到什么）

| 项 | 位置 |
| --- | --- |
| 加「采样次数 / 采样间隔」参数 | 目前**完全没有**；Keithley/ECG/内阻都是单次采样 |
| 加量程/速度下发命令 | 内阻 `Th2518A30Commands` 无 RANGE/SPD，量程异常只能手工设 |
| ECG 的 `ABS` / `SCAN` 改为可配 | `EcgResistanceEngine.cs` 硬编码（内阻已按 `ForceScanMode` 二选一） |
| ECG 的 `Math.Abs` 丢符号 | `EcgResistanceEngine.cs`；若仪表用负号表示极性/开路会误判通过 |
| ECG `attempts` 硬编码 1 | `EcgResistanceEngine.cs` |
| TH2518 限值精度 `"0.###"` | 两份命令表；毫欧级限值会被舍 |
| Keithley 5V 硬编码（3 处联动） | 引擎 + 模型 `[ConfigRange(5,5)]` + 编辑器 setter |
| Keithley 关输出命令两处拼写不一致 | 模块 `smua.output = …` vs 驱动 `smua.source.output=…` |
| `InRange` 闭区间 / 边界判定 | 各模块 `EngineSupport.InRange` + 内阻 `BuildReadings` |
| 通讯异常不重试 | 引擎 `catch → Failure(Invalid)`，只有 `Ng` 才重测 |
| `InstrumentDeviceResolver` 绑错名回落首台 | `client/AppFramework.Hardware/Instrument/InstrumentDeviceResolver.cs`（已记 Warn） |
| 解析失败静默 `continue` | 两份 TH2518 解析器；响应格式变化会静默变「响应缺失」 |
| LCR 解析器只认带电容单位的数值 | `LcrResponseParser.cs`；不认 `OVER`/`-----`/`INF`/裸数 |
| 串口参数解析未知值静默回落默认 | `LcrSerialConnectionOptions.cs`（Keithley 同） |
| `StandardValue` 恒为上下限中点 | `MesRelayTestUploadMapper.cs`（`TestItemResult` 无该属性） |
| 单位不进 MES payload | `MesRelayFinishworkCheckDetail` 无 unit 字段 |
| `itemCode` 无稳定编码 | 直接用 `"{子站名}-{通道Label}"`，改档案标签就改 MES 编码 |

### P2 — 回来再议（结构性重构，不建议现场做）

- `Keithley2602Transport` / `LcrSerialTransport` 是 400+ 行**逐行拷贝**（Plugin / Options 同样同构）。
- 三个模块的 `InstrumentCommandAdapter` / `EngineSupport` 逻辑同构，可抽公共库（当前刻意不抽，保持模块独立）。
- 死代码 / 陈旧注释：`InternalResistanceInstrumentGate`（已被 `InstrumentCommandCoordinator` 取代）、未使用的 i18n 键 `IR_Err_NoEnabledChannel`。
- `InstrumentCommandCoordinator._gates` 字典只增不删（仪表热重载后旧 key 泄漏）。
- 心跳探测是「软超时」（客户端层 `Task.Run(同步 HSL)` 不观察 token），重连与握手协调器多处 `CancellationToken.None`。
- `ScanManager.StopAll` 在调用线程同步等待（UI 线程调用会卡界面）。
- `ConfigManager.Get<T>()` 每次深拷贝（单条码约 10+ 次 JSON 往返）。

---

## 10. 现场调试最短路径与故障速查

### 10.1 最短路径

1. **确认包与分支**：日志里搜「测试模块扫描装配」，确认四个 ModuleId 都在（`client/AppFramework/Extensions/TestModules.cs`）。
2. **确认硬件绑定**：硬件设置 → 工位行 → PLC / 仪器都已选且类型在白名单内。
3. **确认 PLC 通讯**：设备功能窗看 PLC 连接态；工位装配后在 PLC 功能页按地址权限表读写寄存器。
4. **确认仪表通讯**：设备功能窗 → 各仪表控制台发 `*IDN?`（TH2690 只能发预置查询命令）。
5. **确认 MES**：连接设置 → MES 中转站；离线先关「开工检查」。
6. **跑一轮**：PLC 发启动请求 → 看工位主页卡片 → 看日志（`Integration` / `MesRelay` / `Upload` / `Http` 源）。
7. **抓原始报文**：LCR / Keithley / TH2690 用设备功能窗 RawTraffic；TH2518 看设备日志与控制台 `[TX]/[RX]`。

### 10.2 故障速查

| 现象 | 最可能原因 | 处置 |
| --- | --- | --- |
| 「未配置真实安全夹具，禁止加压测试」 | `IInsulationSafetyFixture` 无生产实现 | B1；必须补真实夹具适配，不得改 `RequiresSafetyFixture` |
| TH2690 测量结果 Invalid / 「疑似未产生新样本」 | 回包格式或时间戳判据与实机不符 | B2；抓 `TH2690 measurement captured` 日志，按实机格式改解析器 |
| 「LCR 配置无效或无启用测试项」 | 档案校验失败或档案内没有启用通道 | 看错误串里的 `RT_Err_*` 键；检查档案通道列表里是否有启用项（已无首通道/本侧通道数窗口设置） |
| 「LCR 响应没有可识别的数值/电容单位」 | 解析器只认带电容单位的数值 | 抓 RawTraffic，按实机格式改 `LcrResponseParser` |
| 「仪器未连接」 | 仪器实例未创建 / 未连接 / TypeId 不匹配 | 硬件设置确认绑定；注意 `InstrumentDeviceResolver` 会回落同型首台 |
| 仪表读数不随档案频率/电压变化 | LCR 三字段只校验不下发 | B3；把 SCPI 写进 `SetupCommands` |
| 改 PLC 参数后工位报 `ObjectDisposedException` 或假死 | 只改了 JSON 没走设置页保存 / 设备未重绑 | 走设置页保存触发热重载；确认 PLC 功能窗恢复在线 |
| 待机轮询全部停摆且无日志 | 轮询闸争用 / PLC 读超时 | 先把 `StandbyPollIntervalMs` 调到 200–300；查 PLC 连接 |
| 扫码枪扫了没反应 | 取码模式配成 `FirstIdle`（四个模块不参与抢占池，条码静默丢） | 改配 `IdentifySwitch` |
| 手动点「开始测试」没反应 | 手动条码为空 / 正在测试 / 工位未空闲 | 填写手动条码再点；手动启动不需要 PLC，但开工检查/重测限制/仪器连接校验仍会拦截 |
| 开工检查/重测限制被拒后，MES 仍收到该 SN 的 NG | 跑的是旧版本（拒绝仍落库上传） | 当前版本拒绝只回写 PLC NG，不落库、不上传（B6）；升级到本版 |
| 开工检查一直拒绝 | 网络不通 / URL 未配 / 工位码重复（含已禁用模块） | 看拒绝码：`MES_STARTWORK_UNREACHABLE` / `MES_STARTWORK_CONFIG_ERROR`；离线可关「开工检查」 |
| 配了 300s 超时但 30s 就断 | 流水线 30s 硬编码先触发 | `TimeoutSeconds` 配 ≤30 |
| 结果没上传但也没报错 | `EnableResultUpload` 默认 false / 上传被拒 | 查 `Upload` / `Http` 日志；查 `UploadRetry` 待发目录 |
| 调试面板点不动 / 10s 超时 | 自动化测试正持有仪器闸（无超时） | 等测试结束；或改闸等待策略 |
| 跑测试时仪表被判失联 | 持闸期间心跳被挂起 | 属预期；别误判 |
| 打包报 `素材根存在清单外文件` | 素材根多了 `media-manifest.json` 之外的文件 | 删掉或先登记进清单 |
| 打包报缺 `microsoft.netcore.app.host.win-x64` 10.x | 自包含发布缺 apphost 包 | 出发前预热缓存（8.1 第 4 项） |
| 带授权安装后客户端所有功能都显示未授权 / Unmanaged | 包内公钥为空或与部署机不是同一把 | 看 `build-manifest.json`：`licenseKey=none` 或 `licensePublicKeySha256` 与部署机 `--info` 不符；换公钥重打（§8.2 全量授权包） |
| 打包产物里仍有 `ResistanceTest.dll` | 打到了旧 publish 目录 | 清 `publish/` 重跑；确认源码已是本版 |

---

## 11. 附录

### 11.1 验证命令

```powershell
# 构建（按 family）
dotnet build client/AppFramework.sln -c Release -p:BranchFamily=resistance --disable-build-servers
dotnet build client/AppFramework.sln -c Release -p:BranchFamily=full --disable-build-servers

# 测试（与构建分开；每工程一条）
dotnet test client/tests/AppFramework.Module.Capacitance.Tests/AppFramework.Module.Capacitance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Module.InsulationResistance.Tests/AppFramework.Module.InsulationResistance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Module.EcgResistance.Tests/AppFramework.Module.EcgResistance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Module.InternalResistance.Tests/AppFramework.Module.InternalResistance.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Hardware.Instrument.TH2518A30.Tests/AppFramework.Hardware.Instrument.TH2518A30.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Hardware.Instrument.Serial.Tests/AppFramework.Hardware.Instrument.Serial.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Client.Tests/AppFramework.Client.Tests.csproj -c Release --disable-build-servers
dotnet test client/tests/AppFramework.Installer.Tests/AppFramework.Installer.Tests.csproj -c Release --disable-build-servers

# 静态检查
powershell -File client/tools/check-xaml-bindings.ps1
powershell -File client/tools/check-project-references.ps1
powershell -File client/tools/check-repo-hygiene.ps1
powershell -File client/tools/check-assembly-version.ps1

# 收尾
dotnet build-server shutdown
```

> 切换 family 前先 `dotnet restore`，不要复用跨 family 的 `obj/project.assets.json`。

### 11.2 相关测试工程

| 工程 | 覆盖 |
| --- | --- |
| `client/tests/AppFramework.Module.Capacitance.Tests` | 电容状态机 / 子站执行 / LCR 引擎与解析 / 仪表协调器 / PLC 地址格式 / 通道显示 |
| `client/tests/AppFramework.Module.InsulationResistance.Tests` | 绝缘状态机 / 子站执行 / Keithley / TH2690 引擎与解析 / 安全释放 / PLC 地址格式 |
| `client/tests/AppFramework.Module.EcgResistance.Tests` | ECG 状态机 / 子站执行 / 引擎 / TH2518 与内阻命令表一致性护栏 / PLC 地址格式 |
| `client/tests/AppFramework.Module.InternalResistance.Tests` | 内阻状态机 / PLC 握手 / 结果合成 / Runner / 档案编辑器 / 设置面板 / MES 完整性 |
| `client/tests/AppFramework.Hardware.Instrument.TH2518A30.Tests` | TH2518 传输层 |
| `client/tests/AppFramework.Hardware.Instrument.Serial.Tests` | 串口仪表传输层 + TH2690 测量序列 |
| `client/tests/AppFramework.Client.Tests` | 模块发现 / 契约面 / 上传编排 / 集成绑定 / UI 布局护栏 |

### 11.3 相关文档

| 文档 | 内容 |
| --- | --- |
| `docs/wpf-module-decoupling-improvement-plan.md` | 四模块解耦与 MES 中转站上传的批次计划与验收标准 |
| `docs/wpf-ui-layout-spec.md` | WPF 页面与组件布局规范（改 XAML 前必读） |
| `docs/tasks/2026-11-30-resistance-tr155-connection-optimization-plan.md` | 四模块 UI/i18n 快修、连接设置重构的交付记录 |
| `docs/tasks/TR155-right-wiper-wpf-migration-plan.md` | 「新增/改名模块必改的 6 类文件」权威清单 |
| `client/installer/RELEASE-GUIDE.md` | 安装器发布指南（前置条件、标准流程、`-SkipPublish`、授权、故障排查） |
| `client/installer/README.md` | 安装器构建、授权、产品身份键、素材目录约定 |
| `C:\Users\winadmin\workspace\project\docs\th2690-insulation-resistance-integration-plan.md` | TH2690 接入方案（含手册页码、协议缺口、阶段门槛、实机验收矩阵） |
| `C:\Users\winadmin\workspace\project\docs\TH2690使用说明书.pdf` | TH2690 仪表手册（V1.8@2026.09） |

### 11.4 新增/改名一个模块要改的地方

1. `client/AppFramework/AppFramework.csproj` — 对应 family 条件组加 `ProjectReference`，并加 `BRANCH_XXX` 常量。
2. `client/AppFramework/Extensions/TestModules.cs` — 加进 `FallbackModuleAssemblyNames`。
3. `client/installer/scripts/components.manifest.json` — `families[].moduleIds` / `hardwareIds`。
4. `client/installer/build-installer.ps1` 与 `build-update-package.ps1` — 裁剪断言数组（两处同口径）。
5. `client/AppFramework.sln` — 加入逻辑工程、`.UI` 工程与测试工程（三个 GUID/条目）。
6. `client/AppFramework/Composition/HardwarePlugins.cs` / `DeviceFunctionWindows.cs` — `#if BRANCH_*` 同步。
7. 若接 MesRelay：`MesRelayEndpointResolver` 加常量与分支（否则 `Resolve` 落到「未知模块」→ `Enabled=false`，设置页行能存但**永不生效**）。

护栏：`client/tools/check-project-references.ps1`、`client/tools/check-repo-hygiene.ps1`，以及模块自己的测试工程（状态机 + 引擎 + 地址格式至少各一条）。
