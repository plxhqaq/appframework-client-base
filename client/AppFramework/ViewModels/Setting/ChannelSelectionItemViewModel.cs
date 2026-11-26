using AppFramework.Core.Share.ViewModels;
using AppFramework.Module;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>工位通道勾选项（勾选状态变更时通知宿主同步工位选定通道列表）。
    /// 实现 <see cref="IStationChannelSelection"/>（需求4）：模块工位设置面板无需认识宿主类型，
    /// 即可用同一实例渲染通道复选行。</summary>
    public class ChannelSelectionItemViewModel : ViewModelBase, IStationChannelSelection
    {
        private readonly HardwareSettingViewModel _host;
        private readonly StationSettingItemViewModel _station;
        private bool _isSelected;

        public ChannelSelectionItemViewModel(HardwareSettingViewModel host, StationSettingItemViewModel station,
            string id, string displayName, bool isSelected)
        {
            _host = host;
            _station = station;
            Id = id;
            DisplayName = displayName;
            _isSelected = isSelected;
        }

        /// <summary>通道 Id（持久化值）</summary>
        public string Id { get; }

        /// <summary>本地化显示名</summary>
        public string DisplayName { get; }

        /// <summary>是否勾选（变更时通知宿主按列表顺序重建工位选定通道列表）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (value == _isSelected)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _isSelected, value);
                _host.OnStationChannelSelectionChanged(_station);
            }
        }
    }
}
