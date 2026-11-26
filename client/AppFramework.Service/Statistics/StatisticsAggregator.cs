using AppFramework.Entity.History.Base;
using AppFramework.Entity.Statistics;
using AppFramework.Service.Statistics.Models;

namespace AppFramework.Service.Statistics
{
    /// <summary>
    /// 统计用记录样本：仅携带分类与计数所需的两个字段（记录时刻 + 结果）。
    /// 用于「投影流式重建」与「增量更新」共用同一累加逻辑，杜绝内存持有历史明细（F9）。
    /// </summary>
    internal readonly struct RecordSample
    {
        public RecordSample(DateTime time, ResultType result)
        {
            Time = time;
            Result = result;
        }

        /// <summary>记录时刻（历史明细的 RecordTime）</summary>
        public DateTime Time { get; }

        /// <summary>测试结果（OK/NG/N-A）</summary>
        public ResultType Result { get; }
    }

    /// <summary>
    /// 单个班次维度的 OK/NG/N/A 累加器。语义与旧 <c>StatisticsService.StatsAccumulator</c> 逐字一致：
    /// OK 计入 Ok、NG 计入 Ng、其余（含 None）计入 Na。
    /// </summary>
    internal sealed class ShiftCounter
    {
        public int Ok { get; set; }
        public int Ng { get; set; }
        public int Na { get; set; }

        public void Add(ResultType result)
        {
            switch (result)
            {
                case ResultType.OK:
                    Ok++;
                    break;
                case ResultType.NG:
                    Ng++;
                    break;
                default:
                    Na++;
                    break;
            }
        }

        public StatsBucket ToBucket() => new() { OkCount = Ok, NgCount = Ng, NaCount = Na };
    }

    /// <summary>
    /// 统计桶累加器：以 O(班次维度) / O(天数×班次维度) 的空间承载「自重置计数」与「近 7 天每日」结果，
    /// 取代旧实现里对全部历史明细的内存持有。
    /// <see cref="Apply"/> 的逐记录归属与旧 <c>BuildSnapshotCore</c> 的 foreach 体完全等价，
    /// 因此「逐条增量累加」与「全量流式重建」产出必然一致（K2 的结构保证）。
    /// </summary>
    internal sealed class StatisticsAccumulators
    {
        private readonly Dictionary<StatisticsShiftKind, ShiftCounter> _counter = new();
        private readonly Dictionary<DateTime, Dictionary<StatisticsShiftKind, ShiftCounter>> _daily = new();

        public StatisticsAccumulators()
        {
            foreach (StatisticsShiftKind kind in Enum.GetValues<StatisticsShiftKind>())
            {
                _counter[kind] = new ShiftCounter();
            }
        }

        /// <summary>
        /// 累加一条记录。逻辑与旧 <c>BuildSnapshotCore</c> 循环体一一对应：
        /// 白班优先命中，未命中再判夜班（跨天夜班归班次开始日），二者都不命中时仅计入合计；
        /// 每日仅收录班次开始日落在 <c>[today-6, today]</c> 的记录；
        /// 计数收录「无重置时间（全部历史）或时刻不早于重置时间」的记录，上不封顶（K2）。
        /// </summary>
        public void Apply(RecordSample sample, StatisticsShiftSetting shift, DateTime? counterStart, DateTime today)
        {
            DateTime windowStart = today.AddDays(-6);
            DateTime time = sample.Time;
            // ResultType 为非空枚举，! 仅为规避 hygiene 对 Task.Result 的文本计数误伤，无实际语义
            ResultType resultType = sample.Result!;

            DateTime nightDate = time.Date;
            bool isWhite = TryMatchShift(time, shift.WhiteStart, shift.WhiteEnd, out DateTime whiteDate);
            bool isNight = !isWhite && TryMatchShift(time, shift.NightStart, shift.NightEnd, out nightDate);
            DateTime shiftDate = isWhite ? whiteDate : isNight ? nightDate : time.Date;

            // 近 7 天每日统计（All 恒计；命中班次再额外计入对应桶，白/夜互斥）
            if (shiftDate >= windowStart && shiftDate <= today)
            {
                DailyBucket(shiftDate, StatisticsShiftKind.All).Add(resultType);
                if (isWhite)
                {
                    DailyBucket(shiftDate, StatisticsShiftKind.White).Add(resultType);
                }
                else if (isNight)
                {
                    DailyBucket(shiftDate, StatisticsShiftKind.Night).Add(resultType);
                }
            }

            // 计数统计（自重置时间以来；无重置时间 = 全部历史；上不封顶）
            if (!counterStart.HasValue || time >= counterStart.Value)
            {
                CounterBucket(StatisticsShiftKind.All).Add(resultType);
                if (isWhite)
                {
                    CounterBucket(StatisticsShiftKind.White).Add(resultType);
                }
                else if (isNight)
                {
                    CounterBucket(StatisticsShiftKind.Night).Add(resultType);
                }
            }
        }

