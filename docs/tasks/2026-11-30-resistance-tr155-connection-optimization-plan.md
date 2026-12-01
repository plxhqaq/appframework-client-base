# 电容/电阻四模块、TR155 与连接设置优化计划与交付记录

> 状态：代码已实施；正在执行最终构建、测试与桌面 UI 验收。
> 目标仓库：`appframework-client-base`（`client/`）。
> 老程序参考：`AppFramework`（TR155 右摆臂源程序）。
> 编写日期：2026-11-30。

## 1. 实施前审计结论

1. 电容/电阻四模块（电容、绝缘电阻、ECG 电阻、内腔电阻）的档案缺键、单子站卡片不铺满、结果表无行号/列宽不自适应，均已在源码中确认，可直接修复。
2. TR155 老主页确实没有迁移：`RightWiperMotor` 当前 `StationViewModelType => null`，走宿主共享 `StationView`，老程序的每工位统计、PLC/安卓状态、日志、重连、重置计数等都没有；主页全局列数上限仍是 3。
3. TR155 档案编辑器的“只有块标题/描述缺失”不是缺文案，而是布局 bug：动作参数、固定格式、ADB 三组的 `Grid` 没有行定义，多个 Label 和输入框全部叠在同一格；数值表又用 260/220/100/70/90 等硬编码宽度。
4. 固定格式 CSV 当前无条件写单件、日汇总、工位汇总三份文件，没有任何开关；需把开关和汇总根目录等设置补进档案。
5. ADB 当前是模块私有能力：路径/序列号/超时/限速存在档案和工位 `ModuleSectionJson` 里，硬件设置页没有“安卓设备”分类；右摆臂工位设置也不能选择安卓设备。需要抽象为独立硬件类别。
6. 连接设置“文字重叠”的直接原因已找到：MES 中转站共享地址卡片 `Grid` 只定义了列、没有定义行，URL 输入框、提示文字、红色配置错误文字都落在第 0 行叠在一起（`ConnectionSettingView.xaml:337-351`）。分类需从 6 个页签收敛为 4 个大类，并统一 `LabeledField` 上标签版式。

## 2. 范围与口径

### 2.1 本文范围

- 四模块：`Capacitance`（电容测试）、`InsulationResistance`（绝缘电阻测试）、`EcgResistance`（ECG 电阻测试）、`InternalResistance`（内腔电阻测试）。
  - 前三个共用 `AppFramework.Module.ResistanceTest.UI`；内腔模块有自己的一套同构 UI，问题相同，一并修。
- TR155：`RightWiperMotor`（右摆臂电机测试）主页、档案、ADB 通讯、固定格式文件、硬件设置。
- 连接设置页：`AppFramework/View/Setting/ConnectionSettingView.xaml` 及其 ViewModel/代码后置。
- 硬件设置页：页签命名、安卓设备新页签、工位安卓设备绑定。

### 2.2 不在本文范围

- 不改服务端接口与上传协议；不改主板 ADB 命令哈希和 `dji_mb_ctrl` 协议。
- 不重写测试状态机、结果落库、上传调度框架；只在现有扩展点上补能力。
- 不做旧数据兼容迁移：当前为测试期，档案/工位 JSON 中已废弃的 ADB 字段允许忽略；不保留双读写。
- 不引入新的第三方 UI 库；继续使用 `LabeledField`、`Setting*Style`、`AntDataGridBaseStyle` 等现有控件与样式。
- 本机没有真实 PLC、主板、ADB 设备、扫码枪，实机验收仍需现场执行；本文只承诺自动化测试与桌面 UI 验收。

### 2.3 已确认的现状事实（带定位）

