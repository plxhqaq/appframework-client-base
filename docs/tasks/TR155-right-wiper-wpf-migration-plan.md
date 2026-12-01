# TR155 右摆臂电机测试迁移到老 WPF 框架——实施记录

> 状态：代码实施与自动化验证完成（2026-11-27）；实机动作与上传联调待现场执行。
> 来源分支：`AppFramework` / `TR155右摆臂4工位`。
> 目标仓库：`AppFrameworkCS` / `master`（老 WPF 客户端）。
> 编写日期：2026-11-27。

## 1. 目标与范围

将 TR155 右摆臂电机测试的完整业务迁移到老客户端现有模块框架，新增：

- 测试模块：`RightWiperMotor`（显示名“右摆臂电机测试”）。
- 安装/产品分支：family `motor`，显示名“电机综合测试”；首轮包含 `RightWiperMotor`，后续可继续加入其他电机相关测试模块。
- 同时接入 `full`，避免默认综合包缺模块。
- 模块逻辑工程、UI 工程、测试工程。
- 模块专属工位设置、档案段、主页、结果落库、固定格式 CSV、非 MES 中转站上传适配。

本机为 HDD，实施时按小批次读取/写入；每批只改一个完整闭环，构建与测试分成独立命令执行，不连续读取生成物。

### 不在本轮范围

- 不改变服务端持久化模型或上传接口协议；仅在 `BranchCatalog` 同步新家族/模块目录契约。
- 不重写通用模块发现、状态机管理器、上传调度框架；只在确有缺口时做最小扩展。
- 不保留新客户端主程序里的共享状态对象、静态字典和反射状态机实现。
- 不为 MES 中转站增加本模块专用协议；具体排除策略见第 8 节。
- 现场不使用多把 USB 扫码枪；本轮不做 Windows Raw Input、USB 多实例或扫码枪选择页改造。

## 2. 现状审计结论

### 2.1 新客户端实现

当前实现不是独立插件，而是硬编码在主程序中的四套 FSM：

- UI：`AppFramework/AppFramework/View/Home/HomeView.xaml`，固定四列。
- VM：`AppFramework/AppFramework/ViewModels/Home/HomeViewModel.cs`，固定创建四个 Android 设备和四个 FSM。
- 状态机：`AppFramework/AppFramework/FSM/FiniteStateMachineFactory.cs`，每工位复用同一组状态对象。
- 状态：`AppFramework/AppFramework/FSM/State/State*.cs`。
- 共享状态：`AppFramework/AppFramework/FSM/SharedResources.cs`，进程级静态字典。
- 档案：`AppFramework/AppFramework.Utils/Config/Model/Configuration/ArchiveModel.cs`。
- 结果与文件：`AppFramework/AppFramework/FSM/State/StateCompleted.cs`。
- 扫码：`HomeViewModel.cs` 中单个 `_lastScanData`，哪个工位先轮询到就抢走。
- MES：仅 `SyncSNCheckUrl` 的 `MesSendValueModel`，`CHECKSTATION` 当前为空。

### 2.2 老框架可复用能力

- 模块发现与描述符：`AppFramework.Module/TestModuleDiscovery.cs`、`AppFramework/Extensions/TestModules.cs`。
- 编译期分支裁剪：`AppFramework/AppFramework.csproj` 的 `BranchFamily` 条件引用。
- 每工位状态容器：`IModuleServiceRegistrar.ContributeStationServices` + `IModuleRuntimeFactory.CreateStationRuntime`。
- 参考模块：`AppFramework.Module.ServoPress` / `.UI`，适合借鉴“每工位独立 Context + 工厂 + 自定义主页”。
- 扫码：`AppFramework.Orchestration/Stations/ScanManager.cs` 已支持：
  - `IdentifySwitch`：先扫工位识别码，再扫产品码。
  - `FirstIdle`：抢占式广播，由 PLC 启动信号决定领取工位。
  - 自动触发扫码、扫码枪与工位绑定、单枪多工位。
- 上传：`AppFramework.Communication.Upload` 已有规范载荷、通道目录、调度器和各通道 Mapper。
- 档案：`TestProfile` + `ModuleProfileSectionConverter` + `IProfileSectionEditor`。
- 工位扩展：`StationHardwareConfig.ModuleSectionJson` 可保存模块专属工位参数，无需污染通用配置模型。

### 2.3 老框架需要补齐的缺口

