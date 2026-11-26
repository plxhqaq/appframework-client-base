// ============================================================================
//  文件：IDeviceDebugStationPanel.cs
//  说明：设备调试工位卡片契约。宿主统一「设备调试」页只负责枚举全部工位、
//        聚合卡片、驱动定时刷新与权限门控；每张工位卡片的 UI/VM 由其所属测试
//        模块贡献（整张卡片，含实时数据/通道参数/工位操作）。宿主据此接口多态
//        驱动模块贡献的卡片，不解释卡片内部。
// ============================================================================

namespace AppFramework.Module
{
    /// <summary>
    /// 设备调试工位卡片契约：由测试模块实现（通常为其工位卡片 ViewModel），
    /// 经 <see cref="ITestModuleDescriptor.CreateDeviceDebugPanel"/> 交宿主统一页聚合渲染。
    /// 宿主只调用本接口的刷新/初始化成员，卡片内部数据绑定与命令由模块自持。
    /// </summary>
    public interface IDeviceDebugStationPanel
    {
        /// <summary>工位名称（全局唯一）</summary>
        string StationName { get; }

        /// <summary>工位序号（宿主按此升序排列卡片，1# 左上角）</summary>
        int StationNumber { get; }

        /// <summary>实时数据刷新：宿主 200ms 定时调用</summary>
        void RefreshRealtime();

        /// <summary>文本刷新：语言切换时调用（PLC 按钮文本等）</summary>
        void RefreshTexts();

        /// <summary>卡片首帧初始化（如 PLC 状态异步读取）；可空实现。</summary>
        Task InitializeAsync();
    }
}