| 问题 | 现状证据 |
|---|---|
| 档案缺国际化键 | 共用编辑器标题绑定写成 `[ModuleTitleKey]`，这是拿字面量 `"ModuleTitleKey"` 去查资源，不是 VM 属性的值；资源表没有该键，因此显示原始键名。见 `AppFramework.Module.ResistanceTest.UI/Views/ResistanceTestProfileSectionEditorView.xaml:30`。 |
| 只有一个子工位不铺满 | 工位卡片内 `UniformGrid Columns="2"` 固定两列，一个子站只占一半。见 `ResistanceTestStationView.xaml:83`、`InternalResistanceStationView.xaml:83`。 |
| 列表无行号/列宽不自适应 | 两个工位页的结果表都是固定 `50/*` 六列、`RowHeaderWidth="0"`，无行号；档案通道表也固定 `60/*`。见 `ResistanceTestStationView.xaml:125-150`、`InternalResistanceStationView.xaml:125-150`、`ResistanceTestProfileSectionEditorView.xaml:224-245`、`InternalResistanceStationSettingsPanelView.xaml:64-86`。 |
| TR155 老主页未迁移 | `RightWiperModuleDescriptor.cs:94-96` 返回 `null`，宿主用共享 `StationView`；老主页的档案下拉、序列号手动设置/清空、总数/良率/PASS/FAIL、PLC/安卓状态、重连、重置计数、测试项行号表、日志区在共享页都没有。 |
| 一行最多 3 工位 | `HomeViewModel.cs:91` 为 `Math.Clamp(Stations.Count, 1, 3)`。 |
| 档案参数只有块标题/无描述 | `RightWiperProfileSectionEditorView.xaml:71-114` 的动作参数组、`:118-140` 的固定格式组、`:144-161` 的 ADB 组：`Grid` 只有列定义，没有行定义，所有 Label 和输入控件叠在同一格；`RightWiperStationSettingsPanelView.xaml:18-35` 同样问题。 |
| 档案宽度硬编码 | `RightWiperProfileSectionEditorView.xaml:20`、`:52-55` 使用 260/220/100/70/90；各组标签列固定 250；数值表无法随窗口/字体缩放。 |
| 固定格式不能开关 | `RightWiperCsvWriter.Write` 无条件写单件、日汇总、工位汇总三份文件；档案只有目录和站点信息，没有文件级开关。 |
| ADB 未抽象为硬件 | ADB 路径/序列号/超时/限速在 `RightWiperProfileSection` 与 `RightWiperStationSection`；`HardwareCategory` 没有安卓设备；`HardwareSettingView` 没有安卓页签；模块能力没有安卓设备白名单。 |
| 指令间隔方式不清晰 | `RightWiperTestEngine.cs:9-11` 硬编码 800/500/1000ms 等待，`AdbDjiBoardClient.cs:34/42/110-118` 又有统一 800ms 限速；两层叠加且不区分读/写，连接、清理、重连等路径可能绕过节拍。 |
| 硬件页签命名不统一 | `HardwareSettingView.xaml:419-421` 为“PLC 连接设置”，`:533-535` 为“扫码枪连接设置”；采集器/仪器/伺服压机/工位设置不带“连接设置”后缀。 |
| 连接设置分类/重叠 | `ConnectionSettingView.xaml` 当前 6 个页签（通用/服务器/上传/MQTT/校验/数据获取）；MES 中转站共享地址卡片 `:337-351` 缺 `RowDefinitions`，URL 输入框、提示、红字重叠。其余字段普遍是“左 Label + 右输入”的共享标签列，不是 `LabeledField`。 |

## 3. 目标与分批

按“先独立快修、再动数据模型、最后大页重构”的顺序推进，每批可单独构建/验收。

### 批次 A：四模块 UI/i18n 快修（不改数据模型）

#### A1. 档案标题缺键

- 在 `ResistanceTestProfileSectionEditorViewModel` 增加 `ModuleTitle` 只读属性，返回 `LanguageManager.Instance[_definition.DisplayNameKey]`。
- XAML 标题改为 `Text="{Binding ModuleTitle}"`，不再使用 `[ModuleTitleKey]`。
- 在编辑器生命周期内订阅 `LanguageManager.PropertyChanged`，语言切换时 `RaisePropertyChanged(nameof(ModuleTitle))`；编辑器实现 `IDisposable`，宿主 `ArchiveSettingViewModel` 在切换档案/离开页面时释放旧编辑器，避免事件泄漏。
- 对四个模块做一次资源键全量核对：`Capacitance`/`InsulationResistance`/`EcgResistance` 共用本编辑器；`InternalResistance` 用独立编辑器，一并纳入回归。
- 加一条自动化护栏：扫描各模块 UI 的 XAML `[...]` 资源键与中英文 resx，发现缺键即失败（动态键走明确 allowlist），防止同类问题再出现。

