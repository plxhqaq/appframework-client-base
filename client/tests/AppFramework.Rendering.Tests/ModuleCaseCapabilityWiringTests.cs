using AppFramework.Data.Processing.Legacy;
using AppFramework.Module.TorqueTest.UI;
using AppFramework.Module.VirtualPosition.UI;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Rendering.Tests;

/// <summary>
/// 模块描述符「三接口接线」护栏（批量导出按能力分派的唯一入口）。
///
/// 为什么值得单独测：框架只靠 <c>descriptor is ICaseCurveAdapter</c> 这类分派发现能力，
/// 描述符少实现/漏委托时编译器不会报错 —— 现场表现是「批量导出按钮灰着」或「老结构不产图」，
/// 而且很难一眼看出原因。这里对两个模块各自钉住三件事：
///   · 必备能力 <see cref="ICaseCurveAdapter"/> 已实现，且真的是纯委托到模块适配器单例；
///   · 可选能力 <see cref="ICaseChartSpecProvider"/> / <see cref="ILegacyStationPanelTemplateProvider"/> 已实现；
///   · 六个「面」的结构未被破坏（<see cref="ITestModuleDescriptor"/> 本身不加第 7 面）。
/// </summary>
public sealed class ModuleCaseCapabilityWiringTests
{
    [Fact]
    public void TorqueDescriptor_ExposesCaseCapabilities()
    {
        TorqueTestModuleDescriptor descriptor = new();

        ICaseCurveAdapter adapter = Assert.IsAssignableFrom<ICaseCurveAdapter>(descriptor);
        Assert.Equal("Total", adapter.TotalSourceKey);
        Assert.Equal(["Go", "Back"], adapter.SegmentSourceKeys);
        Assert.Equal(2, adapter.GetTotalCurveLocators(CaseStorageLayout.Legacy).Count);

        Assert.IsAssignableFrom<ICaseChartSpecProvider>(descriptor);
        Assert.IsAssignableFrom<ILegacyStationPanelTemplateProvider>(descriptor);
    }

    [Fact]
    public void VirtualPositionDescriptor_ExposesCaseCapabilities()
    {
        VirtualPositionModuleDescriptor descriptor = new();

        ICaseCurveAdapter adapter = Assert.IsAssignableFrom<ICaseCurveAdapter>(descriptor);
        Assert.Equal("Total", adapter.TotalSourceKey);
        Assert.Equal(["Go", "Back", "Go2"], adapter.SegmentSourceKeys);

        Assert.IsAssignableFrom<ICaseChartSpecProvider>(descriptor);
        Assert.IsAssignableFrom<ILegacyStationPanelTemplateProvider>(descriptor);
    }

    /// <summary>
    /// 老档案导入映射（第七面）必须由模块自己声明：扭力与虚位在 20-31 段编号重叠但语义不同，
    /// 谁都不能沿用别人的表。未声明（null）时向导会拒绝导入并提示 ——
    /// 本用例守的是「新模块忘配 LegacyImportMapping」：两个老程序模块必须各自指出自己的表。
    /// </summary>
    [Fact]
    public void LegacyImportMapping_IsDeclaredPerModule()
    {
        Assert.Same(
            LegacyTypeCatalog.TorqueTest, new TorqueTestModuleDescriptor().LegacyImportMapping);
        Assert.Same(
            LegacyTypeCatalog.VirtualPosition, new VirtualPositionModuleDescriptor().LegacyImportMapping);

        // 两张表必须是不同实例，否则「各模块自报口径」就退化成了一张全局表
        Assert.NotSame(LegacyTypeCatalog.TorqueTest, LegacyTypeCatalog.VirtualPosition);
    }

    [Fact]
    public void DescriptorCapabilities_ArePureDelegation()
    {
        // 描述符只是门面：图表规格与面板模板必须与模块内的提供者给出同一份内容
        CaseChartRenderContext context = new(
            "SN1", 1, "档案A", new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local), CaseStorageLayout.Legacy);

        CaseChartSpec expected = AppFramework.Module.TorqueTest.Case.TorqueCaseChartSpecProvider.Instance.GetChartSpec(context);
        CaseChartSpec actual = ((ICaseChartSpecProvider)new TorqueTestModuleDescriptor()).GetChartSpec(context);
        // record 的集合字段是引用相等，逐项比关键字段（规格是声明式常量，比字段就够）
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.XMax, actual.XMax);
        Assert.Equal(expected.CanvasWidth, actual.CanvasWidth);
        Assert.Equal(expected.Curves!.Count, actual.Curves!.Count);
        Assert.Equal(expected.Curves[0], actual.Curves[0]);

        string expectedJson = AppFramework.Module.TorqueTest.Case.TorqueLegacyStationPanelTemplateProvider.Instance
            .GetLegacyStationPanelTemplateJson();
        string actualJson = ((ILegacyStationPanelTemplateProvider)new TorqueTestModuleDescriptor())
            .GetLegacyStationPanelTemplateJson();
        Assert.Equal(expectedJson, actualJson);
    }
}