1. 当前没有 Android/ADB 主板通讯抽象；新分支的 `AndroidDevice` 不能直接复制成静态工具。
2. 上传编排“某通道无视图”当前会回退全量；若必须让本模块绝不走 MES 中转站，需要增加显式通道排除语义。
3. 固定格式上传文档目前没有独立模板编辑器；本模块需要在档案段中提供结构化设置与格式预览。
4. 范围编辑窗口已存在于宿主 `AppFramework`，而模块 UI 工程不引用宿主；复用窗口需要一个最小服务桥接，不能复制第二套编辑器，也不能让模块反向引用宿主。

## 3. 目标模块结构

建议新增三个工程：

```text
AppFramework.Module.RightWiperMotor/
  Models/
  Hardware/
  Runtime/
  Results/
  Profiles/
  Upload/
  RightWiperContext.cs

AppFramework.Module.RightWiperMotor.UI/
  ViewModels/
  Views/
  RightWiperModuleDescriptor.cs
  RightWiperMotorModuleResourceDictionary.xaml

AppFramework.Module.RightWiperMotor.Tests/
```

### 3.1 模块描述符

`RightWiperModuleDescriptor` 声明：

- `ModuleId = "RightWiperMotor"`。
- `DisplayNameKey` 走中英文资源。
- 需要 PLC、扫码枪；不需要采集器、仪器、伺服压机。
- 档案段类型：`RightWiperProfileSection`。
- 每工位 Scoped Context。
- 复用共享主页 VM；运行时声明自行接管持久化，避免重复入库。
- 自定义工位设置面板。
- 上传贡献：`RightWiperUploadContribution`。
- 模块资源字典。

### 3.2 工位数量

不再写死 4。复用老框架 `StationCount`（1–8），`motor` 现场按 4 工位配置；主页按工位集合动态生成，单工位、四工位均可用，不改变框架全局默认工位数。

## 4. 测试流程重设计

### 4.1 核心原则

- 每个工位一个 `RightWiperContext`，只持有本轮测试数据。
- 每轮测试创建一个 `RightWiperTestEngine`，进入测试时冻结档案快照。
- 使用一个异步 `RunAsync(CancellationToken)` 主流程，不复制 16 个可变状态类。
- 状态枚举只用于 UI 展示和日志，不在状态对象里保存采样列表、计数器、档案引用。
- 所有等待均为可取消、带超时的异步等待；禁止无超时 `while` 和空转忙轮询。
- 每个阶段只做“动作 + 结果判定 + 返回下一阶段”，禁止 `finally` 覆盖已确定的错误流向。
- 状态转换串行化，任意时刻只有一个流程推进者。
- 结果使用不可变快照；落库、CSV、上传都读取同一份快照。

### 4.2 流程阶段

```text
Idle
  → WaitingStart
  → ValidatingScan
  → PreTestCheck
  → SetClosedLoopSpeed
  → ReadBoardUnload
  → SetOpenLoopSpeed
  → WaitPlcUnload
  → LoadCylinder
  → WaitLoadReady
  → ReadLoad
  → UnloadCylinder
  → SwitchPhotoPosition
  → WaitPhotoReady
  → SwingOut
  → SwingBack
  → WaitHall
  → TriggerCamera
  → WaitCameraResult
  → ReadStaticCurrent
  → ResetPhotoPosition
  → Finalize
  → Idle
```

异常统一进入：

```text
Aborting → SafeReset → Finalize → Idle
```

### 4.3 动作与结果对应

| 阶段 | 设备/地址 | 输出 |
|---|---|---|
| 启动 | PLC `Address_Start[工位]` | 进入扫码与准入 |
| 准入 | MES 测试许可、档案校验、设备在线 | 拒绝则不启动、不产结果 |
| 闭环空载 | 主板写 `SetSpeed`；按次数/间隔采电流；读输出端转速 | 空载转速、空载电流 |
| 开环空载 | 主板写 `SetVoltage`（语义已改为第二转速）；按 `PLCUnloadReadTime` 等待 | 当前版本不判定 PLC 空载转速 |
| 加载 | PLC 气缸控制/就绪、负载控制/就绪 | 加载/卸载动作 |
| 负载 | PLC 读转速、旋向；主板读电流；采集霍尔序列 | 负载转速、负载电流、旋向 `true/false`、霍尔中间态 |
| 摆臂 | 主板写外摆/收回；读电位器电压、过程电流、停位霍尔 | 外摆电压、收回电压、收回电流、霍尔 `true/false` |
| 拍照 | PLC 切拍照位、触发相机、等 CameraReady、读 ZeroAngle | 停位角 |
| 静态电流 | 主板读 `RotatingMotorCurrent` | 静态电流 |
| 收尾 | 停止电机、卸载、拍照位复位、清本轮缓存 | 固定格式文件、历史、上传 |

