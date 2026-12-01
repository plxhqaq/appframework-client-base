// ============================================================================
//  文件：StationSettingsPanel.cs
//  说明：需求4（工位设置下沉模块）契约面。四个类型放在同一文件，因为它们只服务于
//        一个场景——宿主硬件设置页把「每工位硬件绑定 + 图表外观」渲染权交给模块，
//        模块返回自己的面板，面板用宿主提供的硬件绑定渲染通用行，专属参数自行渲染。
//
//  分工：
//    · IStationChannelSelection —— 通道勾选项最小契约。宿主既有
//      ChannelSelectionItemViewModel 已实现，模块面板无需认识宿主类型即可渲染复选通道；
//    · IStationHardwareBinding —— 宿主工位行对模块暴露的只读+可写绑定面
//      （与宿主默认模板绑定的成员一一对应，模块可直接复用同一份模板）；
//    · IStationSettingsPanel  —— 模块面板契约（载入/写回/校验）；
//    · StationSettingsPanelDescriptor —— 面板 View/ViewModel 类型描述符（供宿主预判）。
//
//  回归保证：旧模块不实现本面（DIM 默认 null）→ 宿主回退默认硬件绑定面板，
//  UI 与改造前完全一致；工位配置里 ModuleSectionJson 为空也不影响任何既有字段。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Module
{
    /// <summary>
    /// 工位通道勾选项最小契约（由宿主 <c>ChannelSelectionItemViewModel</c> 实现）。
    /// 模块面板只需按此渲染复选框列表，勾选变更由宿主侧联动重建工位选定通道（有序）。
    /// </summary>
    public interface IStationChannelSelection
    {
        /// <summary>通道 Id（持久化值）</summary>
        string Id { get; }

        /// <summary>本地化显示名</summary>
        string DisplayName { get; }

        /// <summary>是否勾选（双向绑定；变更时宿主按列表顺序重建工位选定通道列表）</summary>
        bool IsSelected { get; set; }
    }

    /// <summary>
    /// 宿主工位行的硬件绑定面（需求4）：模块面板通过它读写采集器/通道/PLC/扫码枪/仪器引用
    /// 与图表外观，无需依赖宿主 ViewModel 类型。
    ///
    /// 成员与宿主共享模板 <c>StationHardwareBindingTemplate</c> 的绑定路径一一对应，
    /// 因此模块面板只要把本接口实例交给该模板渲染，即可获得与改造前完全一致的硬件设置行；
    /// 行显隐（<c>ShowsXxx</c>）仍由宿主按模块能力声明驱动，模块面板不得自行改写。
    /// </summary>
    public interface IStationHardwareBinding
    {
        /// <summary>本工位归属模块 Id</summary>
        string ModuleId { get; }

        /// <summary>工位名称（全局唯一，作为状态机名称）</summary>
        string StationName { get; }

        /// <summary>引用的数据采集器名称（下拉选择；变更时宿主重建通道勾选列表）</summary>
        string CollectorName { get; set; }

        /// <summary>可勾选的数据通道列表（随引用采集器的描述符重建；勾选状态即工位选定通道）</summary>
        IReadOnlyList<IStationChannelSelection> ChannelSelections { get; }

        /// <summary>引用的 PLC 连接名称（下拉选择）</summary>
        string PlcName { get; set; }

        /// <summary>PLC 地址工位号（0 = 跟随界面工位序号）</summary>
        int PlcStationNumber { get; set; }

        /// <summary>绑定的扫码枪实例名（空 = 未绑定）</summary>
        string ScannerName { get; set; }

        /// <summary>工位绑定的仪器实例名（空/无效 = 回退第一个允许的仪器实例）</summary>
        string InstrumentName { get; set; }

        /// <summary>工位显式绑定的 Android 设备实例名（空 = 未绑定；无效引用清空，不自动选择首台）</summary>
        string AndroidDeviceName { get; set; }

        /// <summary>
        /// 工位绑定的伺服压机实例名（空 = 未绑定，运行时回退 <see cref="PlcName"/> 指向的 RTU 客户端，
        /// 保证改造前只填了 PLC 的旧配置升级后仍可运行）。
        /// </summary>
        string ServoPressName { get; set; }

        /// <summary>可选的采集器名称列表（按本工位模块能力过滤）</summary>
        IReadOnlyList<string> AvailableCollectors { get; }

        /// <summary>可选的 PLC 名称列表（按本工位模块能力过滤）</summary>
        IReadOnlyList<string> AvailablePlcs { get; }

        /// <summary>可选的扫码枪名称列表（首项空串表示未绑定）</summary>
        IReadOnlyList<string> AvailableScanners { get; }

        /// <summary>可选的仪器名称列表（按本工位模块能力过滤）</summary>
        IReadOnlyList<string> AvailableInstruments { get; }

        /// <summary>可选的 Android 设备名称列表（仅 Android 模块显示；按模块显式类型白名单过滤）</summary>
        IReadOnlyList<string> AvailableAndroidDevices { get; }

        /// <summary>可选的伺服压机名称列表（按本工位模块能力过滤）</summary>
        IReadOnlyList<string> AvailableServoPresses { get; }

        /// <summary>是否显示采集器选择行（模块能力声明驱动）</summary>
        bool ShowsCollector { get; }

        /// <summary>是否显示数据通道勾选行</summary>
        bool ShowsChannels { get; }

        /// <summary>是否显示 PLC 选择行</summary>
        bool ShowsPlc { get; }

        /// <summary>是否显示扫码枪选择行</summary>
        bool ShowsScanner { get; }

        /// <summary>是否显示仪器绑定行</summary>
        bool ShowsInstrument { get; }

        /// <summary>是否显示 Android 设备绑定行（仅模块显式声明非空类型白名单时显示）</summary>
        bool ShowsAndroidDevice { get; }

        /// <summary>是否显示伺服压机选择行（模块能力声明驱动）</summary>
        bool ShowsServoPress { get; }

        /// <summary>是否显示图表外观配置区（模块无数据源时不显示）</summary>
        bool ShowsChart { get; }

        /// <summary>图表总标题（空 = 使用界面语言默认值）</summary>
        string ChartTitle { get; set; }

        /// <summary>图表 X 轴标题（空 = 使用界面语言默认值）</summary>
        string ChartXAxisTitle { get; set; }

        /// <summary>图表 Y 轴标题（空 = 使用界面语言默认值）</summary>
        string ChartYAxisTitle { get; set; }

        /// <summary>无曲线数据时图表默认 X 轴最小值</summary>
        double DefaultXMin { get; set; }

        /// <summary>无曲线数据时图表默认 X 轴最大值</summary>
        double DefaultXMax { get; set; }

        /// <summary>无曲线数据时图表默认 Y 轴最小值</summary>
        double DefaultYMin { get; set; }

        /// <summary>无曲线数据时图表默认 Y 轴最大值</summary>
        double DefaultYMax { get; set; }

        /// <summary>图表字体大小</summary>
        double ChartFontSize { get; set; }
    }

    /// <summary>
    /// 模块工位设置面板契约（需求4）。宿主在硬件设置页按工位绑定模块创建面板并调用
    /// <see cref="Load"/>；保存时调用 <see cref="WriteTo"/> 取回改写后的工位配置。
    ///
    /// 约定：
    ///  · 面板只改「模块专属」部分（一般序列化进 <see cref="StationHardwareConfig.ModuleSectionJson"/>），
    ///    通用硬件绑定由 <see cref="IStationHardwareBinding"/> 直接落宿主属性；
    ///  · <see cref="WriteTo"/> 必须原样保留不认识的目标字段（宿主其它段写入依赖它）；
    ///  · <see cref="Validate"/> 返回的错误文案由宿主聚合后阻断保存。
    /// </summary>
    public interface IStationSettingsPanel
    {
        /// <summary>
        /// 载入工位配置：<paramref name="config"/> 提供模块专属段（可为默认实例），
        /// <paramref name="hardware"/> 为宿主硬件绑定面，<paramref name="changed"/> 供面板标脏。
        /// </summary>
        void Load(StationHardwareConfig config, IStationHardwareBinding hardware, Action changed);

        /// <summary>把面板编辑结果写回工位配置（返回同一实例或改写后的副本）。</summary>
        StationHardwareConfig WriteTo(StationHardwareConfig target);

        /// <summary>校验面板字段；返回空 = 通过（默认实现 = 无约束，旧面板零改动）。</summary>
        IReadOnlyList<string> Validate() => [];
    }

    /// <summary>
    /// 模块工位设置面板描述符（需求4）：声明面板的 View 与 ViewModel 类型。
    /// 宿主以 <see cref="IModuleUiContribution.CreateStationSettingsPanel"/> 取实例渲染，
    /// 本描述符供 UI 侧预判/诊断使用（null = 该模块不贡献面板）。
    /// </summary>
    /// <param name="ViewType">面板 View 类型</param>
    /// <param name="ViewModelType">面板 ViewModel 类型（应实现 <see cref="IStationSettingsPanel"/>）</param>
    public sealed record StationSettingsPanelDescriptor(Type ViewType, Type ViewModelType);
}
