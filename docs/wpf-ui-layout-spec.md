# WPF 页面与组件布局规范

> 生效版本：2026-12-04（批次 A / U1）
> 适用范围：`client/AppFramework` 宿主页面、`client/AppFramework.Module.*.UI` 模块自有页面。
> 目标：新增页面或页面内新增功能时，不再各自拼卡片、标题、底部按钮，样式只有一处来源。

## 1. 总原则

1. **先找组件，再写布局**：能用第 4 节组件拼出来的，不再手写同义 XAML。
2. **样式只引用键，不写死数值**：字号、间距、颜色引用 `App.xaml` 的 `Setting*` / `Ant*` 样式与语义画刷；
   禁止在页面里新写 `FontSize="13"`、`Foreground="#333"`、`Margin="0,15,20,20"` 这类魔法值。
3. **视觉层次不超过三层**：页面 → 卡片 → 卡内分段（`SettingCardInnerStyle`），不出现「卡中卡中卡」。
4. **语义决定位置**：破坏性操作固定在卡片底部左侧，常规操作固定在右侧；页面级提交操作固定在页底操作栏。
5. **模块 UI 可继续私有**：本规范只统一外壳与版式，不要求模块之间共享业务视图（决策 D6）。

## 2. 页面骨架

设置页顶部固定区只有**页签条或操作按钮**，不再有标题页头（U5 页头方案已废止）。
分割线由共享样式/组件落在页面内 Y=75（1px 线占 [75,76)，窗口 [80,81)，与左侧菜单头像行下边框
逐像素重合）：内容浮卡上边距 5；页签侧 = 上边距 19 + 页签高 50 + 内容区上边距 6；
无页签的 76px 带（`SettingsPageShell` / 档案工具栏）把 1px 线画在带内，落点相同。

> 页签落点依赖 `AntTabs.xaml` 模板里 `<hc:SlidingTabContainer Padding="0">` 显式归零：
> HandyControl `Theme.xaml` 给该容器的隐式样式带 2px 内边距，不归零时页签下移 2、分割线落到 Y=79。
>
> 唯一例外：关于页（`VersionUpdateView`）在 76px 带内用 `PageHeaderTitleStyle` 放页面标题
> 「关于此应用程序」（`VU_AboutAppTitle`），检查更新按钮仍在卡片内；旧版整条标题页头
> （`PageHeaderBorderStyle`）照旧禁止（护栏：`UiLayoutConventionTests` 仅对关于页放行标题样式）。

**有页签的设置页**（参考 `TemplateTabbedPageSkeletonView.xaml`）：

```
Grid
├─ Row 0  TabControl Style=SettingsTabControlStyle
│         └─ TabItem Style=SettingsTabItemStyle
│              └─ ScrollViewer → StackPanel Style=SettingsPageContentStyle
└─ Row 1  SettingsActionBar（仅需要「恢复默认 / 重置 / 保存」的页面）
```

**无页签的设置页**（参考 `TemplatePageSkeletonView.xaml` / `UiComponentSampleView.xaml`）：

```
SettingsPageShell
├─ Top     操作按钮工具栏（固定 76px，Bottom 1px SplitBrush 分割线，垂直居中）
├─ Content 正文（ScrollViewer → StackPanel Style=SettingsPageContentStyle）
└─ Footer  SettingsActionBar（可选，为空时塌陷）
```

- 设置页禁止再使用 `PageHeaderBorderStyle` / `PageHeaderTitleStyle`；这两者只保留给非设置内容页
  （首页 `DeviceHomeView`、设备调试 `DeviceDebugView`、数据统计 `DataStatisticsView`）。
- 页面不再逐页写 `Margin="0 15 0 0"`、`BorderThickness="0 1 0 0"`、`TabItem Height="50"`：
  一律引用 `SettingsTabControlStyle` / `SettingsTabItemStyle` / `SettingsPageShell`。
- 正文外边距统一 `SettingsPageContentStyle`（`30,12,30,0`）；正文列宽需要限制时给 `MaxWidth` + 左对齐，不做全宽拉伸。
- 嵌套页签（内容区内的第二层页签，如档案编辑区）不套用页面级页签样式，保持内容上下文。
- 页面级操作栏用 `SettingsActionBar`，不自行拼按钮栈；档案页等「编辑区返回管理区」的场景置 `ShowBack="True"`，
  无系统默认值的页面置 `ShowResetToDefault="False"`。

## 3. 间距与字号

