using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Processing.Models;
using ReactiveUI;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 表达式变量映射行（表达式变量名 → 直接上游节点名 + 取值轴）。
    /// 行变化实时触发所属 <see cref="ToolParameterItemViewModel"/> 整体序列化写回；
    /// 引用步骤变化时联动刷新上游输出类型徽章。
    /// </summary>
    public class VariableMappingItemViewModel : ViewModelBase
    {
        private readonly ToolParameterItemViewModel _owner;
        private string _name = string.Empty;
        private string _step = string.Empty;
        private string _axis = string.Empty;
        private DataKind _upstreamKind = DataKind.None;

        /// <summary>空候选共享实例（每次 get 新建会让 ItemsSource 换实例，Selector 重置过程把已选 Axis 回写清空）</summary>
        private static readonly IReadOnlyList<EnumOptionViewModel> NoAxisOptions = [];

        private static IReadOnlyList<EnumOptionViewModel>? _xyAxisOptions;
        private static string? _xyAxisOptionsLang;

        /// <summary>
        /// X/Y 候选共享实例：同一份列表反复赋给 ItemsSource 才不会重置选中；
        /// 显示文本是本地化资源，故按当前语言缓存，切语言后自动重建。
        /// </summary>
        private static IReadOnlyList<EnumOptionViewModel> XyAxisOptions
        {
            get
            {
                string lang = LanguageManager.CurrentCulture.Name;
                if (_xyAxisOptions is null || !string.Equals(_xyAxisOptionsLang, lang, StringComparison.Ordinal))
                {
                    _xyAxisOptions = [EnumOptionViewModel.Create("X"), EnumOptionViewModel.Create("Y")];
                    _xyAxisOptionsLang = lang;
                }

                return _xyAxisOptions;
            }
        }

        /// <summary>取值轴候选（曲线/点 → X/Y；其余为空。曲线变量在表达式含数组操作（count/in）时自动按数组注入）</summary>
        public IReadOnlyList<EnumOptionViewModel> AxisOptions => UpstreamKind switch
        {
            DataKind.Curve or DataKind.Points => XyAxisOptions,
            _ => NoAxisOptions
        };

        /// <summary>表达式中的变量名</summary>
        public string Name
        {
            get => _name;
            set
            {
                value ??= string.Empty;
                if (_name == value)
                {
                    return;
                }
                _name = value;
                this.RaisePropertyChanged(nameof(Name));
                this.RaisePropertyChanged(nameof(NameError));
                this.RaisePropertyChanged(nameof(HasNameError));
                _owner.CommitVariableItems();
            }
        }

        /// <summary>
        /// 变量名非法提示（空串 = 合法）：不能以数字开头。
        /// 字符集（英字母/数字/下划线）由输入框的 AsciiInput 清洗保证，
        /// 但「首位不得为数字」是位置规则（纯数字名会与表达式里的数字字面量歧义），
        /// 剔除式清洗会把用户输入吞掉，所以这里只报错 + 不写回参数。
        /// </summary>
        public string NameError
        {
            get
            {
                string trimmed = _name.Trim();
                return trimmed.Length > 0 && char.IsAsciiDigit(trimmed[0])
                    ? LanguageManager.Instance["ARC_VariableNameDigitStart"]
                    : string.Empty;
            }
        }

        /// <summary>变量名非法（行内红字提示显示用）</summary>
        public bool HasNameError => NameError.Length > 0;

        /// <summary>引用的直接上游节点名</summary>
        public string Step
        {
            get => _step;
            set
            {
                // null 只可能是下拉控件重置 SelectedItem 时的回写（候选项里没有 null），
                // 当成无效写入忽略：本字段清空语义由空串承担（要清空请删行），否则选中会被静默抹掉
                if (value is null)
                {
                    return;
                }
                if (_step == value)
                {
                    return;
                }
                _step = value;
                this.RaisePropertyChanged(nameof(Step));
                _owner.CommitVariableItems();
                _owner.RefreshVariableUpstreamKinds();
            }
        }

        /// <summary>取值轴（""=默认 Y；曲线/点变量可选 X/Y）</summary>
        public string Axis
        {
            get => _axis;
            set
            {
                value ??= string.Empty;
                if (_axis == value)
                {
                    return;
                }
                _axis = value;
                this.RaisePropertyChanged(nameof(Axis));
                _owner.CommitVariableItems();
            }
        }

        /// <summary>引用上游的输出类型（编辑时推断；由所属参数项刷新）</summary>
        public DataKind UpstreamKind
        {
            get => _upstreamKind;
            internal set
            {
                if (_upstreamKind == value)
                {
                    return;
                }
                _upstreamKind = value;
                this.RaisePropertyChanged(nameof(UpstreamKind));
                this.RaisePropertyChanged(nameof(UpstreamKindText));
                // 徽章容器的 Visibility 绑的就是 HasUpstream：漏这一条会让已算好的类型文本看不见（上游选完不立即显型）
                this.RaisePropertyChanged(nameof(HasUpstream));
                this.RaisePropertyChanged(nameof(IsAxisSelectable));
                this.RaisePropertyChanged(nameof(AxisOptions));
            }
        }

        /// <summary>上游输出类型徽章文本（曲线/点/值/字符串；未引用为空）</summary>
        public string UpstreamKindText => UpstreamKind switch
        {
            DataKind.Curve => LanguageManager.Instance["ARC_KindCurve"],
            DataKind.Points => LanguageManager.Instance["ARC_KindPoints"],
            DataKind.Value => LanguageManager.Instance["ARC_KindValue"],
            DataKind.String => LanguageManager.Instance["ARC_KindString"],
            _ => string.Empty
        };

        /// <summary>是否已引用上游（徽章显示用）</summary>
        public bool HasUpstream => UpstreamKind != DataKind.None;

        /// <summary>取值轴是否可选（仅点/曲线类型有意义）</summary>
        public bool IsAxisSelectable => UpstreamKind is DataKind.Curve or DataKind.Points;

        /// <summary>
        /// 创建变量映射行（初始值直接赋字段，不触发写回）。
        /// </summary>
        public VariableMappingItemViewModel(ToolParameterItemViewModel owner, string name = "", string step = "", string axis = "")
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _name = name;
            _step = step;
            _axis = axis;
        }
    }
}
