using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;

namespace AppFramework.Client.Tests.Math;

/// <summary>
/// 方程包络的表达式缓存治理（阶段 4 D5）。
///
/// 背景：<c>CurveMath.EnvelopeExpressionCache</c> 原本是裸 <c>ConcurrentDictionary</c>（只增不减），
/// 键为用户可编辑的 Flee 表达式串（键空间开放），已改为 <c>BoundedLruCache</c>（有界、近似 LRU）。
/// 直接改造带来的语义差异有两处必须锁死：
/// 1) 缓存不提供 GetOrAdd，改为「未命中 → 现场编译 → 写回」，并发下同一表达式可能被编译多次（后写者胜）；
/// 2) 条目会被淘汰，被淘汰的表达式再次使用时必须能重新编译并给出与首次完全一致的判定结论。
///
/// 若这两点回归，表现为「同样的包络配置，判定结果随调用次数/并发时序漂移」，
/// 属于 OK/NG 判定的静默错误，肉眼无法发现，故用确定性断言锁定（G1-7 配对测试）。
///
/// 全部用例仅传入内存数组，无 UI / 硬件 / 数据库依赖。
/// </summary>
public sealed class CurveMathEnvelopeCacheTests
{
    /// <summary>缓存条目上限（与 <c>CurveMath.MaxEnvelopeExpressionCacheEntries</c> 一致；用于制造淘汰）。</summary>
    private const int CacheCapacity = 64;

    /// <summary>
    /// 上下限为 <c>x ± k</c>、曲线 Y 恒为 0 时：点 x 越界 ⟺ lower = x - k &gt; 0，即 x &gt; k。
    /// x 取 0..4 故 k ≥ 4 全部点在带内（OK），k &lt; 4 时首个越界在索引 k+1、共 4-k 个点越界（NG）。
    /// 于是「同一个 k」对应一个确定的判定结论，可作为缓存命中/淘汰前后的对照基准。
    /// </summary>
    private static EnvelopeResult Evaluate(int k, bool strict = false)
    {
        double[] x = [0, 1, 2, 3, 4];
        double[] y = [0, 0, 0, 0, 0];
        EnvelopeSpec spec = new()
        {
            Mode = EnvelopeMode.Equation,
            UpperExpression = $"x + {k}",
            LowerExpression = $"x - {k}",
        };
        return CurveMath.EvaluateEnvelope(new CurveData(x, y), spec, strict);
    }

    [Fact]
    public void RepeatedEvaluation_IsStable()
    {
        // 命中缓存后逐点复用同一个 Context（变量表被反复覆写），必须每次都得到相同结论
        EnvelopeResult first = Evaluate(2);
        EnvelopeResult second = Evaluate(2);
        EnvelopeResult third = Evaluate(2);

        Assert.Null(first.Error);          // D5 修复回归点：Flee 需要编译期声明自变量，否则这里永远带错误
        Assert.False(first.IsOk);
        Assert.Equal(first.FirstViolationIndex, second.FirstViolationIndex);
        Assert.Equal(first.FirstViolationIndex, third.FirstViolationIndex);
        Assert.Equal(3, first.FirstViolationIndex);   // k=2：x=0..2 在带内，首个越界在索引 3（x=3）
    }

    [Fact]
    public void InRangeEnvelope_EvaluatesOk()
    {
        Assert.True(Evaluate(5).IsOk);
        Assert.True(Evaluate(5, strict: true).IsOk);
    }

    [Fact]
    public void EvictedExpression_IsRecompiledWithIdenticalVerdict()
    {
        EnvelopeResult baseline = Evaluate(0);
        Assert.False(baseline.IsOk);

        // 装入超过容量数量的不同表达式，把 k=0 那条挤出缓存
        for (int k = 1; k <= CacheCapacity + 8; k++)
        {
            Evaluate(k);
        }

        EnvelopeResult afterEviction = Evaluate(0);

        Assert.Equal(baseline.IsOk, afterEviction.IsOk);
        Assert.Equal(baseline.FirstViolationIndex, afterEviction.FirstViolationIndex);
        Assert.Equal(baseline.Error, afterEviction.Error);
    }