### 4.4 地址与参数

PLC 地址继续按工位映射，默认值沿用当前实现：

- Start：`500 + 工位偏移`
- Cylinder：`510/520`
- Load：`530/540`
- Photo：`550/560`
- Alarm：`570`
- Camera Trigger：`590`
- ZeroAngle：`600 + 工位×2`
- CameraReady：`620 + 工位×2`
- RotationDirection：`200 + 工位偏移`
- RotationalSpeed：`210 + 工位×2`

地址放在模块 PLC 地址表中，由 `AddressTableFactory` 声明权限；档案只保存工艺参数，不保存任意地址字符串。

### 4.5 异常与安全收尾

- PLC 报警、ADB 通讯失败、写入失败、等待超时统一转 `Aborting`。
- `SafeReset`  best-effort 执行：停转、卸载气缸、收回摆臂、拍照位复位、清相机 Ready。
- 安全收尾失败必须单独记录，不覆盖首个根因。
- 已正式启动后的异常形成 FAIL 记录，未完成项标记“未完成”；未通过扫码/准入的拒绝不形成测试记录。
- 用户取消/手动停止发生在启动后时按 FAIL 记录；发生在启动前时直接回待机。
- ADB 每个工位独立串行调用，命令带超时、取消、重连与明确错误码。

### 4.6 旋向/霍尔布尔判定

旧实现把 PLC 旋向和停位霍尔先映射成 `5.0/50.0`，再用 `[0,10];` 范围和 K/B 补偿判定，调试人员无法从测试项直接看懂结果。新实现保留相同业务条件，但取消这套数值代理：

```text
RotationDirectionPassed: bool?   // true = 旋向正确，false = 旋向错误，null = 未完成
TakebackHallPassed: bool?        // true = 停位霍尔正常，false = 异常，null = 未完成
```

- 旋向：PLC 原始值 `== 1` 得到 `true`，其余有效读值得到 `false`；原始值只进诊断日志。
- 霍尔：采样序列中存在 `0` 且最后一个读值为 `1` 得到 `true`，否则得到 `false`；完整序列只进诊断详情。
- 两项不再配置范围、USL/LSL、K/B，不再生成 `5/50` 实测值，也不参与数值补偿。
- 主页、结果表、历史、固定格式 CSV 和上传结果直接标识 `true/false`；未完成保持“未完成”，不能用默认 `false` 冒充失败。
- 布尔项固定 CSV 的范围列留空；原始旋向值和霍尔序列只写日志/诊断详情。
- 上传规范项使用 `StringValue = "true"/"false"`，`IsOk` 与布尔结果一致，`Value`、单位、上下限和标准值均为空。

## 5. 主板通讯适配

新增模块内抽象：

```text
IBoardCommunicationClient
  ConnectAsync()
  WriteAsync(commandHash, value)
  ReadIntAsync(commandHash)
  IsConnected
```

实现：

```text
AdbDjiBoardClient
```

要求：

- 复用当前 ADB 命令协议与命令哈希，不改变现场主板协议。
- ADB 路径优先使用工位配置；未配置时优先加载运行目录 `adb/adb.exe`，不存在则从 PATH 解析 `adb`。仓库不伪造官方二进制，现场可将官方 ADB 文件放入模块 UI 的 `adb/` 后随发布产物打包。
- 连接时校验 `Connect()` 返回值；不再无条件显示“已连接”。
- 每工位绑定独立设备序列号，通过模块工位设置面板配置。
- 对 `adb devices -l`、shell 命令执行、响应解析做超时与异常封装。
- 保留原始响应片段到调试日志，避免只看到“通讯失败”。
- 首轮不引入新的硬件插件大类，ADB 设备作为本模块私有硬件能力，通过 `ModuleSectionJson` 保存绑定。

## 6. 扫码方案

### 6.1 复用框架路由

