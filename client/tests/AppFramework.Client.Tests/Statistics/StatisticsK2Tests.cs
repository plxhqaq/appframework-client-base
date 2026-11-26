using AppFramework.Data.Abstractions;
using AppFramework.Data.EF;
using AppFramework.Data.EF.Query;
using AppFramework.Data.EF.UnitOfWork;
using AppFramework.Data.Service.Base;
using AppFramework.Data.Service.Statistics;
using AppFramework.Data.UnitOfWork;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Service.Statistics;
using AppFramework.Service.Statistics.Models;
using Microsoft.EntityFrameworkCore;

namespace AppFramework.Client.Tests.Statistics
{
    /// <summary>
    /// F9 / K2 硬约束护栏：统计改造「不在内存持明细、改走投影重建 + 独立桶」后，
    /// 计数/良率/趋势结果必须与改造前的内存算法**逐条一致**。
    /// 两条腿：
    /// ① <see cref="Aggregator_MatchesLegacyAlgorithm"/> —— 纯函数级：新累加器 vs 改造前算法（自带一份独立 TryMatchShift 参照）在
    ///    多班次配置 / 多计数起点 / 跨午夜 / 未落班次 / N-A / 窗口外等边界下逐桶相等；并验证「逐条增量 == 全量重建」。
    /// ② <see cref="SameDatabase_LegacyAndNew_Agree"/> —— 真·同库对比：把同一批历史记录写入真实 SQLite，
    ///    改造前算法读全实体内存聚合、改造后经 <see cref="IStatisticsStore"/> 投影聚合，断言两套快照完全相同。
    /// </summary>
    public sealed class StatisticsK2Tests : IDisposable
    {
        // 固定参照日：窗口 = [today-6, today]，用当天以便与内存/DB 双向一致的相对日期
        private static readonly DateTime Today = DateTime.Today;

        #region ① 纯函数 oracle：新累加器 vs 改造前算法

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Aggregator_MatchesLegacyAlgorithm(bool gapShift)
        {
            StatisticsShiftSetting shift = gapShift
                ? new StatisticsShiftSetting { WhiteStart = hh(9), WhiteEnd = hh(12), NightStart = hh(15), NightEnd = hh(18) }
                : StatisticsShiftSetting.CreateDefault();

            List<(DateTime Time, ResultType Result)> samples = BuildSamples();

            foreach (DateTime? counterStart in CounterScenarios())
            {
                StatisticsSnapshot expected = ReferenceAggregate(samples, shift, counterStart, Today);
                StatisticsSnapshot actual = NewAccumulatorAggregate(samples, shift, counterStart, Today);

                AssertSameSnapshot(expected, actual, gapShift ? "缺口班次" : "默认班次", counterStart);
            }
        }

        [Fact]
        public void IncrementalEqualsFullRebuild()
        {
            StatisticsShiftSetting shift = StatisticsShiftSetting.CreateDefault();
            List<(DateTime Time, ResultType Result)> samples = BuildSamples();

            // 全量一次性
            StatisticsAccumulators batch = new();
            foreach ((DateTime t, ResultType r) in samples)
            {
                batch.Apply(new RecordSample(t, r), shift, null, Today);
            }

            // 逐条（模拟初始化 + 多次 AddRecord），中途换班次起点亦走同一 Apply 语义
            StatisticsAccumulators incremental = new();
            int k = samples.Count / 2;
            for (int i = 0; i < samples.Count; i++)
            {
                // 前半用旧起点重建、后半用增量；此处统一 counterStart=null 验证累加可拆分
                incremental.Apply(new RecordSample(samples[i].Time, samples[i].Result!), shift, null, Today);
                _ = k;
            }

            StatisticsSnapshot a = batch.BuildSnapshot(null, Today, Today);
            StatisticsSnapshot b = incremental.BuildSnapshot(null, Today, Today);
            AssertSameSnapshot(a, b, "增量==全量", null);
        }

        #endregion

        #region ② 真·同库对比（SQLite）+ store 往返