#### A2. 单子站铺满

- 两个工位 VM（`ResistanceTestStationViewModel`、`InternalResistanceStationViewModel`）增加 `CardColumns`：
  - 0/1 个子站 → 1 列（铺满）；
  - 2 个及以上 → 2 列（保持现有双列并排）。
- `UniformGrid Columns="{Binding CardColumns}"` 替换固定 `Columns="2"`；卡集合变化时刷新属性。
- 验收：1 个子站时卡片占满整行；2 个时仍左右并排；不改变结果刷新、保存、上传链路。

#### A3. 结果表/通道表自适应列宽与行号

- 两个工位页卡片内的通道读数表：
  - 开启 `hc:DataGridAttach.ShowRowNumber="True"`，`HeadersVisibility="All"`，`RowHeaderWidth="32"`；
  - 列宽改为：通道 `Auto MinWidth=44`、项目 `2* MinWidth=90`、值/下限/上限 `* MinWidth=56`、结果 `Auto MinWidth=44`；
  - 增加 `HorizontalScrollBarVisibility="Auto"`，窄卡片允许横向滚动；
  - 列头短文案 + 完整 ToolTip（避免“下限/上限/结果”被截）。
- 档案通道表（电容/绝缘/ECG 共用）、内腔子站表：
  - 同样加行号；
  - 去掉固定 `60` 列宽，改为 `Auto`/`*` + `MinWidth`；
  - 表头允许换行，宽度不足时横向滚动，不再裁掉列头。
- 复用 `AntDataGridBaseStyle` 的列头自适应高度能力，不在视图里再写固定 `ColumnHeaderHeight`。

### 批次 B：TR155 档案与固定格式

#### B1. 档案编辑器布局重做

- 文件：`RightWiperProfileSectionEditorView.xaml`、`RightWiperProfileSectionEditorViewModel.cs`。
- 三组参数（动作、固定格式、ADB）全部改为：
  - `LabeledField LabelPlacement="Top"`：描述在输入框左上方；
  - 每行显式行/列定义，禁止再出现“只有列定义、子元素全在 Row=0”的写法；
  - 两个短字段一行用 `Grid` 的 `*` 列 + `MinWidth`，不再用 250/260/220/100/70/90 固定宽度；
  - 长文本/说明用 `TextWrapping="Wrap"`，随窗口宽度收放。
- 数值判定项表改为数据网格：
  - 加行号；
  - 测试项名称、范围、单位、K、B 使用 `Auto`/`*` + `MinWidth`；
  - 范围单元格保留文本编辑 + “打开范围编辑器”按钮；
  - 窄窗口横向滚动，不压缩到列头不可读。
- 目标：任何字段都不再“只有块标题没有描述”，任何宽度下不重叠、不裁切。

#### B2. 固定格式上传文件设置补齐

在 `RightWiperProfileSection` 增加（默认可保持当前行为）：

| 字段 | 默认 | 说明 |
|---|---|---|
| `EnableSingleItemFile` | `true` | 单件报告（原 MES 单件 CSV） |
| `EnableDailySummaryFile` | `true` | 日汇总 CSV |
| `EnableStationSummaryFile` | `true` | 工位汇总 CSV |
| `SummaryRoot` | 空 | 汇总根目录；空 = 沿用软件设置保存路径 |
| `TemplateVersion` | `"v1"` | 固定格式模板版本，写入文件/配置，便于后续轮换 |

