// ============================================================================
//  文件：ServoPressDebugItemViewModel.cs
//  说明：设备调试页「实时数据」卡片里的一格读数（标签 + 数值 + 单位 + 告警态）。
//        宿主把设备调试页做成卡片墙，每格读数是一张小卡片，本类即其 ViewModel：
//        · LabelKey 走资源键，语言切换时经 RefreshLabel 重新取词；
//        · SetValue 只在「值或告警态真的变了」时才发通知——调试页 200ms 刷新一轮，
//          12 格读数若每次都通知，绑定层会持续重排文本，CPU 白烧且画面轻微抖动。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>
    /// 调试页实时数据项：一格读数（标签资源键 + 数值 + 单位 + 告警高亮）。
    /// 数值与告警态由所属工位面板每 200ms 写入，仅在变化时通知界面。
    /// </summary>
    public sealed class ServoPressDebugItemViewModel : ViewModelBase
    {
        private string _value = "—";
        private string _unit = string.Empty;
        private bool _isAlert;

        /// <param name="labelKey">标签资源键（如 <c>SP_Fig_CurrentPressure</c>）</param>
        /// <param name="unit">单位（压力随工位配置变化，故由面板按刷新周期写入）</param>
        public ServoPressDebugItemViewModel(string labelKey, string unit = "")
        {
            LabelKey = labelKey;
            _unit = unit;
        }

        /// <summary>标签资源键</summary>
        public string LabelKey { get; }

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
            }
        }

        /// <summary>数值文本（不含单位）</summary>
        public string Value => _value;

        /// <summary>告警态（故障码非 0 时置真，界面以危险色高亮）</summary>
        public bool IsAlert => _isAlert;

        /// <summary>界面显示文本（有单位时拼在数值后）</summary>
        public string DisplayText => _unit.Length == 0 ? _value : $"{_value} {_unit}";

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
