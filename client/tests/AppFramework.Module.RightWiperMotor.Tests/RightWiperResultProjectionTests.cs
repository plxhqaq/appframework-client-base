using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Upload;
using AppFramework.Service.Upload;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperResultProjectionTests
{
    [Fact]
    public void Projection_PreservesNullableBooleansAndPersistsAllElevenItems()
    {
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = false,
            NumericResults = [RightWiperNumericTestResult.Unfinished("静态电流/mA", "mA", "[-10,10];")],
        };

        var result = RightWiperResultProjection.ToExecutionResult(snapshot, new RightWiperProfileSection());

        Assert.Equal(11, result.ItemResults.Count);
        Assert.All(result.ItemResults, item => Assert.True(item.ShouldPersist));
        Assert.All(result.ItemResults, item => Assert.False(item.IsJudged));
        Assert.All(result.ItemResults, item => Assert.Equal("未完成", item.Error));
        Assert.All(result.ItemResults, item => Assert.True(item.IsOk));
        Assert.All(result.ItemResults, item => Assert.Null(item.Value));
        Assert.All(result.ItemResults, item => Assert.Null(item.StringValue));
        Assert.False(result.IsEmptyCurve);
    }

    [Fact]
    public void Projection_CompletedBooleanResultsUseTrueFalseStringsWithoutNumericValue()
    {
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = true,
            OverallOk = true,
            RotationDirectionPassed = true,
            TakebackHallPassed = false,
        };

        var result = RightWiperResultProjection.ToExecutionResult(snapshot, new RightWiperProfileSection());
        var direction = result.ItemResults.Single(item => item.ItemName == RightWiperResultProjection.RotationDirectionItemName);
        var hall = result.ItemResults.Single(item => item.ItemName == RightWiperResultProjection.TakebackHallItemName);

        Assert.Equal("true", direction.StringValue);
        Assert.Null(direction.Value);
        Assert.True(direction.IsOk);
        Assert.Equal("false", hall.StringValue);
        Assert.Null(hall.Value);
        Assert.False(hall.IsOk);
    }

    [Fact]
    public void UploadPlan_CoversFiveChannelsExcludesRelayAndOmitsUnfinishedItems()
    {
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = false,
            NumericResults = [RightWiperNumericTestResult.Unfinished("静态电流/mA", "mA", "[-10,10];")],
            RotationDirectionPassed = true,
        };
        var result = RightWiperResultProjection.ToExecutionResult(snapshot, new RightWiperProfileSection());
        UploadPlanInput input = new("RightWiperMotor", 1, "工位1", "SN", "档案", DateTime.Now, result);

        UploadPlan plan = Assert.IsType<UploadPlan>(RightWiperUploadContribution.Instance.BuildPlan(input));

        Assert.Equal(
            [UploadChannelIds.Mes, UploadChannelIds.MesSendValue, UploadChannelIds.IoT, UploadChannelIds.DataSend, UploadChannelIds.Mqtt],
            plan.Channels.Select(channel => channel.ChannelId));
        Assert.All(plan.Channels, channel => Assert.Single(channel.Items!));
        Assert.Equal(RightWiperResultProjection.RotationDirectionItemName, plan.Channels[0].Items![0].ItemName);
        Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.ExcludedChannelIds));
    }
}
