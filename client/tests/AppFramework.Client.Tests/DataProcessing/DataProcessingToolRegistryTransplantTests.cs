// ============================================================================
//  文件：DataProcessingToolRegistryTransplantTests.cs
//  说明：G6-7（A2）声明式贡献的回归护栏。
//        A2 把 DI 注册改为"模块在一次性 ServiceCollection 上贡献描述符、宿主转写进组合根"。
//        TorqueTest 与 VirtualPosition 的 AddXxxSystem 各自调用 AddBuiltinDataProcessingTools
//        （注册全套内置数据处理工具）；旧路径两模块共用同一宿主集合，AddDataProcessingTool
//        的类型存在性守卫让第二个模块整体跳过。声明式贡献后各自在一次性集合上跑，守卫各自通过，
//        宿主转写得到两套重复的工具标记描述符；DataProcessingToolRegistry 首次解析枚举
//        GetServices<IDataProcessingTool>() 时会把同一（无状态）工具登记两次——曾因此在
//        Register 抛「已存在同 ToolId 的数据处理工具：Filter.MovingAverage」致工位初始化失败。
//        本用例锁定修复后的行为：同实现类型重复登记幂等；跨实现类型抢占同一 ToolId 仍抛错。
//        纯内存、无硬件/无 UI，属本地确定性单测（G1-7）。
// ============================================================================

using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;

namespace AppFramework.Client.Tests.DataProcessing;

/// <summary>
/// <see cref="DataProcessingToolRegistry"/> 对声明式贡献（G6-7）重复枚举的容错回归。
/// </summary>
public sealed class DataProcessingToolRegistryTransplantTests
{
    private sealed class FilterToolA : IDataProcessingTool
    {
        public string ToolId => "Filter.MovingAverage";
        public string DisplayName => "假移动平均";
        public string Description => "回归用假工具";
        public ToolCategory Category => ToolCategory.Algorithm;
        public DataKind OutputKind => DataKind.Curve;
        public ToolInputConstraint InputConstraint => new(null, 1);
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
            => throw new NotImplementedException("本用例不执行工具，仅验证注册枚举");
    }

    /// <summary>与 <see cref="FilterToolA"/> 同 ToolId 但不同实现类型：模拟真实的配置冲突。</summary>
    private sealed class FilterToolB : IDataProcessingTool
    {
        public string ToolId => "Filter.MovingAverage";
        public string DisplayName => "同键异型工具";
        public string Description => "回归用假工具";
        public ToolCategory Category => ToolCategory.Algorithm;
        public DataKind OutputKind => DataKind.Curve;
        public ToolInputConstraint InputConstraint => new(null, 1);
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    [Fact]
    public void Register_SameTypeSameToolIdTwice_IsIdempotent()
    {
        DataProcessingToolRegistry registry = new();

        // 声明式贡献转写后枚举到同一实现类型的重复实例：应幂等跳过，不抛。
        registry.Register(new FilterToolA());
        registry.Register(new FilterToolA());

        Assert.Single(registry.GetAll());
        Assert.NotNull(registry.Get("Filter.MovingAverage"));
    }

    [Fact]
    public void Register_DifferentTypeSameToolId_Throws()
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new FilterToolA());

        // 不同实现类型抢占同一 ToolId 仍是真实配置冲突，保持抛错。
        Assert.Throws<InvalidOperationException>(() => registry.Register(new FilterToolB()));
    }

    [Fact]
    public void Register_SameTypeEnumerationFromTransplant_AbsorbedIdempotently()
    {
        // 直接复刻 DataProcessingToolRegistry 工厂体对 GetServices<IDataProcessingTool>() 的枚举：
        // 声明式贡献转写后，宿主集合里同一工具会有两条标记描述符，枚举得到同型实例重复。
        // 修复前逐条 Register 到第二条即抛「已存在同 ToolId」；修复后应被幂等吸收、GetAll 去重。
        IDataProcessingTool[] enumerated = [new FilterToolA(), new FilterToolA()];
        DataProcessingToolRegistry registry = new();

        foreach (IDataProcessingTool tool in enumerated)
        {
            registry.Register(tool);
        }

        Assert.Single(registry.GetAll());
        Assert.NotNull(registry.Get("Filter.MovingAverage"));
    }
}