| 用途 | 取值来源 |
| --- | --- |
| 正文字号 | `BodyFontSize`（经 `Setting*` 样式自动绑定） |
| 次级标题/说明 | `CommentFontSize`（`SettingSubHeaderTextBlockStyle`） |
| 提示/错误/警告 | `FontSize75`（`SettingHint/Error/WarnTextBlockStyle`） |
| 卡片外边距 | `SettingCardStyle` 内置 `Margin=0,6`，页面不要再叠加上下大间距 |
| 卡片内边距 | `SettingCardStyle` 内置 `Padding=18,14` |
| 表单行间距 | `LabeledField` 默认 `Margin=0,6,0,0` |
| 卡片内分段 | `SettingCardInnerStyle`（1px 描边、透明底、`Padding=12`） |
| 底部操作区 | 分隔线 `SplitBrush` + 上内距 12，组件已内置 |

- 不新增颜色键；语义色一律用 `AntBrushes.xaml` 既有键（`PrimaryBrush` / `SuccessBrush` / `WarningBrush` / `DangerBrush` / 对应 `Dark*Brush`）。
- 状态文本用 `ResultStateText*Style`（第 4.7 节），不要再手写 `Foreground` + `FontWeight`。

## 4. 组件目录

组件统一位于 `client/AppFramework.UI/Controls/`，命名空间 `AppFramework.UI.Controls`，
样式来源为宿主 `App.xaml` 的 `Setting*` 键（模块 UI 同样可见）。

### 4.0 设置页骨架 —— 样式与 SettingsPageShell

位置：`App.xaml`（`SettingsTabControlStyle` / `SettingsTabItemStyle` / `SettingsPageContentStyle`）与
`AppFramework.UI/Controls/SettingsPageShell.cs`（隐式样式在 `App.xaml`）。

- 页签页三段式：`SettingsTabControlStyle`（Margin 19 + 1px 底线）+ `SettingsTabItemStyle`（高 50）
  + `SettingsPageContentStyle`（`30,12,30,0`），页签下分割线在页面 [75,76)（窗口 [80,81)）。
- 无页签页用 `SettingsPageShell`：`Top`（76px 操作区）/ `Content`（正文）/ `Footer`（可选 `SettingsActionBar`）。
  继承 `ContentControl`，三个槽位里的 `x:Name` 仍留在页面命名域。
- 页面不得自写页头、页签外边距或底部三按钮栈。

### 4.1 SettingsCard —— 设置卡

位置：`AppFramework.UI/Controls/SettingsCard.xaml`

- 结构：卡片外观（`SettingCardStyle`）→ 标题行 → 内容区 → 底部操作区。
- `Title`：卡片标题；为空且无 `HeaderExtra` 时标题行整体收起。
- `HeaderExtra`：标题右侧槽位，放启用开关（`SettingSwitchStyle`）等。
- `Footer`：底部操作区；非空时自动带 1px 分隔线，内部放 `CardFooterActions`。
- `Body`：卡片正文。**必须**写在 `<ui:SettingsCard.Body>` 槽位——UserControl 的 `Content` 已被外壳占用，
  直接把子元素写在 `<ui:SettingsCard>` 下会替换掉整个卡片外壳。

```xml
<ui:SettingsCard Title="连接参数">
    <ui:SettingsCard.HeaderExtra>
        <ToggleButton Style="{StaticResource SettingSwitchStyle}" IsChecked="{Binding Enabled}"/>
    </ui:SettingsCard.HeaderExtra>
    <ui:SettingsCard.Body>
        <StackPanel>
            <ui:LabeledField Label="地址">
                <TextBox Style="{StaticResource SettingTextBoxStyle}" Text="{Binding Host}"/>
            </ui:LabeledField>
        </StackPanel>
    </ui:SettingsCard.Body>
    <ui:SettingsCard.Footer>
        <ui:CardFooterActions>
            <ui:CardFooterActions.Danger>
                <Button Content="删除" Style="{StaticResource SettingDangerButtonStyle}" Command="{Binding DeleteCommand}"/>
            </ui:CardFooterActions.Danger>
            <ui:CardFooterActions.Actions>
                <StackPanel Orientation="Horizontal">
                    <Button Content="测试连接" Style="{StaticResource SettingButtonStyle}" Margin="0,0,10,0"/>
                    <Button Content="保存" Style="{StaticResource SettingPrimaryButtonStyle}"/>
                </StackPanel>
            </ui:CardFooterActions.Actions>
        </ui:CardFooterActions>
    </ui:SettingsCard.Footer>
</ui:SettingsCard>
```

### 4.2 CardFooterActions —— 卡片底部操作区

位置：`AppFramework.UI/Controls/CardFooterActions.xaml`

- `Danger`：破坏性操作，固定左侧（解决「删除按钮位置新老卡片不一致」问题）。
- `Actions`：常规操作，固定右侧；多个按钮用横向 `StackPanel` 排列，间距写在按钮 `Margin`。
- 槽位为空时对应侧塌陷，不占位。
- **约定**：删除 / 解绑 / 清空等破坏性动作只放 `Danger`，不得混进右侧按钮栈。