- 保留现有站点信息字段：`DriveLetter`、`StationId`、`StationName`、`TestSite`、`ProjectName`、`OperatorId`、`TestSoftwareRevision`、`PcName`。
- `RightWiperCsvWriter.Write` 按开关分别写文件；全关时只入库/上传，不写固定格式文件。
- 汇总根目录优先取 `SummaryRoot`，为空回退 `SoftwareSettings.SaveFilePath`；路径解析继续走 `AppPathPlaceholder`。
- 模板版本进入文件/配置，后续表头变化时可轮换旧文件，不静默混写。
- 更新档案编辑器 ViewModel、校验、CSV 单元测试和默认档案。

#### B3. 档案中移除 ADB 连接参数

- 档案不再保存 `AdbPath`、`AdbDeviceId`、`AdbCommandTimeoutMs`、`AdbRateLimitMs`；这些迁到安卓设备硬件实例（见批次 C）。
- 工位设置面板只保留模块工艺/超时参数（PLC 命令超时、PLC 就绪超时等），ADB 组删除。
- 旧档案/旧工位 JSON 中多余字段按未知字段忽略，不做兼容读写。

### 批次 C：ADB 硬件化与指令节拍

#### C1. 新增“安卓设备”硬件类别

- 新增 `HardwareCategory.AndroidDevice`。
- 新增配置段 `AndroidDeviceSettings`（独立 JSON），实例字段：
  - `Name`（全局唯一）
  - `TypeId = "AdbAndroid"`
  - `SerialNumber`（ADB 序列号，硬件设置页可编辑）
  - `AdbPath`（空 = 运行目录 `adb/adb.exe`，再回退 PATH）
  - `CommandTimeoutMs`（默认 5000）
  - `WriteIntervalMs`（默认 800）
  - `ReadIntervalMs`（默认 500）
  - `SpecialIntervalMs`（默认 1000）
  - `AutoStart` / `AutoReconnect` / `ReconnectIntervalSeconds`
- 新增 `AppFramework.Hardware.Android` 工程：
  - `AdbAndroidDevice : HardwareDeviceBase`，实现连接（`adb devices -l` 校验序列号）、断开、`ProbeAliveAsync`、命令执行与节拍；
  - `AdbAndroidPlugin` 插件描述符（连接参数元数据、工厂、显示名）；
  - 对外接口 `IAndroidBoardDevice`：按命令哈希读/写整数，供模块适配。
- 节拍器规则（设备级，所有命令必经）：
  - 上一条为写 → 下一条至少等 `WriteIntervalMs`；
  - 上一条为读 → 下一条至少等 `ReadIntervalMs`；
  - 特殊读（霍尔等）→ 至少等 `SpecialIntervalMs`；
  - 串行门锁保证同一设备同一时刻只有一条 ADB 命令；
  - 连接、断开、清理命令也纳入节拍，不再有“绕过间隔”的路径。
- 默认值沿用老程序 800/500/1000ms，硬件设置页可调；档案不再保存这些值。

#### C2. 模块侧改接

- `AdbDjiBoardClient` 改为薄适配器：保留 `IBoardCommunicationClient` 接口与命令哈希，内部委托 `IAndroidBoardDevice`；删除模块内的路径/序列号/超时/限速逻辑。
- `RightWiperModuleDescriptor` 从 `IHardwareRegistry` 按工位绑定的安卓设备名解析 `IAndroidBoardDevice`，校验类型在白名单内；解析失败时明确报“未绑定/未连接安卓设备”，不再静默回退。
- `RightWiperContext` 暴露 `IAndroidBoardDevice? AndroidDevice`，供主页状态/重连使用。
- `RightWiperStationSection` 只保留 PLC 超时；`RightWiperProfileSection` 删除 ADB 字段。
- 引擎删除散落的 `WriteSettleMs/ReadSettleMs/SpecialSettleMs` 命令间隔，只保留工艺等待（PLC 空载/负载、外摆/收回、霍尔特殊采样）；命令间隔全部交给设备节拍器，避免两层叠加。
- 增加单元测试：用假时钟验证写→读、读→读、读→写、写→写、特殊读的最小间隔；验证连接/清理路径也走节拍。

#### C3. 硬件设置页与工位绑定

