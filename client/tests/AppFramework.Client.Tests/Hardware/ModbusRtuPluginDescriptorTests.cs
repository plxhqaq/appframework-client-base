// ============================================================================
//  文件：ModbusRtuPluginDescriptorTests.cs
//  说明：Modbus-RTU（RS485 串口）PLC 插件描述符护栏（实施计划 §8.2）。
//        描述符是设置页「PLC 连接参数」的唯一事实源：TypeId 错 → 配置里选不到该类型；
//        默认值错 → 新建 PLC 实例按错参数连现场（115200/偶校验是伺服压机口径）；
//        Choice 选项缺 → 下拉空、用户无法选回现场值。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Modbus.Plugins;

namespace AppFramework.Client.Tests.Hardware;

/// <summary><see cref="ModbusRtuPlcPlugin"/> 的描述符元数据断言。</summary>
public sealed class ModbusRtuPluginDescriptorTests
{
    private static ConnectionPropertyDescriptor Desc(string key) =>
        ModbusRtuPlcPlugin.Instance.ConnectionProperties.Single(property => property.Key == key);

    [Fact]
    public void DeviceType_IsDeclaredInHardwareDeviceTypes()
    {
        // 配置落库的 TypeId 字符串与插件常量同源；漏加常量会让「类型 → 插件」映射断链
        Assert.Equal("ModbusRtu", HardwareDeviceTypes.ModbusRtu);
        Assert.Equal(HardwareDeviceTypes.ModbusRtu, ModbusRtuPlcPlugin.Instance.TypeId);
        Assert.NotEqual(HardwareDeviceTypes.ModbusTcp, HardwareDeviceTypes.ModbusRtu);
    }

    [Fact]
    public void DisplayNameKey_IsLocalizedResourceKey()
    {
        Assert.Equal("HSW_PluginModbusRtu", ModbusRtuPlcPlugin.Instance.DisplayNameKey);
    }

    [Fact]
    public void Instance_IsSingleton()
    {
        Assert.Same(ModbusRtuPlcPlugin.Instance, ModbusRtuPlcPlugin.Instance);
    }

    [Fact]
    public void ConnectionProperties_DeclareFullSerialParameterSet()
    {
        // 端口/波特率/数据位/校验位/停止位 + 站号 + 超时 + RTS + 静默延时 + 心跳地址
        // + 字符串长度 / 32 位字序 / 字符串字节序（电阻模块条码定长读取需要）
        Assert.Equal(
            ["PortName", "BaudRate", "DataBits", "Parity", "StopBits", "Station",
             "ConnectTimeoutMs", "ReceiveTimeoutMs", "RtsEnable", "SleepTimeMs", "HeartbeatAddress",
             "StringLength", "DataFormat", "IsStringReverse"],
            ModbusRtuPlcPlugin.Instance.ConnectionProperties.Select(property => property.Key).ToArray());
    }

    [Theory]
    [InlineData("PortName", "COM1")]
    [InlineData("BaudRate", "115200")]   // 伺服压机现场固定档位
    [InlineData("DataBits", "8")]
    [InlineData("Parity", "Even")]       // 现场偶校验
    [InlineData("StopBits", "One")]
    [InlineData("Station", "1")]
    [InlineData("ConnectTimeoutMs", "1000")]
    [InlineData("ReceiveTimeoutMs", "5000")]
    [InlineData("RtsEnable", "false")]
    [InlineData("SleepTimeMs", "20")]
    [InlineData("HeartbeatAddress", "5376")]
    [InlineData("StringLength", "32")]
    [InlineData("DataFormat", "CDAB")]
    [InlineData("IsStringReverse", "false")]
    public void ConnectionProperties_CarryFieldDefaults(string key, string expectedDefault)
    {
        // 默认值即「新建 PLC 实例」的落库初值：与老程序 PLCUtils 初始化口径逐项一致
        Assert.Equal(expectedDefault, Desc(key).DefaultValue);
    }

    [Theory]
    [InlineData("BaudRate")]
    [InlineData("DataBits")]
    [InlineData("Parity")]
    [InlineData("StopBits")]
    [InlineData("RtsEnable")]
    public void ChoiceProperties_ProvideOptions(string key)
    {
        // ChoicesProvider 为 null 时设置页渲染成空下拉（静默降级，不报错）。
        // PortName 例外：选项来自 SerialPort.GetPortNames()，构建机无串口时为空列表，单独断言。
        ConnectionPropertyDescriptor descriptor = Desc(key);

        Assert.Equal(PropertyEditorKind.Choice, descriptor.Kind);
        Assert.NotNull(descriptor.ChoicesProvider);
        Assert.NotEmpty(descriptor.ChoicesProvider!());
    }

    [Theory]
    [InlineData("Station", 0, 255)]
    [InlineData("ConnectTimeoutMs", 100, 60000)]
    [InlineData("ReceiveTimeoutMs", 100, 60000)]
    [InlineData("SleepTimeMs", 0, 500)]
    public void IntegerProperties_DeclareRange(string key, double min, double max)
    {
        ConnectionPropertyDescriptor descriptor = Desc(key);

        Assert.Equal(PropertyEditorKind.Integer, descriptor.Kind);
        Assert.Equal(min, descriptor.Min);
        Assert.Equal(max, descriptor.Max);
    }

    [Fact]
    public void ChoiceOptions_ContainFieldValuesNeededOnSite()
    {
        Assert.Contains(Desc("BaudRate").ChoicesProvider!(), choice => choice.Value == "115200");
        Assert.Contains(Desc("DataBits").ChoicesProvider!(), choice => choice.Value == "8");
        Assert.Contains(Desc("Parity").ChoicesProvider!(), choice => choice.Value == "Even");
        Assert.Contains(Desc("StopBits").ChoicesProvider!(), choice => choice.Value == "One");
        Assert.Contains(Desc("RtsEnable").ChoicesProvider!(), choice => choice.Value == "false");
    }

    [Fact]
    public void PortNameChoices_AreEnumeratedAtRuntime()
    {
        // 串口名无法静态枚举：每次调用应返回本机当前串口（构建机可能为空，只断言可调用）
        IReadOnlyList<ChoiceOption> choices = Desc("PortName").ChoicesProvider!();

        Assert.Equal(PropertyEditorKind.Choice, Desc("PortName").Kind);
        Assert.NotNull(choices);
        Assert.All(choices, choice => Assert.Equal(choice.Value, choice.Display));
    }

    [Fact]
    public void EveryProperty_DeclaresDisplayNameKey()
    {
        // 缺 DisplayNameKey 的设置项在界面上只有裸键名/空白
        Assert.All(
            ModbusRtuPlcPlugin.Instance.ConnectionProperties,
            property => Assert.False(string.IsNullOrWhiteSpace(property.DisplayNameKey)));
    }
}
