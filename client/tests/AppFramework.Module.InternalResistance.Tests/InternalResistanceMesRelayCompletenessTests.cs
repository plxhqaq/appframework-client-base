using System.Globalization;
using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Testing;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceMesRelayCompletenessTests
{
    [Fact]
    public void Map_PreMeasurementFailure_PreservesEveryNgZeroChannelRow()
    {
        InternalResistanceSubStationResult result = new(
            "左", "SN-EARLY", DateTimeOffset.Now, DateTimeOffset.Now,
            [
                new InternalResistanceChannelReading(1, "CH1", 0, 0, 10, false),
                new InternalResistanceChannelReading(2, "CH2", 0, -5, 5, false)
            ],
            Attempts: 0);
        GraphExecutionResult graph = InternalResistanceResultComposer.Compose(result);

        MesRelayFinishworkRequest request = new MesRelayTestUploadMapper(new MesRelayApiSettings())
            .Map(ToPayload(graph));

        Assert.Null(request.IsOk);
        Assert.Equal(20, request.WorkStationResult);
        Assert.Equal(graph.ItemResults.Count, request.CheckDetailList.Count);
        for (int index = 0; index < graph.ItemResults.Count; index++)
        {
            TestItemResult graphItem = graph.ItemResults[index];
            MesRelayFinishworkCheckDetail uploadItem = request.CheckDetailList[index];
            Assert.Equal(graphItem.ItemName, uploadItem.ItemCode);
            Assert.Equal(graphItem.ItemName, uploadItem.ItemName);
            Assert.Null(uploadItem.IsOk);
            Assert.Equal(20, uploadItem.ItemResult);
            Assert.Equal("0", uploadItem.ItemValue);
            Assert.Equal(graphItem.MinValue?.ToString("G17", CultureInfo.InvariantCulture) ?? string.Empty, uploadItem.LowerLimit);
            Assert.Equal(graphItem.MaxValue?.ToString("G17", CultureInfo.InvariantCulture) ?? string.Empty, uploadItem.UpperLimit);
        }
    }

    [Fact]
    public void Map_NoEnabledChannels_ProducesNoTestValueRows()
    {
        InternalResistanceSubStationResult result = new(
            "左", "SN-EMPTY", DateTimeOffset.Now, DateTimeOffset.Now, [], Attempts: 0);
        GraphExecutionResult graph = InternalResistanceResultComposer.Compose(result);

        MesRelayFinishworkRequest request = new MesRelayTestUploadMapper(new MesRelayApiSettings())
            .Map(ToPayload(graph));

        Assert.Null(request.IsOk);
        Assert.Equal(20, request.WorkStationResult);
        Assert.Empty(request.CheckDetailList);
    }

    private static TestResultUploadPayload ToPayload(GraphExecutionResult graph) => new()
    {
        OverallOk = graph.OverallOk,
        SerialNumber = "SN-COMPLETENESS",
        StationNumber = "1#Station",
        StationName = "ResistanceStation",
        ArchiveName = "P1",
        ModuleId = "InternalResistance",
        FinishedAt = DateTimeOffset.Now,
        Items =
        [
            .. graph.ItemResults.Select(item => new UploadTestItem
            {
                ItemName = item.ItemName,
                Value = item.Value,
                IsOk = item.IsOk,
                IsJudged = item.IsJudged,
                Unit = item.Unit,
                MinValue = item.MinValue,
                MaxValue = item.MaxValue,
            })
        ]
    };
}