- `HardwareSettingView` 新增“安卓设备”页签，实例 CRUD 与采集器/仪器同构，至少可编辑：名称、类型、序列号、ADB 路径、命令超时、写间隔、读间隔、特殊间隔、自启动/重连。
- 页签命名统一去掉“连接设置”后缀：
  - `HSW_PlcSettings`：`PLC 连接设置` → `PLC`
  - `CSV_ScannerConnectionSettings`：`扫码枪连接设置` → `扫码枪`（新增 `HSW_ScannerSettings` 键，旧键不再引用）
  - 其余“数据采集器/仪器/伺服压机/工位设置”保持不变。
- 模块能力新增 `AllowedAndroidDeviceTypeIds`：
  - `RightWiperMotor` 设 `{ "AdbAndroid" }`；
  - 其他模块设空集，工位设置页不显示安卓设备行。
- `IStationHardwareBinding`、`StationHardwareConfig`、`StationRuntimeRequest` 增加 `AndroidDeviceName`；`StationSettingItemViewModel` 增加可选安卓设备列表与 `ShowsAndroid`；共享 `StationHardwareBindingTemplate` 增加安卓设备选择行。
- 右摆臂工位设置面板：模块下拉选 `RightWiperMotor` 后出现“安卓设备”绑定行，可选择具体设备；切换模块时按能力隐藏/回退。
- 硬件主页设备卡片：安卓设备按通用 `IHardwareDevice` 注册，自动获得连接/断开/重连/状态/配置快照展示；补 `HardwareCategory.AndroidDevice` 的图标触发器。
- 分支与安装器：`HardwarePlugins`/`BranchComposition` 增加 Android 插件清单；`full`、`motor` 引用；安装器 manifest 硬件 ID 与裁剪断言同步；`AppFramework.csproj` 只在 `full/motor` 引 Android 工程。

### 批次 D：TR155 老主页迁移

#### D1. 主页列数

- `HomeViewModel.cs:91` 改为 `Math.Clamp(Stations.Count, 1, 4)`；1 个工位铺满整行，2/3/4 个按等分列排布。
- 该改动影响所有模块主页，验收覆盖 1/2/3/4/8 工位；设备调试页的 3 列上限保持不变（本次不动）。

#### D2. 右摆臂自定义工位主页

- `RightWiperModuleDescriptor`：
  - `StationViewModelType => typeof(RightWiperStationViewModel)`；
  - `CreateStationViewModel` 从容器解析依赖；
  - `RightWiperMotorModuleResourceDictionary.xaml` 增加隐式 `DataTemplate`。
- 新 `RightWiperStationView` + `RightWiperStationViewModel`（WPF，ReactiveUI 绑定，代码后置只做 View 逻辑），按老主页逐项对齐：

| 老主页能力 | 新实现 |
|---|---|
| 测试档案下拉 | `IProfileManager` + 工位 `ProfileName` 持久化（与共享主页同语义） |
| 序列号输入 + 手动设置/清空 | `ManualBarcode`；手动设置空值时用时间戳；清空调 `ClearSerialNumberAndResetAsync` |
| 状态 / 运行时间 | `StateMachine.StateChanged` + `TestStartedAt` + 1s DispatcherTimer |
| 总数 / 良率 / PASS / FAIL | 新模块统计服务，按工位持久化到 `CustomSettings`（区块 `RightWiperStatistics`），重启恢复；提供“重置计数” |
| PLC 状态 / 重连 | `context.PlcClient` 的 `IHardwareDevice.StateChanged`；重连调 `ConnectAsync` |
| 安卓状态 / 重连 | `context.AndroidDevice` 的 `StateChanged`；重连调 `ConnectAsync`（依赖批次 C） |
| 总结果 | `context.CurrentSnapshot.OverallOk`，未测试显示 N/A |
| 测试项表（带行号） | 快照中的 9 个数值项 + 旋向/霍尔布尔项，`DataGrid` 行号 + 自适应列宽 |
| 日志区 | `RightWiperContext.ProgressReported` 事件；引擎 `progress` 回调逐条追加，VM 保留有界日志 |