### 4.3 DeviceFunctionShell —— 设备功能壳

位置：`AppFramework.UI/Controls/DeviceFunctionShell.xaml`

- 用于设备调试页内每个功能块：`Title` + `HeaderExtra`（连接状态等）→ **正文 `Body`** → 固定底部 `Footer`。
- 与 `SettingsCard` 的差异：正文默认带 `ScrollViewer`、底部操作区固定在壳底，适合「说明 + 长表单 + 动作」。
- 正文自身要撑满并独立滚动/虚拟化（列表、寄存器表、多栏控制台）时设 `BodyScrollable="False"`；
  外壳此时只让高度，不再套第二层滚动，避免嵌套滚动破坏虚拟化。
- 设备功能窗统一用本壳（标题/状态从原顶部条迁到 `Title`/`HeaderExtra`），各窗内部视图仍独立，不跨设备合并。
- 静态设置表单仍用 `SettingsCard`，不要为了滚动把设置卡套进功能壳。

### 4.4 StationCard —— 工位卡

位置：`AppFramework.UI/Controls/StationCard.cs`（`ContentControl`，默认模板在 `App.xaml` 的隐式样式里）

- 结构：外框（`RegionBrush` + 1px `BorderBrush` + 圆角 8）→ `Title` + `Status` → 正文（`Content`）。
- 正文直接写成子元素，不要再用自定义 `Body` 槽位：槽位是依赖属性的值，`x:Name` 会被注册到
  另一命名域（WPF 报 MC3093），页面代码后台就拿不到图表/状态文本等命名控件。
- 只统一外框与标题行；工位内具体信息/图表/按钮仍由各工位视图决定。
- `Status` 槽位放状态徽标或 `ResultStateText*Style` 文本。
- `Title`/`Status` 都不设时标题行自动折叠，正文占满卡片；工位主页普遍只保留外框，页面标题仍在页头。
- 模板正文行是 `*`（吃剩余高度）：卡片被压矮时正文随卡片收缩、内部星号行让位，不得改成 `Auto`——
  `Auto` 会按正文自然高度排布，多行多列布局（如设备调试页两行两列）里下部操作区会被顶出卡片裁掉。
- 已套用的 7 个视图：宿主 `StationView`、内阻/耐压/电阻/伺服四个工位页、右雨刮工位页与右雨刮调试面板；
  正文一律作为直接子元素，不再在根节点手写卡片 `Border`。

```xml
<controls:StationCard Margin="2">
    <Grid><!-- 原有工位布局原样保留；内部 x:Name 仍可用 --></Grid>
</controls:StationCard>
```

### 4.5 ScanCodeControl —— 扫码输入

位置：`AppFramework.UI/Controls/ScanCodeControl.xaml`

- 结构：条码输入框 + 确认（e689）/ 清空（e685）按钮 + 状态提示行。
- 只统一输入区视觉，不接管扫码枪分发、条码清洗与校验：
  分发仍在 `ScanManager`，校验仍走模块状态 + `ScanCodeValidationService`。
- `Text` 默认双向；`SubmitCommand` / `ClearCommand` 由调用点绑定。
- `SubmitContent` / `ClearContent` / `Placeholder` 留空时自动使用语言键（`STV_Confirm` / `STV_ClearBarcode` / `STV_ManualBarcode`），
  切换语言自动跟随；显式赋值后使用调用方文案。
- `StatusText` 非空才显示；`StatusBrush` 留空用次级文字色，失败态传 `DangerBrush`。

```xml
<ui:ScanCodeControl Text="{Binding Barcode, Mode=TwoWay}"
                    SubmitCommand="{Binding SubmitBarcodeCommand}"
                    ClearCommand="{Binding ClearBarcodeCommand}"
                    StatusText="{Binding BarcodeError}"
                    StatusBrush="{DynamicResource DangerBrush}"/>
```

### 4.6 SettingsActionBar —— 页面底部操作栏

位置：`AppFramework.UI/Controls/SettingsActionBar.xaml`（由原 `AppFramework/View/Shared` 迁入，键名不变）

- 固定「返回（可选）/ 恢复默认（可选）/ 重置 / 保存」顺序，文案与图标内部固定。
- 依赖属性：`ResetToDefaultCommand`、`ResetCommand`、`SaveCommand`、`SaveButtonState`、`CanReset`、`CanSave`、
  `ShowResetToDefault`、`BackCommand`、`ShowBack`。
- `SaveButtonState` 与 ViewModel 的 `ButtonState` 双向绑定。

### 4.7 ResultStateText —— 结果状态文本

位置：`App.xaml`（`ResultStateTextStyle` 及四态派生键）

