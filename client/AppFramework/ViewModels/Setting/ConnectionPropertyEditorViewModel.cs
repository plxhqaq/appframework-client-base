using System.Globalization;
using System.IO;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware;
using AppFramework.Hardware.Abstractions;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个连接参数的编辑器（动态表单行）：显示名本地化，值以字符串持久化；
    /// 保存时按 Kind/Min/Max 校验（Integer）；Choice 由选项集合约束（落库写选中项 Value）。
    /// </summary>
    public class ConnectionPropertyEditorViewModel : ViewModelBase
    {
        private readonly string _displayNameKey;
        private readonly string? _tooltipKey;
        private readonly string? _visibleWhenKey;
        private readonly IReadOnlySet<string>? _visibleWhenValues;
        private readonly Func<IReadOnlyList<ChoiceOption>>? _choicesProvider;
        private string _value;
        private IReadOnlyList<ChoiceOption> _options = Array.Empty<ChoiceOption>();
        private bool _isVisible = true;
        private bool _isDetectingAdb;
        private string? _adbDetectStatus;

        public ConnectionPropertyEditorViewModel(ConnectionPropertyDescriptor descriptor)
        {
            Key = descriptor.Key;
            _displayNameKey = descriptor.DisplayNameKey;
            _tooltipKey = descriptor.TooltipKey;
            Kind = descriptor.Kind;
            Min = descriptor.Min;
            Max = descriptor.Max;
            DefaultValue = descriptor.DefaultValue;
            _visibleWhenKey = descriptor.VisibleWhenKey;
            _visibleWhenValues = descriptor.VisibleWhenValues;
            _choicesProvider = Kind == PropertyEditorKind.Choice ? descriptor.ChoicesProvider : null;
            _value = descriptor.DefaultValue;

            // Choice：惰性求值一次选项快照（反映运行时网卡枚举；编辑器重建时刷新）
            RefreshOptions();
            LanguageChanged.Subscribe(_ => OnLanguageChanged());

            BrowseAdbPathCommand = ReactiveCommand.Create(
                BrowseAdbPath,
                this.WhenAnyValue(x => x.IsDetectingAdb).Select(detecting => !detecting));
            DetectAdbPathCommand = ReactiveCommand.CreateFromTask(
                DetectAdbPathAsync,
                this.WhenAnyValue(x => x.IsDetectingAdb).Select(detecting => !detecting));
        }

        /// <summary>参数键（Settings 字典键）</summary>
        public string Key { get; }

        /// <summary>本地化显示名</summary>
        public string DisplayName => LanguageManager.Instance[_displayNameKey];

        /// <summary>本地化悬浮提示（未声明 TooltipKey 时为 null，不显示提示）</summary>
        public string? Tooltip => _tooltipKey is null ? null : LanguageManager.Instance.TryGet(_tooltipKey);

        /// <summary>编辑器类型</summary>
        public PropertyEditorKind Kind { get; }

        /// <summary>数值下限（Kind=Integer 时有效）</summary>
        public double? Min { get; }

        /// <summary>数值上限（Kind=Integer 时有效）</summary>
        public double? Max { get; }

        /// <summary>默认值文本（缺失键回退）</summary>
        public string DefaultValue { get; }

        /// <summary>Choice 候选项快照（非 Choice 时为空列表；下拉展示经每项 LocalizedDisplay 本地化）</summary>
        public IReadOnlyList<ChoiceOption> Options => _options;

        private void RefreshOptions()
        {
            if (_choicesProvider is null)
            {
                _options = Array.Empty<ChoiceOption>();
                return;
            }

            try
            {
                _options = _choicesProvider.Invoke() ?? Array.Empty<ChoiceOption>();
            }
            catch
            {
                _options = Array.Empty<ChoiceOption>();
            }
        }

        private void OnLanguageChanged()
        {
            this.RaisePropertyChanged(nameof(DisplayName));
            this.RaisePropertyChanged(nameof(Tooltip));
            if (_choicesProvider is null)
            {
                return;
            }

            // 下拉项展示名在读取 LocalizedDisplay 时取词：重建选项快照并抬属性，让控件按新语言重新取值
            RefreshOptions();
            this.RaisePropertyChanged(nameof(Options));
            this.RaisePropertyChanged(nameof(SelectedOption));
        }

        public bool IsAdbPath => string.Equals(Key, "AdbPath", StringComparison.OrdinalIgnoreCase);
        public ReactiveCommand<RxVoid, RxVoid> BrowseAdbPathCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> DetectAdbPathCommand { get; }
        public bool IsDetectingAdb
        {
            get => _isDetectingAdb;
            private set => this.RaiseAndSetIfChanged(ref _isDetectingAdb, value);
        }

        /// <summary>
        /// ADB 探测提示；空闲时为 null 而非空串——空串会让 Detail 行渲染一个空文本行，白占一行高度。
        /// </summary>
        public string? AdbDetectStatus
        {
            get => _adbDetectStatus;
            private set => this.RaiseAndSetIfChanged(ref _adbDetectStatus, value);
        }

        /// <summary>条件可见性依赖的参数键（null = 始终可见）</summary>
        public string? VisibleWhenKey => _visibleWhenKey;

        /// <summary>条件可见性：是否显示（由宿主行 VM 在依赖键值变化时重算）</summary>
        public bool IsVisible
        {
            get => _isVisible;
            private set => this.RaiseAndSetIfChanged(ref _isVisible, value);
        }

        /// <summary>
        /// 按依赖键当前值重算可见性（依赖键缺失或值未命中命中集合时隐藏；
        /// 未声明条件或未声明命中集合时恒显示）。不修改 Value，无递归风险。
        /// </summary>
        /// <param name="dependencyValue">VisibleWhenKey 对应编辑器的当前值（找不到为 null）</param>
        internal void RefreshVisibility(string? dependencyValue)
        {
            if (_visibleWhenKey is null || _visibleWhenValues is null)
            {
                IsVisible = true;
                return;
            }

            IsVisible = dependencyValue is not null && _visibleWhenValues.Contains(dependencyValue);
        }

        /// <summary>当前值文本（保存时全量回写到 Settings 字典）</summary>
        public string Value
        {
            get => _value;
            set
            {
                this.RaiseAndSetIfChanged(ref _value, value);
                // 数字编辑器与文本值同步（Kind = Integer 时控件绑 NumericValue）
                this.RaisePropertyChanged(nameof(NumericValue));
            }
        }

        /// <summary>
        /// 整数参数的数值视图（仅在 Kind = Integer 时由数字框绑定）。
        /// getter：不可解析时回退到下限（无下限则 0），保证控件总有合法初值；
        /// setter：取整后回写 <see cref="Value"/>，越界值由数字框 Min/Max 约束兜底。
        /// </summary>
        public double NumericValue
        {
            get => long.TryParse(Value, out long parsed) ? parsed : Min ?? 0d;
            set => Value = ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Choice 当前选中项（双向）：getter 依 Value 匹配选项实例；setter 将选中项 Value 落到持久化字符串。
        /// 选项即合法集，允许为空（未选择）。
        /// </summary>
        public ChoiceOption? SelectedOption
        {
            get => Options.FirstOrDefault(o => o.Value == Value);
            set => Value = value?.Value ?? string.Empty;
        }

        private void BrowseAdbPath()
        {
            Microsoft.Win32.OpenFileDialog dialog = new()
            {
                Title = LanguageManager.Instance["HSW_AdbBrowse"],
                Filter = "ADB executable|adb.exe|Executable files|*.exe",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (!string.IsNullOrWhiteSpace(Value) && File.Exists(Value))
            {
                dialog.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(Value));
            }

            if (dialog.ShowDialog() == true)
            {
                Value = dialog.FileName;
                AdbDetectStatus = null;
            }
        }

        private async Task DetectAdbPathAsync()
        {
            IsDetectingAdb = true;
            AdbDetectStatus = LanguageManager.Instance["HSW_AdbDetecting"];
            try
            {
                string? detected = await AdbExecutableLocator.DetectAsync();
                if (detected is not null)
                {
                    Value = detected;
                    AdbDetectStatus = LanguageManager.Instance["HSW_AdbDetected"];
                }
                else
                {
                    AdbDetectStatus = LanguageManager.Instance["HSW_AdbNotFound"];
                }
            }
            finally
            {
                IsDetectingAdb = false;
            }
        }

        /// <summary>校验当前值（Integer：可解析为整数且在 Min/Max 范围内；Text/Choice 恒通过）</summary>
        public bool Validate()
        {
            if (Kind != PropertyEditorKind.Integer)
            {
                // Text 与 Choice（选项即合法集）恒通过
                return true;
            }

            if (!long.TryParse(Value, out long parsed))
            {
                return false;
            }

            return (!Min.HasValue || parsed >= Min.Value)
                && (!Max.HasValue || parsed <= Max.Value);
        }
    }
}
