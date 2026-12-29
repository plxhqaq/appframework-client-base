// ============================================================================
//  文件：ServoPressIoLampViewModel.cs
//  说明：设备调试页「IO 监控」卡片的一个端子状态灯（端子号 + 功能描述 + 亮灭）。
//        输入取快照 U5-15 物理输入位（SI1..SI12，描述按 P5 出厂功能映射预设），
//        输出取 U5-16 物理输出位（SO1..SO8，无预设描述）——老程序 IO 状态页只监控
//        输入，此处输入输出都监控；灯样式复用框架通用控件 AppFramework.UI.IoIndicator。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.Module.ServoPress.UI.ViewModels
{
    /// <summary>IO 监控状态灯：端子号固定为 SI/SO 编号（不本地化），描述按资源键取词，亮灭随快照刷新。</summary>
    public sealed class ServoPressIoLampViewModel : ViewModelBase
    {
        private readonly string? _descriptionKey;
        private bool _isOn;

        public ServoPressIoLampViewModel(string terminalLabel, string? descriptionKey = null)
        {
            TerminalLabel = terminalLabel;
            _descriptionKey = descriptionKey;
        }

        /// <summary>端子号文本（如 SI1 / SO8）</summary>
        public string TerminalLabel { get; }

        /// <summary>功能描述（如「伺服使能」）；输出端子无预设时为 null，灯控件自动塌陷描述行。</summary>
        public string? Description => _descriptionKey == null ? null : LanguageManager.Instance[_descriptionKey];

        /// <summary>是否得电（点亮）</summary>
        public bool IsOn
        {
            get => _isOn;
            private set => this.RaiseAndSetIfChanged(ref _isOn, value);
        }

        /// <summary>写入亮灭状态（仅在变化时通知）</summary>
        public void SetOn(bool isOn) => IsOn = isOn;

        /// <summary>语言切换后重取描述词。</summary>
        public void RefreshText() => this.RaisePropertyChanged(nameof(Description));
    }
}
