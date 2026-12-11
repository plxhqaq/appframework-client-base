// ============================================================================
//  文件：HardwarePlugins.cs
//  说明：硬件插件集中清单（采集器/PLC/扫码枪/仪器/伺服压机/安卓设备六类），组合根职责，故置于宿主。
//        新增硬件类型时在对应数组追加一项即可；DI 注册、硬件引导服务与设置页
//        共用本清单，替代分散在各调用点的内联插件数组。
//  依赖：引用具体硬件插件项目（FY072/Modbus/Scan.*/TH9110）——仅宿主（组合根）
//        持有，编排层与模块只依赖硬件抽象层。
//  分支裁剪（需求3）：安装器 family 编译期不引用其它分支的硬件插件工程，
//        相关 using 与数组项用 BRANCH_* 条件编译包裹；被裁掉的分支数组为空（不报错）。
// ============================================================================

#if BRANCH_FULL || BRANCH_TORQUE
using AppFramework.Hardware.DataAcquisition.C2A4.Plugins;
using AppFramework.Hardware.DataAcquisition.FY072.Plugins;
#endif
#if BRANCH_FULL || BRANCH_TORQUE || BRANCH_SERVOPRESS || BRANCH_MOTOR || BRANCH_RESISTANCE
using AppFramework.Hardware.PLC.Modbus.Plugins;
#endif
#if BRANCH_FULL || BRANCH_HIPOT
using AppFramework.Hardware.Instrument.TH9110;
#endif
// Android 契约在 AppFramework.Hardware（全分支可用）；ADB 实现仅在 full/motor 引用，
// 列表里的插件项由下方 #if 控制，非 motor 家族得到空清单。
using AppFramework.Hardware.Android;
#if BRANCH_FULL || BRANCH_RESISTANCE
using AppFramework.Hardware.Instrument.Keithley2602;
using AppFramework.Hardware.Instrument.LcrSerial;
using AppFramework.Hardware.Instrument.TH2518A30;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Hardware.PLC.Keyence.Plugins;
#endif
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Hardware.Scan.Ethernet.Plugins;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.Hardware.Scan.Serial.Plugins;
using AppFramework.Hardware.Scan.Usb.Plugins;

namespace AppFramework.Composition
{
    /// <summary>
    /// 硬件插件集中清单（静态）。数组顺序即设置页类型下拉顺序；
    /// 同一插件可提供多个描述符实例（如网口扫码枪的客户端/服务器两种角色）。
    /// </summary>
    public static class HardwarePlugins
    {
        /// <summary>采集器插件清单（hipot 分支无采集器，编译期裁剪为空）</summary>
        public static IReadOnlyList<ICollectorPluginDescriptor> CollectorPlugins { get; } =
        [
#if BRANCH_FULL || BRANCH_TORQUE
            Fy072CollectorPlugin.Instance,
            C2A4CollectorPlugin.Instance
#endif
        ];

        /// <summary>PLC 插件清单（hipot 分支无 PLC，编译期裁剪为空；servopress 仅串口 RTU）</summary>
        public static IReadOnlyList<IPlcPluginDescriptor> PlcPlugins { get; } =
        [
#if BRANCH_FULL || BRANCH_TORQUE || BRANCH_MOTOR || BRANCH_RESISTANCE
            ModbusTcpPlcPlugin.Instance,
#endif
#if BRANCH_FULL || BRANCH_TORQUE || BRANCH_SERVOPRESS || BRANCH_RESISTANCE
            ModbusRtuPlcPlugin.Instance,
#endif
#if BRANCH_FULL || BRANCH_RESISTANCE
            KeyenceMcPlcPlugin.Instance
#endif
        ];

        /// <summary>扫码枪插件清单</summary>
        public static IReadOnlyList<IScanPluginDescriptor> ScanPlugins { get; } =
        [
            SerialScanPlugin.Instance,
            EthernetScanPlugin.ClientInstance,
            EthernetScanPlugin.ServerInstance,
            UsbScanPlugin.Instance
        ];

        /// <summary>仪器插件清单（torque 分支无仪器，编译期裁剪为空）</summary>
        public static IReadOnlyList<IInstrumentPluginDescriptor> InstrumentPlugins { get; } =
        [
#if BRANCH_FULL || BRANCH_HIPOT
            Th9110Plugin.Instance,
#endif
#if BRANCH_FULL || BRANCH_RESISTANCE
            Th2518A30Plugin.Instance,
            Keithley2602Plugin.Instance,
            Th2690Plugin.Instance,
            LcrSerialPlugin.Instance
#endif
        ];

        /// <summary>安卓设备插件清单（full/motor 分支启用）</summary>
        public static IReadOnlyList<IAndroidDevicePluginDescriptor> AndroidDevicePlugins { get; } =
        [
#if BRANCH_FULL || BRANCH_MOTOR
            AdbAndroidPlugin.Instance
#endif
        ];

        /// <summary>伺服压机插件清单（hipot/torque 分支无压机，编译期裁剪为空）</summary>
        public static IReadOnlyList<IServoPressPluginDescriptor> ServoPressPlugins { get; } =
        [
#if BRANCH_FULL || BRANCH_SERVOPRESS
            XinjeHpfServoPressPlugin.Instance
#endif
        ];
    }
}
