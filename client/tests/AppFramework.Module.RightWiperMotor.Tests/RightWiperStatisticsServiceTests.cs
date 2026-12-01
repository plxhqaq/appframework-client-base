using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;
using AppFramework.Module.RightWiperMotor.Services;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperStatisticsServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "right-wiper-statistics", Guid.NewGuid().ToString("N"));
    private readonly ConfigManager _config;

    public RightWiperStatisticsServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _config = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _directory,
            EnableFileWatcher = false,
        });
    }

    [Fact]
    public void RecordResult_PersistsPerStation_AndResetOnlyClearsSelectedStation()
    {
        RightWiperStatisticsService service = new(_config);
        service.RecordResult("工位1", passed: true);
        service.RecordResult("工位1", passed: false);
        service.RecordResult("工位2", passed: true);

        RightWiperStatisticsService reloaded = new(_config);
        RightWiperStatistics first = reloaded.Get("工位1");
        Assert.Equal(2, first.Total);
        Assert.Equal(1, first.Pass);
        Assert.Equal(1, first.Fail);
        Assert.Equal(50, first.Yield);

        reloaded.Reset("工位1");

        Assert.Equal(0, reloaded.Get("工位1").Total);
        Assert.Equal(1, reloaded.Get("工位2").Total);
        Assert.Equal(1, reloaded.Get("工位2").Pass);
        Assert.Equal(0, new RightWiperStatisticsService(_config).Get("工位1").Total);
    }

    [Fact]
    public async Task RecordResult_ConcurrentStations_DoNotLoseUpdates()
    {
        RightWiperStatisticsService service = new(_config);
        string[] stations = ["工位1", "工位2", "工位3", "工位4"];

        await Task.WhenAll(stations.Select(station => Task.Run(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                service.RecordResult(station, passed: i % 2 == 0);
            }
        })));

        Assert.All(stations, station =>
        {
            RightWiperStatistics statistics = service.Get(station);
            Assert.Equal(100, statistics.Total);
            Assert.Equal(50, statistics.Pass);
            Assert.Equal(50, statistics.Fail);
        });
    }

    [Fact]
    public void InvalidPersistedCounts_AreNormalized()
    {
        _config.SetValue("RightWiperStatistics", "工位1.Total", 1);
        _config.SetValue("RightWiperStatistics", "工位1.Pass", 2);
        RightWiperStatisticsService service = new(_config);

        Assert.Equal(0, service.Get("工位1").Total);
        Assert.Equal(0, service.Get("工位1").Pass);
    }

    public void Dispose()
    {
        _config.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
