// ============================================================================
//  文件：ServoPressDebugItemViewModel.cs
//  说明：设备调试页「实时数据」卡片里的一格读数（标签 + 数值 + 单位 + 告警态）。
//        宿主把设备调试页做成卡片墙，每格读数是一张小卡片，本类即其 ViewModel：
//        · LabelKey 走资源键，语言切换时经 RefreshLabel 重新取词；
//        · SetValue 只在「值或告警态真的变了」时才发通知——调试页 200ms 刷新一轮，
//          10 格读数若每次都通知，绑定层会持续重排文本，CPU 白烧且画面轻微抖动；
//        · 个别读数（光栅脉冲）支持点击切换显示模式：EnableTap 注册回调后
//          TapCommand 非空，ToolTip 用 HintText 提示可切换。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>
    /// 调试页实时数据项：一格读数（标签资源键 + 数值 + 单位 + 告警高亮，可选点击切换）。
    /// 数值与告警态由所属工位面板每 200ms 写入，仅在变化时通知界面。
    /// </summary>
    public sealed class ServoPressDebugItemViewModel : ViewModelBase
    {
        private string _value = "—";
        private string _unit = string.Empty;
        private string _hintText = string.Empty;
        private bool _isAlert;
        private ReactiveCommand<RxVoid, RxVoid>? _tapCommand;
        private Action? _onTapped;

        /// <param name="labelKey">标签资源键（如 <c>SP_Fig_CurrentPressure</c>）</param>
        /// <param name="unit">单位（压力随工位配置变化，故由面板按刷新周期写入）</param>
        public ServoPressDebugItemViewModel(string labelKey, string unit = "")
        {
            LabelKey = labelKey;
            _unit = unit;
        }

        /// <summary>标签资源键</summary>
        public string LabelKey { get; }

        /// <summary>读数格所在网格行（面板创建时按行主序写入，界面 ItemContainerStyle 消费）</summary>
        public int LayoutRow { get; set; }

        /// <summary>读数格所在网格列（末列加宽，故障码/历史故障占最右列）</summary>
        public int LayoutColumn { get; set; }

        /// <summary>本地化标签（语言切换后由 <see cref="RefreshLabel"/> 重新取词）</summary>
        public string Label => LanguageManager.Instance[LabelKey];

        /// <summary>单位（空 = 不显示单位）</summary>
        public string Unit
        {
            get => _unit;
            set
            {
                this.RaiseAndSetIfChanged(ref _unit, value ?? string.Empty);
                this.RaisePropertyChanged(nameof(DisplayText));
                this.RaisePropertyChanged(nameof(ToolTipText));
            }
        }

        /// <summary>数值文本（不含单位）</summary>
        public string Value => _value;

        /// <summary>告警态（故障码非 0 时置真，界面以危险色高亮）</summary>
        public bool IsAlert => _isAlert;

        /// <summary>界面显示文本（有单位时拼在数值后）</summary>
        public string DisplayText => _unit.Length == 0 ? _value : $"{_value} {_unit}";

        /// <summary>悬浮提示（可切换项 = 数值 + 切换提示；普通项 = 数值文本）</summary>
        public string ToolTipText => _hintText.Length == 0 ? DisplayText : $"{DisplayText}（{_hintText}）";

        /// <summary>点击切换命令（未注册回调的普通读数项为 null，绑定后点击无效）</summary>
        public ReactiveCommand<RxVoid, RxVoid>? TapCommand => _tapCommand;

        /// <summary>
        /// 注册点击切换回调（如光栅脉冲的 mm/脉冲切换）；重复注册只换回调，命令实例不变。
        /// </summary>
        public void EnableTap(Action onTapped)
        {
            _onTapped = onTapped;
            _tapCommand ??= ReactiveCommand.Create(() => _onTapped?.Invoke());
            this.RaisePropertyChanged(nameof(TapCommand));
        }

        /// <summary>写入切换提示文本（空 = 清除提示）</summary>
        public void SetHint(string hint)
        {
            string newHint = hint ?? string.Empty;
            if (string.Equals(_hintText, newHint, StringComparison.Ordinal))
            {
                return;
            }

            _hintText = newHint;
            this.RaisePropertyChanged(nameof(ToolTipText));
        }

        /// <summary>
        /// 写入新读数：值或告警态变化时才发通知（200ms 刷新下的空转保护）。
        /// </summary>
        /// <param name="value">新数值文本</param>
        /// <param name="isAlert">是否告警高亮</param>
        public void SetValue(string value, bool isAlert = false)
        {
            string newValue = value ?? string.Empty;
            bool valueChanged = !string.Equals(_value, newValue, StringComparison.Ordinal);
            bool alertChanged = _isAlert != isAlert;

            if (!valueChanged && !alertChanged)
            {
                return;
            }

            if (valueChanged)
            {
                _value = newValue;
                this.RaisePropertyChanged(nameof(Value));
                this.RaisePropertyChanged(nameof(DisplayText));
                this.RaisePropertyChanged(nameof(ToolTipText));
            }

            if (alertChanged)
            {
                _isAlert = isAlert;
                this.RaisePropertyChanged(nameof(IsAlert));
            }
        }

        /// <summary>语言切换后重新取词（标签直接由 LanguageManager 索引器取，此处只触发重读）</summary>
        public void RefreshLabel() => this.RaisePropertyChanged(nameof(Label));
    }
}