- 引擎 `RightWiperContext.CreateEngine()` 把 `progress` 回调接到新增 `ProgressReported` 事件；报告内容包括当前阶段、完成/异常。
- 工位统计服务在模块 `ContributeServices` 注册为单例，内部加锁，避免四工位并发写配置互相覆盖。
- 新增中英文键：总数/良率/PASS/FAIL/重置计数/PLC 状态/安卓状态/重连/日志/手动设置等；优先复用现有 `STV_*`、`RW_*`。
- 视觉沿用现有主题卡片与 `StateBadgeStyle`，不复制老程序的字体/颜色硬编码；4 列在 1920 宽下验证，1366 宽允许卡片内横向滚动/紧凑排版。

### 批次 E：连接设置页重构

#### E1. 四个一级页签

| 一级页签 | 内容 |
|---|---|
| 通用设置 | 上传总开关、设备名称、数据库连接 |
| 服务平台连接 | 服务器地址/网关/心跳/重连/设备身份/AppKey/ApiKey/权限清单 |
| HTTP 接口 | 单一纵向滚动区，按 MES、MES 中转站、IoT、数采、校验接口、数据获取六个分区展示，不再使用内层 TabControl |
| MQTT 接口 | Broker 连接、标准通道、动力通道 |

- `CSV_TabUploadApi` 值改为“HTTP 接口”；`CSV_TabMqttUpload` 值改为“MQTT 接口”；`CSV_TabServerConnection` 值改为“服务平台连接”。
- HTTP 页签内部改为单一纵向滚动区，以分区标题标识六个平台分类；不再使用二级页签。
- 每个接口卡片默认折叠，标题栏右侧保留启用开关，开关右侧增加与一级导航一致的展开/折叠箭头；启用与展开相互独立。没有启用开关的同类卡片同样支持折叠。
- 保留现有全部字段和 `x:Name`，ViewModel 属性不变；只重排视图、补新键。

#### E2. 统一 LabeledField 上标签版式

- 文本框、数值、下拉、密码框统一使用 `LabeledField LabelPlacement="Top"`：
  - 描述在输入框左上方；
  - 红色错误/黄色提示放 `Detail`，在输入框下方另起一行；
  - 长描述 `TextWrapping="Wrap"`，不再固定标签列 160/共享列。
- 应用程序内所有普通 `LabeledField` 默认采用连接设置页的上标签样式；复选框字段保持原有左右布局，不因全局默认值改变而被拆成两行。
- 直接修掉 `ConnectionSettingView.xaml` 中 MES 中转站共享地址卡片的缺 `RowDefinitions` 问题：URL 输入、提示、红色错误各占独立行。
- 开关类字段用 `LabeledField` 包 `ToggleButton`；卡片头启用开关采用“启用文字 + 开关 + 折叠箭头”的横向标题栏。
- 底部保存/重置栏保持不变；`ConnectionSettingView.xaml.cs` 的按名绑定保持不变，减少回归面；若个别控件因模板包裹需改绑定，逐项对照并在代码后置注释更新。

#### E3. 显示验收

- 1366×768 与 1920×1080 两种窗口、中文/英文两种语言下截图检查：
  - 无文字重叠、无红字压输入框；
  - 长标签自动换行，输入框不被挤出；
  - HTTP 二级分类切换后字段完整；
  - 保存/重置/启用开关行为不变。

## 4. 实施顺序与依赖

1. **批次 A**（四模块 UI/i18n）：独立，先做，快速消除用户可见问题。
2. **批次 B**（TR155 档案/固定格式）：依赖 A 的样式经验，不依赖 ADB 硬件；可先落地。
3. **批次 C**（ADB 硬件化）：跨 Core/Hardware/Orchestration/Module/UI，是本轮最大改造；先于 D 的主页安卓状态。
4. **批次 D**（TR155 老主页）：依赖 C 的安卓设备接口；列数改动可提前单独合入。
5. **批次 E**（连接设置重构）：UI 独立，可与 B/C 并行；建议最后做，避免与其它设置页样式调整冲突。
6. **批次 F**（回归与现场验收清单）：全量构建、测试、XAML 检查、截图、现场实机项。

