using AppFramework.Communication.WebApi.MesRelay;

namespace AppFramework.Client.Tests.Integration;

public sealed class MesRelayEndpointResolverTests
{
    [Fact]
    public void Defaults_UseExactEnglishWorkStationCodes_AndKeepFinishEnabledForMigration()
    {
        MesRelayApiSettings settings = new();

        Assert.Equal("InternalResistance", settings.WorkStationCode);
        Assert.False(settings.StartworkCheckEnabled);
        Assert.True(settings.FinishworkEnabled);
        foreach (string moduleId in MesRelayEndpointResolver.AllModuleIds)
        {
            MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);
            Assert.Equal(moduleId, endpoint.WorkStationCode);
        }
    }

    [Fact]
    public void Resolve_FourModules_SelectOnlyTheirOwnBaseUrlAndSwitches()
    {
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
            FinishworkEnabled = false,
            LineCode = "LINE-INTERNAL",
            WorkStationCode = "STATION-INTERNAL",
            TimeoutSeconds = 11,
            TypeEndpoints =
            [
                Endpoint("InsulationResistance", true, false),
                Endpoint("Capacitance", false, true),
                Endpoint("EcgResistance", true, true),
            ],
        };

        MesRelayResolvedEndpointSettings internalResistance = MesRelayEndpointResolver.Resolve(settings, "InternalResistance");
        Assert.False(internalResistance.IsTypeEndpoint);
        Assert.Equal("http://internal.example/api", internalResistance.UploadUrl);
        Assert.True(internalResistance.StartworkCheckEnabled);
        Assert.False(internalResistance.FinishworkEnabled);
        Assert.Equal("LINE-INTERNAL", internalResistance.LineCode);
        Assert.Equal("STATION-INTERNAL", internalResistance.WorkStationCode);
        Assert.Equal(11, internalResistance.TimeoutSeconds);

        foreach (MesRelayTypeEndpointSettings configured in settings.TypeEndpoints)
        {
            MesRelayResolvedEndpointSettings actual = MesRelayEndpointResolver.Resolve(settings, configured.ModuleId);
            Assert.True(actual.IsTypeEndpoint);
            Assert.Equal(settings.UploadUrl, actual.UploadUrl);
            Assert.Equal(configured.StartworkCheckEnabled, actual.StartworkCheckEnabled);
            Assert.Equal(configured.FinishworkEnabled, actual.FinishworkEnabled);
            Assert.Equal(configured.ModuleId, actual.WorkStationCode);
        }
    }

    [Theory]
    [InlineData("InsulationResistance")]
    [InlineData("Capacitance")]
    [InlineData("EcgResistance")]
    [InlineData("UnknownModule")]
    [InlineData(null)]
    public void Resolve_MissingOrUnknownModule_NeverFallsBackToAnotherEndpoint(string? moduleId)
    {
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
            FinishworkEnabled = true,
            LineCode = "LINE-INTERNAL",
        };

        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, moduleId);

        Assert.False(endpoint.Enabled);
        Assert.False(endpoint.StartworkCheckEnabled);
        Assert.False(endpoint.FinishworkEnabled);
        Assert.Equal(
            MesRelayEndpointResolver.IsKnownModule(moduleId) ? settings.UploadUrl : string.Empty,
            endpoint.UploadUrl);
        Assert.Equal(string.Empty, endpoint.LineCode);
    }

    [Fact]
    public void Resolve_DisabledType_DoesNotInheritEnabledTopLevelFields()
    {
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
            FinishworkEnabled = true,
            TypeEndpoints = [Endpoint("Capacitance", false, false)],
        };
        settings.TypeEndpoints[0].Enabled = false;

        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, "Capacitance");

        Assert.False(endpoint.Enabled);
        Assert.False(endpoint.StartworkCheckEnabled);
        Assert.False(endpoint.FinishworkEnabled);
        Assert.Equal("http://internal.example/api", endpoint.UploadUrl);
    }

    [Fact]
    public void Resolve_TypeWithoutSharedUrl_DoesNotUseLegacyPerModuleUrl()
    {
        MesRelayApiSettings settings = new()
        {
            TypeEndpoints = [Endpoint("Capacitance", true, true)],
        };

        MesRelayResolvedEndpointSettings endpoint = MesRelayEndpointResolver.Resolve(settings, "Capacitance");

        Assert.Equal(string.Empty, endpoint.UploadUrl);
        Assert.Equal(string.Empty, MesRelayEndpointResolver.Resolve(settings, "EcgResistance").UploadUrl);
    }

    [Fact]
    public void ConfigRoundTrip_PreservesNewFieldsForTopLevelAndTypes()
    {
        using MesRelayTestConfig config = new();
        MesRelayApiSettings settings = new()
        {
            Enabled = true,
            UploadUrl = "http://internal.example/api",
            StartworkCheckEnabled = true,
            FinishworkEnabled = false,
            LineCode = "LINE-1",
            WorkStationCode = "INTERNAL-CUSTOM",
            TypeEndpoints = [Endpoint("Capacitance", true, false)],
        };
        settings.TypeEndpoints[0].LineCode = "LINE-2";
        settings.TypeEndpoints[0].WorkStationCode = "CAP-CUSTOM";
        config.Set(settings);

        MesRelayApiSettings loaded = config.Manager.Get<MesRelayApiSettings>();

        Assert.True(loaded.StartworkCheckEnabled);
        Assert.False(loaded.FinishworkEnabled);
        Assert.Equal("LINE-1", loaded.LineCode);
        Assert.Equal("INTERNAL-CUSTOM", loaded.WorkStationCode);
        MesRelayTypeEndpointSettings type = Assert.Single(loaded.TypeEndpoints);
        Assert.True(type.StartworkCheckEnabled);
        Assert.False(type.FinishworkEnabled);
        Assert.Equal("LINE-2", type.LineCode);
        Assert.Equal("CAP-CUSTOM", type.WorkStationCode);
    }

    [Fact]
    public void FindDuplicateWorkStationCode_DetectsConfiguredDuplicatesCaseInsensitively()
    {
        MesRelayApiSettings settings = new()
        {
            WorkStationCode = "shared-station",
            TypeEndpoints = [Endpoint("Capacitance", true, true)],
        };
        settings.TypeEndpoints[0].WorkStationCode = "SHARED-STATION";

        Assert.Equal("shared-station", MesRelayEndpointResolver.FindDuplicateWorkStationCode(settings));
    }

    [Fact]
    public void FindDuplicateWorkStationCode_ReturnsNullForUniqueDefaults()
    {
        Assert.Null(MesRelayEndpointResolver.FindDuplicateWorkStationCode(new MesRelayApiSettings()));
    }

    [Theory]
    [InlineData("http://example.com", "http://example.com/UploadData/Finishwork")]
    [InlineData("http://example.com/", "http://example.com/UploadData/Finishwork")]
    [InlineData("http://example.com/api/mes", "http://example.com/api/mes/UploadData/Finishwork")]
    public void TryCreateOperationUri_AppendsFixedRouteWithoutLosingBasePath(string baseUrl, string expected)
    {
        bool valid = MesRelayApiClient.TryCreateOperationUri(baseUrl, "UploadData/Finishwork", out Uri? uri);

        Assert.True(valid);
        Assert.Equal(expected, uri?.AbsoluteUri.TrimEnd('/'));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://example.com")]
    [InlineData("http://example.com?token=secret")]
    [InlineData("http://example.com/#fragment")]
    public void TryCreateOperationUri_RejectsMissingUnsupportedOrNonBaseUrls(string baseUrl)
    {
        Assert.False(MesRelayApiClient.TryCreateOperationUri(baseUrl, "UploadData/Finishwork", out Uri? uri));
        Assert.Null(uri);
    }

    private static MesRelayTypeEndpointSettings Endpoint(
        string moduleId,
        bool start,
        bool finish) => new()
        {
            ModuleId = moduleId,
            Enabled = true,
            StartworkCheckEnabled = start,
            FinishworkEnabled = finish,
            TimeoutSeconds = 23,
        };
}