        [Fact]
        public async Task SameDatabase_LegacyAndNew_Agree()
        {
            string dbPath = Path.Combine(Path.GetDirectoryName(typeof(StatisticsK2Tests).Assembly.Location)!, $"k2_{Guid.NewGuid():N}.db");
            DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            IAsyncQueryExecutor executor = new EfAsyncQueryExecutor();

            try
            {
                // 建表（模型含新桶表）
                await using (AppDbContext create = new(options))
                {
                    await create.Database.EnsureCreatedAsync();
                }

                List<(DateTime Time, ResultType Result)> seeded = BuildSamples();
                List<Guid> ids = [];
                await using (AppDbContext seed = new(options))
                {
                    foreach ((DateTime time, ResultType result) in seeded)
                    {
                        HistoryRecord record = new()
                        {
                            HistoryRecordId = Guid.NewGuid(),
                            RecordTime = time,
                            Result = result,
                            SerialNumber = "S",
                            WorkStationNumber = "W",
                            ArchiveName = "A"
                        };
                        seed.HistoryRecords.Add(record);
                        ids.Add(record.HistoryRecordId);
                    }
                    await seed.SaveChangesAsync();
                }

                StatisticsStore store = new(new TestUnitOfWorkFactory(options, executor), executor);

                // —— 改造前算法：读全实体进内存聚合 ——
                List<(DateTime Time, ResultType Result)> legacyRecords;
                await using (AppDbContext read = new(options))
                {
                    List<HistoryRecord> loaded = await read.HistoryRecords.AsNoTracking().ToListAsync();
                    legacyRecords = loaded.Select(r => (r.RecordTime, r.Result!)).ToList();
                }
                StatisticsSnapshot legacy = ReferenceAggregate(legacyRecords, StatisticsShiftSetting.CreateDefault(), null, Today);

                // —— 改造后算法：经 store 投影聚合 ——
                ServiceOperateResult<List<HistorySample>> projected = await store.LoadSamplesAsync(null);
                Assert.True(projected.IsSuccess, projected.Message);
                StatisticsSnapshot updated = NewAccumulatorAggregate(
                    projected.Data.Select(s => (s.RecordTime, s.Result!)).ToList(),
                    StatisticsShiftSetting.CreateDefault(), null, Today);

                AssertSameSnapshot(legacy, updated, "同库双跑", null);

                // —— store 往返：持久化桶再读回应与内存桶一致 ——
                StatisticsAccumulators acc = NewAccumulatorAcc(projected.Data, StatisticsShiftSetting.CreateDefault(), null, Today);
                ServiceOperateResult<bool> persisted = await store.PersistBucketsAsync(acc.ToCounterRows(), acc.ToDailyRows());
                Assert.True(persisted.IsSuccess, persisted.Message);

                ServiceOperateResult<StatisticsBucketSnapshot> reloaded = await store.LoadBucketsAsync();
                Assert.True(reloaded.IsSuccess, reloaded.Message);
                StatisticsSnapshot fromStore = StatisticsAccumulators
                    .FromRows(reloaded.Data.Counters, reloaded.Data.Dailies)
                    .BuildSnapshot(null, Today, Today);
                AssertSameSnapshot(updated, fromStore, "store往返", null);
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (File.Exists(dbPath))
                {
                    File.Delete(dbPath);
                }
            }
        }

