using AppFramework.Core.Config.Service;

namespace AppFramework.Module.RightWiperMotor.Services;

/// <summary>右边刷按工位累计测试统计。</summary>
public sealed class RightWiperStatistics
{
    public int Total { get; set; }
    public int Pass { get; set; }
    public int Fail => Total - Pass;
    public double Yield => Total == 0 ? 0 : Pass * 100d / Total;
}

/// <summary>以 CustomSettings 持久化右边刷工位统计。</summary>
public sealed class RightWiperStatisticsService : IDisposable
{
    private const string SectionName = "RightWiperStatistics";
    private readonly IConfigManager _configManager;
    private readonly Dictionary<string, RightWiperStatistics> _cache = new(StringComparer.Ordinal);
    private static readonly object SyncRoot = new();

    public RightWiperStatisticsService(IConfigManager configManager)
    {
        _configManager = configManager;
    }

    public event EventHandler? Changed;

    public RightWiperStatistics Get(string stationName)
    {
        lock (SyncRoot)
        {
            if (_cache.TryGetValue(stationName, out RightWiperStatistics? cached))
            {
                return cached;
            }

            RightWiperStatistics statistics = new()
            {
                Total = _configManager.GetValue(SectionName, GetKey(stationName, "Total"), 0),
                Pass = _configManager.GetValue(SectionName, GetKey(stationName, "Pass"), 0),
            };
            if (statistics.Total < 0 || statistics.Pass < 0 || statistics.Pass > statistics.Total)
            {
                statistics = new RightWiperStatistics();
            }

            _cache[stationName] = statistics;
            return statistics;
        }
    }

    public void RecordResult(string stationName, bool passed)
    {
        lock (SyncRoot)
        {
            RightWiperStatistics statistics = Get(stationName);
            statistics.Total++;
            if (passed)
            {
                statistics.Pass++;
            }
            Persist(stationName, statistics);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Reset(string stationName)
    {
        lock (SyncRoot)
        {
            RightWiperStatistics statistics = new();
            _cache[stationName] = statistics;
            Persist(stationName, statistics);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Persist(string stationName, RightWiperStatistics statistics)
    {
        _configManager.SetValue(SectionName, GetKey(stationName, "Total"), statistics.Total);
        _configManager.SetValue(SectionName, GetKey(stationName, "Pass"), statistics.Pass);
    }

    private static string GetKey(string stationName, string field)
        => $"{stationName}.{field}";

    public void Dispose() => Changed = null;
}
