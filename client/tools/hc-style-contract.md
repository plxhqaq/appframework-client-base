# HandyControl 样式键契约（C 类 + B 类保留项）

> 来源任务：`docs/optimization-execution-plan.md` **H3**（§5.4-3）切分 4。
> 本文件与 `hc-theme-contract.md`（Color/Brush 契约）同级，登记"本仓库刻意依赖 HC 样式键"的清单，
> 使下次动 HC 版本时有明确的对账面。版本 pin：**3.6.0-rc2**（决策 A7，不升级）。

---

## 已本地化（本轮 H3 B 类代码替换）

| 原 HC 键 | 本地替代 | 处数 | 替代位置 |
|---|---|---|---|
| ButtonIcon | `AntIconButtonStyle` | 6 | AntButton.xaml 定义，AntInput(2)/AntSelect(1)/AntNumericUpDown(2)/AntTag(1) 引用 |
| BorderClip | 内联 `ClipToBounds="True"`（code-behind 覆 CornerRadius） | 1 | AvatarControl.xaml |
| BorderCircularClip | 内联 `CornerRadius="9999" ClipToBounds="True"` | 1 | AntTag.xaml |
| RectangleFocusVisualCircular | 内联 Rectangle + StrokeDashArray | 1 | AntTag.xaml FocusVisualStyle |
| ProgressBarBaseStyle | `AntProgressBarBaseStyle`（本地胶囊圆角模板：PART_Track/PART_Indicator + 不定量滑动动画） | 5 | AntProgress.xaml（隐式 + 4 个扁平色变体） |

> **【机制契约】AntProgressBarBaseStyle 的三条不可回退口径**：
> ① 轨道/指示条圆角由 `ProgressBarRadiusConverter`（参数 `track`）按 `ActualHeight` 现算，不写死 999 —— 视图侧改 `Height` 才能保持胶囊；
> ② 不定量滑块必须是 `Rectangle`（`RadiusX` 用参数 `capX` 预放大 1/0.25、`RadiusY` 用 `capY`），不能改回 `Border+CornerRadius`：ScaleX 压扁等距圆角就是“两端尖、中间鼓”的透镜形；动画 ScaleX 与转换器常量 `IndeterminateScaleX` 必须同值；
> ③ 百分比文字由 `controls:ProgressBarEx.PercentMode`（None/Center/Right）逐控件开启，可见性/文本/字号全部走模板内多值绑定；模板元素上的 Binding 是本地值，优先级高于 `ControlTemplate.Triggers`，因此**不得**再用触发器或默认属性去设这些 `Visibility`（不会生效 / XAML 重复赋值）。

> **【机制契约】AntIconButtonStyle 必须自己渲染 `hc:IconElement.Geometry`**（模板内 `<Path Fill="{TemplateBinding Foreground}" Data="{TemplateBinding hc:IconElement.Geometry}"/>`）。
> 原因： 6 处站点中多数（AntInput 清除 / AntNumericUpDown 上下箭头 / AntTag 关闭）未写局部 `Template`，完全依赖 Style 模板绘制图标。一旦把 `Path` 从本样式模板里去掉，图标会静默消失（背景 Transparent 十零内容＝不可见）。若未来要拆分本样式或新增 B 类站点，务必保留 `PART_Icon` 子树。

---

## B 类保留（不替换，登记为契约）

| HC 键 | 处数 | 消费方 | 不替换理由 |
|---|---|---|---|
| BaseStyle | 8 | AntCard/AntCheckbox/AntList/AntPagination/AntTag | 本地以同名键覆盖，BasedOn 取 hc 公共根（Foreground/Background/LayoutTransform），等价于重写全部控件模板 |
| WindowGlow | 2 | LoginView / AvatarSettingsView | hc GlowWindow 效果（DropShadowEffect），替换需自绘且收益仅降一个键 |
| StatusBarBaseStyle | 1 | StatusBarControl | 与 H4 结论合并处理，本轮不动 |
| ToggleButtonIconTransparent | 1 | AntInput.xaml PasswordBox 眼睛按钮 | 使用 `hc:IconSwitchElement.Geometry/GeometrySelected` 图标切换机制，本地 ghost ToggleButton 不支持此对偶；待后续补 IconSwitch 模板 |

---

## C 类（含 ControlTemplate，不消灭）

| 组 | HC 键 | 处数 | 站点 | 用了它的什么 |
|---|---|---|---|---|
| 进度 | ProgressBarCircleBaseStyle | 5 | AntProgress.xaml | ControlTemplate（圆环进度） |
| 输入 | InputElementBaseStyle | 3 | AntInput/AntNumericUpDown/AntSelect | ControlTemplate（文本框基线） |
| 输入 | TextBoxExtendBaseStyle | 1 | AntInput.xaml | ControlTemplate（扩展文本框） |
| 输入 | PasswordBoxPlusInternalStyle | 1 | AntInput.xaml | ControlTemplate（密码框内部） |
| 表格 | DataGridBaseStyle | 1 | AntTable.xaml | ControlTemplate |
| 表格 | DataGridRowStyle | 1 | AntTable.xaml | 行模板 |
| 表格 | DataGridCellStyle | 1 | AntTable.xaml | 单元格模板 |
| 表格 | DataGridColumnHeaderStyle | 1 | AntTable.xaml | 列头模板 |
| 表格 | DataGridRowHeaderStyle | 1 | AntTable.xaml | 行头模板 |
| 表格 | GridViewColumnHeaderGripper | 1 | AntTable.xaml | 列拖拽 grip 模板 |
| 滚动条 | ScrollBarBaseRepeatButton | 4 | AntScrollBar/AntMenu | RepeatButton 模板 |
| 滚动条 | ScrollBarBaseThumbVertical | 1 | AntScrollBar | Thumb 模板 |
| 滚动条 | ScrollBarBaseThumbHorizontal | 1 | AntScrollBar | Thumb 模板 |
| 滚动条 | ScrollViewerUpDown | 3 | AntScrollBar/AntMenu | ScrollViewer 上下按钮模板 |
| 其余 | CalendarBaseStyle | 1 | CalendarWithClock | Calendar 模板 |
| 其余 | ToggleButtonSwitch | 1 | RecordQueryView | 开关按钮模板 |
| 其余 | WatermarkBaseStyle | 1 | App.xaml | 水印控件模板 |
| 其余 | DividerBaseStyle | 1 | App.xaml | 分隔线模板 |

**合计 C 类**：18 键 / 33 处。

**不消灭的三条理由**（摘自 h3-theme-coupling-inventory.md §2.2-C）：
1. 这些键直接借了 hc 的 ControlTemplate 结构，摘掉等于自绘模板，成本远超收益。
2. A7 已精确 pin 版本，键改名风险被 pin 挡住；未登记的隐性依赖才是真风险。
3. 键缺失对 `StaticResource` 引用是"启动就崩"的显式失败模式，可接受。

---

## 维护规则

- 新增对 HC 样式键的 `BasedOn`/`Style` 依赖时，须在本文件加行登记。
- 移除依赖时，把该键从"C 类"或"B 类保留"移入"已本地化"段落。
- 升级 HC 版本（当前不计划）前，逐条核对本表键是否改名/改语义。