每批完成后给出可运行结果；不把多批混在一次构建里判断成败。

## 5. 测试与验收

### 5.1 自动化

- 四模块资源键扫描：XAML `[...]` / C# `LanguageManager["..."]` 与中英文 resx 对比，缺键失败。
- 卡片列数：1 子站 = 1 列，2+ = 2 列；两种工位 VM 各一组 xunit。
- DataGrid：行号列存在、列宽不为固定 50/60、窄宽度下可横向滚动（XAML 静态断言/视图模型断言）。
- 固定格式 CSV：三开关组合 8 种情况；全关不写文件；汇总根目录覆盖/回退；模板版本表头轮换；并发追加不串行。
- 安卓设备：配置序列化、序列号匹配、连接失败/超时、节拍器假时钟断言、热重载增删改、分支裁剪。
- 模块/工位绑定：RightWiper 显示安卓行，其它模块隐藏；未绑定/类型不允许时保存校验报错。
- 连接设置：现有 ViewModel 属性不变；XAML 绑定静态检查通过；开关/保存/重置命令行为不变。
- 运行 `tools/check-xaml-bindings.ps1`、repo hygiene、安装器/裁剪相关测试。

### 5.2 构建/测试命令（分开执行）

- 构建（full）：`dotnet build client/AppFramework.sln -c Release -p:BranchFamily=full --disable-build-servers`
- 构建（motor）：`dotnet build client/AppFramework.sln -c Release -p:BranchFamily=motor --disable-build-servers`（切换 family 前先 restore，不复用跨 family 的 `obj/project.assets.json`）
- 模块测试：`dotnet test client/tests/AppFramework.Module.RightWiperMotor.Tests/AppFramework.Module.RightWiperMotor.Tests.csproj -c Release --disable-build-servers`
- 客户端回归：`dotnet test client/tests/AppFramework.Client.Tests/AppFramework.Client.Tests.csproj -c Release --disable-build-servers`
- 构建与测试分成两条独立命令；构建后清理 CLI 侧 .NET Host，不误杀 VS 常驻 MSBuild 节点。

### 5.3 桌面 UI 验收

- 四模块：四个档案逐个打开，无原始键名；1 子站铺满、2 子站并排；结果表有行号，1366/1920 下列头完整。
- TR155：1/2/3/4 工位主页；每行最多 4 个；1 个时铺满；档案/序列号/统计/PLC/安卓/日志/重连/重置均可见可操作；重启后统计保留。
- 档案：动作/固定格式/数值表/工位面板无重叠；每个输入都有左上描述；缩放字体后不裁切。
- 固定格式：分别关闭单件/日汇总/工位汇总，检查目录下文件生成情况；汇总根目录覆盖生效。
- 硬件设置：页签命名统一；安卓设备页签可新增/编辑序列号；RightWiper 工位出现安卓设备下拉，其它模块不出现。
- 连接设置：4 个一级页签；HTTP 为六分区纵向滚动；卡片默认折叠，启用开关不触发展开，箭头可独立展开/折叠；中英文切换无重叠。
- 硬件设置：安卓设备新增/编辑/删除按钮文案为“删除”；ADB 路径支持文件选择和有限范围自动检测；六类硬件的自启动/自动重连结构一致，复选框与输入框对齐。
- 安卓设备功能页：可选择读/写/特殊命令，发送、取消、清空并查看标准输出/错误；ADB 命令按设备串行且受限流保护。
- 右摆臂调试页：显示 PLC 与安卓实时值；安卓仅手动刷新；提供连接、全量读取、停止、外摆、收回、设置转速快捷命令并显示结果。
- 右摆臂主页：每行最多 4 工位；删除连接状态卡；统计为 2×2，第三行重置计数；结果表使用紧凑行高并显示行号。
- 用户信息页：顶部页签分隔线与侧栏头像下方分隔线对齐。