| 语义 | 样式键 | 颜色 |
| --- | --- | --- |
| 合格 / 成功 / 已连接 | `ResultStateTextOkStyle` | `DarkSuccessBrush` |
| 不合格 / 失败 / 故障 | `ResultStateTextNgStyle` | `DarkDangerBrush` |
| 空闲 / 待机 / 未开始 | `ResultStateTextIdleStyle` | `SecondaryTextBrush`（常规字重） |
| 告警 / 警告 | `ResultStateTextWarnStyle` | `DarkWarningBrush` |

- 字号、换行、对齐由基样式 `ResultStateTextStyle` 统一，调用点只选语义键。
- 不再用主色表示成功、用危险色表示告警。
- 逐项结果列表（内阻通道、耐压卡片、伺服步序、雨刮结果）的状态由数据项触发切换，保留页面本地
  `DataTrigger` 样式，但前景色必须用 `DarkSuccessBrush` / `DarkDangerBrush` 与本表对齐；
  表示结果的**色块背景**（如雨刮总结果块）仍用基础 `SuccessBrush` / `DangerBrush`，不要套用暗色 token。

## 5. 布局检查清单（新增/改页面前逐项自查）

- [ ] 设置页没有标题页头：有页签用 `SettingsTabControlStyle` / `SettingsTabItemStyle`，无页签用 `SettingsPageShell`；
      `PageHeaderBorderStyle` 只用于首页 / 设备调试 / 数据统计等非设置内容页。
      唯一例外是关于页顶部带内的页面标题（`PageHeaderTitleStyle` + `VU_AboutAppTitle`），其余设置页不得引用。
- [ ] 设置页正文使用 `SettingsPageContentStyle`，未再逐页写 15/50/6 这组页签数值。
- [ ] 页面级保存/重置使用 `SettingsActionBar`，未自拼按钮栈。
- [ ] 每个分组用 `SettingsCard`，没有再手写 `Border` + 标题 + 分隔线。
- [ ] 卡片底部操作使用 `CardFooterActions`：破坏性操作在左，常规操作在右。
- [ ] 设置卡/设备功能壳正文使用 `Body` 槽位（`<ui:SettingsCard.Body>` / `<ui:DeviceFunctionShell.Body>`）；工位卡正文是直接子元素。
- [ ] 卡内二级分区用 `SettingCardInnerStyle`，没有卡中卡同色发闷。
- [ ] 输入控件统一使用 `SettingTextBoxStyle` / `SettingComboBoxStyle` / `SettingNumberUpDownStyle` 等 Setting 家族样式。
- [ ] 工位主页外框使用 `StationCard`（7 个已迁视图见 §4.4），根节点没有再手写卡片 `Border`。
- [ ] 状态文本使用 `ResultStateText*Style`，颜色语义与状态一致；本地触发式结果文本的前景色用 `Dark*` 变体。
- [ ] 扫码输入使用 `ScanCodeControl`；校验逻辑仍留在模块状态/服务中。
- [ ] 无新写死的字号、颜色、卡片内边距；无新增同义样式键。

## 6. 样例页

- `client/AppFramework/View/Samples/UiComponentSampleView.xaml`
- `client/AppFramework.Module.Template.UI/Views/TemplatePageSkeletonView.xaml`（无页签骨架：`SettingsPageShell.Top` →
  `SettingsCard` → `SettingsActionBar`）与 `TemplateTabbedPageSkeletonView.xaml`（多页签骨架：
  `SettingsTabControlStyle` + `SettingsTabItemStyle` + 可选页脚）；另见 `TemplateDeviceDebugPanelView.xaml`
  （`StationCard` 版调试面板样例）。建页直接复制，不再手写页头、卡片与底栏。
- 仅 Debug 构建注册（DI + 「系统与帮助」侧栏入口 `MW_UiComponentSample`），正式包不暴露。
- 覆盖：设置卡（带开关/底部操作）、无底部操作卡、结果状态四态、设备功能壳、工位卡 + 扫码控件、页面操作栏。

## 7. 禁止事项

1. 在页面内重新定义 `SettingCardStyle` / `SettingActionBar` 等已收敛样式或控件的同义实现。
2. 把删除按钮放进右侧常规操作栈，或按页面随意决定其左右位置。
3. 在组件外手写 `FontSize` / `Foreground` 十六进制色值。
4. 让 `ScanCodeControl` 负责扫码枪事件订阅或业务校验（会破坏模块自定义扫码流程）。
5. 为统一而合并模块自有业务视图（决策 D6：模块视图保持独立）。
6. 在工位主页根节点手写卡片 `Border`，或在新模块模板里复制旧卡片/底栏写法（护栏：`UiLayoutConventionTests`）。
7. 在设置页重新加回标题页头，或逐页手写页签外边距 / 高度（护栏：`UiLayoutConventionTests`）。
