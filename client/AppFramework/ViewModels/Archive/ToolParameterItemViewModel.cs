using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Expression;
using AppFramework.Services;
using ReactiveUI;
using ReactiveUI.Primitives;
// 别名：与主项目其它 Archive VM 保持一致（避免与 WinForms 侧类型二义）
using ParameterDictionary = System.Collections.Generic.Dictionary<string, object?>;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 工具参数编辑项：包装 <see cref="ToolParameterDescriptor"/>，
    /// 按 Kind 暴露类型化值属性，setter 归一写回节点 Parameters 字典。
    /// </summary>
    public class ToolParameterItemViewModel : ViewModelBase
    {
        private readonly GraphNodeViewModel _owner;
        private readonly System.Collections.Generic.Dictionary<string, object?> _parameters;

        /// <summary>参数描述符</summary>
        public ToolParameterDescriptor Descriptor { get; }

        /// <summary>参数显示名（ARC_Param_* 资源，缺失时回退 Key）</summary>
        public string DisplayName
        {
            get
            {
                string text = LanguageManager.Instance[Descriptor.DisplayNameKey];
                return text.Length > 0 ? text : Descriptor.Key;
            }
        }

        /// <summary>输入提示</summary>
        public string Hint => Descriptor.Hint;

        /// <summary>是否存在输入提示</summary>
        public bool HasHint => Descriptor.Hint.Length > 0;

        private bool _isVisible = true;
        /// <summary>参数项可见性（按描述符 VisibleWhen 规则联动；未配置时始终可见）</summary>
        public bool IsVisible
        {
            get => _isVisible;
            internal set => this.RaiseAndSetIfChanged(ref _isVisible, value);
        }

        /// <summary>列表参数行集合（DoubleList/PointList/FileList 条目化输入）</summary>
        public ObservableCollection<ToolParameterListItemViewModel> ListItems { get; } = [];

        /// <summary>点集条目数超过该阈值时，加载即自动收纳（可手动展开）</summary>
        private const int ListAutoCollapseThreshold = 6;

        private bool _isListExpanded = true;
        /// <summary>列表区是否展开（多行点集默认收纳，避免撑长面板；头部可手动切换）</summary>
        public bool IsListExpanded
        {
            get => _isListExpanded;
            set => this.RaiseAndSetIfChanged(ref _isListExpanded, value);
        }

        /// <summary>列表条目数（收纳头部计数展示用；增删行时刷新）</summary>
        public int ListItemCount => ListItems.Count;

        /// <summary>列表收纳头部文本（本地化“共 N 项”，随增删行刷新）</summary>
        public string ListHeaderText =>
            string.Format(LanguageManager.Instance["ARC_ListItemCount"], ListItems.Count);

        /// <summary>数值型参数当前值（Integer/Double）</summary>
        public double? NumericValue
        {
            get
            {
                if (Descriptor.Kind is not (ToolParameterKind.Integer or ToolParameterKind.Double))
                {
                    return null;
                }
                return ReadAsDouble();
            }
            set
            {
                if (value is not null)
                {
                    WriteValue(Descriptor.Kind == ToolParameterKind.Integer ? (object)(int)value.Value : value.Value);
                }
            }
        }

        /// <summary>布尔参数当前值</summary>
        public bool BoolValue
        {
            get
            {
                if (_parameters.TryGetValue(Descriptor.Key, out object? value) && value is bool b)
                {
                    return b;
                }
                return Descriptor.DefaultValue is bool defaultValue && defaultValue;
            }
            set => WriteValue(value);
        }

        /// <summary>枚举/文本/表达式/步骤引用参数当前值</summary>
        public string TextValue
        {
            get
            {
                if (Descriptor.Kind is ToolParameterKind.Enum
                    or ToolParameterKind.Range
                    or ToolParameterKind.String
                    or ToolParameterKind.Color
                    or ToolParameterKind.Expression
                    or ToolParameterKind.StepReference
                    or ToolParameterKind.File)
                {
                    return ReadAsString();
                }
                return string.Empty;
            }
            set
            {
                // 颜色参数下拉没有「空/未设置」选项：ComboBox 在 ItemsSource 首次绑定或重建的瞬间，
                // 会因一时找不到匹配项而把 SelectedValue 清成 null，并经双向绑定回写本 setter。
                // 若照常写回并重建 ColorOptions，就会形成「清空→回写→重建 ItemsSource→再清空」的无限递归
                // （点击曲线输出/颜色参数节点页直接 StackOverflow）。这里忽略这类瞬时回写，只回推源值让下拉复位。
                if (Descriptor.Kind == ToolParameterKind.Color
                    && value != NamedColorOptionViewModel.CustomValue
                    && string.IsNullOrWhiteSpace(value))
                {
                    this.RaisePropertyChanged(nameof(TextValue));
                    return;
                }

                value ??= string.Empty;

                // 颜色参数：命中「自定义...」哨兵 → 弹选择器；取消则复位，否则用选中的真实色值继续写回
                if (Descriptor.Kind == ToolParameterKind.Color && value == NamedColorOptionViewModel.CustomValue)
                {
                    string? picked = ColorPaletteManager.ResolveSelection(value, ReadAsString());
                    if (picked is null)
                    {
                        this.RaisePropertyChanged(nameof(TextValue));
                        return;
                    }

                    value = picked;
                }

                // 可选参数留空时移除键（交给工具按默认处理）
                if (value.Length == 0 && Descriptor.IsOptional)
                {
                    _parameters.Remove(Descriptor.Key);
                    ResetExpressionValidation();
                    _owner.NotifyParametersChanged();
                    _owner.NotifyDirty();
                }
                else
                {
                    WriteValue(value);
                    // 表达式文本变更后需重新校验（三态归位未校验）
                    if (Descriptor.Kind == ToolParameterKind.Expression)
                    {
                        ResetExpressionValidation();
                    }
                }

                // 程序性赋值（浏览回填等）后刷新绑定显示
                this.RaisePropertyChanged(nameof(TextValue));
                this.RaisePropertyChanged(nameof(SummaryText));
                this.RaisePropertyChanged(nameof(SummaryValueText));

                // 范围参数：文本变更后刷新段摘要 chips
                if (Descriptor.Kind == ToolParameterKind.Range)
                {
                    this.RaisePropertyChanged(nameof(RangeSummarySegments));
                    this.RaisePropertyChanged(nameof(HasRangeSummary));
                }

                // 颜色参数：文本变更后刷新预览色块与下拉选项（自定义色需合成进列表）
                if (Descriptor.Kind == ToolParameterKind.Color)
                {
                    _colorOptions = null;
                    this.RaisePropertyChanged(nameof(ColorBrush));
                    this.RaisePropertyChanged(nameof(ColorOptions));
                }
            }
        }

        /// <summary>颜色参数下拉选项（命名色板 + 当前自定义色合成项 + 「自定义...」，随色板版本/当前值重建）</summary>
        private IReadOnlyList<NamedColorOptionViewModel>? _colorOptions;
        private int _colorOptionsVersion = -1;
        public IReadOnlyList<NamedColorOptionViewModel> ColorOptions
        {
            get
            {
                if (_colorOptions is null || _colorOptionsVersion != ColorPaletteManager.Version)
                {
                    _colorOptions = ColorPaletteManager.BuildOptions(null, TextValue);
                    _colorOptionsVersion = ColorPaletteManager.Version;
                }

                return _colorOptions;
            }
        }

        /// <summary>颜色预览画刷（非法颜色串回退透明）</summary>
        public System.Windows.Media.Brush ColorBrush => CreateColorBrush(TextValue);

        /// <summary>
        /// 只读概览用的「值」文本（不带参数名）：
        /// 列表/映射类参数取条目数，枚举取本地化显示，布尔取启用/未启用文案，其余取原始文本；
        /// 仅展示，不参与任何写回（完整编辑在节点编辑窗口）。
        /// </summary>
        /// <remarks>
        /// 单列排版（编辑页悬浮卡）用 <see cref="SummaryText"/>；
        /// 两列排版（预览页悬浮卡的「标签列 + 值」）必须用本属性，否则标签会被写两遍。
        /// </remarks>
        public string SummaryValueText
        {
            get
            {
                string raw = ReadAsString();
                return Descriptor.Kind switch
                {
                    ToolParameterKind.DoubleList or ToolParameterKind.PointList or ToolParameterKind.FileList
                        => ListItems.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ToolParameterKind.VariableMap => VariableItems.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ToolParameterKind.Boolean => ParseBool(raw)
                        ? LanguageManager.Instance["ARC_Enabled"]
                        : LanguageManager.Instance["ARC_Disabled"],
                    ToolParameterKind.Enum => EnumDisplay(raw),
                    _ => raw
                };
            }
        }

        /// <summary>
        /// 只读概览用的单行摘要（“参数名: 值”）：单列排版（编辑页悬浮卡）用这一份，
        /// 值部分与 <see cref="SummaryValueText"/> 同源，避免两处格式化口径跑偏。
        /// </summary>
        public string SummaryText => $"{DisplayName}: {SummaryValueText}";

        /// <summary>枚举值转本地化显示（无匹配选项时回退原值）</summary>
        private string EnumDisplay(string value)
        {
            foreach (EnumOptionViewModel option in EnumOptions)
            {
                if (option.Value == value)
                {
                    return option.Display;
                }
            }
            return value;
        }

        /// <summary>布尔参数文本解析（“true” 不区分大小写；其余视为 false）</summary>
        private static bool ParseBool(string text) => bool.TryParse(text, out bool result) && result;

        /// <summary>枚举候选（值 + 本地化显示）</summary>
        public System.Collections.Generic.IReadOnlyList<EnumOptionViewModel> EnumOptions
        {
            get
            {
                System.Collections.Generic.List<EnumOptionViewModel> options = [];
                foreach (string option in Descriptor.Options)
                {
                    options.Add(EnumOptionViewModel.Create(Descriptor.Key, option));
                }
                return options;
            }
        }

        /// <summary>变量映射行集合（VariableMap）</summary>
        public ObservableCollection<VariableMappingItemViewModel> VariableItems { get; } = [];

        /// <summary>校验表达式命令（Expression 参数专用）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ValidateExpressionCommand { get; }

        /// <summary>浏览文件命令（File 参数专用：弹出文件选择框回填路径）</summary>
        public ReactiveCommand<RxVoid, RxVoid> BrowseFileCommand { get; }

        /// <summary>打开范围可视化编辑器命令（Range 参数专用：表格 + 数值轴预览）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenRangeEditorCommand { get; }

        /// <summary>打开可复用表达式编辑器命令（Expression 参数专用：文本区 + 函数/变量插入 + 编译校验）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OpenExpressionEditorCommand { get; }

        /// <summary>是否数学表达式参数（模板据此显隐「可视化编辑」入口）</summary>
        public bool IsExpressionParam => Descriptor.Kind == ToolParameterKind.Expression;

        /// <summary>是否区间范围参数（模板据此显隐「可视化编辑」按钮与段摘要）</summary>
        public bool IsRangeParam => Descriptor.Kind == ToolParameterKind.Range;

        /// <summary>范围串段摘要（输入框下方 chips；非范围参数为空列表）</summary>
        public System.Collections.Generic.IReadOnlyList<string> RangeSummarySegments =>
            IsRangeParam ? RangeSummary.Of(ReadAsString()) : [];

        /// <summary>存在可展示的范围段摘要</summary>
        public bool HasRangeSummary => RangeSummarySegments.Count > 0;

        private string _expressionError = string.Empty;
        /// <summary>表达式校验错误信息（空串 = 无错误/未校验）</summary>
        public string ExpressionError
        {
            get => _expressionError;
            private set => this.RaiseAndSetIfChanged(ref _expressionError, value);
        }

        private bool? _expressionIsValid;
        /// <summary>表达式校验结果三态（true=合法 / false=非法 / null=未校验）</summary>
        public bool? ExpressionIsValid
        {
            get => _expressionIsValid;
            private set
            {
                this.RaiseAndSetIfChanged(ref _expressionIsValid, value);
                this.RaisePropertyChanged(nameof(HasExpressionError));
                this.RaisePropertyChanged(nameof(IsExpressionValid));
            }
        }

        /// <summary>存在校验错误（错误文本显示用）</summary>
        public bool HasExpressionError => ExpressionIsValid == false;

        /// <summary>校验通过（绿色标识显示用）</summary>
        public bool IsExpressionValid => ExpressionIsValid == true;

        /// <summary>上游节点名候选（直接上游，由所属节点 VM 提供）</summary>
        public System.Collections.Generic.IReadOnlyList<string> StepRefCandidates => _owner.InputRefCandidates;

        /// <summary>上游节点名候选变化（连线/改名后由所属节点 VM 通知）</summary>
        internal void RaiseStepRefCandidatesChanged()
        {
            this.RaisePropertyChanged(nameof(StepRefCandidates));
        }

        /// <summary>添加变量映射行</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddVariableCommand { get; }

        /// <summary>删除变量映射行</summary>
        public ReactiveCommand<VariableMappingItemViewModel, RxVoid> RemoveVariableCommand { get; }

        /// <summary>添加列表行（DoubleList/PointList/FileList）</summary>
        public ReactiveCommand<RxVoid, RxVoid> AddListItemCommand { get; }

        /// <summary>删除列表行（DoubleList/PointList/FileList）</summary>
        public ReactiveCommand<ToolParameterListItemViewModel, RxVoid> RemoveListItemCommand { get; }

        /// <summary>浏览列表行文件（FileList 专用：弹出文件选择框回填路径）</summary>
        public ReactiveCommand<ToolParameterListItemViewModel, RxVoid> BrowseListItemFileCommand { get; }
        /// <summary>Whether this PointList param supports envelope import / template download.</summary>
        public bool CanManageEnvelopePoints => Descriptor.Kind == ToolParameterKind.PointList;

        /// <summary>Import points from csv/txt/xlsx, replace the point list and write back (PointList only).</summary>
        public ReactiveCommand<RxVoid, RxVoid> ImportPointsCommand { get; }

        /// <summary>Download the envelope point-set import template csv (PointList only).</summary>
        public ReactiveCommand<RxVoid, RxVoid> DownloadEnvelopeTemplateCommand { get; }

        /// <summary>variableAxes 平行键（与 variables 同级，由本类直写；描述符不登记）</summary>
        private const string VariableAxesKey = "variableAxes";

        /// <summary>变量映射行变化（增删行/轴变更时由模板触发整体写回）</summary>
        public void CommitVariableItems()
        {
            if (Descriptor.Kind != ToolParameterKind.VariableMap)
            {
                return;
            }

            if (VariableItems.Count == 0)
            {
                _parameters.Remove(Descriptor.Key);
                _parameters.Remove(VariableAxesKey);
                _owner.NotifyDirty();
                return;
            }

            ParameterDictionary dict = new();
            ParameterDictionary? axesDict = null;
            foreach (VariableMappingItemViewModel item in VariableItems)
            {
                if (!string.IsNullOrWhiteSpace(item.Name) && !item.HasNameError && item.Step.Length > 0)
                {
                    dict[item.Name.Trim()] = item.Step;
                    if (item.Axis is "X" or "Y")
                    {
                        (axesDict ??= new())[item.Name.Trim()] = item.Axis;
                    }
                }
            }

            if (dict.Count > 0)
            {
                _parameters[Descriptor.Key] = dict;
                // 轴字典平行写入（仅轴字典非空时写入，空则移除；旧档案无该键 = 全部默认 Y）
                if (axesDict is not null)
                {
                    _parameters[VariableAxesKey] = axesDict;
                }
                else
                {
                    _parameters.Remove(VariableAxesKey);
                }
            }
            else
            {
                _parameters.Remove(Descriptor.Key);
                _parameters.Remove(VariableAxesKey);
            }
            _owner.NotifyParametersChanged();
            _owner.NotifyDirty();
        }

        /// <summary>刷新变量映射行的上游输出类型徽章（连线/改名/装载后由所属节点 VM 调用）</summary>
        internal void RefreshVariableUpstreamKinds()
        {
            if (Descriptor.Kind != ToolParameterKind.VariableMap)
            {
                return;
            }

            foreach (VariableMappingItemViewModel item in VariableItems)
            {
                item.UpstreamKind = item.Step.Length > 0
                    ? _owner.GetUpstreamOutputKind(item.Step)
                    : DataKind.None;
            }
        }

        /// <summary>校验表达式合法性（静态分析 + 工具运行时同一注册方式；更新校验状态属性）</summary>
        private void ValidateExpression()
        {
            if (Descriptor.Kind != ToolParameterKind.Expression)
            {
                return;
            }

            string expression = ReadAsString();
            if (expression.Length == 0)
            {
                ExpressionIsValid = null;
                ExpressionError = string.Empty;
                return;
            }

            string? error;
            try
            {
                error = MathExpressionValidator.Validate(expression, CollectVariables());
            }
            catch (Exception ex)
            {
                // 命令链兜底：ReactiveCommand 会静默吞未订阅的异常，转为可见的校验错误
                error = ex.Message;
            }

            ExpressionIsValid = error is null;
            ExpressionError = error ?? string.Empty;
        }

        /// <summary>重置校验状态（文本变更后待重新校验）</summary>
        private void ResetExpressionValidation()
        {
            ExpressionIsValid = null;
            ExpressionError = string.Empty;
        }

        /// <summary>收集同节点全部变量映射行（名称/上游输出类型/取值轴，静态分析与编译校验用）</summary>
        private System.Collections.Generic.IReadOnlyList<ExpressionVariable> CollectVariables()
        {
            System.Collections.Generic.List<ExpressionVariable> variables = [];
            foreach (ToolParameterItemViewModel item in _owner.ParameterItems)
            {
                if (item.Descriptor.Kind != ToolParameterKind.VariableMap)
                {
                    continue;
                }

                foreach (VariableMappingItemViewModel row in item.VariableItems)
                {
                    if (!string.IsNullOrWhiteSpace(row.Name))
                    {
                        DataKind kind = row.Step.Length > 0
                            ? _owner.GetUpstreamOutputKind(row.Step)
                            : DataKind.None;
                        variables.Add(new ExpressionVariable(
                            row.Name.Trim(), kind, row.Axis.Length > 0 ? row.Axis : null));
                    }
                }
            }
            return variables;
        }

        /// <summary>添加变量映射行</summary>
        public void AddVariableItem()
        {
            VariableItems.Add(new VariableMappingItemViewModel(this));
        }

        /// <summary>删除变量映射行</summary>
        public void RemoveVariableItem(VariableMappingItemViewModel item)
        {
            VariableItems.Remove(item);
            CommitVariableItems();
        }

        /// <summary>
        /// 列表参数行变化整体写回（DoubleList 逗号连接；PointList/FileList 分号连接；空行跳过；全空移除键）。
        /// </summary>
        public void CommitListItems()
        {
            if (Descriptor.Kind is not (ToolParameterKind.DoubleList
                or ToolParameterKind.PointList
                or ToolParameterKind.FileList))
            {
                return;
            }

            System.Collections.Generic.List<string> parts = [];
            foreach (ToolParameterListItemViewModel item in ListItems)
            {
                string text = item.Text.Trim();
                if (text.Length > 0)
                {
                    parts.Add(text);
                }
            }

            if (parts.Count == 0)
            {
                _parameters.Remove(Descriptor.Key);
                _owner.NotifyParametersChanged();
                _owner.NotifyDirty();
                return;
            }

            string separator = Descriptor.Kind == ToolParameterKind.DoubleList ? "," : ";";
            WriteValue(string.Join(separator, parts));
        }

        /// <summary>添加列表行（新行为空，序列化时自动跳过）</summary>
        private void AddListItem()
        {
            ListItems.Add(new ToolParameterListItemViewModel(this));
        }

        /// <summary>删除列表行并写回</summary>
        private void RemoveListItem(ToolParameterListItemViewModel item)
        {
            if (item is null)
            {
                return;
            }
            ListItems.Remove(item);
            CommitListItems();
        }

        /// <summary>浏览列表行文件（FileList 专用：弹出文件选择框回填路径）</summary>
        private void BrowseListItemFile(ToolParameterListItemViewModel item)
        {
            if (item is null)
            {
                return;
            }

            Microsoft.Win32.OpenFileDialog dialog = new();
            string current = item.Text;
            if (System.IO.File.Exists(current))
            {
                dialog.InitialDirectory = System.IO.Path.GetDirectoryName(current) ?? string.Empty;
            }

            dialog.Filter = Descriptor.FileFilter.Length > 0
                ? Descriptor.FileFilter
                : "所有文件 (*.*)|*.*";

            if (dialog.ShowDialog() == true)
            {
                item.Text = dialog.FileName;
            }
        }

        /// <summary>
        /// 刷新参数项可见性（显隐联动）：VisibleWhenKey 引用的任一参数键当前值命中
        /// VisibleWhenValues 时可见；未配置规则时始终可见。
        /// </summary>
        internal void RefreshVisibility()
        {
            if (Descriptor.VisibleWhenKey.Length == 0 || Descriptor.VisibleWhenValues.Length == 0)
            {
                IsVisible = true;
                return;
            }

            string[] expected = Descriptor.VisibleWhenValues.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string key in Descriptor.VisibleWhenKey.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string current = string.Empty;
                foreach (ToolParameterItemViewModel sibling in _owner.ParameterItems)
                {
                    if (string.Equals(sibling.Descriptor.Key, key, StringComparison.Ordinal))
                    {
                        current = sibling.ReadAsString();
                        break;
                    }
                }

                if (expected.Contains(current, StringComparer.OrdinalIgnoreCase))
                {
                    IsVisible = true;
                    return;
                }
            }

            IsVisible = false;
        }

        /// <summary>浏览文件（File 参数专用：弹出文件选择框回填路径）</summary>
        private void BrowseFile()
        {
            Microsoft.Win32.OpenFileDialog dialog = new();
            string current = TextValue;
            if (System.IO.File.Exists(current))
            {
                dialog.InitialDirectory = System.IO.Path.GetDirectoryName(current) ?? string.Empty;
            }

            dialog.Filter = Descriptor.FileFilter.Length > 0
                ? Descriptor.FileFilter
                : "所有文件 (*.*)|*.*";

            if (dialog.ShowDialog() == true)
            {
                TextValue = dialog.FileName;
            }
        }

        /// <summary>
        /// 打开范围可视化编辑器（确定后走 TextValue setter 回填，校验/脏标记链与原样一致）
        /// </summary>
        private void OpenRangeEditor()
        {
            if (Descriptor.Kind != ToolParameterKind.Range)
            {
                return;
            }

            string? edited = RangeEditorLauncher.Edit(TextValue);
            if (edited is not null)
            {
                TextValue = edited;
            }
        }

        /// <summary>
        /// 打开可复用表达式编辑器（Expression 参数）：把同节点变量映射行快照成可插入变量，
        /// 确定后走 TextValue setter 回填（与手输同一条 ResetExpressionValidation→参数提交→NotifyDirty 链，无需新提交代码）。
        /// </summary>
        private void OpenExpressionEditor()
        {
            if (Descriptor.Kind != ToolParameterKind.Expression)
            {
                return;
            }

            // 数学表达式节点：编辑器内用自定义变量名引用「原始输入」（节点直接上游），
            // 确定后既回写表达式文本，也把新增变量同步到变量映射行（VariableMap）。
            ExpressionEditorRequest request = new()
            {
                CurrentText = ReadAsString(),
                NamingMode = ExpressionEditorNamingMode.Custom,
                AvailableInputs = CollectEditorInputs(),
                ExistingVariables = CollectExistingVariables(),
                EnableAxisSelection = true
            };

            ExpressionEditorResult? result = ExpressionEditorLauncher.EditWithVariables(request);
            if (result is null)
            {
                return;
            }

            // 1) 文本走既有 setter（ResetExpressionValidation→参数提交→NotifyDirty），与手输同一条链
            TextValue = result.Text;
            // 2) 为编辑器新增的变量补 VariableMap 行（不删既有行；仅追加尚未存在的名字）
            SyncVariableMapRows(result.Variables);
        }

        /// <summary>收集节点全部直接上游作为编辑器可引用的「原始输入」（含输出类型，决定轴可选性与校验类型）。</summary>
        private System.Collections.Generic.List<ExpressionEditorInput> CollectEditorInputs()
        {
            System.Collections.Generic.List<ExpressionEditorInput> inputs = [];
            foreach (string name in _owner.InputRefCandidates)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                DataKind kind = _owner.GetUpstreamOutputKind(name);
                inputs.Add(new ExpressionEditorInput
                {
                    Id = name,
                    DisplayName = name,
                    Kind = kind,
                    // 轴可选性由输出类型推：曲线/点可选 X|Y，其余不参与坐标取值（与旧计算属性等价）
                    AllowedAxes = kind is DataKind.Curve or DataKind.Points
                        ? ExpressionEditorAxis.XY
                        : ExpressionEditorAxis.None,
                    DefaultAxis = ExpressionEditorAxis.Y
                });
            }

            return inputs;
        }

        /// <summary>把现有变量映射行快照成编辑器已定义变量（打开时的基础集；名字/输入/轴一并带入）。</summary>
        private System.Collections.Generic.List<ExpressionEditorVariable> CollectExistingVariables()
        {
            System.Collections.Generic.List<ExpressionEditorVariable> variables = [];
            ToolParameterItemViewModel? mapItem = FindVariableMapItem();
            if (mapItem is null)
            {
                return variables;
            }

            foreach (VariableMappingItemViewModel row in mapItem.VariableItems)
            {
                if (string.IsNullOrWhiteSpace(row.Name))
                {
                    continue;
                }

                DataKind kind = row.Step.Length > 0 ? _owner.GetUpstreamOutputKind(row.Step) : DataKind.Value;
                bool axisSelectable = kind is DataKind.Curve or DataKind.Points;
                // 变量映射行轴 "" 对曲线/点表示默认 Y；值类不参与坐标取值（None）
                ExpressionEditorAxis axis = row.Axis switch
                {
                    "X" => ExpressionEditorAxis.X,
                    "Y" => ExpressionEditorAxis.Y,
                    _ => axisSelectable ? ExpressionEditorAxis.Y : ExpressionEditorAxis.None
                };
                ExpressionEditorAxis allowed = axisSelectable ? ExpressionEditorAxis.XY : ExpressionEditorAxis.None;
                string name = row.Name.Trim();
                variables.Add(new ExpressionEditorVariable
                {
                    Name = name,
                    DisplayName = ExpressionEditorViewModel.BuildCustomDisplayName(name, row.Step, axis),
                    InputId = row.Step,
                    InputKind = kind,
                    AllowedAxes = allowed,
                    DefaultAxis = axis,
                    SelectedAxis = axis
                });
            }

            return variables;
        }

        /// <summary>编辑器确定后：把新增变量补成变量映射行（名字唯一由编辑器保证；此处只追加尚未存在的名字，不动既有行）。</summary>
        private void SyncVariableMapRows(System.Collections.Generic.IReadOnlyList<ExpressionEditorVariable> editorVariables)
        {
            ToolParameterItemViewModel? mapItem = FindVariableMapItem();
            if (mapItem is null)
            {
                return;
            }

            bool added = false;
            foreach (ExpressionEditorVariable variable in editorVariables)
            {
                string name = variable.Name.Trim();
                string step = variable.InputId;
                if (name.Length == 0 || step.Length == 0)
                {
                    continue;
                }

                // 悬空保护：输入已不在当前直接上游（连线被删等）则不写，避免落一个无效 Step
                if (!_owner.InputRefCandidates.Contains(step))
                {
                    continue;
                }

                if (mapItem.VariableItems.Any(r => string.Equals(r.Name.Trim(), name, StringComparison.Ordinal)))
                {
                    continue;
                }

                string axis = variable.SelectedAxis switch
                {
                    ExpressionEditorAxis.X => "X",
                    ExpressionEditorAxis.Y => "Y",
                    _ => string.Empty
                };
                mapItem.VariableItems.Add(new VariableMappingItemViewModel(mapItem, name, step, axis));
                added = true;
            }

            if (added)
            {
                mapItem.CommitVariableItems();
                mapItem.RefreshVariableUpstreamKinds();
            }
        }

        /// <summary>定位同节点的变量映射参数项（Expression 编辑器的写回目标）。</summary>
        private ToolParameterItemViewModel? FindVariableMapItem()
        {
            foreach (ToolParameterItemViewModel item in _owner.ParameterItems)
            {
                if (item.Descriptor.Kind == ToolParameterKind.VariableMap)
                {
                    return item;
                }
            }

            return null;
        }

        /// <summary>Butterworth 截止频率参数键（奈奎斯特联动校验用）</summary>
        private const string CutoffFrequencyKey = "cutoffFrequency";

        /// <summary>Butterworth 采样率参数键（同一 Parameters 字典内的兄弟参数）</summary>
        private const string SampleRateKey = "sampleRate";

        private string _filterNyquistWarning = string.Empty;
        /// <summary>Butterworth 截止频率项的奈奎斯特越界告警（其余参数项恒为空串）</summary>
        public string FilterNyquistWarning
        {
            get => _filterNyquistWarning;
            private set
            {
                if (_filterNyquistWarning == value)
                {
                    return;
                }
                _filterNyquistWarning = value;
                this.RaisePropertyChanged(nameof(FilterNyquistWarning));
                this.RaisePropertyChanged(nameof(HasFilterNyquistWarning));
            }
        }

        /// <summary>存在奈奎斯特越界告警</summary>
        public bool HasFilterNyquistWarning => _filterNyquistWarning.Length > 0;

        /// <summary>
        /// 重算跨参数联动告警：仅 Butterworth 的 cutoffFrequency 项生效
        /// （截止频率必须低于采样率一半，否则滤波无效）。
        /// 本项写值与兄弟项写值（经宿主 RefreshToolCrossChecks）都会触发。
        /// </summary>
        internal void RefreshCrossCheck()
        {
            if (Descriptor.Key != CutoffFrequencyKey)
            {
                FilterNyquistWarning = string.Empty;
                return;
            }

            double cutoff = NumericValue ?? 0;
            double sampleRate = ToInvariantDouble(_parameters.TryGetValue(SampleRateKey, out object? rate) ? rate : null);
            FilterNyquistWarning = sampleRate > 0 && cutoff >= sampleRate / 2
                ? LanguageManager.Instance["ARC_FilterNyquistWarning"]
                : string.Empty;
        }

        /// <summary>不变文化解析参数数值（缺失/非法 → 0）</summary>
        private static double ToInvariantDouble(object? value) =>
            value is not null
            && double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double result)
                ? result
                : 0;

        /// <summary>
        /// 创建参数编辑项（按描述符从 Parameters 取现值或默认值初始化）
        /// </summary>
        public ToolParameterItemViewModel(GraphNodeViewModel owner, ToolParameterDescriptor descriptor)
        {
            _owner = owner;
            Descriptor = descriptor;
            _parameters = owner.Node.Parameters;

            AddVariableCommand = ReactiveCommand.Create(AddVariableItem);
            RemoveVariableCommand = ReactiveCommand.Create<VariableMappingItemViewModel>(RemoveVariableItem);
            ValidateExpressionCommand = ReactiveCommand.Create(ValidateExpression);
            BrowseFileCommand = ReactiveCommand.Create(BrowseFile);
            OpenRangeEditorCommand = ReactiveCommand.Create(OpenRangeEditor);
            OpenExpressionEditorCommand = ReactiveCommand.Create(OpenExpressionEditor);
            AddListItemCommand = ReactiveCommand.Create(AddListItem);
            RemoveListItemCommand = ReactiveCommand.Create<ToolParameterListItemViewModel>(RemoveListItem);
            BrowseListItemFileCommand = ReactiveCommand.Create<ToolParameterListItemViewModel>(BrowseListItemFile);
            ImportPointsCommand = ReactiveCommand.Create(ImportPoints);
            DownloadEnvelopeTemplateCommand = ReactiveCommand.Create(DownloadEnvelopeTemplate);

            // 装载即算一次跨参数告警（历史档案里的越界值一打开就能看到）
            RefreshCrossCheck();

            // VariableMap：从 Parameters 读出映射行（含取值轴）初始化集合
            if (descriptor.Kind == ToolParameterKind.VariableMap
                && _parameters.TryGetValue(descriptor.Key, out object? value) && value is not null)
            {
                IReadOnlyDictionary<string, string> axes = MathExpressionTool.ParseVariableAxes(
                    _parameters.TryGetValue(VariableAxesKey, out object? axesObj) ? axesObj : null);

                foreach (KeyValuePair<string, string> pair in MathExpressionTool.ParseVariableMap(value))
                {
                    VariableItems.Add(new VariableMappingItemViewModel(
                        this, pair.Key, pair.Value, axes.TryGetValue(pair.Key, out string? axis) ? axis : string.Empty));
                }
            }

            // 列表参数：从 Parameters 读出条目初始化集合（数值列表兼容逗号/分号分隔）
            if (descriptor.Kind is ToolParameterKind.DoubleList
                or ToolParameterKind.PointList
                or ToolParameterKind.FileList
                && _parameters.TryGetValue(descriptor.Key, out object? listValue) && listValue is not null)
            {
                char[] separators = descriptor.Kind == ToolParameterKind.DoubleList ? [',', ';'] : [';'];
                string raw = listValue.ToString() ?? string.Empty;
                foreach (string part in raw.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    ListItems.Add(new ToolParameterListItemViewModel(this, part));
                }
            }

            // 列表条目变化实时刷新收纳头部计数；多行点集（如包络生成/导入回写）加载即默认收纳
            ListItems.CollectionChanged += (_, _) =>
            {
                this.RaisePropertyChanged(nameof(ListItemCount));
                this.RaisePropertyChanged(nameof(ListHeaderText));
            };
            IsListExpanded = ListItems.Count <= ListAutoCollapseThreshold;
        }

        /// <summary>Import points: csv/txt takes first two numeric columns per line as X,Y; xlsx uses MiniExcel streaming. Result replaces the point list.</summary>
        private void ImportPoints()
        {
            if (Descriptor.Kind != ToolParameterKind.PointList)
            {
                return;
            }

            Microsoft.Win32.OpenFileDialog dialog = new()
            {
                Filter = "Points file (*.csv;*.txt;*.xlsx)|*.csv;*.txt;*.xlsx|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            System.Collections.Generic.List<(double X, double Y)> points;
            try
            {
                bool isExcel = System.IO.Path.GetExtension(dialog.FileName)
                    .Equals(".xlsx", System.StringComparison.OrdinalIgnoreCase);
                points = isExcel ? ReadPointsFromExcel(dialog.FileName) : ReadPointsFromText(dialog.FileName);
            }
            catch (System.Exception ex)
            {
                AppFramework.UI.Controls.AntMessageBox.Show(ex.Message,
                    LanguageManager.Instance["MW_PromptText"],
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            if (points.Count == 0)
            {
                AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["ENV_ImportNoData"],
                    LanguageManager.Instance["MW_PromptText"],
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            ListItems.Clear();
            foreach ((double x, double y) in points)
            {
                ListItems.Add(new ToolParameterListItemViewModel(this,
                    x.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ","
                    + y.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
            }

            CommitListItems();

            // 导入通常一次回填大量点：按阈值决定展开/收纳
            IsListExpanded = ListItems.Count <= ListAutoCollapseThreshold;
            this.RaisePropertyChanged(nameof(ListHeaderText));
        }

        /// <summary>Download the envelope point-set import template (embedded csv in AppFramework.Resources, UTF-8 no BOM).</summary>
        private void DownloadEnvelopeTemplate()
        {
            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                FileName = "envelope_points_template.csv",
                DefaultExt = ".csv",
                Filter = "CSV file (*.csv)|*.csv|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            const string resourceName = "AppFramework.Resources.Templates.envelope_points_template.csv";
            System.Reflection.Assembly resourcesAssembly =
                typeof(AppFramework.Resources.Internationalization.Language.LanguageResource).Assembly;
            using (System.IO.Stream? stream = resourcesAssembly.GetManifestResourceStream(resourceName))
            {
                if (stream is not null)
                {
                    using System.IO.FileStream target = System.IO.File.Create(dialog.FileName);
                    stream.CopyTo(target);
                }
                else
                {
                    System.IO.File.WriteAllText(dialog.FileName,
                        "X,Y\r\n10,20\r\n20,35\r\n30,50\r\n",
                        new System.Text.UTF8Encoding(false));
                }
            }

            AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["ENV_TemplateSaved"],
                LanguageManager.Instance["MW_PromptText"],
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }

        private static System.Collections.Generic.List<(double X, double Y)> ReadPointsFromText(string path)
        {
            System.Collections.Generic.List<(double X, double Y)> points = new();
            foreach (string rawLine in System.IO.File.ReadLines(path))
            {
                string line = rawLine.Trim().Trim('"');
                if (line.Length == 0)
                {
                    continue;
                }

                string[] fields = line.Split(new[] { ',', ';', '\t', ' ' },
                    System.StringSplitOptions.RemoveEmptyEntries);
                double? x = null;
                double? y = null;
                foreach (string field in fields)
                {
                    if (!double.TryParse(field.Trim().Trim('"'), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double value))
                    {
                        continue;
                    }

                    if (x is null)
                    {
                        x = value;
                    }
                    else
                    {
                        y = value;
                        break;
                    }
                }

                if (x is not null && y is not null)
                {
                    points.Add((x.Value, y.Value));
                }
            }

            return points;
        }

        private static System.Collections.Generic.List<(double X, double Y)> ReadPointsFromExcel(string path)
        {
            System.Collections.Generic.List<(double X, double Y)> points = new();
            System.Collections.IEnumerable rows = MiniExcelLibs.MiniExcel.Query(path, useHeaderRow: false);
            foreach (object row in rows)
            {
                if (row is not System.Collections.IDictionary dict)
                {
                    continue;
                }

                double? x = null;
                double? y = null;
                foreach (object cellValue in dict.Values)
                {
                    double? value = ToCellDouble(cellValue);
                    if (value is null)
                    {
                        continue;
                    }

                    if (x is null)
                    {
                        x = value;
                    }
                    else
                    {
                        y = value;
                        break;
                    }
                }

                if (x is not null && y is not null)
                {
                    points.Add((x.Value, y.Value));
                }
            }

            return points;
        }

        private static double? ToCellDouble(object value)
        {
            if (value is null)
            {
                return null;
            }

            return double.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed) ? parsed : null;
        }
        #region 私有

        private double? ReadAsDouble()
        {
            if (_parameters.TryGetValue(Descriptor.Key, out object? value) && value is not null)
            {
                switch (value)
                {
                    case double d: return d;
                    case int i: return i;
                    case long l: return l;
                    case string s when double.TryParse(s, out double parsed): return parsed;
                }
            }

            return Descriptor.DefaultValue switch
            {
                int i => i,
                long l => l,
                double d => d,
                _ => null
            };
        }

        /// <summary>读取参数当前文本（不含默认值回退；所属节点读取显隐联动条件用）</summary>
        internal string ReadAsString()
        {
            if (_parameters.TryGetValue(Descriptor.Key, out object? value) && value is not null)
            {
                return value.ToString() ?? string.Empty;
            }

            return Descriptor.DefaultValue?.ToString() ?? string.Empty;
        }

        /// <summary>创建颜色预览画刷（非法颜色串回退透明画刷）</summary>
        private static System.Windows.Media.Brush CreateColorBrush(string color)
        {
            try
            {
                if (System.Windows.Media.ColorConverter.ConvertFromString(color) is System.Windows.Media.Color mediaColor)
                {
                    System.Windows.Media.SolidColorBrush brush = new(mediaColor);
                    brush.Freeze();
                    return brush;
                }
            }
            catch (FormatException)
            {
                // 编辑过程中的非法颜色串：回退透明预览
            }
            return System.Windows.Media.Brushes.Transparent;
        }

        /// <summary>写回参数并通知脏状态（参数可能改变动态输出类型/约束：透传语义变更通知）</summary>
        private void WriteValue(object normalized)
        {
            _parameters[Descriptor.Key] = normalized;
            _owner.NotifyParametersChanged();
            _owner.RefreshToolCrossChecks();
            _owner.NotifyDirty();
            RefreshCrossCheck();
            this.RaisePropertyChanged(nameof(SummaryText));
            this.RaisePropertyChanged(nameof(SummaryValueText));
        }

        #endregion
    }
}
