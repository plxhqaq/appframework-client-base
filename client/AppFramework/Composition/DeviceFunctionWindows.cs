// ============================================================================
//  文件：DeviceFunctionWindows.cs
//  说明：设备功能窗口描述符集中清单（组合根职责，置于宿主，与 TestModules/HardwarePlugins 同构）。
//        新增硬件功能页时在对应数组追加一项：类别默认页（TypeId=null）+ 可选按 TypeId 精确覆盖页。
//        App.xaml.cs 据此注册 IDeviceFunctionWindowRegistry 并合并各页隐式 DataTemplate 字典。
//  依赖：引用各 .UI 工程（Scan/采集/PLC/FY072/TH9110）——仅宿主（组合根）持有。
//  分支裁剪（需求3）：非本分支的 .UI 工程编译期不引用，对应 using/数组项用 BRANCH_* 包裹。
// ============================================================================

#if BRANCH_FULL || BRANCH_TORQUE
using AppFramework.Hardware.DataAcquisition.C2A4.UI;
using AppFramework.Hardware.DataAcquisition.FY072.UI;
using AppFramework.Hardware.DataAcquisition.UI;
#endif
#if BRANCH_FULL || BRANCH_TORQUE || BRANCH_SERVOPRESS || BRANCH_RESISTANCE || BRANCH_MOTOR
using AppFramework.Hardware.PLC.UI;
#endif
#if BRANCH_FULL || BRANCH_HIPOT
using AppFramework.Hardware.Instrument.TH9110.UI;
#endif
#if BRANCH_FULL || BRANCH_RESISTANCE
using AppFramework.Hardware.Instrument.TH2518A30.UI;
using AppFramework.Hardware.Instrument.TH2690.UI;
using AppFramework.Hardware.Instrument.Keithley2602.UI;
using AppFramework.Hardware.Instrument.LcrSerial.UI;
#endif
#if BRANCH_FULL || BRANCH_SERVOPRESS
using AppFramework.Module.ServoPress.UI;
#endif
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Scan.UI;

namespace AppFramework.Composition
{
    /// <summary>
    /// 宿主装载的全部设备功能窗口描述符（静态清单）。注册表解析时精确 (Category,TypeId) 优先、
    /// 回落类别默认 (Category,null)。
    /// </summary>
    public static class DeviceFunctionWindows
    {
        /// <summary>集中清单（新增功能页时在末尾追加一项）</summary>
        public static IReadOnlyList<IDeviceFunctionWindowDescriptor> All { get; } =
        [
            ScanDeviceWindowDescriptor.Instance,
#if BRANCH_FULL || BRANCH_MOTOR
            // Android 设备 ADB 命令页：使用卡片对应的设备实例，由设备层限定序列号并串行执行。
            AndroidDeviceFunctionWindowDescriptor.Instance,
#endif
#if BRANCH_FULL || BRANCH_TORQUE
            CollectorDeviceWindowDescriptor.Instance,
            // 按 TypeId 精确覆盖：FY072 采集盒自定义页（优先于采集器默认页）
            Fy072DeviceWindowDescriptor.Instance,
            // 按 TypeId 精确覆盖：C2A4 采集卡自定义页（优先于采集器默认页）
            C2A4DeviceWindowDescriptor.Instance,
#endif
#if BRANCH_FULL || BRANCH_TORQUE || BRANCH_SERVOPRESS || BRANCH_RESISTANCE || BRANCH_MOTOR
            // PLC 功能页：Modbus（TCP/RTU）与 Keyence MC 参数/寄存器调试
            PlcDeviceWindowDescriptor.Instance,
#endif
#if BRANCH_FULL || BRANCH_SERVOPRESS
            // 伺服压机功能页：动态读写本压机声明地址表（走压机专用 IServoPressTransport）
            ServoPressDeviceWindowDescriptor.Instance,
#endif
#if BRANCH_FULL || BRANCH_HIPOT
            // 按 (Category=Instrument, TypeId=TH9110) 精确页：仪器参数查询
            Th9110DeviceWindowDescriptor.Instance,
#endif
#if BRANCH_FULL || BRANCH_RESISTANCE
            // 按 (Category=Instrument, TypeId=TH2518A30) 精确页：自由命令控制台
            Th2518A30DeviceWindowDescriptor.Instance,
            Keithley2602DeviceWindowDescriptor.Instance,
            Th2690DeviceWindowDescriptor.Instance,
            LcrSerialDeviceWindowDescriptor.Instance,
#endif
        ];
    }
}
