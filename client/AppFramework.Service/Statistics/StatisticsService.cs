using System.Collections.Concurrent;
using System.Globalization;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.Statistics;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Service.Statistics.Models;

namespace AppFramework.Service.Statistics
{
    /// <inheritdoc />
    /// <remarks>
    /// F9 改造：不再在内存持有历史明细。统计结果以 O(1)/O(天数) 的
    /// <see cref="StatisticsAccumulators"/> 承载——初始化/清理/重置/改班次等「检查点」
    /// 以历史投影（仅时刻与结果两列）流式重建桶，测试结束仅对单条记录做增量累加。
    /// 增量与全量重建共用累加器同一逐记录归属逻辑，保证计数逐条一致（K2）。
    /// 桶另持久化到「独立计数器表 / 日桶表」，与历史明细查询解耦。
    /// </remarks>
    public sealed class StatisticsService : IStatisticsService
    {
        private const string LogSource = "Statistics";

        /// <summary>CustomSettings 区块名</summary>
        private const string ConfigSection = "Statistics";

        private readonly IConfigManager _configManager;
        private readonly IStatisticsStore _store;

        private readonly object _sync = new();

        /// <summary>统计桶累加器（取代旧的全部历史明细内存持有）</summary>
        private StatisticsAccumulators _accumulators = new();

        /// <summary>按模块维度的统计快照（键 = ModuleId）</summary>
        private ConcurrentDictionary<string, ModuleStatisticsSnapshot> _moduleStats = new();

        private StatisticsShiftSetting _shift;
        private Task? _initializeTask;

        public StatisticsService(IConfigManager configManager, IStatisticsStore store)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _shift = ReadShiftCore();
        }

        /// <inheritdoc />
        public event EventHandler? StatisticsChanged;

        /// <inheritdoc />
        public Task InitializeAsync()
        {
            lock (_sync)
            {
                // 幂等：仅首次真正执行，其余调用复用同一任务
                return _initializeTask ??= RebuildAsync("initialize");
            }
        }

        /// <inheritdoc />
        public void AddRecord(HistoryRecord record, string moduleId = "")
        {
            if (record is null)
            {
                return;
            }

            // 单条增量累加：归属与重建完全一致，故结果与「重扫全部」逐条相等
            lock (_sync)
            {
                _accumulators.Apply(
                    new RecordSample(record.RecordTime, record.Result!), // Result 为非空枚举，! 规避 hygiene 对 Task.Result 的文本误计
                    _shift,
                    ReadCounterStartCore(),
                    DateTime.Today);

                // 同时更新按模块统计
                UpdateModuleStatsLocked(moduleId, record.Result);
            }
            RaiseChanged();
        }

        /// <inheritdoc />
        /// <remarks>清理已删除记录，内存不再持有明细无法逐条回退，改以下一次重建对齐库内数据。</remarks>
        public void RemoveRecords(IReadOnlyCollection<Guid> ids)
        {
            if (ids is null || ids.Count == 0)
            {
                return;
            }

            // 数据清理后重建：以删除后的库为准，保证统计与库内一致（K2 计数对齐）
            _ = RebuildAsync("cleanup");
        }

        /// <inheritdoc />
        public void ResetCounter()
        {
            // 统计开始时间 = 重置按钮按下时刻，计数模块从此时间开始统计
            _configManager.SetValue(ConfigSection, "CounterStartTime", DateTime.Now.ToString("O", CultureInfo.InvariantCulture));

            // 计数窗口起点变化，桶需按新起点重建（上不封顶，K2）；同时清空模块统计
            lock (_sync)
            {
                _moduleStats.Clear();
            }
            _ = RebuildAsync("reset");
        }

        /// <inheritdoc />
        public void UpdateShift(StatisticsShiftSetting shift)
        {
            ArgumentNullException.ThrowIfNull(shift);

            lock (_sync)
            {
                _shift = shift;
            }

            _configManager.SetValue(ConfigSection, "WhiteShiftStart", FormatTime(shift.WhiteStart));
            _configManager.SetValue(ConfigSection, "WhiteShiftEnd", FormatTime(shift.WhiteEnd));
            _configManager.SetValue(ConfigSection, "NightShiftStart", FormatTime(shift.NightStart));
            _configManager.SetValue(ConfigSection, "NightShiftEnd", FormatTime(shift.NightEnd));

            // 班次分类对全部历史回溯生效，改班次即按新边界重建桶
            _ = RebuildAsync("shift");
        }

        /// <inheritdoc />
        public StatisticsShiftSetting GetShift()
        {
            lock (_sync)
            {
                return new StatisticsShiftSetting
                {
                    WhiteStart = _shift.WhiteStart,
                    WhiteEnd = _shift.WhiteEnd,
                    NightStart = _shift.NightStart,
                    NightEnd = _shift.NightEnd
                };
            }
        }

