using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>诊断严重级别（Error 阻止落图，Warning 提示可继续，Info 仅说明）。</summary>
    public enum GraphTableSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    /// <summary>
    /// 导入/转换诊断码。文案由 UI 层按 <c>GCW_Diag_{Code}</c> 取 resx 格式化，
    /// 数据层只产码与参数，不碰本地化。
    /// </summary>
    public enum GraphTableDiagnosticCode
    {
        /// <summary>档案 JSON 解析失败</summary>
        ImportFailed,

        /// <summary>档案里没有可转换的测试项/计算项</summary>
        NothingToGenerate,

        /// <summary>扭力工程不支持的遗留测试类型（0/13/18/19/>31）</summary>
        UnsupportedTestType,

        /// <summary>计算项类型不是 CustomFormula</summary>
        UnsupportedCalculateType,

        /// <summary>计算项引用了其他计算项（v1 不支持计算项链）</summary>
        CalculationReferenceUnsupported,

        /// <summary>计算项表达式为空或没有变量</summary>
        ExpressionEmpty,

        /// <summary>表达式元素无法还原为合法 Flee 表达式</summary>
        ExpressionUnparsable,

        /// <summary>缺少该类型必需的区间参数（按不判定降级）</summary>
        RangeEmpty,

        /// <summary>老程序必需判定范围但档案里为空（按老程序口径恒判 NG）</summary>
        JudgeRangeEmpty,

        /// <summary>变量取值轴为 None/XY，按 Y 轴降级</summary>
        VariableAxisUnsupported,

        /// <summary>模块未提供对应的滤波工具</summary>
        FilterToolMissing,

        /// <summary>档案未保存采样率，巴特沃斯按默认 1000 Hz</summary>
        SampleRateDefaulted,

        /// <summary>模块未声明该数据源（Go/Back）</summary>
        SourceNotInModule,

        /// <summary>输出名称重复，已自动加序号</summary>
        DuplicateName,

        /// <summary>输出名称为空，已用类型名兜底</summary>
        EmptyName,

        /// <summary>没有任何启用行，生成的图不会产出结果</summary>
        NoEnabledRow,

        /// <summary>增强/查找型计算项引用的测试项不可作参考点（平均值类型/未选类型/已舍弃）</summary>
        ReferenceRowUnsupported,

        /// <summary>增强/查找型计算项的表达式里引用了其它计算项（计算项链不支持）</summary>
        CalculationChainUnsupported
    }

    /// <summary>一条导入/转换诊断（Args 供 resx 格式化，RowName 用于表格定位）。</summary>
    public sealed class GraphTableDiagnostic
    {
        public GraphTableSeverity Severity { get; init; }

        public GraphTableDiagnosticCode Code { get; init; }

        public IReadOnlyList<string> Args { get; init; } = [];

        /// <summary>相关行名称（空 = 档案级）</summary>
        public string RowName { get; init; } = string.Empty;

        public static GraphTableDiagnostic Error(GraphTableDiagnosticCode code, params string[] args)
            => new() { Severity = GraphTableSeverity.Error, Code = code, Args = args };

        public static GraphTableDiagnostic Warning(GraphTableDiagnosticCode code, params string[] args)
            => new() { Severity = GraphTableSeverity.Warning, Code = code, Args = args };

        public static GraphTableDiagnostic Info(GraphTableDiagnosticCode code, params string[] args)
            => new() { Severity = GraphTableSeverity.Info, Code = code, Args = args };
    }

    /// <summary>
    /// 曲线输入声明（模块数据源的轻量投影）：键 + 本地化名 + 图表颜色。
    /// 生成器用它对「曲线输出」节点命名与配色——名称取曲线原始输入名（同名自动加序号，
    /// 因为图表图例就用节点名），颜色取模块声明的默认色，保证图上并排的多条曲线颜色互不相同。
    /// </summary>
    public sealed record LegacyCurveSource(string Key, string? DisplayName = null, string? ColorHex = null);

    /// <summary>
    /// 老档案的档案级滤波参数（老程序在采集完成后对去程/回程分别应用，档案里没有采样率）。
    /// 新 app 的 FilterSettings 已废弃，滤波只能表达为数据链节点，因此这些参数在导入时
    /// 必须落成每个数据源各一个 InputAdapter 节点。
    /// </summary>
    public sealed class LegacyFilterSettings
    {
        /// <summary>SmoothFilterType：0=None / 1=MovingAverage / 2=FirstOrderLowPass / 3=SecondOrderButterworth</summary>
        public int Type { get; init; }

        public int Times { get; init; } = 1;

        public int WindowSize { get; init; } = 3;

        public double Alpha { get; init; } = 0.2;

        public double CutoffFrequency { get; init; } = 10;

        /// <summary>档案里出现了本工具不认识的滤波类型</summary>
        public bool IsUnsupported => Type is < 0 or > 3;

        /// <summary>需要生成滤波节点</summary>
        public bool IsEnabled => Type is 1 or 2 or 3;

        /// <summary>对应的新工具 Id（None/未知返回空串）</summary>
        public string ToolId => Type switch
        {
            1 => "Filter.MovingAverage",
            2 => "Filter.LowPass",
            3 => "Filter.Butterworth",
            _ => string.Empty
        };

        /// <summary>老档案的默认值（无滤波）。</summary>
        public static LegacyFilterSettings None { get; } = new();
    }

    /// <summary>表格中的一条测试项（可编辑；TestTypeCode 变化会刷新派生列）。</summary>
    public sealed class GraphTableTestItemRow : INotifyPropertyChanged
    {
        private int _testTypeCode;

        /// <summary>旧 TestParamsModel.Id（计算项变量靠它回溯到本行）</summary>
        public Guid SourceId { get; init; }

        /// <summary>序号（表格排序与输出 SortNumber）</summary>
        public int SortNumber { get; set; }

        /// <summary>
        /// 序号数值输入包装（hc:NumericUpDown.Value 是 double，直接绑 int 会走隐式类型转换；
        /// 这里显式转成整型，输入框里的小数一律四舍五入）。
        /// </summary>
        public double SortNumberInput
        {
            get => SortNumber;
            set => SortNumber = (int)Math.Round(value);
        }

        private string _name = string.Empty;

        /// <summary>
        /// 测试名称（生成后即输出节点名）。空闲新增行由向导按「类型名 + 同类型序号」自动生成，
        /// 用户手工改过就保留手改值（见 <see cref="IsAutoName"/>）。
        /// </summary>
        public string Name
        {
            get => _name;
            set
            {
                if (_name == value)
                {
                    return;
                }

                _name = value ?? string.Empty;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// 名称是否仍由向导自动生成：true 时选类型/增删行会按类型重排名称；
        /// 用户手工改名（或导入档案自带名称）为 false，向导不再覆盖。
        /// </summary>
        public bool IsAutoName { get; set; }

        /// <summary>ArchiveTestType 数值</summary>
        public int TestTypeCode
        {
            get => _testTypeCode;
            set
            {
                if (_testTypeCode == value)
                {
                    return;
                }

                _testTypeCode = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(TestTypeInfo));
                RaisePropertyChanged(nameof(Curve));
            }
        }

        /// <summary>类型契约（未选择时为 null；按本行所属映射表解析，同码在不同模块语义不同）</summary>
        public LegacyTestTypeInfo? TestTypeInfo
            => Mapping.TryGet(TestTypeCode, out LegacyTestTypeInfo info) ? info : null;

        private LegacyTestTypeMapping _mapping = LegacyTypeCatalog.Default;

        /// <summary>
        /// 本行的类型映射表（由档案所属测试模块决定）。变更后「类型契约 / 作用曲线」两列随之刷新，
        /// 避免切模块后表格里还显示上一个模块的曲线归属。
        /// </summary>
        public LegacyTestTypeMapping Mapping
        {
            get => _mapping;
            set
            {
                if (ReferenceEquals(_mapping, value) || value is null)
                {
                    return;
                }

                _mapping = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(TestTypeInfo));
                RaisePropertyChanged(nameof(Curve));
            }
        }

        /// <summary>作用曲线（只读派生，来自枚举语义）</summary>
        public LegacyCurve Curve => TestTypeInfo?.Curve ?? LegacyCurve.None;

        private string _torqueRange = string.Empty;

        /// <summary>力矩范围串（可视化编辑器写回后要刷新单元格，故走通知属性）</summary>
        public string TorqueRange
        {
            get => _torqueRange;
            set
            {
                if (_torqueRange == value)
                {
                    return;
                }

                _torqueRange = value;
                RaisePropertyChanged();
            }
        }

        private string _angleRange = string.Empty;

        /// <summary>角度范围串（同上：编辑器写回后要刷新单元格）</summary>
        public string AngleRange
        {
            get => _angleRange;
            set
            {
                if (_angleRange == value)
                {
                    return;
                }

                _angleRange = value;
                RaisePropertyChanged();
            }
        }

        public double CompensationK { get; set; } = 1.0d;

        public double CompensationB { get; set; }

        /// <summary>旧 IsIgnore 的反面：不显示判定结果、不计入总结果</summary>
        public bool JudgeEnabled { get; set; } = true;

        public bool IsHidden { get; set; }

        public bool IsEnabled { get; set; } = true;

        /// <summary>分级规则（导入自带；表格只显示摘要，编辑在节点编辑窗）</summary>
        public List<LevelRule> Levels { get; set; } = [];

        /// <summary>分级摘要（如 "A:[0,1]; B:[1,2]"）</summary>
        public string LevelSummary => string.Join("; ", Levels.Select(l => $"{l.LevelName}:{l.JudgeRange}"));

        public event PropertyChangedEventHandler? PropertyChanged;

        private void RaisePropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// 表格中的一条计算项（可编辑：新增/删除/类型/表达式/范围/K/B/开关均走行内编辑，
    /// 与测试项页签同口径；导入行与手工行共用同一模型，生成阶段不再区分来源）。
    /// </summary>
    public sealed class GraphTableCalculationRow : INotifyPropertyChanged
    {
        private int _sortNumber;
        private string _name = string.Empty;
        private int _calculateTypeCode;
        private string _expressionPreview = string.Empty;
        private string _selectRange = string.Empty;
        private string _judgeRange = string.Empty;
        private double _compensationK = 1.0d;
        private double _compensationB;
        private bool _judgeEnabled = true;
        private bool _isHidden;
        private bool _isEnabled = true;

        /// <summary>旧 CalculateTestParamsModel.Id（手工新增行分配新 Guid；仅作行身份，不参与生成）</summary>
        public Guid SourceId { get; init; }

        /// <summary>序号（表格排序与输出 SortNumber）</summary>
        public int SortNumber
        {
            get => _sortNumber;
            set
            {
                if (_sortNumber == value)
                {
                    return;
                }

                _sortNumber = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(SortNumberInput));
            }
        }

        /// <summary>序号数值输入包装（同测试项行：绑定 hc:NumericUpDown.Value，小数四舍五入）。</summary>
        public double SortNumberInput
        {
            get => SortNumber;
            set => SortNumber = (int)Math.Round(value);
        }

        /// <summary>名称（生成后即输出节点名；自动命名行由向导按「类型名 + 序号」重排）。</summary>
        public string Name
        {
            get => _name;
            set
            {
                if (_name == value)
                {
                    return;
                }

                _name = value ?? string.Empty;
                RaisePropertyChanged();
            }
        }

        /// <summary>名称是否仍由向导自动生成（口径同测试项行）。</summary>
        public bool IsAutoName { get; set; }

        /// <summary>ArchiveCalculateTestType 数值（0 = 自定义表达式）</summary>
        public int CalculateTypeCode
        {
            get => _calculateTypeCode;
            set
            {
                if (_calculateTypeCode == value)
                {
                    return;
                }

                _calculateTypeCode = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(CalculationInfo));
                RaisePropertyChanged(nameof(Curve));
            }
        }

        /// <summary>计算类型契约（未登记码为 null，生成时跳过并诊断）</summary>
        public LegacyCalculationTypeInfo? CalculationInfo
            => LegacyCalculationTypeCatalog.TryGet(CalculateTypeCode, out LegacyCalculationTypeInfo info) ? info : null;

        /// <summary>作用曲线（增强/查找类型由枚举语义派生；CustomFormula 为 None）</summary>
        public LegacyCurve Curve => CalculationInfo?.Curve ?? LegacyCurve.None;

        /// <summary>表达式展示文本（导入时重建；编辑器确定后重写）</summary>
        public string ExpressionPreview
        {
            get => _expressionPreview;
            set
            {
                if (_expressionPreview == value)
                {
                    return;
                }

                _expressionPreview = value ?? string.Empty;
                RaisePropertyChanged();
            }
        }

        /// <summary>选取范围（增强/查找类型的相对参考点区间/目标值来源）</summary>
        public string SelectRange
        {
            get => _selectRange;
            set
            {
                if (_selectRange == value)
                {
                    return;
                }

                _selectRange = value ?? string.Empty;
                RaisePropertyChanged();
            }
        }

        /// <summary>判定范围</summary>
        public string JudgeRange
        {
            get => _judgeRange;
            set
            {
                if (_judgeRange == value)
                {
                    return;
                }

                _judgeRange = value ?? string.Empty;
                RaisePropertyChanged();
            }
        }

        public double CompensationK
        {
            get => _compensationK;
            set
            {
                if (_compensationK.Equals(value))
                {
                    return;
                }

                _compensationK = value;
                RaisePropertyChanged();
            }
        }

        public double CompensationB
        {
            get => _compensationB;
            set
            {
                if (_compensationB.Equals(value))
                {
                    return;
                }

                _compensationB = value;
                RaisePropertyChanged();
            }
        }

        public bool JudgeEnabled
        {
            get => _judgeEnabled;
            set
            {
                if (_judgeEnabled == value)
                {
                    return;
                }

                _judgeEnabled = value;
                RaisePropertyChanged();
            }
        }

        public bool IsHidden
        {
            get => _isHidden;
            set
            {
                if (_isHidden == value)
                {
                    return;
                }

                _isHidden = value;
                RaisePropertyChanged();
            }
        }

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled == value)
                {
                    return;
                }

                _isEnabled = value;
                RaisePropertyChanged();
            }
        }

        public List<LevelRule> Levels { get; set; } = [];

        public string LevelSummary => string.Join("; ", Levels.Select(l => $"{l.LevelName}:{l.JudgeRange}"));

        /// <summary>
        /// 表达式元素（导入时按数组顺序拆好；变量名与补偿烘焙在生成阶段按当前表格值解析，
        /// 保证用户在表格里改了 K/B 后生成结果跟着变）。编辑器确定后经 <see cref="ApplyEditedExpression"/> 重建。
        /// </summary>
        internal List<LegacyExpressionToken> Tokens { get; } = [];

        /// <summary>
        /// 当前表达式里的变量引用视图（按 (被引用行, 轴) 首现顺序；变量名与生成器同一口径）。
        /// 向导据此构造编辑器变量列表并预分配新变量名。
        /// </summary>
        public IReadOnlyList<CalculationVariableReference> GetVariableReferences()
        {
            Dictionary<(Guid, int), string> seen = [];
            List<CalculationVariableReference> references = [];
            foreach (LegacyExpressionToken token in Tokens)
            {
                if (!token.IsVariable)
                {
                    continue;
                }

                (Guid, int) key = (token.TestId, token.Axis);
                if (seen.ContainsKey(key))
                {
                    continue;
                }

                // 编辑器回写的 token 带自定义名 → 以其为准（跨重开保名）；
                // 导入 token 无名 → 回落首现顺序位置名（与生成器同一口径）
                string name = !string.IsNullOrWhiteSpace(token.VariableName)
                    ? token.VariableName!
                    : LegacyVariableNaming.Get(seen.Count);
                seen[key] = name;
                references.Add(new CalculationVariableReference
                {
                    TestId = token.TestId,
                    Axis = token.Axis,
                    VariableName = name
                });
            }

            return references;
        }

        /// <summary>
        /// 当前 Tokens 重组出的纯变量名表达式文本（编辑器初始值用）：变量渲染为变量名（不附行名注释），
        /// 名字按 (被引用行, 轴) 首现顺序取，与 <see cref="GetVariableReferences"/> 及生成器同一口径。
        /// </summary>
        public string GetExpressionText()
        {
            Dictionary<(Guid, int), string> seen = [];
            foreach (LegacyExpressionToken token in Tokens)
            {
                if (token.IsVariable)
                {
                    (Guid, int) key = (token.TestId, token.Axis);
                    if (!seen.ContainsKey(key))
                    {
                        // 与 GetVariableReferences 同一优先级：带名 token 用自定义名，无名回落位置名
                        seen[key] = !string.IsNullOrWhiteSpace(token.VariableName)
                            ? token.VariableName!
                            : LegacyVariableNaming.Get(seen.Count);
                    }
                }
            }

            return LegacyExpressionTokenParser.ComposeExpression(
                Tokens,
                token => seen.TryGetValue((token.TestId, token.Axis), out string? name) ? name : null);
        }

        /// <summary>
        /// 用表达式编辑器产出的最终文本重建 Tokens，并刷新 <see cref="ExpressionPreview"/>。
        /// 文本里的标识符命中 nameMap 才成变量 token（未命中的按符号文本处理；编辑器已先行校验，
        /// 正常流程不会产生未登记的标识符）。预览用 displayResolver 把变量渲染为「名(行名)」，与导入口径一致。
        /// </summary>
        public void ApplyEditedExpression(
            string text,
            IReadOnlyDictionary<string, (Guid TestId, int Axis)> nameMap,
            Func<Guid, string?> displayResolver)
        {
            ArgumentNullException.ThrowIfNull(nameMap);
            ArgumentNullException.ThrowIfNull(displayResolver);

            Tokens.Clear();
            foreach (LegacyExpressionToken token in LegacyExpressionTokenParser.Parse(text ?? string.Empty, nameMap))
            {
                Tokens.Add(token);
            }

            ExpressionPreview = LegacyExpressionTokenParser.ComposePreview(Tokens, nameMap, displayResolver);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void RaisePropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>计算项表达式变量的公开引用（internal token 的只读视图，不把可变内部结构泄给 UI）。</summary>
    public sealed class CalculationVariableReference
    {
        /// <summary>被引用测试项行的 SourceId</summary>
        public Guid TestId { get; init; }

        /// <summary>VariableAxisType：None=0 / X=1 / Y=2 / XY=3</summary>
        public int Axis { get; init; }

        /// <summary>该引用在表达式文本里占用的变量名（按首现顺序分配，如 A/B）</summary>
        public string VariableName { get; init; } = string.Empty;
    }

    /// <summary>计算项表达式的一个元素（运算符/常量文本，或指向某测试项行的变量引用）。</summary>
    internal sealed class LegacyExpressionToken
    {
        /// <summary>是否变量引用</summary>
        public bool IsVariable { get; init; }

        /// <summary>Symbol/Const 的原文（变量引用时为空）</summary>
        public string Text { get; init; } = string.Empty;

        /// <summary>变量引用的测试项行 Id</summary>
        public Guid TestId { get; init; }

        /// <summary>VariableAxisType：None=0 / X=1 / Y=2 / XY=3</summary>
        public int Axis { get; init; }

        /// <summary>该变量在表达式文本里的实际变量名（仅变量 token 携带；符号 token 为 null）。</summary>
        public string? VariableName { get; init; }
    }

    /// <summary>
    /// 表达式文本 → Tokens 的解析器（编辑器回写用）：对文本做标识符扫描，
    /// 命中变量表的成变量 token，其余字节（运算符/常量/函数名）归并成符号 token。
    /// 数字与函数名天然落在符号 token；变量名一律字母开头（LegacyVariableNaming），与数字字面量无歧义。
    /// </summary>
    internal static class LegacyExpressionTokenParser
    {
        /// <summary>把文本拆成 Tokens；nameMap 未命中的标识符按符号文本处理。</summary>
        public static List<LegacyExpressionToken> Parse(
            string text,
            IReadOnlyDictionary<string, (Guid TestId, int Axis)> nameMap)
        {
            List<LegacyExpressionToken> tokens = [];
            StringBuilder symbol = new();

            void FlushSymbol()
            {
                if (symbol.Length > 0)
                {
                    tokens.Add(new LegacyExpressionToken { Text = symbol.ToString() });
                    symbol.Clear();
                }
            }

            int i = 0;
            while (i < text.Length)
            {
                char c = text[i];
                if (IsIdentifierStart(c))
                {
                    int start = i;
                    while (i < text.Length && IsIdentifierPart(text[i]))
                    {
                        i++;
                    }

                    string identifier = text[start..i];
                    if (nameMap.TryGetValue(identifier, out (Guid TestId, int Axis) reference))
                    {
                        FlushSymbol();
                        tokens.Add(new LegacyExpressionToken
                        {
                            IsVariable = true,
                            TestId = reference.TestId,
                            Axis = reference.Axis,
                            VariableName = identifier
                        });
                    }
                    else
                    {
                        // 不是登记的变量（如函数名 sqrt）：归入符号文本，保持原样拼回表达式
                        symbol.Append(identifier);
                    }

                    continue;
                }

                symbol.Append(c);
                i++;
            }

            FlushSymbol();
            return tokens;
        }

        /// <summary>用 Tokens 重组展示文本：变量渲染为「名(行名)」（行名缺失时只显变量名），与导入预览口径一致。</summary>
        public static string ComposePreview(
            IReadOnlyList<LegacyExpressionToken> tokens,
            IReadOnlyDictionary<string, (Guid TestId, int Axis)> nameMap,
            Func<Guid, string?> displayResolver)
        {
            StringBuilder builder = new();
            foreach (LegacyExpressionToken token in tokens)
            {
                if (!token.IsVariable)
                {
                    builder.Append(token.Text);
                    continue;
                }

                string name = token.VariableName ?? string.Empty;
                string axis = token.Axis switch { 1 => " X", 2 => " Y", _ => string.Empty };
                string? rowName = displayResolver(token.TestId);
                builder.Append(string.IsNullOrWhiteSpace(rowName) ? name + axis : $"{name}({rowName}{axis})");
            }

            return builder.ToString();
        }

        /// <summary>用 Tokens 重组纯表达式文本（变量用变量名，不附行名注释）；无 VariableName 的导入 token 回退按 nameMap 反查。</summary>
        public static string ComposeExpression(
            IReadOnlyList<LegacyExpressionToken> tokens,
            Func<LegacyExpressionToken, string?> variableNameResolver)
        {
            ArgumentNullException.ThrowIfNull(variableNameResolver);

            StringBuilder builder = new();
            foreach (LegacyExpressionToken token in tokens)
            {
                if (token.IsVariable)
                {
                    string? name = token.VariableName ?? variableNameResolver(token);
                    // 变量名取不到（不应发生：解析器与生成器共用同一口径）时跳过，不把空引用拼进表达式
                    builder.Append(name ?? string.Empty);
                }
                else
                {
                    builder.Append(token.Text);
                }
            }

            return builder.ToString();
        }

        private static bool IsIdentifierStart(char c) =>
            c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 'α' and <= 'ω' or '_';

        private static bool IsIdentifierPart(char c) => IsIdentifierStart(c) || char.IsDigit(c);
    }

    /// <summary>表格文档：档案名 + 档案级滤波 + 两个页签的行 + 导入诊断。</summary>
    public sealed class GraphTableDocument
    {
        public string ArchiveName { get; set; } = string.Empty;

        public LegacyFilterSettings Filter { get; set; } = LegacyFilterSettings.None;

        /// <summary>总等级来源测试项 Id（Guid.Empty = 未指定）</summary>
        public Guid OverallLevelSourceTestId { get; set; }

        /// <summary>
        /// 本表的测试类型映射（档案所属测试模块声明；导入与生成必须用同一张表）。
        /// 默认取框架默认表，保证手工建表（未导入档案）也有可用的类型下拉。
        /// </summary>
        public LegacyTestTypeMapping Mapping { get; set; } = LegacyTypeCatalog.Default;

        public List<GraphTableTestItemRow> TestItems { get; } = [];

        public List<GraphTableCalculationRow> Calculations { get; } = [];

        public List<GraphTableDiagnostic> Diagnostics { get; } = [];
    }

    /// <summary>生成统计（窗口底部摘要用）。</summary>
    public sealed class GraphConversionStatistics
    {
        public int SourceCount { get; set; }

        public int FilterCount { get; set; }

        public int AlgorithmCount { get; set; }

        public int CorrectionCount { get; set; }

        public int OutputCount { get; set; }

        /// <summary>曲线输出（后处理输出分区，每条曲线一个）</summary>
        public int CurveOutputCount { get; set; }

        /// <summary>数据持久化节点数（每条曲线的曲线持久化 + 一个结果数据持久化）</summary>
        public int PersistenceCount { get; set; }

        public int Total => SourceCount + FilterCount + AlgorithmCount + CorrectionCount + OutputCount
            + CurveOutputCount + PersistenceCount;
    }

    /// <summary>生成结果：图 + 诊断 + 统计（有 Error 时 Graph 为 null，不允许落图）。</summary>
    public sealed class GraphConversionResult
    {
        public ProcessingGraphDefinition? Graph { get; init; }

        public IReadOnlyList<GraphTableDiagnostic> Diagnostics { get; init; } = [];

        public GraphConversionStatistics Statistics { get; init; } = new();

        public bool HasErrors => Diagnostics.Any(d => d.Severity == GraphTableSeverity.Error);
    }
}
