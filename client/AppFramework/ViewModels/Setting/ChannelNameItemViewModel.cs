using AppFramework.Core.Share.ViewModels;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单通道编辑行（硬件设置页采集器卡片内）：ChannelId + 本地化默认名 + 自定义名输入 + 显示单位输入。
    /// 自定义名留空 = 使用描述符默认本地化显示名；仅设备调试页优先显示，
    /// 硬件设置页通道摘要始终显示原始名称，避免误解。
    /// 显示单位为自由文本（仅影响呈现，数值仍由换算系数决定）；留空 = 运行时回退 DefaultUnit。
    /// </summary>
    public class ChannelNameItemViewModel : ViewModelBase
    {
        private string _customName;
        private string _unitText;

        public ChannelNameItemViewModel(string channelId, string defaultName, string customName, string? defaultUnit, string? unit)
        {
            ChannelId = channelId;
            DefaultName = defaultName;
            _customName = customName;
            DefaultUnit = defaultUnit;
            _unitText = unit ?? string.Empty;
        }

        /// <summary>通道 Id（描述符声明，只读）</summary>
        public string ChannelId { get; }

        /// <summary>描述符默认显示名（本地化，只读；即通道原始名称）</summary>
        public string DefaultName { get; }

        /// <summary>插件声明的默认显示单位（作单位输入框占位提示；无则为 null）</summary>
        public string? DefaultUnit { get; }

        /// <summary>自定义显示名（留空 = 使用默认名；仅设备调试页优先显示）</summary>
        public string CustomName
        {
            get => _customName;
            set
            {
                string newValue = value ?? string.Empty;
                if (newValue == _customName)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _customName, newValue);
            }
        }

        /// <summary>显示单位（自由文本，留空 = 回退插件默认单位；仅影响呈现）</summary>
        public string UnitText
        {
            get => _unitText;
            set
            {
                string newValue = value ?? string.Empty;
                if (newValue == _unitText)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _unitText, newValue);
            }
        }
    }
}
