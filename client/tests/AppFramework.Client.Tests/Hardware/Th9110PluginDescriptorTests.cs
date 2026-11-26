using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument.TH9110;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// TH9110 插件描述符元数据护栏（配对修复：设置页串口/网口参数组不显隐 + 模式选项未汉化）。
///
/// 为什么值得测：VisibleWhenValues 以「值拷贝」方式在单例初始化时捕获静态字段——
/// 静态字段声明顺序在 Instance 之后时拿到 null，条件显隐静默退化为「全部恒可见」，
/// 且退化发生在类型初始化期、运行期无任何异常，单靠肉眼审查设置页极易漏掉。
/// 这里直接断言描述符快照的契约（串口组只在 Com 显示、网口组只在 Tcp 显示、
/// Mode 选项带本地化键），把该初始化顺序陷阱锁死在测试层。
/// </summary>
public sealed class Th9110PluginDescriptorTests
{
    private static ConnectionPropertyDescriptor Desc(string key) =>
        Th9110Plugin.Instance.ConnectionProperties.Single(p => p.Key == key);

    // ---- 条件显隐快照：串口组 / 网口组 ----

    [Theory]
    [InlineData("PortName")]
    [InlineData("BaudRate")]
    [InlineData("DataBits")]
    [InlineData("StopBits")]
    [InlineData("Parity")]
    [InlineData("FlowControl")]
    public void SerialGroupProperty_VisibleOnlyInComMode(string key)
    {
        ConnectionPropertyDescriptor d = Desc(key);

        Assert.Equal("Mode", d.VisibleWhenKey);
        // 复现点：静态字段初始化顺序错误时这里拿到 null，显隐整体失效
        Assert.NotNull(d.VisibleWhenValues);
        Assert.Contains("Com", d.VisibleWhenValues);
        Assert.DoesNotContain("Tcp", d.VisibleWhenValues);
    }

    [Theory]
    [InlineData("IpAddress")]
    [InlineData("TcpPort")]
    public void TcpGroupProperty_VisibleOnlyInTcpMode(string key)
    {
        ConnectionPropertyDescriptor d = Desc(key);

        Assert.Equal("Mode", d.VisibleWhenKey);
        Assert.NotNull(d.VisibleWhenValues);
        Assert.Contains("Tcp", d.VisibleWhenValues);
        Assert.DoesNotContain("Com", d.VisibleWhenValues);
    }

    [Fact]
    public void ModeAndAutoBusProperties_AlwaysVisible()
    {
        Assert.Null(Desc("Mode").VisibleWhenKey);
        Assert.Null(Desc("AutoSetBusTrigger").VisibleWhenKey);
    }

    // ---- Mode 选项汉化：落库值不变，展示名经资源键本地化 ----

    [Fact]
    public void ModeChoices_CarryLocalizationKeys_AndPersistedValuesUnchanged()
    {
        ConnectionPropertyDescriptor mode = Desc("Mode");
        IReadOnlyList<ChoiceOption> choices = mode.ChoicesProvider!();

        ChoiceOption com = Assert.Single(choices, c => c.Value == "Com");
        ChoiceOption tcp = Assert.Single(choices, c => c.Value == "Tcp");

        // DisplayKey 缺失 = 下拉永远显示英文裸值（本次修复点）
        Assert.Equal("HSW_Th9110ModeCom", com.DisplayKey);
        Assert.Equal("HSW_Th9110ModeTcp", tcp.DisplayKey);

        // 兜底展示名保留（资源缺键时不空白）
        Assert.Equal("Com", com.Display);
        Assert.Equal("Tcp", tcp.Display);
    }
}
