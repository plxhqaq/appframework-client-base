// ============================================================================
//  文件：ServoPressTriggerAndDataChainTests.cs
//  说明：软件触发（普通/双 IO、默认原点信号、可配功能位/物理端子、防抖/窗口/释放重武装、
//        武装联锁）与数据链标量输入/校验断言。
// ============================================================================

using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Persistence;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressTriggerAndDataChainTests
{
    private static ServoPressSnapshot Snap(int functionBits = 0, int rawBits = 0) => new()
    {
        State = (int)ServoDriverState.StandbyAuto,
        EnableState = 1,
        FunctionInputBits = functionBits,
        InputPortBits = rawBits,
        SampledAt = DateTime.Now,
        SampledAtLocal = DateTimeOffset.Now
    };

    [Fact]
    public void SoftwareTrigger_Normal_DebouncesAndRequiresReleaseBeforeNextTrigger()
    {
        ServoPressStationSection settings = ServoPressStationSection.CreateDefault();
        settings.TriggerLogic = ServoPressSoftwareTriggerLogic.Normal;
        settings.TriggerDebounceMs = 20;
        ServoPressSoftwareTrigger trigger = new();
        DateTimeOffset t = DateTimeOffset.Now;

        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0b10), settings, t));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0b10), settings, t.AddMilliseconds(10)));
        Assert.Equal(ServoPressTriggerDecision.Trigger, trigger.Evaluate(Snap(0b10), settings, t.AddMilliseconds(25)));
        // 长按不连发
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0b10), settings, t.AddMilliseconds(100)));
        // 释放后重新武装
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0), settings, t.AddMilliseconds(120)));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0b10), settings, t.AddMilliseconds(140)));
        Assert.Equal(ServoPressTriggerDecision.Trigger, trigger.Evaluate(Snap(0b10), settings, t.AddMilliseconds(165)));
    }

    [Fact]
    public void SoftwareTrigger_DualIo_DefaultSecondIsOriginBit9()
    {
        ServoPressStationSection settings = ServoPressStationSection.CreateDefault();
        Assert.Equal(ServoPressSoftwareTriggerLogic.Normal, settings.TriggerLogic);
        Assert.Equal(9, settings.SecondTriggerFunctionalBit);

        settings.TriggerLogic = ServoPressSoftwareTriggerLogic.DualIo;
        settings.SecondTriggerSource = ServoPressSecondTriggerSource.FunctionalInput;
        settings.TriggerDebounceMs = 20;
        settings.DualIoTimingWindowMs = 300;
        ServoPressSoftwareTrigger trigger = new();
        DateTimeOffset t = DateTimeOffset.Now;

        // 仅启动 / 仅原点都不触发
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(1 << 1), settings, t));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(1 << 9), settings, t.AddMilliseconds(50)));
        // 两者 100ms 内同时出现 → 防抖后触发
        int both = (1 << 1) | (1 << 9);
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(80)));
        Assert.Equal(ServoPressTriggerDecision.Trigger, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(105)));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(200)));
        // 两输入全部释放后重新武装
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0), settings, t.AddMilliseconds(220)));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(240)));
        Assert.Equal(ServoPressTriggerDecision.Trigger, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(270)));
    }

    [Fact]
    public void SoftwareTrigger_DualIo_WindowExpiredRequiresFullRelease()
    {
        ServoPressStationSection settings = ServoPressStationSection.CreateDefault();
        settings.TriggerLogic = ServoPressSoftwareTriggerLogic.DualIo;
        settings.TriggerDebounceMs = 10;
        settings.DualIoTimingWindowMs = 100;
        ServoPressSoftwareTrigger trigger = new();
        DateTimeOffset t = DateTimeOffset.Now;
        int both = (1 << 1) | (1 << 9);

        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(1 << 1), settings, t));
        // 超过 100ms 窗口才按原点：作废，不触发
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(150)));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(300)));
        // 释放后重新开始
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(0), settings, t.AddMilliseconds(320)));
        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(340)));
        Assert.Equal(ServoPressTriggerDecision.Trigger, trigger.Evaluate(Snap(both), settings, t.AddMilliseconds(360)));
    }

    [Fact]
    public void SoftwareTrigger_DualIo_SecondTriggerCanUseRawInputTerminal()
    {
        ServoPressStationSection settings = ServoPressStationSection.CreateDefault();
        settings.TriggerLogic = ServoPressSoftwareTriggerLogic.DualIo;
        settings.SecondTriggerSource = ServoPressSecondTriggerSource.RawInput;
        settings.SecondTriggerRawInputIndex = 4; // SI4 => bit3
        settings.TriggerDebounceMs = 0;
        settings.DualIoTimingWindowMs = 200;
        ServoPressSoftwareTrigger trigger = new();
        DateTimeOffset t = DateTimeOffset.Now;
        int startOnly = 1 << 1;
        int rawSi4 = 1 << 3;

        Assert.Equal(ServoPressTriggerDecision.None, trigger.Evaluate(Snap(startOnly, 0), settings, t));
        Assert.Equal(ServoPressTriggerDecision.Trigger, trigger.Evaluate(Snap(startOnly | 0, rawSi4), settings, t.AddMilliseconds(20)));
    }

    [Fact]
    public void ArmInterlock_ChecksSerialStateNgEnableAndProfile()
    {
        ServoPressStationSection settings = ServoPressStationSection.CreateDefault();
        settings.RequireSerialNumberBeforeStart = true;
        ServoPressSnapshot ready = Snap();
        Assert.False(ServoPressArmInterlock.Check(ready, settings, profileDownloaded: true, serialValid: false).Ok);
        Assert.True(ServoPressArmInterlock.Check(ready, settings, profileDownloaded: true, serialValid: true).Ok);
        Assert.False(ServoPressArmInterlock.Check(ready, settings, profileDownloaded: false, serialValid: true).Ok);
        Assert.False(ServoPressArmInterlock.Check(ready with { State = (int)ServoDriverState.StandbyManual }, settings, true, true).Ok);
        Assert.False(ServoPressArmInterlock.Check(ready with { State = (int)ServoDriverState.Disable }, settings, true, true).Ok);
        Assert.False(ServoPressArmInterlock.Check(ready with { State = (int)ServoDriverState.ProductNg }, settings, true, true).Ok);
        Assert.False(ServoPressArmInterlock.Check(ready with { NgCode = 40 }, settings, true, true).Ok);
        Assert.False(ServoPressArmInterlock.Check(ready with { EnableState = 0, SoftwareEnableState = 0 }, settings, true, true).Ok);
    }

    [Fact]
    public void DataChain_DefaultGraph_ValidatesAndExecutesScalarInput()
    {
        DataProcessingToolRegistry registry = new();
        DataPersistenceTool persistence = new();
        registry.Register(persistence);
        ProcessingGraphEngine engine = new(registry);
        ProcessingGraphDefinition graph = ServoPressDataChainDefaults.CreateDefaultGraph();

        IReadOnlyList<string> errors = GraphValidator.Validate(graph, id => registry.Get(id));
        Assert.Empty(errors);

        GraphInputSet inputs = new(
            new Dictionary<string, CurveData>(),
            new Dictionary<string, double> { ["MaxPressure"] = 1234, ["FinalPressure"] = 1200 });
        GraphExecutionResult result = engine.Execute(graph, inputs);

        Assert.True(result.OverallOk);
        TestItemResult item = Assert.Single(result.ItemResults);
        Assert.Equal("最大压力", item.ItemName);
        Assert.Equal(1234, item.Value);
        Assert.True(item.ShouldPersist);
        Assert.NotEmpty(result.PersistenceRequests);
        Assert.Contains(result.PersistenceRequests[0].Entries, e => e.Kind == DataKind.TestItem);
    }

    [Fact]
    public void DataChain_CurveSourceCannotConnectDirectlyToOutput_TypeValidationRejects()
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new DataPersistenceTool());
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode { Id = "s", Kind = NodeKind.Source, Name = "曲线", InputKey = "PressCurve" }); // SourceKind None => Curve
        graph.Nodes.Add(new GraphNode { Id = "o", Kind = NodeKind.Output, Name = "输出", InputIds = ["s"], SortNumber = 1 });

        Assert.True(GraphValidator.IsConnectionAllowed(NodeKind.Source, NodeKind.Output));
        IReadOnlyList<GraphValidationError> details = GraphValidator.ValidateDetailed(graph, id => registry.Get(id));
        Assert.NotEmpty(details);
        Assert.Contains(details, e => e.NodeId == "o");
    }

}