    [Fact]
    public void Overflow_RingOfExpressions_KeepsEveryVerdictCorrect()
    {
        // 反复轮转一批表达式（模拟多方案/多工位轮流判定），越界项始终要被正确判 NG
        for (int round = 0; round < 3; round++)
        {
            for (int k = 0; k < CacheCapacity + 10; k++)
            {
                EnvelopeResult result = Evaluate(k);
                Assert.Equal(k >= 4, result.IsOk);
            }
        }
    }

    [Fact]
    public void ConcurrentDistinctExpressions_AllEvaluateCorrectly()
    {
        // 「先查后编译再写回」在并发下可能重复编译同一表达式（各自持有独立实例），结论不得受影响
        int[] keys = Enumerable.Range(0, CacheCapacity * 2).ToArray();
        EnvelopeResult[] results = new EnvelopeResult[keys.Length];

        Parallel.For(0, keys.Length, i => results[i] = Evaluate(keys[i]));

        for (int i = 0; i < keys.Length; i++)
        {
            Assert.Equal(keys[i] >= 4, results[i].IsOk);
        }
    }

    [Fact]
    public void ConcurrentSameExpression_IsThreadSafe()
    {
        // 同一表达式被多线程同时首次求值：lock (cached.Sync) 保证逐点求值不互相踩踏变量表
        EnvelopeResult[] results = new EnvelopeResult[16];

        Parallel.For(0, results.Length, i => results[i] = Evaluate(2, strict: true));

        foreach (EnvelopeResult result in results)
        {
            Assert.False(result.IsOk);
            Assert.Equal(2, result.ViolationCount);   // k=2：仅 x=3、x=4 两点越界
        }
    }

    [Fact]
    public void SameTextDifferentVariableName_DoesNotCollide()
    {
        // 缓存键含变量名：先编译“合法配对”（变量 p + 文本 p+5），再用同一文本配默认变量 x（必为误配），
        // 不得命中前一个实例把 p 当 0 算出常量 5，必须如实报“求值失败”
        CurveData curve = new([0, 1, 2, 3, 4], [0, 0, 0, 0, 0]);
        EnvelopeSpec legal = new()
        {
            Mode = EnvelopeMode.Equation,
            UpperExpression = "p + 5",
            LowerExpression = "p - 5",
            VariableName = "p",
        };
        EnvelopeResult ok = CurveMath.EvaluateEnvelope(curve, legal, strict: true);
        Assert.Null(ok.Error);
        Assert.True(ok.IsOk);

        EnvelopeSpec misuse = new()
        {
            Mode = EnvelopeMode.Equation,
            UpperExpression = "p + 5",
            LowerExpression = "-100",
        };
        EnvelopeResult bad = CurveMath.EvaluateEnvelope(curve, misuse, strict: true);

        Assert.False(bad.IsOk);
        Assert.Contains("上限表达式求值失败", bad.Error);
    }

    [Fact]
    public void InvalidExpression_ReportsErrorEveryTime()
    {
        EnvelopeSpec spec = new()
        {
            Mode = EnvelopeMode.Equation,
            UpperExpression = "x +",
            LowerExpression = "0 - 100",
        };
        CurveData curve = new([0, 1], [0, 0]);

        EnvelopeResult first = CurveMath.EvaluateEnvelope(curve, spec);
        EnvelopeResult second = CurveMath.EvaluateEnvelope(curve, spec);

        Assert.False(first.IsOk);
        Assert.Contains("上限表达式求值失败", first.Error);
        Assert.Equal(first.Error, second.Error);
    }

    [Fact]
    public void MissingExpression_ReportsConfigurationError()
    {
        CurveData curve = new([0, 1], [0, 0]);
        EnvelopeSpec spec = new() { Mode = EnvelopeMode.Equation, UpperExpression = "x + 1" };

        EnvelopeResult result = CurveMath.EvaluateEnvelope(curve, spec);

        Assert.False(result.IsOk);
        Assert.Equal("方程包络缺少上限或下限表达式", result.Error);
    }
}
