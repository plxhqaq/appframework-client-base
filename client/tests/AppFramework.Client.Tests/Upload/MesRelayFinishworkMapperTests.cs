using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppFramework.Communication.Upload.Channels;
using AppFramework.Communication.Upload.Mappers;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.MesRelay;
using AppFramework.Communication.WebApi.MesRelay.Models;
using AppFramework.Service.Upload;
using AppFramework.Client.Tests.Integration;

namespace AppFramework.Client.Tests.Upload;

public sealed class MesRelayFinishworkMapperTests
{
    [Fact]
    public void Map_UsesUploadDataContract_AndOnlyJudgedItems()
    {
        TestResultUploadPayload payload = CreatePayload("Capacitance") with
        {
            OverallOk = false,
            Items =
            [
                new UploadTestItem
                {
                    ItemName = "C1", Value = 1.25, IsOk = true, IsJudged = true,
                    MinValue = 0, MaxValue = 10,
                },
                new UploadTestItem
                {
                    ItemName = "C2", Value = 20, IsOk = false, IsJudged = true,
                    MinValue = 0, MaxValue = 10,
                },
                new UploadTestItem { ItemName = "NotJudged", Value = 5, IsJudged = false },
            ],
        };
        MesRelayApiSettings settings = SettingsWithType("Capacitance");

        MesRelayFinishworkRequest request = new MesRelayTestUploadMapper(settings).Map(payload);

        Assert.Equal("LINE-CAP", request.LineCode);
        Assert.Equal("CAP-STATION", request.WorkStationCode);
        Assert.Equal("SN-1", request.Sn);
        Assert.Null(request.IsOk);
        Assert.Equal(20, request.WorkStationResult);
        Assert.Equal(2, request.CheckDetailList.Count);
        MesRelayFinishworkCheckDetail passed = request.CheckDetailList[0];
        Assert.Equal("C1", passed.ItemCode);
        Assert.Equal("C1", passed.ItemName);
        Assert.Equal("1.25", passed.ItemValue);
        Assert.Null(passed.IsOk);
        Assert.Equal(10, passed.ItemResult);
        Assert.Equal(payload.FinishedAt, passed.ItemTime);
        Assert.Equal("10", passed.UpperLimit);
        Assert.Equal("0", passed.LowerLimit);
        Assert.Equal("5", passed.StandardValue);
        Assert.Equal(20, request.CheckDetailList[1].ItemResult);

        string json = JsonSerializer.Serialize(request, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        });
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("LINE-CAP", root.GetProperty("lineCode").GetString());
        Assert.Equal("CAP-STATION", root.GetProperty("workStationCode").GetString());
        Assert.Equal("SN-1", root.GetProperty("sn").GetString());
        Assert.Equal(20, root.GetProperty("workStationResult").GetInt32());
        Assert.False(root.TryGetProperty("isOk", out _));
        Assert.Equal(2, root.GetProperty("checkDetailList").GetArrayLength());
        Assert.False(root.GetProperty("checkDetailList")[0].TryGetProperty("isOk", out _));
        Assert.False(root.TryGetProperty("isNg", out _));
        Assert.False(root.TryGetProperty("testvalue", out _));
        Assert.False(root.TryGetProperty("modelName", out _));
    }

    [Fact]
    public void Map_SmallFaradValuesAndLimits_NeverRoundToZero()
    {
        double value = 1.2345678901234567e-12;
        double min = 1e-12;
        double max = 2e-12;
        double standard = 1.5e-12;
        TestResultUploadPayload payload = CreatePayload("Capacitance") with
        {
            Items =
            [
                new UploadTestItem
                {
                    ItemName = "CapacitanceF", Value = value, StandardValue = standard,
                    MinValue = min, MaxValue = max, IsOk = true, IsJudged = true,
                },
            ],
        };

        MesRelayFinishworkRequest request = new MesRelayTestUploadMapper(new MesRelayApiSettings()).Map(payload);
        MesRelayFinishworkCheckDetail item = Assert.Single(request.CheckDetailList);

        Assert.Equal(value.ToString("G17", CultureInfo.InvariantCulture), item.ItemValue);
        Assert.Equal(min.ToString("G17", CultureInfo.InvariantCulture), item.LowerLimit);
        Assert.Equal(max.ToString("G17", CultureInfo.InvariantCulture), item.UpperLimit);
        Assert.Equal(standard.ToString("G17", CultureInfo.InvariantCulture), item.StandardValue);
        Assert.NotEqual("0", item.ItemValue);
        Assert.Contains("E-12", item.ItemValue, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Map_StandardValue_UsesMidpointOnlyWhenBothLimitsExist_AndEmptyForNulls()
    {
        TestResultUploadPayload payload = CreatePayload() with
        {
            Items =
            [
                new UploadTestItem { ItemName = "Both", Value = 3, MinValue = 1, MaxValue = 2, IsJudged = true },
                new UploadTestItem { ItemName = "OnlyMin", MinValue = 1, IsJudged = true },
                new UploadTestItem { ItemName = "OnlyMax", MaxValue = 2, IsJudged = true },
                new UploadTestItem { ItemName = "Missing", IsJudged = true },
            ],
        };

        MesRelayFinishworkRequest request = new MesRelayTestUploadMapper(new MesRelayApiSettings()).Map(payload);

        Assert.Equal("1.5", request.CheckDetailList[0].StandardValue);
        Assert.Equal(string.Empty, request.CheckDetailList[1].StandardValue);
        Assert.Equal(string.Empty, request.CheckDetailList[2].StandardValue);
        Assert.Equal(string.Empty, request.CheckDetailList[3].ItemValue);
        Assert.Equal(string.Empty, request.CheckDetailList[3].UpperLimit);
        Assert.Equal(string.Empty, request.CheckDetailList[3].LowerLimit);
    }

    [Fact]
    public void Map_NumberFormatting_IsInvariant()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            TestResultUploadPayload payload = CreatePayload() with
            {
                Items = [new UploadTestItem { ItemName = "Value", Value = 1.25, MinValue = 0.1, MaxValue = 2.5, IsJudged = true }],
            };

            MesRelayFinishworkRequest request = new MesRelayTestUploadMapper(new MesRelayApiSettings()).Map(payload);

            Assert.Equal("1.25", request.CheckDetailList[0].ItemValue);
            Assert.Equal(0.1.ToString("G17", CultureInfo.InvariantCulture), request.CheckDetailList[0].LowerLimit);
            Assert.Equal("2.5", request.CheckDetailList[0].UpperLimit);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData("InternalResistance")]
    [InlineData("InsulationResistance")]
    [InlineData("Capacitance")]
    [InlineData("EcgResistance")]
    public async Task Channel_FinishEnabled_RoutesToExactModule(string moduleId)
    {
        using MesRelayTestConfig config = new();
        config.Set(SettingsForAllModules());
        StubClient client = new();
        MesRelayResultUploadChannel channel = new(client, config.Manager);

        await channel.UploadAsync(CreatePayload(moduleId));

        Assert.NotNull(client.Request);
        Assert.Equal(moduleId, client.ModuleId);
        Assert.Equal($"STATION-{moduleId}", client.Request.WorkStationCode);
    }

    [Theory]
    [InlineData("InternalResistance")]
    [InlineData("InsulationResistance")]
    [InlineData("Capacitance")]
    [InlineData("EcgResistance")]
    public async Task Channel_FinishDisabled_DoesNotUploadEvenWhenStartEnabled(string moduleId)
    {
        using MesRelayTestConfig config = new();
        MesRelayApiSettings settings = SettingsForAllModules();
        SetSwitches(settings, moduleId, start: true, finish: false);
        config.Set(settings);
        StubClient client = new();
        MesRelayResultUploadChannel channel = new(client, config.Manager);

        Assert.True(channel.IsEnabled);
        await channel.UploadAsync(CreatePayload(moduleId));
        Assert.Null(client.Request);
    }

    [Theory]
    [InlineData("InsulationResistance")]
    [InlineData("Capacitance")]
    [InlineData("EcgResistance")]
    [InlineData("UnknownModule")]
    [InlineData(null)]
    public async Task Channel_MissingOrUnknownModule_NeverFallsBackToInternalEndpoint(string? moduleId)
    {
        using MesRelayTestConfig config = new();
        config.Set(new MesRelayApiSettings
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            FinishworkEnabled = true,
        });
        StubClient client = new();
        MesRelayResultUploadChannel channel = new(client, config.Manager);

        await channel.UploadAsync(CreatePayload(moduleId));

        Assert.Null(client.Request);
    }

    private static TestResultUploadPayload CreatePayload(string? moduleId = "InternalResistance") => new()
    {
        OverallOk = true,
        SerialNumber = "SN-1",
        StationNumber = "1#",
        StationName = "Station",
        ModuleId = moduleId,
        FinishedAt = new DateTimeOffset(2026, 11, 24, 10, 30, 0, TimeSpan.FromHours(8)),
        Items = [new UploadTestItem { ItemName = "R1", Value = 1.25, MinValue = 0, MaxValue = 10, IsOk = true, IsJudged = true }],
    };

    private static MesRelayApiSettings SettingsWithType(string moduleId) => new()
    {
        TypeEndpoints =
        [
            new MesRelayTypeEndpointSettings
            {
                ModuleId = moduleId,
                Enabled = true,
                LineCode = "LINE-CAP",
                WorkStationCode = "CAP-STATION",
            },
        ],
    };

    private static MesRelayApiSettings SettingsForAllModules()
    {
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            LineCode = "LINE-INTERNAL",
            WorkStationCode = "STATION-InternalResistance",
            FinishworkEnabled = true,
        };
        settings.TypeEndpoints = MesRelayEndpointResolver.TypeModuleIds.Select(moduleId => new MesRelayTypeEndpointSettings
        {
            ModuleId = moduleId,
            Enabled = true,
            FinishworkEnabled = true,
            WorkStationCode = $"STATION-{moduleId}",
        }).ToList();
        return settings;
    }

    private static void SetSwitches(MesRelayApiSettings settings, string moduleId, bool start, bool finish)
    {
        if (moduleId == "InternalResistance")
        {
            settings.StartworkCheckEnabled = start;
            settings.FinishworkEnabled = finish;
            return;
        }

        MesRelayTypeEndpointSettings endpoint = settings.TypeEndpoints.Single(item => item.ModuleId == moduleId);
        endpoint.StartworkCheckEnabled = start;
        endpoint.FinishworkEnabled = finish;
    }

    private sealed class StubClient : IMesRelayApiClient
    {
        public MesRelayFinishworkRequest? Request { get; private set; }
        public string? ModuleId { get; private set; }

        public Task<ApiResult<MesRelayUploadDataResponse>> StartworkCheckAsync(
            MesRelayStartworkCheckRequest request,
            string? moduleId,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Finishwork channel must not call StartworkCheck.");

        public Task<ApiResult<MesRelayUploadDataResponse>> FinishworkAsync(
            MesRelayFinishworkRequest request,
            string? moduleId,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            ModuleId = moduleId;
            return Task.FromResult(ApiResult<MesRelayUploadDataResponse>.Ok(new MesRelayUploadDataResponse(), 200));
        }
    }
}