### 5.4 现场实机项（本机无法替代）

- 真实 ADB 设备按序列号连接、四工位并发、断连重连。
- 主板读写保护：按 800/500/1000ms 默认间隔跑完整流程，确认不再触发读写保护；按现场需要调整间隔后复测。
- PLC 气缸/负载/拍照/外摆/收回动作与安全收尾。
- 固定格式 CSV 用现场工具打开无乱码/串列；上传通道逐项核对。

## 6. 已确认决策

1. **四模块口径**：按 `Capacitance / InsulationResistance / EcgResistance / InternalResistance` 四个模块处理；通用 `ResistanceTest.UI` 是前三个的共享实现，不单独算模块。
2. **ADB 间隔归属**：放在“安卓设备”硬件实例（写 800 / 读 500 / 特殊 1000，可调），档案不再保存。
3. **固定格式默认值**：三个开关默认全开，保持原有“写三份文件”的行为；汇总根目录默认空（跟随软件设置保存路径）。
4. **TR155 统计持久化**：按工位持久化到 `CustomSettings`，重启恢复。
5. **主页列数**：主页统一上限为 4；设备调试页仍保持每行最多 3 个。
6. **全局 LabeledField**：普通字段统一上标签；复选框保持左右布局。硬件自启动/自动重连通过共享模板统一结构。
7. **折叠卡片**：全应用 `SettingCardStyle` 同类卡片统一支持折叠；启用开关与展开状态相互独立。

## 7. 风险与边界

- **安卓硬件是跨层改造**：Core 配置、Hardware 插件、Orchestration 引导、Module 能力、UI 设置页、安装器裁剪都要同步；漏一处会出现“配置能存但设备不创建”或“分支裁剪后缺 DLL”。用编译期分支断言 + 热重载测试兜底。
- **节拍变慢**：默认 800/500/1000ms 会让单轮测试变慢；这是主板保护要求，先按老程序默认值落地，现场再按实测优化，不能为了速度去掉间隔。
- **连接设置页改动面大**：保留 ViewModel 与 `x:Name`，只改布局，避免动后端保存/校验逻辑；逐字段对照，防止漏绑定。
- **4 列布局**：1366 宽下每列约 330px，老主页信息密度高；需要允许卡片内滚动/紧凑排版，验收必须覆盖小屏。
- **零兼容**：旧档案/工位 JSON 的 ADB 字段不再读取；测试期可接受，但现场升级前需重新绑定安卓设备并确认档案。
- **无实机**：本机只能验证布局、逻辑、配置和模拟节拍；ADB 读写保护、PLC 动作、扫码路由必须现场验收。

## 8. 交付物

- 本计划已按批次实施；最终构建、测试与桌面 UI 验收结果记录在第 9 节。
- 批次 C 交付：安卓设备配置示例、串口/ADB 排查日志说明、安装包裁剪断言结果。
- 批次 D 交付：老主页能力对照、右摆臂主页与设备调试页。
- 批次 E 交付：四页签、HTTP 六分区纵向折叠卡片、中英文各一组。

## 9. 本轮追加优化与最终验收

### 9.1 人工验收后的追加项

1. 安卓设备删除按钮精简为“删除”；ADB 路径增加文件选择与有界自动检测。
2. 六类硬件统一自启动/自动重连结构；普通 `LabeledField` 全局改为上标签，复选框保持左右布局。
3. HTTP 接口取消内层页签，改纵向六分区；同类卡片全部默认折叠，启用开关与折叠箭头独立。
4. 用户信息页顶部页签边距与其他页签页统一，分隔线与侧栏头像下沿对齐。
5. 新增安卓设备简单命令收发页；右摆臂调试页增加 PLC/安卓数值、安卓手动刷新和快捷控制。
6. 右摆臂主页每行 4 工位，删除连接状态卡，统计 2×2 + 重置按钮，结果表改紧凑样式并显示行号。

### 9.2 验证结果

- 待补充：最终 full/motor 构建、单元测试、桌面 UI 验收与清理结果。
