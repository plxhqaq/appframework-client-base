# AppFramework.Module.Template / .UI — 新建测试模块骨架（两段式）

本目录是「模块化工位与档案系统」下**新建测试模块的起点**，演示**标准两段式**结构。所有成员均为
**可编译的空骨架 + `TODO` 注释**，实现者按需把 `TODO` 替换为本模块真实逻辑。整体结构与样板模块
`AppFramework.Module.TorqueTest`（逻辑）/ `AppFramework.Module.TorqueTest.UI`（UI）完全对称。

## 标准即两段式

| 项目 | 目标框架 | 职责 |
| --- | --- | --- |
| `AppFramework.Module.<你的模块>`（逻辑段） | `net8.0-windows`，**不开 `UseWPF`** | 与 UI 无关的内容：工位运行时、状态机状态、档案段模型、DI 扩展；可独立单元测试 |
| `AppFramework.Module.<你的模块>.UI`（UI 段） | `net8.0-windows10.0.19041.0` + `UseWPF` | 描述符、自有页面 View/VM、模块资源字典（隐式 DataTemplate） |

依赖方向锁定：**`.UI` → 逻辑 → `AppFramework.Module` 抽象**，逻辑侧严禁回指 UI（防循环引用）。
样板模块 TorqueTest 亦遵循此标准，不再有「单项目自包含」的例外形态。

## 接入清单（目标 ≤ 1 天）

1. **复制两段式骨架** → 目录/项目重命名为 `AppFramework.Module.<你的模块>` 与 `.UI`，全局改命名空间
   `AppFramework.Module.Template`（逻辑）/ `AppFramework.Module.Template.UI`（UI）。
2. **实现描述符** `.UI\TemplateModuleDescriptor.cs` 的每个 `TODO`：
   - `ModuleId`（常量 `ModuleIdValue` 位于逻辑段 `TemplateStationRuntime`，改这里即可，作为档案分区/工位绑定稳定键）；
   - `DisplayNameKey`（在 `AppFramework.Resources` 语言 resx 补中英键）；
   - `Capabilities`（允许的设备类型集 + 所需通道角色）；
   - `ProfileSectionType` 与逻辑段 `Models/TemplateProfileSection.cs`（本模块私有档案段字段）；
   - `DataSources` + `CreateDefaultGraph()`（数据链数据源键）；
   - `CreateStationRuntime`（接本模块状态机工厂）；
   - `IntegrationBindings`（可选）：声明本模块使用的外部接口端点与用途，默认空 = 只走本地规则（见「外部接口接入」）；
   - `Pages`（自有页面，如设备调试）、`ProfileSectionEditor`（档案段编辑器，可 null）；
   - `StationViewModelType` / `CreateStationViewModel`（主页形态，见下）。
3. **填充运行时** 逻辑段 `TemplateStationRuntime.cs`（`IStationRuntime` 五段式：订阅通道 / 握手 / 空闲轮询 / 重绑 / UI 快照）。
4. **宿主登记（仅两处，无需改 App.xaml）**：
   - 在 `AppFramework/Extensions/TestModules.cs` 的 `All` 清单追加一个描述符实例；
   - 在 `AppFramework.csproj` 加一条对 `.UI` 项目的 `ProjectReference`。
   宿主 `App.xaml.cs` 会按描述符 `ResourceDictionaryUri` **动态合并**模块资源字典（pack URI 程序集名 = `.UI` 项目名），
   **无需**在 `App.xaml` 手工添加条目。

## 两种模块形态

- **(a) 单测试工位（复用默认主页）** —— 如扭力/虚位：`StationViewModelType => null`、`CreateStationViewModel => null`，
  直接复用宿主共享默认主页 `StationViewModel`/`StationView`（其只绑定 `IStationRuntime` 通用显示面）。
- **(b) 复合工位（自定义主页 + 内部聚合多子运行时）** —— 如按键：一个逻辑工位同时测两个按键、各用独立档案、
  两子流程同时启动。`TemplateStationRuntime` 内部聚合 N 个子运行时，对外仍暴露单一工位身份
  （`IsIdle`/`CurrentStateDisplayName` 取聚合语义）；`StationViewModelType` 返回自定义主页 VM 类型、
  `CreateStationViewModel` 返回该 VM 实例；自定义 View/VM 的隐式 `DataTemplate` 声明在
  `.UI\TemplateModuleResourceDictionary.xaml`。多档案的选择与持久化由模块自定义主页负责（宿主配置层仍只绑一个 `ModuleId`）。

## 模块无 UI 时（ContributesUi=false）

若某模块**完全不贡献 UI**（`Pages` 为空、`StationViewModelType`/`CreateStationViewModel` 返回 null、`ProfileSectionEditor` 为 null、
`ResourceDictionaryUri` 为 null），描述符可暴露 `ITestModuleDescriptor.ContributesUi => false`（默认由上述成员推导）。
宿主合并模块 UI 资源字典前可先判该标志，对无 UI 的模块完全不加载其 UI 程序集——模块数增长时保护首屏。

