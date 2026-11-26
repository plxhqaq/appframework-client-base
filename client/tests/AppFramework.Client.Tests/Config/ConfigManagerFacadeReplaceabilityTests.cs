using System.Reflection;
using AppFramework.Core.Config.Service;

namespace AppFramework.Client.Tests.Config;

/// <summary>
/// G1-7 先红：D2「ConfigManager 可替换门面」的结构性护栏（改造前应为红）。
///
/// 考察的是「静态门面契约」本身，而非配置读写行为（后者已由 ConfigManagerTests 覆盖）：
/// ① ConfigManager 仍实现 IConfigManager（既有事实，回归位）；
/// ② 静态 Instance 的<strong>返回类型必须是接口 IConfigManager</strong>，而非具体 ConfigManager——
///    这是可替换门面成立的前提（否则测试无法用替身顶替，调用面被钉死在具体类型上）；
/// ③ 存在 public static SetProvider(IConfigManager?) 接缝用于顶替/回落；
/// ④ 原有 public static Initialize(ConfigManager) DI 装配接缝保持不变（具体签名不能被破坏，
///    ConfigServiceCollectionExtensions 以 `new ConfigManager()` 具体实例喂它）。
///
/// 走反射按名断言：即便改造前 Instance 返回具体类型、SetProvider 尚不存在，本文件仍可编译，
/// 用例会以「运行时断言失败」的形式呈现红→绿（与 D2 LanguageManager 门面同一手法）。
/// </summary>
public sealed class ConfigManagerFacadeReplaceabilityTests
{
    private static readonly Type ManagerType = typeof(ConfigManager);

    private static PropertyInfo? InstanceProperty =>
        ManagerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);

    [Fact]
    public void ConfigManager_ImplementsIConfigManager()
    {
        Assert.True(
            typeof(IConfigManager).IsAssignableFrom(ManagerType),
            "ConfigManager 必须继续实现 IConfigManager（门面契约的落地类型）");
    }

    [Fact]
    public void Instance_ReturnsIConfigManager_NotConcreteType()
    {
        PropertyInfo? prop = InstanceProperty;
        Assert.NotNull(prop);
        Assert.Equal(
            typeof(IConfigManager),
            prop!.PropertyType);
    }

    [Fact]
    public void ConfigManager_HasPublicProviderInstallSeam()
    {
        MethodInfo? method = ManagerType.GetMethod("SetProvider", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);

        ParameterInfo[] parameters = method!.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(IConfigManager), parameters[0].ParameterType);
    }

    [Fact]
    public void Initialize_KeepsConcreteDiSeam()
    {
        MethodInfo? method = ManagerType.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);

        ParameterInfo[] parameters = method!.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(ConfigManager), parameters[0].ParameterType);
    }
}