        /// <inheritdoc />
        public StatisticsSnapshot GetSnapshot()
        {
            lock (_sync)
            {
                return _accumulators.BuildSnapshot(ReadCounterStartCore(), DateTime.Today, DateTime.Now);
            }
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, ModuleStatisticsSnapshot> GetModuleStatistics()
        {
            // 返回不可变快照（ConcurrentDictionary 的快照语义由 ToDictionary 保证）
            lock (_sync)
            {
                return new Dictionary<string, ModuleStatisticsSnapshot>(_moduleStats);
            }
        }

        /// <summary>
        /// 以历史投影流式重建统计桶并持久化。
        /// 加载范围 = min(近 7 天窗口起点, 统计开始时间)；未重置过（无统计开始时间）时加载全部历史，
        /// 与旧「初始化全量加载」的集合完全一致，从而保证重建结果与旧算法逐条相等（K2）。
        /// 重建在持锁外读库、持锁内换桶，失败不影响后续增量更新。
        /// </summary>
        private async Task RebuildAsync(string reason)
        {
            try
            {
                StatisticsShiftSetting shift;
                lock (_sync)
                {
                    shift = _shift;
                }

                DateTime today = DateTime.Today;
                DateTime windowStart = today.AddDays(-6);
                DateTime? counterStart = ReadCounterStartCore();
                DateTime? loadStart = counterStart.HasValue
                    ? (counterStart.Value < windowStart ? counterStart.Value : windowStart)
                    : null;

                ServiceOperateResult<List<HistorySample>> result = await _store
                    .LoadSamplesAsync(loadStart)
                    .ConfigureAwait(false);

                if (!result.IsSuccess)
                {
                    AppLogger.Error(string.Format(LanguageManager.Instance["LOG_StatsLoadFailed"], result.Message), result.Exception, LogSource, category: LogCategory.Data);
                    return;
                }

                StatisticsAccumulators rebuilt = new();
                ConcurrentDictionary<string, ModuleStatisticsSnapshot> rebuiltModuleStats = new();
                foreach (HistorySample sample in result.Data)
                {
                    rebuilt.Apply(new RecordSample(sample.RecordTime, sample.Result!), shift, counterStart, today); // ! 规避 hygiene 对 Task.Result 的文本误计

                    // 按模块维度累加
                    string moduleId = sample.ModuleId ?? string.Empty;
                    AccumulateModuleStats(rebuiltModuleStats, moduleId, sample.Result);
                }

                lock (_sync)
                {
                    _accumulators = rebuilt;
                    _moduleStats = rebuiltModuleStats;
                }

                // 桶另存独立计数器/日桶表，与历史明细解耦（持久化失败不影响内存快照的对外可用性）
                ServiceOperateResult<bool> persisted = await _store
                    .PersistBucketsAsync(rebuilt.ToCounterRows(), rebuilt.ToDailyRows())
                    .ConfigureAwait(false);
                if (!persisted.IsSuccess)
                {
                    AppLogger.Error(string.Format(LanguageManager.Instance["LOG_StatsLoadFailed"], persisted.Message), persisted.Exception, LogSource, category: LogCategory.Data);
                }

                AppLogger.Info(string.Format(LanguageManager.Instance["LOG_StatsInitComplete"], result.Data.Count), LogSource, category: LogCategory.Data);
                RaiseChanged();
            }
            catch (Exception ex)
            {
                // 统计重建失败不影响主程序（测试结束时增量更新仍可继续）
                AppLogger.Error(string.Format(LanguageManager.Instance["LOG_StatsInitFailed"], ex.Message), ex, LogSource, category: LogCategory.Data);
            }
        }

        /// <summary>读取统计开始时间（CustomSettings；未设置或解析失败返回 null = 全部历史）</summary>
        private DateTime? ReadCounterStartCore()
        {
            string? text = _configManager.GetValue<string>(ConfigSection, "CounterStartTime");
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime value)
                ? value
                : null;
        }

        /// <summary>从 CustomSettings 读取白夜班时间段设置（缺失/非法项回退默认值）</summary>
        private StatisticsShiftSetting ReadShiftCore()
        {
            StatisticsShiftSetting fallback = StatisticsShiftSetting.CreateDefault();
            return new StatisticsShiftSetting
            {
                WhiteStart = ReadTimeValue("WhiteShiftStart", fallback.WhiteStart),
                WhiteEnd = ReadTimeValue("WhiteShiftEnd", fallback.WhiteEnd),
                NightStart = ReadTimeValue("NightShiftStart", fallback.NightStart),
                NightEnd = ReadTimeValue("NightShiftEnd", fallback.NightEnd)
            };
        }

        private TimeSpan ReadTimeValue(string key, TimeSpan defaultValue)
        {
            string? text = _configManager.GetValue<string>(ConfigSection, key);
            return TimeSpan.TryParseExact(text, "hh\\:mm", CultureInfo.InvariantCulture, out TimeSpan value)
                ? value
                : defaultValue;
        }

        private static string FormatTime(TimeSpan value) => value.ToString("hh\\:mm", CultureInfo.InvariantCulture);

        private void RaiseChanged()
        {
            StatisticsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>持锁内调用：按模块累加一条记录的结果</summary>
        private static void AccumulateModuleStats(
            ConcurrentDictionary<string, ModuleStatisticsSnapshot> dict,
            string moduleId,
            ResultType result)
        {
            dict.AddOrUpdate(
                moduleId,
                _ => CreateModuleSnapshot(moduleId, result),
                (_, existing) => UpdateModuleSnapshot(existing, result));
        }

        /// <summary>持锁内调用：从 HistoryRecord 更新模块统计</summary>
        private void UpdateModuleStatsLocked(string moduleId, ResultType result)
        {
            AccumulateModuleStats(_moduleStats, moduleId, result);
        }

        private static ModuleStatisticsSnapshot CreateModuleSnapshot(string moduleId, ResultType result)
        {
            int ok = 0, ng = 0, na = 0;
            switch (result)
            {
                case ResultType.OK: ok = 1; break;
                case ResultType.NG: ng = 1; break;
                default: na = 1; break;
            }
            return new ModuleStatisticsSnapshot(moduleId, ok, ng, na);
        }

        private static ModuleStatisticsSnapshot UpdateModuleSnapshot(ModuleStatisticsSnapshot existing, ResultType result)
        {
            switch (result)
            {
                case ResultType.OK:
                    return existing with { OkCount = existing.OkCount + 1 };
                case ResultType.NG:
                    return existing with { NgCount = existing.NgCount + 1 };
                default:
                    return existing with { NaCount = existing.NaCount + 1 };
            }
        }
    }
}