| 现场方式 | 框架配置 |
|---|---|
| 多工位、多把串口/以太网枪 | 每把枪一个实例；枪绑定一个或多个工位；开启自动扫码 |
| 单枪多工位、先扫工位码 | `IdentifySwitch` |
| 单枪多工位、PLC 抢占 | `FirstIdle`，PLC 启动信号决定领取者 |
| 一枪一工位 | 直接绑定，单候选直投 |

### 6.2 本模块接线

- 不再使用 `_lastScanData`。
- 产品码统一由 `IScanManager` 投递到 `IStationRuntime.SubmitSerialNumberAsync`。
- 扫码来源、枪名、工位、时间写入本轮 Session 日志。
- 重复扫码：未启动时覆盖；已启动时拒绝覆盖并提示。
- 抢占模式：一条码只允许一个领取者；领取后清其他工位信号。
- 自动扫码超时与工位扫码校验超时继续使用框架对齐机制。

### 6.3 USB 扫码枪边界

现场只使用一把 USB 键盘仿真扫码枪，继续复用现有 USB 插件及其单例限制：

- 一把 USB 枪可服务多个工位，路由仍走 `IScanManager`。
- 不引入 Windows Raw Input，不把一个 USB 枪拆成多个 `IScanClient`。
- 不修改 `ScanSectionViewModel.HasOtherUsb`，不增加“多 USB 枪”验收项。
- 多工位能力通过 `IdentifySwitch` 或 `FirstIdle` 实现，不依赖多 USB 硬件。

## 7. 档案段与界面优化

### 7.1 档案段结构

`RightWiperProfileSection` 分五组：

1. **基本信息**：档案名、项目名称、固定格式模板版本。
2. **动作参数**：两级转速、采样次数/间隔、PLC 空载/负载等待、外摆/收回等待、负载转速统计方式。
3. **判定范围**：9 个数值判定项继续使用范围字符串；旋向、霍尔为布尔判定项，直接显示 `true/false`，不配置范围和补偿。
4. **补偿参数**：仅数值判定项配置 K/B，使用紧凑表格，默认折叠。
5. **文件与上传**：保存根目录、StationID、StationName、TestSite、固定格式开关、MES 字段映射。

### 7.2 输入方式

- 保留 `[-10,10];` 这类范围字符串及多段范围串，档案模型和序列化格式不变，兼容现有输入与老档案。
- 复用框架现有 `RangeEditorLauncher.Edit(current)` → `RangeEditorWindow`：表格编辑上下界算子、多段区间和数值轴预览，确定后回写结果串，取消保持原值。
- 范围单元格保留直接文本编辑，并提供“打开范围编辑器”按钮/双击入口；不改成仅两个数字框，也不另写范围解析器，校验继续复用 `RangeCollection`。
- 模块 UI 不直接引用宿主程序集：在 `AppFramework.UI` 定义最小范围编辑服务契约，由宿主适配现有 `RangeEditorLauncher`；档案编辑器实例化处增加服务注入入口。窗口和 ViewModel 只保留现有一份。
- 非范围数字输入带单位、范围、步长和校验。
- 参数多时采用“分组卡片 + 页签/折叠区”，不再使用当前双列超长 GroupBox。
- 判定项采用表格：测试项、类型（数值/布尔）、单位、范围或结果、启用、补偿入口；布尔项固定显示 `true/false`，补偿列禁用。
- 补偿采用“测试项 + K + B”的表格编辑弹窗，仅数值项可编辑。
- 文件设置提供路径选择、只读模板说明、CSV 预览。
- 档案保存前统一校验；错误定位到具体字段，不用保存后运行时报错。

### 7.3 固定格式上传文档

固定格式仍属于本模块档案段，不放进通用连接设置。

保留当前 CSV 业务结构：

- 单机文件：`保存根目录/StationID StationName/yyyy-MM-dd/SN 日期 时间.csv`。
- 汇总文件：保留现有日汇总与工位汇总路径规则。
- 文件编码：UTF-8 无 BOM。
- 模板版本写入模块配置；模板结构变更时旧文件轮换，不静默混写。
- 使用 CSV 库或统一转义，禁止手写逗号拼接。
- SN 做文件名安全处理；写文件失败不丢失测试结果，进入待重试/错误日志。
- 汇总文件按文件路径加锁，四个工位并发追加不互相覆盖。

## 8. MES 与上传适配

### 8.1 覆盖通道

除 MES 中转站外，本模块接入老框架现有全部结果上传通道：

