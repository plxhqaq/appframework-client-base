using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest.Tests;

/// <summary>
/// 等待完成判据 <see cref="HipotResultTracker"/> 的行为断言（G1-7 先红复现）。
///
/// 现场缺陷复现：FETCh:AUTO=ON 时测试中 FETCh? 返回的是「当前测试状态」——
/// 未完成步骤的字段为 "-----" 占位。旧等待逻辑只检查「DC/IR 两种模式出现过」即提前完成，
/// 启动测试约 5s 后（首个兜底轮询）软件流程就结束并落 NG 记录，而仪器实际仍在测试。
///
/// 新语义（用户口径）：只有所有测试项结果不为 "-----" 才说明测试结束——即所有已收集
/// 步骤均为终结论（非空且非全 '-'）且直流耐压、绝缘电阻两步齐备（双保险：即便状态帧
/// 只列已完成步骤也不会在双步仪表上早停）。另锁定合并语义：后到的占位状态帧不得
/// 把已收终结论回退为未完成。
/// </summary>
public sealed class HipotResultTrackerTests
{
    [Fact]
    public void StatusFrame_PlaceholderVerdicts_IsNotFinished()
    {
        // 复现现场缺陷：t≈5s 的首个 FETCh? 状态帧——两步都已出现但结论为 "-----" 占位
        //（电压/实测值同为占位）。旧行为（仅判模式存在性）在此即判完成 → 5s 早停。
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,-----,-----,-----;STEP 2:IR,-----,-----,-----;"));

        Assert.Equal(2, tracker.Snapshot().Count);
        Assert.False(tracker.IsTestFinished);
    }

    [Fact]
    public void FinalFrame_BothStepsFinal_IsFinished()
    {
        // 测试结束的自动返回帧：两步均为终结论（PASS/FAIL 皆可）→ 完成
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;"));

        Assert.True(tracker.IsTestFinished);
    }

    [Fact]
    public void PartialProgress_StatusThenFinal_FinishesOnlyOnFinal()
    {
        // 现场时序：先状态帧（占位），后终帧——中途任何一步未终都不得判完成
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,-----,-----,-----;STEP 2:IR,-----,-----,-----;"));
        Assert.False(tracker.IsTestFinished);

        // 单步先完成（状态帧给出 DC 终结论、IR 仍占位）：不再满足「全部终结论」
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,-----,-----,-----;"));
        Assert.False(tracker.IsTestFinished);

        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;"));
        Assert.True(tracker.IsTestFinished);
    }

    [Fact]
    public void StaleStatusFrame_DoesNotOverwriteFinalVerdict()
    {
        // 兜底轮询与自动返回帧可能交错：后到的占位状态帧不得把已收终结论回退为未完成
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;"));
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,-----,-----,-----;STEP 2:IR,-----,-----,-----;"));

        Assert.True(tracker.IsTestFinished);
        HipotStepResult dc = Assert.Single(tracker.Snapshot(), step => step.StepNumber == 1);
        Assert.Equal("PASS", dc.Verdict);
    }

    [Fact]
    public void MissingIrStep_IsNotFinished()
    {
        // 只收到 DC 步终结论（状态帧仅列已完成步骤的仪表行为兜底）：双步缺一不得判完成
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,4.382,0.000002,PASS;"));

        Assert.False(tracker.IsTestFinished);
    }

    [Fact]
    public void EmptyTracker_IsNotFinished()
    {
        Assert.False(new HipotResultTracker().IsTestFinished);
    }

    [Fact]
    public void Snapshot_OrdersByStepNumber_AndKeepsLatestMerge()
    {
        // 乱序到达（状态帧先后不一）→ 快照按步骤号升序；占位后升级的终结论取后者
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 2:IR,-----,-----,-----;STEP 1:DC,4.382,0.000002,PASS;"));
        tracker.Merge(HipotTestResponseParser.Parse("STEP 2:IR,2.502,1.486e+11,FAIL;"));

        List<HipotStepResult> snapshot = [.. tracker.Snapshot()];

        Assert.Equal([1, 2], snapshot.Select(step => step.StepNumber).ToArray());
        Assert.True(snapshot[0].IsPass);
        Assert.True(snapshot[1].HasFinalVerdict);
        Assert.False(snapshot[1].IsPass);
        Assert.True(tracker.IsTestFinished); // FAIL 也是终结论：仪器已测完，判定交合成器
    }

    [Fact]
    public void ExtraUnknownMode_AllFinal_StillFinishes_PlaceholderDoesNot()
    {
        // 未来仪表附加步骤（如 3 步配置）：所有已收集步骤均终结论 + DC/IR 齐备才完成
        HipotResultTracker allFinal = new();
        allFinal.Merge(HipotTestResponseParser.Parse(
            "STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;STEP 3:AC,1.5,0.1,PASS;"));
        Assert.True(allFinal.IsTestFinished);

        HipotResultTracker pending = new();
        pending.Merge(HipotTestResponseParser.Parse(
            "STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;STEP 3:AC,-----,-----,-----;"));
        Assert.False(pending.IsTestFinished);
    }

    [Fact]
    public void Merge_ReplacesPartialWithPartial_KeepsLatest()
    {
        // 同为占位/非终时后到覆盖（电压等字段可能逐步出现）；只为锁定合并规则不留死角
        HipotResultTracker tracker = new();
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,-----,-----,-----;"));
        tracker.Merge(HipotTestResponseParser.Parse("STEP 1:DC,4.380,-----,-----;"));

        HipotStepResult step = Assert.Single(tracker.Snapshot());
        Assert.Equal(4.380, step.VoltageKv!.Value, 6);
        Assert.False(tracker.IsTestFinished);
    }
}
