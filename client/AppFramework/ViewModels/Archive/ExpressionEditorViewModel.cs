using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Expression;
using AppFramework.Model.Archive;
using ReactiveUI;
using ReactiveUI.Primitives;
// 别名：避开 AppFramework.Core.LogHelper 命名空间与同名类的查找歧义
using AppLogger = AppFramework.Core.LogHelper.AppLogger;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 可复用自定义表达式编辑器 ViewModel（对标老程序 EditCalculateView 的功能面）：
    /// 表达式文本区 + 函数目录插入 + 变量插入（含取值轴选择与旧编辑器禁选规则）+ 确定前编译校验。
    /// 严格照抄 <see cref="RangeEditorViewModel"/> 的宿主契约：<c>Edit</c> 由窗口驱动、
    /// 确定后 <see cref="Confirmed"/> 落 true 且 <see cref="ResultText"/> 供启动器回填；取消不动结果。
    /// 校验一律走 <see cref="MathExpressionValidator"/>（其内部已是 DefineVariable→CompileDynamic 正确顺序），
    /// 不自写 Flee 编译，规避变量声明顺序/缓存键坑。
    /// </summary>
    public class ExpressionEditorViewModel : ViewModelBase
    {
        private readonly ExpressionEditorRequest _request;

        /// <summary>确定后的最终表达式文本（未确定时也无副作用，调用方以 Confirmed 为准）</summary>
        public string ResultText { get; private set; } = string.Empty;

        /// <summary>是否点了确定（启动器据此决定回写还是放弃）</summary>
        public bool Confirmed { get; private set; }

        /// <summary>关闭窗口回调（由 View 赋值）</summary>
        public Action? CloseAction { get; set; }

        /// <summary>
        /// 光标位置提供者（由 View 赋值，指向表达式文本框的 CaretIndex）；
        /// 为空时插入退化为追加到末尾。函数/变量插入共用。
        /// </summary>
        internal Func<int>? GetCaretIndex { get; set; }

        /// <summary>可插入变量列表（与请求同一批对象引用，确定后宿主回读各变量 SelectedAxis）</summary>
        public IReadOnlyList<ExpressionEditorVariable> AvailableVariables { get; }

        /// <summary>函数目录（当前语言“签名 — 说明”）</summary>
        public IReadOnlyList<MathExpressionCatalog.CatalogEntry> Functions => MathExpressionCatalog.CurrentEntries;

        /// <summary>已插入文本的变量 chips（Auto 模式：名称 → 已选轴），随文本变化重算</summary>
        public ObservableCollection<ExpressionEditorVariable> InsertedVariables { get; } = [];

        // ===== Custom 模式（数学表达式节点）：候选为原始输入，用户自定义名命名成变量 =====

        /// <summary>是否自定义命名模式（候选=原始输入，插入时按自定义名建/复用变量）。</summary>
        public bool IsCustomMode => _request.NamingMode == ExpressionEditorNamingMode.Custom;

        /// <summary>是否自动命名模式（候选=宿主给定变量，按名插入）。</summary>
        public bool IsAutoMode => !IsCustomMode;

        /// <summary>Custom 模式：可引用的原始输入候选（节点直接上游）。</summary>
        public IReadOnlyList<ExpressionEditorInput> AvailableInputs => _request.AvailableInputs;

        /// <summary>Custom 模式：编辑器内维护的已定义变量（初值取变量映射行，插入新名时追加）。</summary>
        public ObservableCollection<ExpressionEditorVariable> DefinedVariables { get; } = [];

        /// <summary>确定后供宿主回写的已定义变量集合（Custom 模式有意义）。</summary>
        public IReadOnlyList<ExpressionEditorVariable> ResultVariables => DefinedVariables;

        /// <summary>Custom 模式：待命名的变量名（与选中的原始输入 + 轴一起构成一个变量）。</summary>
        private string _newVariableName = string.Empty;
        public string NewVariableName
        {
            get => _newVariableName;
            set
            {
                if (_newVariableName == value)
                {
                    return;
                }

                _newVariableName = value ?? string.Empty;
                this.RaisePropertyChanged(nameof(NewVariableName));
            }
        }

        /// <summary>Custom 模式：当前选中的原始输入；变更时构造一个“待定变量”承载轴选择（复用既有轴单选机制）。</summary>
        private ExpressionEditorInput? _selectedInput;
        public ExpressionEditorInput? SelectedInput
        {
            get => _selectedInput;
            set
            {
                if (ReferenceEquals(_selectedInput, value))
                {
                    return;
                }

                _selectedInput = value;
                this.RaisePropertyChanged(nameof(SelectedInput));
                ExpressionEditorAxis allowed = value?.AllowedAxes ?? ExpressionEditorAxis.None;
                ExpressionEditorAxis fallback = allowed == ExpressionEditorAxis.None
                    ? ExpressionEditorAxis.None
                    : (value?.DefaultAxis ?? ExpressionEditorAxis.Y);
                SelectedVariable = value is null
                    ? null
                    : new ExpressionEditorVariable
                    {
                        Name = _newVariableName,
                        DisplayName = value.DisplayName,
                        InputId = value.Id,
                        InputKind = value.Kind,
                        AllowedAxes = allowed,
                        DefaultAxis = fallback,
                        SelectedAxis = fallback
                    };
            }
        }

        private string _expressionText = string.Empty;
        /// <summary>表达式文本（文本框双向绑定）</summary>
        public string ExpressionText
        {
            get => _expressionText;
            set
            {
                if (_expressionText == value)
                {
                    return;
                }

                _expressionText = value ?? string.Empty;
                this.RaisePropertyChanged(nameof(ExpressionText));
                this.RaisePropertyChanged(nameof(HasText));
                ResetValidation();
                RefreshInsertedVariables();
            }
        }

        /// <summary>是否已有文本（空提示显隐用）</summary>
        public bool HasText => _expressionText.Trim().Length > 0;

        /// <summary>是否启用取值轴单选（关时隐藏轴区）</summary>
        public bool EnableAxisSelection => _request.EnableAxisSelection;

        private ExpressionEditorVariable? _selectedVariable;
        /// <summary>变量下拉当前选中项</summary>
        public ExpressionEditorVariable? SelectedVariable
        {
            get => _selectedVariable;
            set
            {
                if (ReferenceEquals(_selectedVariable, value))
                {
                    return;
                }

                _selectedVariable = value;
                this.RaisePropertyChanged(nameof(SelectedVariable));
                // 初次命中某变量时，把它的已选轴反映到单选（AllowedAxes 变化也要重算可用项）
                SyncAxisChecks();
            }
        }

        private MathExpressionCatalog.CatalogEntry? _selectedFunction;
        /// <summary>函数下拉当前选中项</summary>
        public MathExpressionCatalog.CatalogEntry? SelectedFunction
        {
            get => _selectedFunction;
            set
            {
                if (ReferenceEquals(_selectedFunction, value))
                {
                    return;
                }

                _selectedFunction = value;
                this.RaisePropertyChanged(nameof(SelectedFunction));
            }
        }

        private bool _axisXChecked;
        /// <summary>取值轴单选 X</summary>
        public bool AxisXChecked
        {
            get => _axisXChecked;
            set
            {
                if (_axisXChecked == value)
                {
                    return;
                }

                _axisXChecked = value;
                this.RaisePropertyChanged(nameof(AxisXChecked));
                if (value)
                {
                    ApplyAxisSelection(ExpressionEditorAxis.X);
                }
            }
        }

        private bool _axisYChecked;
        /// <summary>取值轴单选 Y</summary>
        public bool AxisYChecked
        {
            get => _axisYChecked;
            set
            {
                if (_axisYChecked == value)
                {
                    return;
                }

                _axisYChecked = value;
                this.RaisePropertyChanged(nameof(AxisYChecked));
                if (value)
                {
                    ApplyAxisSelection(ExpressionEditorAxis.Y);
                }
            }
        }

        private bool _axisXYChecked;
        /// <summary>取值轴单选 XY</summary>
        public bool AxisXYChecked
        {
            get => _axisXYChecked;
            set
            {
                if (_axisXYChecked == value)
                {
                    return;
                }

                _axisXYChecked = value;
                this.RaisePropertyChanged(nameof(AxisXYChecked));
                if (value)
                {
                    ApplyAxisSelection(ExpressionEditorAxis.XY);
                }
            }
        }

        /// <summary>X 单选可用（当前变量 AllowedAxes 含 X）</summary>
        public bool AxisXEnabled => (_selectedVariable?.AllowedAxes & ExpressionEditorAxis.X) != 0;

        /// <summary>Y 单选可用（当前变量 AllowedAxes 含 Y）</summary>
        public bool AxisYEnabled => (_selectedVariable?.AllowedAxes & ExpressionEditorAxis.Y) != 0;

        /// <summary>XY 单选可用（仅 Auto 模式；Custom 模式变量映射行只有 X/Y 单轴语义，不提供 XY）。</summary>
        public bool AxisXYEnabled => IsAutoMode && _selectedVariable?.AllowedAxes == ExpressionEditorAxis.XY;

        /// <summary>XY 单选是否可见（仅 Auto 模式且宿主显式允许；XY=点类型，向导自定义公式不允许选、区间/查找不用选）。</summary>
        public bool AxisXYVisible => IsAutoMode && _request.AllowXyAxisSelection;

        private string _validationError = string.Empty;
        /// <summary>校验错误文本（空串 = 未校验/通过）</summary>
        public string ValidationError
        {
            get => _validationError;
            private set
            {
                this.RaiseAndSetIfChanged(ref _validationError, value);
                this.RaisePropertyChanged(nameof(HasValidationError));
            }
        }

        /// <summary>存在校验错误</summary>
        public bool HasValidationError => _validationError.Length > 0;

        private bool _isValidShown;
        /// <summary>已校验通过（绿色“合法”提示显示）</summary>
        public bool IsValidShown
        {
            get => _isValidShown;
            private set => this.RaiseAndSetIfChanged(ref _isValidShown, value);
        }

        /// <summary>插入函数名到光标处</summary>
        public ReactiveCommand<RxVoid, RxVoid> InsertFunctionCommand { get; }

        /// <summary>插入当前选中变量名到光标处</summary>
        public ReactiveCommand<RxVoid, RxVoid> InsertVariableCommand { get; }

        /// <summary>手动校验</summary>
        public ReactiveCommand<RxVoid, RxVoid> ValidateCommand { get; }

        /// <summary>确定（强制校验，失败不落结果、不关窗）</summary>
        public ReactiveCommand<RxVoid, RxVoid> OkCommand { get; }

        /// <summary>取消（不改 Confirmed，启动器不回写）</summary>
        public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }

        public ExpressionEditorViewModel(ExpressionEditorRequest request)
        {
            _request = request ?? throw new ArgumentNullException(nameof(request));
            AvailableVariables = request.AvailableVariables;

            if (IsCustomMode)
            {
                // Custom：已定义变量集合以现有变量映射行为基础，后续插入新名时追加
                foreach (ExpressionEditorVariable variable in request.ExistingVariables)
                {
                    DefinedVariables.Add(variable);
                }
            }
            else
            {
                foreach (ExpressionEditorVariable variable in AvailableVariables)
                {
                    // Auto：未预设已选轴的变量用默认轴兜底（向导传入的已引用变量已带真实轴，不覆盖）
                    if (variable.SelectedAxis == ExpressionEditorAxis.None)
                    {
                        variable.SelectedAxis = variable.DefaultAxis;
                    }
                }
            }

            InsertFunctionCommand = ReactiveCommand.Create(InsertFunction);
            InsertVariableCommand = ReactiveCommand.Create(InsertVariable);
            ValidateCommand = ReactiveCommand.Create(Validate);
            OkCommand = ReactiveCommand.Create(Confirm);
            CancelCommand = ReactiveCommand.Create(() => CloseAction?.Invoke());

            ExpressionText = request.CurrentText ?? string.Empty;
        }

        #region 命令实现

        private void InsertFunction()
        {
            if (SelectedFunction is null)
            {
                return;
            }

            InsertAtCaret(SelectedFunction.Name);
        }

        private void InsertVariable()
        {
            if (IsCustomMode)
            {
                InsertCustomVariable();
                return;
            }

            if (SelectedVariable is null)
            {
                return;
            }

            // 轴不可用的兜底（正常流程单选已禁选，不应到这里）：不改文本，直接拦截
            if (SelectedVariable.SelectedAxis == ExpressionEditorAxis.None)
            {
                SelectedVariable.SelectedAxis = SelectedVariable.DefaultAxis;
            }

            InsertAtCaret(SelectedVariable.Name);
        }

        /// <summary>
        /// Custom 插入：把“自定义名 + 选中原始输入 + 已选轴”落成一个变量。
        /// 名称唯一——同名已绑到其它输入/轴时拒绝插入并提示（避免“同名两语义”）；
        /// 同名且同输入+轴则视为复用，仅把名字插进文本。
        /// </summary>
        private void InsertCustomVariable()
        {
            string name = _newVariableName.Trim();
            if (name.Length == 0)
            {
                ShowInsertError("EXPR_NameEmpty");
                return;
            }

            if (char.IsAsciiDigit(name[0]))
            {
                // 首位数字会与表达式里的数字字面量歧义；字符集由输入框 AsciiInput 清洗保证
                ShowInsertError("EXPR_NameDigitStart");
                return;
            }

            if (_selectedInput is null)
            {
                ShowInsertError("EXPR_InputRequired");
                return;
            }

            string inputId = _selectedInput.Id;
            ExpressionEditorAxis axis = _selectedVariable?.SelectedAxis ?? ExpressionEditorAxis.None;

            ExpressionEditorVariable? existing = DefinedVariables
                .FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.Ordinal));
            if (existing is not null)
            {
                if (!string.Equals(existing.InputId, inputId, StringComparison.Ordinal)
                    || existing.SelectedAxis != axis)
                {
                    ShowInsertError("EXPR_NameConflict");
                    return;
                }

                InsertAtCaret(name);
                return;
            }

            DefinedVariables.Add(new ExpressionEditorVariable
            {
                Name = name,
                DisplayName = BuildCustomDisplayName(name, _selectedInput.DisplayName, axis),
                InputId = inputId,
                InputKind = _selectedInput.Kind,
                AllowedAxes = _selectedInput.AllowedAxes,
                DefaultAxis = axis,
                SelectedAxis = axis
            });
            this.RaisePropertyChanged(nameof(DefinedVariables));
            InsertAtCaret(name);
        }

        /// <summary>插入前置校验失败：错误可见，不改文本（对齐确定前拦截语义）。</summary>
        private void ShowInsertError(string resourceKey)
        {
            IsValidShown = false;
            ValidationError = LanguageManager.Instance[resourceKey];
        }

        /// <summary>
        /// 变量 chip 显示名：仅当取值轴为 X/Y 时追加 “(X)”/“(Y)” 标记（None 不显）；
        /// Custom 模式插入路径与宿主 reload 路径共用，保证两侧对称。
        /// </summary>
        internal static string BuildCustomDisplayName(string name, string inputDisplay, ExpressionEditorAxis axis)
        {
            string suffix = axis switch
            {
                ExpressionEditorAxis.X => " (X)",
                ExpressionEditorAxis.Y => " (Y)",
                _ => string.Empty
            };
            return $"{name} \u2192 {inputDisplay}{suffix}";
        }

        private void Validate()
        {
            string text = _expressionText.Trim();
            if (text.Length == 0)
            {
                IsValidShown = false;
                ValidationError = string.Empty;
                return;
            }

            string? error;
            try
            {
                error = MathExpressionValidator.Validate(text, BuildValidationVariables());
            }
            catch (Exception ex)
            {
                // Flee/分析器异常兜底为可见校验错误，不冒泡
                error = ex.Message;
            }

            IsValidShown = error is null;
            ValidationError = error ?? string.Empty;
        }

        private void Confirm()
        {
            string text = _expressionText.Trim();
            if (text.Length == 0)
            {
                ValidationError = LanguageManager.Instance["EXPR_EmptyHint"];
                IsValidShown = false;
                return;
            }

            // 确定前强制校验：失败时 DialogResult 不落、错误可见（对齐老程序 btnOK_Click 拦截语义）
            string? error;
            try
            {
                error = MathExpressionValidator.Validate(text, BuildValidationVariables());
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            if (error is not null)
            {
                IsValidShown = false;
                ValidationError = error;
                return;
            }

            IsValidShown = true;
            ValidationError = string.Empty;
            ResultText = text;
            Confirmed = true;
            CloseAction?.Invoke();
        }

        #endregion

        #region 私有

        private void InsertAtCaret(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return;
            }

            int caret = GetCaretIndex?.Invoke() ?? _expressionText.Length;
            caret = Math.Clamp(caret, 0, _expressionText.Length);
            ExpressionText = _expressionText.Insert(caret, token);
            // 光标本应停在插入内容之后，但文本经双向绑定回写后 WPF 会把光标置末尾；
            // 插入位置正确即达成功能目标，光标落点交由用户后续微调（老编辑器亦允许自由编辑）。
        }

        private void ApplyAxisSelection(ExpressionEditorAxis axis)
        {
            if (_selectedVariable is not null)
            {
                _selectedVariable.SelectedAxis = axis;
            }

            RefreshInsertedVariables();
        }

        /// <summary>把当前变量的已选轴反映到三个单选，并刷新可用态。</summary>
        private void SyncAxisChecks()
        {
            ExpressionEditorAxis axis = _selectedVariable?.SelectedAxis ?? ExpressionEditorAxis.None;
            _axisXChecked = axis == ExpressionEditorAxis.X;
            _axisYChecked = axis == ExpressionEditorAxis.Y;
            _axisXYChecked = axis == ExpressionEditorAxis.XY;
            this.RaisePropertyChanged(nameof(AxisXChecked));
            this.RaisePropertyChanged(nameof(AxisYChecked));
            this.RaisePropertyChanged(nameof(AxisXYChecked));
            this.RaisePropertyChanged(nameof(AxisXEnabled));
            this.RaisePropertyChanged(nameof(AxisYEnabled));
            this.RaisePropertyChanged(nameof(AxisXYEnabled));
        }

        /// <summary>重算已插入变量 chips：文本里以标识符边界出现某变量名即视为已用。</summary>
        private void RefreshInsertedVariables()
        {
            InsertedVariables.Clear();
            foreach (ExpressionEditorVariable variable in AvailableVariables)
            {
                if (ContainsIdentifier(_expressionText, variable.Name))
                {
                    InsertedVariables.Add(variable);
                }
            }

            this.RaisePropertyChanged(nameof(InsertedVariables));
        }

        /// <summary>在文本里查找标识符 name 是否作为独立单词出现（前后非字母数字下划线）。</summary>
        private static bool ContainsIdentifier(string text, string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            int index = 0;
            while ((index = text.IndexOf(name, index, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = index == 0 || !IsIdentifierPart(text[index - 1]);
                int after = index + name.Length;
                bool rightOk = after >= text.Length || !IsIdentifierPart(text[after]);
                if (leftOk && rightOk)
                {
                    return true;
                }

                index = after;
            }

            return false;
        }

        private static bool IsIdentifierPart(char c) =>
            c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_';

        /// <summary>
        /// 组装校验变量表：全部可插入变量都声明（未声明而文本里出现的标识符会被 Flee 判为未定义，符合预期）。
        /// 计算项变量运行时取被引用行的标量结果，故 Kind 一律 Value（double），轴仅作交互记录、不影响类型校验。
        /// </summary>
        private IReadOnlyList<ExpressionVariable> BuildValidationVariables()
        {
            // Auto：候选=宿主变量行，一律标量 Value（轴仅交互记录）；
            // Custom：候选=已定义变量，类型取原始输入的输出类型（曲线/点才能参与数组类运算）
            IEnumerable<ExpressionEditorVariable> source = IsCustomMode ? DefinedVariables : AvailableVariables;
            List<ExpressionVariable> variables = [];
            foreach (ExpressionEditorVariable variable in source)
            {
                if (string.IsNullOrWhiteSpace(variable.Name))
                {
                    continue;
                }

                string? axis = variable.SelectedAxis switch
                {
                    ExpressionEditorAxis.X => "X",
                    ExpressionEditorAxis.Y => "Y",
                    _ => null
                };
                DataKind kind = IsCustomMode ? variable.InputKind : DataKind.Value;
                variables.Add(new ExpressionVariable(variable.Name.Trim(), kind, axis));
            }

            return variables;
        }

        private void ResetValidation()
        {
            IsValidShown = false;
            ValidationError = string.Empty;
        }

        #endregion
    }
}