| 通道 | ChannelId | 适配内容 |
|---|---|---|
| MES 过站数据上报 | `MesSendValue` | SN、设备号、工位、1/0 结果、完成时间 |
| MES 测试结果上传 | `MES` | 总体结果 + 11 个判定项 |
| 数采平台 | `DataSend` | 总体结果 + 11 个测试项 |
| IoT 数据采集 | `IoT` | 总体结果 + 参数数组、单位 |
| MQTT | `MQTT` | 标准/动力两路共用规范载荷，分别按现有配置发布 |
| MES 中转站 | `MesRelay` | 本模块不适配、不验收 |

### 8.2 上传贡献

新增 `RightWiperUploadContribution`：

- 为每个非中转站通道生成明确的 `UploadPlan`。
- 9 个数值判定项统一名称、单位、上下限、标准值、是否参与判定。
- 旋向、霍尔两项作为布尔判定项上传：`StringValue` 为 `true/false`，`IsOk` 与结果一致，不填数值、单位、上下限或标准值。
- `PLCUnloadRotationalSpeed` 维持当前业务口径：不参与总结果、不进入 11 项上传；如现场要求恢复，再作为独立变更。
- MES 过站数据的 `CheckStation` 使用真实工位，不再留空。
- 测试完成且结果快照生成后调用统一调度器；上传失败不回滚测试结果。
- 测试许可优先复用 `MesTestPermitValidator`，不引入中转站开工校验。

### 8.3 中转站显式排除

当前 `ForChannel` 对没有视图的通道会回退全量，因此“ simply 不写 MesRelay 视图”并不能保证不上传。

推荐方案：给上传编排增加最小的“模块禁用通道”语义，例如 `UploadPlan.ExcludedChannelIds`，由组装器写入载荷，调度器分发前跳过。这样：

- 本模块显式排除 `MesRelay`。
- 其他模块行为不变。
- 不把模块判断硬编码进调度器或 MesRelay 通道。

如果审核意见是“中转站保持通用全量、只是不做专项适配”，则可不做此框架扩展；需在实施前明确。

## 9. 发现的旧设计问题与优化方向

| 问题 | 影响 | 本轮处理 |
|---|---|---|
| 状态对象跨工位复用 + 静态字典 | 数据串位、重入脏状态 | Session/Context 完全隔离 |
| `OnExit` 写结果、采样、切状态 | 异常路径结果不确定 | 结果只在阶段内显式产出 |
| `finally` 再次切状态 | 覆盖报警/异常 | 移除 finally 转场 |
| 多个等待循环无超时 | 卡死工位 | 统一超时 + 取消 |
| PLC 等待空转忙轮询 | CPU 占用高 | 固定轮询间隔异步等待 |
| 档案测试中热更新 | 同一轮前后限值不同 | 开测冻结快照 |
| `SetVoltage` 实际已是转速 | 命名误导 | 改名 `SetOpenLoopSpeed` |
| `SetLoad` 隐藏但模型保留 | 无效配置 | 新档案模型移除 |
| PLC 空载转速已注释但仍留配置 | 误以为参与判定 | 新模型不暴露；如现场要恢复再补 |
| 默认第二转速 115 与设置页 7500 不一致 | 新建档案结果不同 | 列为现场确认项，不擅自定值 |
| 负载转速默认 Max，界面/算法口径需统一 | 判定波动 | 统一统计枚举与说明，默认值待确认 |
| 旋向/霍尔用 `5/50` 数值代理再套范围判定 | 调试人员看不懂结果，配置误导 | 改为 `true/false` 布尔项；原始值仅作诊断 |
| 扫码全局单缓存 | 错工位、丢码、无法审计 | 复用 ScanManager 路由 |
| 固定四工位硬编码 | 无法单工位/扩展 | 动态工位集合 |
| `Connect()` 未判断就显示已连接 | 假在线 | 显式连接结果 |
| CSV 手写拼接、并发追加 | 串列、覆盖、脏数据 | 统一转义、锁、原子写 |
| MES 仅一处接口、CHECKSTATION 空 | 现场对接不完整 | 第 8 节全通道适配 |
| ADB 同步命令无超时 | 阻塞流程 | 异步客户端 + 超时/取消 |

## 10. 分支与安装包接线

需要同步修改：

- `AppFramework/AppFramework.csproj`：
  - 新增 `BRANCH_MOTOR`。
  - 新增 `motor` 条件组，显示名“电机综合测试”，首轮引用 RightWiperMotor UI、Modbus TCP 与扫码枪插件；Modbus RTU 不在 motor 注册。后续电机模块只追加到该 family，不新建彼此重复的分支。
  - `full` 条件组同样引用 RightWiperMotor UI。