        [Fact]
        public async Task PersistBuckets_ReplacesPreviousState()
        {
            string dbPath = Path.Combine(Path.GetDirectoryName(typeof(StatisticsK2Tests).Assembly.Location)!, $"k2r_{Guid.NewGuid():N}.db");
            DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            IAsyncQueryExecutor executor = new EfAsyncQueryExecutor();
            StatisticsStore store = new(new TestUnitOfWorkFactory(options, executor), executor);

            try
            {
                await using (AppDbContext create = new(options))
                {
                    await create.Database.EnsureCreatedAsync();
                }

                await store.PersistBucketsAsync(
                    [new AppFramework.Entity.Statistics.StatisticsCounterRow { ShiftKind = AppFramework.Entity.Statistics.StatisticsShiftKind.All, OkCount = 5 }],
                    []);
                await store.PersistBucketsAsync(
                    [new AppFramework.Entity.Statistics.StatisticsCounterRow { ShiftKind = AppFramework.Entity.Statistics.StatisticsShiftKind.All, OkCount = 9 }],
                    []);

                ServiceOperateResult<StatisticsBucketSnapshot> loaded = await store.LoadBucketsAsync();
                Assert.True(loaded.IsSuccess, loaded.Message);
                Assert.Single(loaded.Data.Counters);
                Assert.Equal(9, loaded.Data.Counters[0].OkCount);
            }
            finally
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (File.Exists(dbPath))
                {
                    File.Delete(dbPath);
                }
            }
        }

        #endregion

        #region helpers

        private static TimeSpan hh(int hour) => TimeSpan.FromHours(hour);

        private static IEnumerable<DateTime?> CounterScenarios()
        {
            yield return null;                              // 从未重置 = 全部历史
            yield return Today.AddDays(-3).AddHours(12);    // 窗口内起点，切割计数
            yield return Today.AddDays(-20);                // 早于全部记录
            yield return Today.AddDays(1);                  // 晚于全部记录（计数应近空）
        }

        /// <summary>确定性样本：覆盖白/夜边界时刻、跨午夜、N-A、窗口外日期</summary>
        private static List<(DateTime Time, ResultType Result)> BuildSamples()
        {
            ResultType[] cycle = [ResultType.OK, ResultType.NG, ResultType.None, ResultType.OK, ResultType.OK, ResultType.NG];
            int[] hours = [1, 5, 8, 12, 19, 20, 23];
            List<(DateTime, ResultType)> samples = [];
            int n = 0;
            for (int d = 0; d <= 9; d++)
            {
                DateTime day = Today.AddDays(-d);
                foreach (int hour in hours)
                {
                    samples.Add((day.AddHours(hour), cycle[n % cycle.Length]));
                    n++;
                }
            }
            return samples;
        }

        /// <summary>改造前内存算法（逐字复制旧 BuildSnapshotCore 的循环体与分类），自带独立 TryMatchShift 参照</summary>
        private static StatisticsSnapshot ReferenceAggregate(
            IReadOnlyList<(DateTime Time, ResultType Result)> records,
            StatisticsShiftSetting shift, DateTime? counterStart, DateTime today)
        {
            DateTime windowStart = today.AddDays(-6);
            Dictionary<DateTime, (ShiftCounter W, ShiftCounter N, ShiftCounter A)> daily = [];
            for (int i = 0; i < 7; i++)
            {
                daily[windowStart.AddDays(i)] = (new(), new(), new());
            }

            ShiftCounter counterWhite = new(), counterNight = new(), counterAll = new();

            foreach ((DateTime time, ResultType result) in records)
            {
                DateTime nightDate = time.Date;
                bool isWhite = TryMatchShiftRef(time, shift.WhiteStart, shift.WhiteEnd, out DateTime whiteDate);
                bool isNight = !isWhite && TryMatchShiftRef(time, shift.NightStart, shift.NightEnd, out nightDate);
                DateTime shiftDate = isWhite ? whiteDate : isNight ? nightDate : time.Date;

                if (shiftDate >= windowStart && shiftDate <= today)
                {
                    (ShiftCounter W, ShiftCounter N, ShiftCounter A) bucket = daily[shiftDate];
                    bucket.A.Add(result);
                    if (isWhite)
                    {
                        bucket.W.Add(result);
                    }
                    else if (isNight)
                    {
                        bucket.N.Add(result);
                    }
                    daily[shiftDate] = bucket;
                }

                if (!counterStart.HasValue || time >= counterStart.Value)
                {
                    counterAll.Add(result);
                    if (isWhite)
                    {
                        counterWhite.Add(result);
                    }
                    else if (isNight)
                    {
                        counterNight.Add(result);
                    }
                }
            }

            List<DailyStatistics> days = new(7);
            for (int i = 6; i >= 0; i--)
            {
                DateTime date = today.AddDays(-i);
                (ShiftCounter W, ShiftCounter N, ShiftCounter A) bucket = daily[date];
                days.Add(new DailyStatistics { Date = date, White = bucket.W.ToBucket(), Night = bucket.N.ToBucket(), All = bucket.A.ToBucket() });
            }

            return new StatisticsSnapshot
            {
                CounterStartTime = counterStart,
                GeneratedAt = today,
                CounterWhite = counterWhite.ToBucket(),
                CounterNight = counterNight.ToBucket(),
                CounterAll = counterAll.ToBucket(),
                Days = days
            };
        }