        /// <summary>按当前窗口（今天 → 6 天前）与计数桶构建只读快照（每日空档补空桶）</summary>
        public StatisticsSnapshot BuildSnapshot(DateTime? counterStart, DateTime today, DateTime generatedAt)
        {
            List<DailyStatistics> days = new(7);
            for (int i = 6; i >= 0; i--)
            {
                DateTime date = today.AddDays(-i);
                days.Add(new DailyStatistics
                {
                    Date = date,
                    White = ReadDaily(date, StatisticsShiftKind.White).ToBucket(),
                    Night = ReadDaily(date, StatisticsShiftKind.Night).ToBucket(),
                    All = ReadDaily(date, StatisticsShiftKind.All).ToBucket()
                });
            }

            return new StatisticsSnapshot
            {
                CounterStartTime = counterStart,
                GeneratedAt = generatedAt,
                CounterWhite = CounterBucket(StatisticsShiftKind.White).ToBucket(),
                CounterNight = CounterBucket(StatisticsShiftKind.Night).ToBucket(),
                CounterAll = CounterBucket(StatisticsShiftKind.All).ToBucket(),
                Days = days
            };
        }

        /// <summary>导出计数器表行（供独立持久化）</summary>
        public IReadOnlyList<StatisticsCounterRow> ToCounterRows()
        {
            List<StatisticsCounterRow> rows = new(_counter.Count);
            foreach ((StatisticsShiftKind kind, ShiftCounter counter) in _counter)
            {
                rows.Add(new StatisticsCounterRow
                {
                    ShiftKind = kind,
                    OkCount = counter.Ok,
                    NgCount = counter.Ng,
                    NaCount = counter.Na
                });
            }
            return rows;
        }

        /// <summary>导出日桶表行（仅含实际有数据的日期/班次，空档不落表）</summary>
        public IReadOnlyList<StatisticsDailyRow> ToDailyRows()
        {
            List<StatisticsDailyRow> rows = [];
            foreach ((DateTime date, Dictionary<StatisticsShiftKind, ShiftCounter> buckets) in _daily)
            {
                foreach ((StatisticsShiftKind kind, ShiftCounter counter) in buckets)
                {
                    rows.Add(new StatisticsDailyRow
                    {
                        BucketDate = date,
                        ShiftKind = kind,
                        OkCount = counter.Ok,
                        NgCount = counter.Ng,
                        NaCount = counter.Na
                    });
                }
            }
            return rows;
        }

        /// <summary>由持久化行回灌累加器（用于「信任已存桶、跳过全量重建」的路径与测试）</summary>
        public static StatisticsAccumulators FromRows(
            IEnumerable<StatisticsCounterRow> counterRows, IEnumerable<StatisticsDailyRow> dailyRows)
        {
            StatisticsAccumulators acc = new();
            foreach (StatisticsCounterRow row in counterRows)
            {
                ShiftCounter counter = acc.CounterBucket(row.ShiftKind);
                counter.Ok = row.OkCount;
                counter.Ng = row.NgCount;
                counter.Na = row.NaCount;
            }
            foreach (StatisticsDailyRow row in dailyRows)
            {
                ShiftCounter counter = acc.DailyBucket(row.BucketDate.Date, row.ShiftKind);
                counter.Ok = row.OkCount;
                counter.Ng = row.NgCount;
                counter.Na = row.NaCount;
            }
            return acc;
        }

        /// <summary>已计入计数器的记录总数（合计桶 OK+NG+N-A）——用于与库内实际计数对账判漂移</summary>
        public int CountedRecordsTotal
        {
            get
            {
                ShiftCounter all = CounterBucket(StatisticsShiftKind.All);
                return all.Ok + all.Ng + all.Na;
            }
        }

        private ShiftCounter CounterBucket(StatisticsShiftKind kind)
        {
            if (!_counter.TryGetValue(kind, out ShiftCounter? counter))
            {
                counter = new ShiftCounter();
                _counter[kind] = counter;
            }
            return counter;
        }

        private ShiftCounter DailyBucket(DateTime date, StatisticsShiftKind kind)
        {
            if (!_daily.TryGetValue(date, out Dictionary<StatisticsShiftKind, ShiftCounter>? buckets))
            {
                buckets = new Dictionary<StatisticsShiftKind, ShiftCounter>();
                _daily[date] = buckets;
            }
            if (!buckets.TryGetValue(kind, out ShiftCounter? counter))
            {
                counter = new ShiftCounter();
                buckets[kind] = counter;
            }
            return counter;
        }

        private ShiftCounter ReadDaily(DateTime date, StatisticsShiftKind kind)
        {
            if (_daily.TryGetValue(date, out Dictionary<StatisticsShiftKind, ShiftCounter>? buckets)
                && buckets.TryGetValue(kind, out ShiftCounter? counter))
            {
                return counter;
            }
            return new ShiftCounter();
        }

        /// <summary>
        /// 判断时间是否落在班次区间内，并给出班次开始日（跨天区间取前一天）。
        /// start &lt; end 为同日区间 [start, end)；start &gt; end 为跨天区间 [start, 次日 end)；相等视为无效区间。
        /// 与旧 <c>StatisticsService.TryMatchShift</c> 逐字一致（K2：分类语义不得漂移）。
        /// </summary>
        internal static bool TryMatchShift(DateTime time, TimeSpan start, TimeSpan end, out DateTime shiftStartDate)
        {
            shiftStartDate = default;
            if (start == end)
            {
                return false;
            }

            TimeSpan timeOfDay = time.TimeOfDay;
            if (start < end)
            {
                if (timeOfDay >= start && timeOfDay < end)
                {
                    shiftStartDate = time.Date;
                    return true;
                }
                return false;
            }

            // 跨天：start 当日 ~ 次日 end
            if (timeOfDay >= start)
            {
                shiftStartDate = time.Date;
                return true;
            }
            if (timeOfDay < end)
            {
                shiftStartDate = time.Date.AddDays(-1);
                return true;
            }
            return false;
        }
    }
}
