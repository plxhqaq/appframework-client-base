// ============================================================================
//  文件：TemplateStationDebugPanelViewModel.cs
//  说明：设备调试工位卡片 ViewModel 样例（实现宿主契约 IDeviceDebugStationPanel）。
//        重构后设备调试形态为「宿主单页 + 模块贡献整张工位卡片」：宿主统一页按工位
//        回调描述符 CreateDeviceDebugPanel 得到本卡片 VM，交隐式 DataTemplate 渲染，
//        并经接口多态驱动 RefreshRealtime/RefreshTexts/InitializeAsync。参照样板
//        AppFramework.Module.TorqueTest.UI\ViewModels\StationDebugPanelViewModel。
// ============================================================================

using AppFramework.Core.Share.ViewModels;

namespace AppFramework.Module.Template.UI.ViewModels
{
    /// <summary>
    /// 模板设备调试工位卡片 ViewModel（样例骨架）。
    /// </summary>
    public sealed class TemplateStationDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
    {
        public TemplateStationDebugPanelViewModel(string stationName, int stationNumber)
        {
            StationName = stationName;
            StationNumber = stationNumber;
        }

        /// <inheritdoc />
        public string StationName { get; }

        /// <inheritdoc />
        public int StationNumber { get; }

        /// <summary>TODO: 暴露本模块工位的实时数据/通道参数/PLC 操作等到界面属性与命令。</summary>

        /// <inheritdoc />
        /// <remarks>宿主 200ms 定时调用；样例空实现。</remarks>
        public void RefreshRealtime()
        {
        }

        /// <inheritdoc />
        /// <remarks>语言切换时调用；样例空实现。</remarks>
        public void RefreshTexts()
        {
        }

        /// <inheritdoc />
        /// <remarks>卡片首帧异步初始化（如 PLC 状态读取）；样例无操作。</remarks>
        public Task InitializeAsync() => Task.CompletedTask;
    }
}