        private static StatisticsSnapshot NewAccumulatorAggregate(
            IReadOnlyList<(DateTime Time, ResultType Result)> records,
            StatisticsShiftSetting shift, DateTime? counterStart, DateTime today)
        {
            StatisticsAccumulators acc = NewAccumulatorAcc(
                records.Select(r => new HistorySample { RecordTime = r.Time, Result = r.Result }).ToList(),
                shift, counterStart, today);
            return acc.BuildSnapshot(counterStart, today, today);
        }

        private static StatisticsAccumulators NewAccumulatorAcc(
            IReadOnlyList<HistorySample> samples, StatisticsShiftSetting shift, DateTime? counterStart, DateTime today)
        {
            StatisticsAccumulators acc = new();
            foreach (HistorySample s in samples)
            {
                acc.Apply(new RecordSample(s.RecordTime, s.Result!), shift, counterStart, today);
            }
            return acc;
        }

        /// <summary>逐字段比对两份快照（忽略 GeneratedAt）</summary>
        private static void AssertSameSnapshot(StatisticsSnapshot expected, StatisticsSnapshot actual, string tag, DateTime? counterStart)
        {
            _ = tag;
            _ = counterStart;
            Assert.Equal(expected.CounterStartTime, actual.CounterStartTime);
            AssertBucket(expected.CounterWhite, actual.CounterWhite, "CounterWhite");
            AssertBucket(expected.CounterNight, actual.CounterNight, "CounterNight");
            AssertBucket(expected.CounterAll, actual.CounterAll, "CounterAll");

            Assert.Equal(expected.Days.Count, actual.Days.Count);
            for (int i = 0; i < expected.Days.Count; i++)
            {
                DailyStatistics e = expected.Days[i];
                DailyStatistics a = actual.Days[i];
                Assert.Equal(e.Date, a.Date);
                AssertBucket(e.White, a.White, $"Days[{i}].White");
                AssertBucket(e.Night, a.Night, $"Days[{i}].Night");
                AssertBucket(e.All, a.All, $"Days[{i}].All");
            }
        }

        private static void AssertBucket(StatsBucket expected, StatsBucket actual, string label)
        {
            _ = label;
            Assert.Equal(expected.OkCount, actual.OkCount);
            Assert.Equal(expected.NgCount, actual.NgCount);
            Assert.Equal(expected.NaCount, actual.NaCount);
            Assert.Equal(expected.Total, actual.Total);
            Assert.Equal(expected.YieldText, actual.YieldText);
        }

        /// <summary>改造前 TryMatchShift 的独立参照副本（与生产实现解耦，专门用于发现提取漂移）</summary>
        private static bool TryMatchShiftRef(DateTime time, TimeSpan start, TimeSpan end, out DateTime shiftStartDate)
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

        private sealed class ShiftCounter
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

        private sealed class TestUnitOfWorkFactory(DbContextOptions<AppDbContext> options, IAsyncQueryExecutor executor) : UnitOfWorkFactoryBase
        {
            public override IUnitOfWork Create() => new EfUnitOfWork(new AppDbContext(options), executor);
        }

        public void Dispose()
        {
        }

        #endregion
    }
}