- `AppFramework/Extensions/TestModules.cs`：加入模块程序集兜底名。
- `installer/scripts/components.manifest.json`：
  - 新增 family `motor`，label/productName 为“电机综合测试”。
  - 首轮模块集合：`RightWiperMotor`；后续其他电机模块按同一 family 扩展。
  - 硬件集合：Modbus、扫码枪；ADB 文件随应用载荷。
- `installer/build-installer.ps1` / `build-update-package.ps1`：
  - 新增分支必存/禁存 DLL 断言。
  - ADB 属于应用载荷；提供官方文件时随发布目录递归打包，不额外创建驱动组件。
- 安装器文档与测试中的 family 列表。
- full 接线护栏测试，防止再次漏引用。

## 11. 测试与验收

### 11.1 自动化测试

新增 `AppFramework.Module.RightWiperMotor.Tests`：

- 状态流程正常完成、11 项判定、部分失败、未完成项。
- 旋向 `true/false` 映射；霍尔 `0→1` 正常、缺 `0`/末值非 `1` 异常；未完成不落默认 `false`。
- 布尔项不生成范围、上下限、K/B 或 `5/50` 代理值。
- PLC 报警、ADB 读写失败、超时、取消、安全收尾。
- 四工位并发数据隔离。
- 档案快照不受运行中编辑影响。
- 范围串解析/序列化、补偿计算、统计方式；范围编辑服务回写与取消保持原值。
- 固定格式 CSV 黄金样本（含布尔 `true/false`、空范围列）、文件名安全、并发追加。
- 五个非中转站通道的 Mapper/UploadPlan；布尔项只传字符串结果和 `IsOk`，不传代理数值。
- MesRelay 排除策略。
- 扫码识别码、单 USB 枪多工位、抢占只领取一次。
- 模块发现、full 引用、motor 裁剪断言。

### 11.2 实机验收

- 四工位独立运行与一把 USB 枪服务四工位。
- 串口/以太网多枪自动扫码仅按现场实际配置验收；不验收多 USB 枪。
- 正常 PASS、各项 NG、PLC 报警、ADB 断连、超时恢复。
- 拍照位、气缸、负载、外摆/收回动作与安全复位。
- 档案范围编辑：混合开闭区间、多段范围、取消不修改、确定回写。
- 固定格式 CSV 用现场工具打开无乱码、无串列。
- 各上传接口逐通道核对 SN、工位、结果、项目明细。

### 11.3 构建纪律

- 构建与测试分成两条独立 Bash 命令。
- 使用 `--disable-build-servers`，完成后清理 CLI 侧 .NET Host，不误杀 VS 常驻 MSBuild。
- 每批只构建受影响工程；不反复全量 restore。
- 不读取 `bin/obj` 生成物做源码分析。

## 12. 实施批次

每批完成后给出可运行/可验证结果，再进入下一批。

1. **基线与黄金样本**：固定当前流程、CSV 样例、参数默认值、接口报文样例。
2. **模块骨架**：三工程、描述符、full/motor 接线、空主页。
3. **档案模型与界面**：分组表单、范围字符串、现有范围编辑窗口桥接、校验、固定格式设置。
4. **硬件适配**：PLC 地址表、ADB 客户端、工位设备绑定。
5. **异步测试主流程**：Session、超时、取消、异常收尾；旋向/霍尔改为布尔判定。
6. **扫码接入**：识别码、自动扫码、抢占领取；一把 USB 枪多工位，不做多 USB 改造。
7. **结果与文件**：规范结果、历史、固定 CSV、汇总 CSV。
8. **上传**：五个非中转站通道 + MesRelay 排除策略。
9. **主页 UI**：动态工位、状态、结果、日志、手动扫码入口。
10. **安装分支**：motor family（电机综合测试）、ADB 打包、裁剪断言。
11. **自动化测试与实机联调**：先纯逻辑，再硬件冒烟，最后现场验收。

## 13. 审核口径

### 13.1 已确认

1. 产品分支 family 使用 `motor`，显示名“电机综合测试”；首轮模块 `RightWiperMotor`，未来可继续纳入其他电机测试模块，并同时接入 `full`。
2. `[-10,10];` 等范围字符串保留，界面复用框架现有范围编辑窗口。
3. 现场不使用多把 USB 扫码枪；本轮只做单 USB 枪多工位，不做 Raw Input 改造。
4. 旋向、霍尔取消 `5/50` 数值代理、范围和 K/B，改为 `true/false` 布尔判定；原始值仅用于诊断。