## 依赖约束（务必遵守）

- **逻辑段**（`net8.0-windows`，**禁 `UseWPF`**）允许依赖：`AppFramework.Module`（抽象）、硬件**抽象**层、`Service`、`Core`/`Core.Share`、`FiniteStateMachine`、`Data.Processing`、`Resources`。
- **UI 段**（`.UI`，`UseWPF=true`）才允许依赖 `AppFramework.UI` 与 `HandyControl`；逻辑段严禁引 `AppFramework.UI` / `HandyControl` / WPF。
- **两段都禁止**依赖：`AppFramework.Orchestration`、宿主 `AppFramework`、任何**具体硬件插件**（如 `...FY072` / `...PLC.Modbus` / `...Scan.*`）。
- UI 段 `UseWPF=true` 且**镜像宿主 `UseWindowsForms=true`**（消除 `UserControl` 二义性；View 基类写全限定 `System.Windows.Controls.UserControl`）。

## 外部接口接入（I5 起）

外部接口不再写进设置页或 WebApi 的模块清单，由模块自己声明绑定，宿主据此生成「外部接口设置」页行、
预检路由与上传路由。新增接口只需 Provider 一条注册，新增模块只需描述符一行声明。

```csharp
// TemplateModuleDescriptor
public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
[
    // 测试前校验走 MES 过漏站（TestPermit193）；MesRelay 只服务四个电阻电容模块，其它模块不得声明
    new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation),
];
```

规则：
- 不声明 = 只走本地档案规则，不接任何外部系统（模板默认）；
- `IntegrationUse.ResultUpload` 可加 `UploadExclusive: true` 表示独占上传通道（同一模块的其它上传端点不参与）；
- 模块 `ModuleId` 由扫码工步/上传路由自动注入，不要再手工透传。

## 扫码工步接入（S5）

### 默认接法（推荐）

上下文实现 `IScanStepHost` 的 5 个钩子，状态直接继承 `ScanStepStateBase<Context>`；
清洗、空码/NoRead 过滤、档案规则、外部校验、超时文案与轮询节拍全部由基类承担。

```csharp
// Context：成功写序列号并进测试；失败写错误信息回等待
public sealed class XxxContext : IStationRuntime, IScanStepHost
{
    public IScanExternalValidation? ExternalValidation { get; init; }

    void IScanStepHost.SetError(string? message) => ErrorMessage = message;
    string? IScanStepHost.ValidateProfileRule(string barcode) =>
        ScanCodeValidationService.MatchesProfileRule(barcode, Profile?.CodeRule, useRegex: true, StationName, ModuleId)
            ? null : ScanCodeValidationService.FormatProfileRuleFailure(StationNumber, barcode);
    string IScanStepHost.FormatScanTimeoutMessage() =>
        ScanCodeValidationService.FormatScanTimeout(StationNumber, ScanTimeoutMs);
    async Task<ScanStepOutcome> IScanStepHost.OnScanVerifiedAsync(string barcode, CancellationToken token)
    { SerialNumber = barcode; await FireEventAsync(XxxEvents.BarcodeVerified).ConfigureAwait(false); return ScanStepOutcome.Completed; }
    async Task IScanStepHost.OnScanRejectedAsync(string reason, bool isTimeout, CancellationToken token)
    { ErrorMessage = reason; await FireEventAsync(XxxEvents.BarcodeInvalid).ConfigureAwait(false); }
}

// State：只留进入清场与名称
public sealed class ScanCheckState : ScanStepStateBase<XxxContext>
{
    public ScanCheckState(XxxContext context) : base(context) { }
    public override string Name => XxxStates.ScanCheck;
}
```

工厂把 `IScanExternalValidation` 注入上下文（`ExternalValidation = externalValidation`），
端点由描述符 `IntegrationBindings` 决定；没有声明绑定时不调用任何外部系统。

### 自定义接法（特殊时序）

需要等 PLC 闸门、抢占重扫、写 PLC 标志等特殊时序时，不继承基类，直接自写 `IState.ExecuteAsync`，
但条码清洗/档案规则/超时文案仍调用 `ScanCodeValidationService` 的公共方法，不要复制字符串逻辑。
先例：RightWiperMotor 的 `ScanCheckState`（保留 Start=0 回写与提示时序）与 Torque/VirtualPosition
（扫码标志 + 等采集标志 11）都在钩子里完成模块特有动作，基类升级不强制它们跟进。

### 关于 `PlcBarcodeReader`（S5 可选项，结论：暂不抽）

当前 PLC 读码只有 InternalResistance 与 ResistanceTest 两处，各自地址表、码长与回退语义不同，
抽公共助手会把地址映射绑进模块协议层，收益低于耦合成本；待出现第三个 PLC 读码模块再评估。
