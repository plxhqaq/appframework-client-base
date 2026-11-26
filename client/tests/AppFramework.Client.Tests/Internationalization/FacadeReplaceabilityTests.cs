// ============================================================================
//  文件：FacadeReplaceabilityTests.cs
//  说明：D2（G7-4）静态单例分层——LanguageManager 门面可替换性的结构护栏。
//        目标形态：仿已就位的 AppLogger（内部 _instance: IAppLogger + Initialize 接缝），
//        给 LanguageManager 引入 ILanguageProvider 接口，把静态 Instance 改为
//        "默认真实实例、可由组合根/单测通过 SetProvider 替换"的门面，
//        使单测能注入 FakeLanguageProvider 捕获本地化取值，而不必改 1052 个调用点。
//        本用例以「按类型名/成员名反射」断言形状，改造前红、改造后绿（G1-7）。
// ============================================================================

using System.Reflection;
using AppFramework.Core.Internationalization;

namespace AppFramework.Client.Tests.Internationalization;

/// <summary>
/// 断言 <see cref="LanguageManager"/> 已具备可替换的语言门面：存在 <c>ILanguageProvider</c>
/// 契约、<c>Instance</c> 以该契约对外暴露、且有公共安装接缝（<c>SetProvider</c>）。
/// 纯反射，不触硬件/UI，改造前红、改造后绿。
/// </summary>
public sealed class FacadeReplaceabilityTests
{
    private const string ProviderTypeName = "AppFramework.Core.Internationalization.ILanguageProvider";

    [Fact]
    public void LanguageManager_Assembly_ExposesILanguageProvider()
    {
        Type? provider = typeof(LanguageManager).Assembly.GetType(ProviderTypeName, throwOnError: false);
        Assert.NotNull(provider);
        Assert.True(provider!.IsInterface, "ILanguageProvider 应为接口");
    }

    [Fact]
    public void LanguageManager_ImplementsILanguageProvider()
    {
        Type? provider = typeof(LanguageManager).Assembly.GetType(ProviderTypeName, throwOnError: false);
        Assert.NotNull(provider);
        Assert.True(provider!.IsAssignableFrom(typeof(LanguageManager)),
            "LanguageManager 须实现 ILanguageProvider");
    }

    [Fact]
    public void Instance_ReturnsILanguageProvider_NotConcreteType()
    {
        PropertyInfo? instance = typeof(LanguageManager).GetProperty(
            "Instance", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(instance);
        Assert.Equal(typeof(LanguageManager).Assembly.GetType(ProviderTypeName), instance!.PropertyType);
    }

    [Fact]
    public void LanguageManager_HasPublicProviderInstallSeam()
    {
        // 门面替换接缝：公共静态方法，接受 ILanguageProvider（传 null 允许恢复默认）。
        MethodInfo? setter = typeof(LanguageManager).GetMethod(
            "SetProvider", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(setter);

        ParameterInfo[] parameters = setter!.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(LanguageManager).Assembly.GetType(ProviderTypeName), parameters[0].ParameterType);
    }
}