### 13.2 实施口径

1. MES 中转站必须不接收本模块结果，已通过 `ExcludedChannelIds` 在载荷与分发器两层显式排除 `MesRelay`。
2. 已启动后异常/手动停止统一记 FAIL 并上传；启动前拒绝不记结果。
3. 第二转速与负载转速统计沿用源分支当前默认值，不在迁移中擅自改变现场工艺参数。
4. `PLCUnloadRotationalSpeed` 继续保持不参与总结果和上传。
5. 固定格式 CSV 保持现有列布局和汇总规则，同时补齐标准转义、UTF-8 无 BOM、CRLF、路径锁、表头轮换与同名单项冲突处理。
6. ADB 使用“工位指定路径 → 运行目录内置文件 → PATH”解析顺序；仓库不内置来源不明的官方二进制。

## 14. 实施结果与验收边界

### 14.1 已落地

- 新增 `AppFramework.Module.RightWiperMotor`、`.UI`、`.Tests` 三个工程并接入客户端解决方案。
- 每工位独立 Context、状态机、主板客户端和测试引擎；取消共享状态对象、进程级静态字典与反射状态创建。
- 档案段改为分组卡片；9 个数值项保留范围串并桥接现有范围编辑器，旋向/霍尔为不可空完成的布尔判定。
- 标准结果落库由模块接管，固定 CSV 与上传共用不可变结果快照；上传只在数据库保存成功后执行。
- 五个非中转站通道接入，`MesRelay` 在编排、载荷和分发器三层显式排除。
- `motor`（电机综合测试）与 `full` 完成编译期、运行时、安装器裁剪和产品名称接线。
- PLC 抢占领取同时要求本工位扫码完成信号和本工位 Start；异常收尾逐项 best-effort，并清相机 Ready。
- ADB 支持指定序列号、内置文件/PATH 回退、超时与取消；空白设备选择会绑定实际发现的序列号。

### 14.2 自动化验证

- `motor` 与 `full` 宿主 Release 构建通过。
- `motor` 按 family 重新 restore 后干净发布，物理产物与 deps 仅含 RightWiperMotor 核心/UI 和 Modbus PLC；切换 family 时必须先 restore，不能跨 family 复用 `obj/project.assets.json`。
- RightWiper 模块回归 16 项通过。
- 安装器/裁剪/产品名称测试 161 项通过。
- 客户端全量回归 1323 项通过（含接口精确成员契约与数值/布尔展示回归）。
- 服务端 BranchCatalog 相关测试 8 项通过；仓库既有家族清单一致性用例因 `servopress`/`resistance` 缺项未纳入本轮通过口径。
- XAML 绑定静态检查通过（26 个视图、218 个根绑定）。
- repo hygiene 已执行；未发现 RightWiper 相关编码/路径问题，但仓库既有 16 个非本轮文件带 BOM，仓库级检查仍为红项。
- PowerShell 脚本语法、BOM 与安装器 manifest JSON 校验通过。

### 14.3 尚未替代实机验收的部分

- 未连接真实 PLC、主板、扫码枪、相机或上传服务，不能据自动化测试声明实机动作、安全复位和接口联调通过。
- 未启动 WPF 做人工界面验收；范围编辑窗口回写、主题/分辨率适配和现场操作流程仍需在桌面环境确认。
- 服务端家族目录另有既存 `servopress`/`resistance` 与安装器清单不一致问题，不属于本模块迁移范围，验证时单独标注。
- 第二转速默认值、负载转速统计口径和 `PLCUnloadRotationalSpeed` 是否恢复判定，仍需现场工艺确认。

## 15. 2026-12-01 界面优化、绑定口径与桌面验收

### 15.1 本轮落地

