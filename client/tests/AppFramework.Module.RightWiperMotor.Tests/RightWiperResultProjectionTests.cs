using AppFramework.Core.Internationalization;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Upload;
using AppFramework.Service.Upload;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperResultProjectionTests
{
    [Fact]
    public void Projection_PersistsAllEightItemsAndMarksUnfinishedOnesPending()
    {
        RightWiperProfileSection profile = new();
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = false,
            NumericResults = [RightWiperNumericTestResult.Unfinished(profile.StaticCurrent.TestName, "mA", "[-10,10];")],
        };

        var result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);

        Assert.Equal(8, result.ItemResults.Count);
        Assert.All(result.ItemResults, item => Assert.True(item.ShouldPersist));
        Assert.All(result.ItemResults, item => Assert.False(item.IsJudged));
        Assert.All(result.ItemResults, item => Assert.Equal(LanguageManager.Instance["RW_Error_Unfinished"], item.Error));
        Assert.All(result.ItemResults, item => Assert.True(item.IsOk));
        Assert.All(result.ItemResults, item => Assert.Null(item.Value));
        Assert.All(result.ItemResults, item => Assert.Null(item.StringValue));
        Assert.False(result.IsEmptyCurve);
    }

    [Fact]
    public void Projection_HeightResultCarriesValueAndRange()
    {
        RightWiperProfileSection profile = new();
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = true,
            OverallOk = true,
            NumericResults = [profile.HeightDiff.Judge(2.5)],
        };

        var result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);
        var height = result.ItemResults.Single(item => item.ItemName == profile.HeightDiff.TestName);

        Assert.Equal(2.5, height.Value);
        Assert.Equal("2.5", height.StringValue);
        Assert.Equal(2.1, height.MinValue);
        Assert.Equal(2.9, height.MaxValue);
        Assert.True(height.IsJudged);
        Assert.True(height.IsOk);
        Assert.Null(height.Error);
    }

    [Fact]
    public void Projection_FollowsProfileDisplayOrder()
    {
        RightWiperProfileSection profile = new()
        {
            NumericItemOrder =
            [
                nameof(RightWiperProfileSection.HeightDiff),
                nameof(RightWiperProfileSection.LoadSpeed),
            ],
        };
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = true,
            OverallOk = true,
            NumericResults = [profile.HeightDiff.Judge(2.5), profile.LoadSpeed.Judge(135)],
        };

        var result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);

        Assert.Equal(8, result.ItemResults.Count);
        Assert.Equal(profile.HeightDiff.TestName, result.ItemResults[0].ItemName);
        Assert.Equal(profile.LoadSpeed.TestName, result.ItemResults[1].ItemName);
        Assert.Equal(Enumerable.Range(1, 8), result.ItemResults.Select(item => item.SortNumber));
    }

    [Fact]
    public void VisionProjection_AppendsBooleanItemsAfterOrderedNumerics()
    {
        RightWiperVisionProfileSection profile = new()
        {
            NumericItemOrder =
            [
                nameof(RightWiperVisionProfileSection.TakebackCurrent),
                nameof(RightWiperVisionProfileSection.StaticCurrent),
            ],
        };
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = true,
            OverallOk = true,
            RotationDirectionPassed = true,
            TakebackHallPassed = false,
        };

        var result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);

        Assert.Equal(11, result.ItemResults.Count);
        Assert.Equal(profile.TakebackCurrent.TestName, result.ItemResults[0].ItemName);
        Assert.Equal(profile.StaticCurrent.TestName, result.ItemResults[1].ItemName);
        Assert.Equal(LanguageManager.Instance["RW_RotationDirection"], result.ItemResults[9].ItemName);
        Assert.Equal(LanguageManager.Instance["RW_TakebackHall"], result.ItemResults[10].ItemName);
        Assert.Equal(11, result.ItemResults[10].SortNumber);
        Assert.False(result.ItemResults[10].IsOk);
    }

    [Fact]
    public void UploadPlan_CoversFiveChannelsExcludesRelayAndOmitsUnfinishedItems()
    {
        RightWiperProfileSection profile = new();
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            Completed = false,
            NumericResults =
            [
                profile.LoadSpeed.Judge(135),
                RightWiperNumericTestResult.Unfinished(profile.StaticCurrent.TestName, "mA", "[-10,10];"),
            ],
        };
        var result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);
        UploadPlanInput input = new("RightWiperMotor", 1, "工位1", "SN", "档案", DateTime.Now, result);

        UploadPlan plan = Assert.IsType<UploadPlan>(RightWiperUploadContribution.Instance.BuildPlan(input));

        Assert.Equal(
            [UploadChannelIds.Mes, UploadChannelIds.MesSendValue, UploadChannelIds.IoT, UploadChannelIds.DataSend, UploadChannelIds.Mqtt],
            plan.Channels.Select(channel => channel.ChannelId));
        Assert.All(plan.Channels, channel => Assert.Single(channel.Items!));
        Assert.Equal(profile.LoadSpeed.TestName, plan.Channels[0].Items![0].ItemName);
        Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.ExcludedChannelIds));
    }
}