- `CollapsibleSettingCard`：标题栏右侧箭头改用侧栏一级菜单同款字体 chevron（`\ue61d`、`SideBarIconFont`、展开 90°），展开/折叠统一走 `MotionManager` 通用动画；默认展开，仅连接设置等卡片较多的页面按卡片显式 `IsExpanded=False`。
- LabeledField 全局统一为连接设置的“标签左缘与输入框左缘对齐、无侧边空隙、垂直间距一致”；修复“启用磁盘缓存”复选框文字位于框前的问题，CheckBox 文案一律在框后。
- 设备调试页卡片列数跟随测试类型声明：`IModuleUiContribution.HomeStationColumns`（默认 4），RightWiper 声明 4，混排最多 4 列。
- RightWiper 主页仅结果列表缩小字号，其余保持正文尺寸。
- 安卓设备功能页改为随窗口拉伸：修掉第二个输出框缺少 `Grid.Column="1"` 导致两框叠在左列、右侧整列留白的问题；小窗与大窗下标准/错误输出两栏均并排填满。
- 右摆臂档案编辑器“判定范围与补偿”DataGrid 行头改为零内边距并留足宽度，序号列恢复显示（1–9 实测）。
- 新增/改动的页面绑定口径：RightWiper 工位/调试/设置/档案编辑器与安卓设备功能页的根级 VM 绑定全部改为 ReactiveUI（`WhenActivated` + `Bind/OneWayBind/BindCommand` + 数值 double↔int 转换），仅语言资源、DataTemplate 项级绑定、`Style.Triggers` 与枚举 `SelectedValue` 下拉保留 XAML，口径同连接设置/硬件设置。

### 15.2 验收记录

- `AppFramework.sln` Debug 构建通过（0 错误，仅既有可空性警告）。
- 桌面实测（150% DPI，2880×1800）：主页 4 工位一行、结果列表小字号；设备调试 4 卡一行；连接设置四页签默认折叠、箭头与侧栏一致、点击可展开；MQTT Broker 卡展开后 LabeledField 对齐、磁盘缓存复选框在文案前；安卓功能窗小/大尺寸两栏输出自适应；档案编辑器序号列 1–9 可见。
- 安卓设备设置文件验收后已按备份恢复并核验 SHA-256 一致。
- repo hygiene 仍为红项：11 个既有非本轮文件带 BOM，计数器因本轮之前已批准的迁移批次而增长；本轮未新增 BOM/编码问题。
- 未连接真实 PLC/主板/ADB 设备，未做硬件动作验收；按既定约束未提交、未推送。

## 16. 2026-12-01 补充轮次：种子用户、档案参数导入与界面细节

### 16.1 本轮落地

- 种子数据：`SysUserSeeder.EnsureAnonymousUserAsync` 自愈空白用户名占位用户，角色统一为“工程师”（启动实测由普通用户改为工程师）。
- 档案数据链向导：加载老档案时同步导入其支持的测试参数。`LegacyArchiveTestParameters` 经 `IProfileSectionEditor.ImportLegacyTestParameters`（默认实现）逐段落回填，扭力与虚位档案编辑器实现该接口，向导导入后提示 `GCW_ParametersImported`。
- 硬件设置页间距：连接参数行的 `Detail` 由空字符串改为 `null`，不再为每行渲染一条空白 Detail 文本行；六个硬件页签输入框间距恢复紧凑一致。
- 数据管理页：配置信息、临时数据页签改用 `ScrollViewer + StackPanel` 承载 `CollapsibleSettingCard`，卡片高度随内容自适应，折叠后外边框收缩到标题行；文件列表限高 240 内部滚动。
- 右摆臂主页：序列号“设置/清空”按钮自适应宽度；统计清零移至左侧；统计顺序为总数/良率、PASS/FAIL；序列号单独一行，运行时间与总结果同一行。
- ADB 路径探测：`AdbExecutableLocator.GetCandidates` 先查应用根目录 `adb\adb.exe` 与根目录 `adb.exe`，再查上一层目录 `adb.exe` 与 `adb\adb.exe`，其后才是 SDK/PATH；新增 `AdbExecutableLocatorTests` 固化候选顺序契约。

### 16.2 验收记录

- `AppFramework.sln` Debug 全量测试通过：14 个测试工程共 2401 项，0 失败（含新增 ADB 候选顺序用例）。
- 桌面实测（150% DPI）：硬件设置连接参数与 ADB 行间距紧凑；数据管理两页签卡片折叠后边框随标题行收缩；右摆臂主页按钮文字完整、统计与序列号排版符合要求。
- 界面验收后 `full/Config` 已按备份恢复，`AndroidDeviceSettings.json` SHA-256 与备份一致（`bc9b365a…8afbb`）。
- 未连接真实 PLC/主板/ADB 设备，未做硬件动作验收；按既定约束未提交、未推送。

