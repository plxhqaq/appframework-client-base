// ============================================================================
//  文件：RetryPolicyTests.cs
//  说明：阶段 4（代码质量 D2）——RetryPolicy 把 MQTT 重连、服务器网关重连、硬件重连巡检、
//        配置文件读写重试的四套手写退避收口成一份，这里守住它的四条契约：
//        1) 指数退避：首次取基数、逐次倍增、封顶生效、极大尝试次数不得溢出成无穷大；
//        2) 抖动：结果落在无抖动值的 0.5x~1.5x 内，且不得为负；
//        3) 状态化倍增（NextBackoffSeconds）：无历史取基数、倍增封顶、不溢出；
//        4) 重试循环：只重试判据认可的异常、次数用尽上抛最后一次异常、取消后不再白等。
//
//        为什么值得测：退避公式全仓共用后，一处算错会同时让 MQTT/服务器/硬件重连提速或停摆；
//        而"重试是否吞掉了不该重试的异常"属于只能在确定性单测里验证的行为（现场复现代价太高）。
// ============================================================================

using AppFramework.Core.Utils;

namespace AppFramework.Client.Tests.Core;

public sealed class RetryPolicyTests
{
    private static readonly TimeSpan Base1s = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Cap60s = TimeSpan.FromSeconds(60);

    // ===== 指数退避 =====

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ExponentialBackoff_FirstAttempt_ReturnsBase(int attempt)
    {
        Assert.Equal(Base1s, RetryPolicy.ExponentialBackoff(Base1s, attempt, Cap60s));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 8)]
    [InlineData(7, 64)]
    public void ExponentialBackoff_DoublesWhileBelowCap(int attempt, int expectedSeconds)
    {
        // 封顶给足，专看倍增本身对不对
        TimeSpan cap = TimeSpan.FromSeconds(1000);
        Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            RetryPolicy.ExponentialBackoff(Base1s, attempt, cap));
    }

    [Fact]
    public void ExponentialBackoff_AboveCap_IsClamped()
    {
        Assert.Equal(Cap60s, RetryPolicy.ExponentialBackoff(Base1s, 10, Cap60s));
    }

    [Fact]
    public void ExponentialBackoff_HugeAttempt_DoesNotOverflowToInfinity()
    {
        // 位移不设上限时 Math.Pow(2, 100000) = +Inf，Task.Delay 会拿到 Timeout.InfiniteTimeSpan 而永久挂起
        TimeSpan delay = RetryPolicy.ExponentialBackoff(Base1s, 100000, Cap60s);
        Assert.Equal(Cap60s, delay);
    }

    [Fact]
    public void ExponentialBackoff_NegativeBase_ClampsToZero()
    {
        // 配置被人为写成负数时不能把负时长传给 Task.Delay（会抛 ArgumentOutOfRangeException）
        Assert.Equal(TimeSpan.Zero, RetryPolicy.ExponentialBackoff(TimeSpan.FromSeconds(-5), 1, Cap60s));
    }

    [Fact]
    public void ExponentialBackoff_Jitter_StaysWithinHalfToDouble()
    {
        for (int i = 0; i < 200; i++)
        {
            TimeSpan delay = RetryPolicy.ExponentialBackoff(Base1s, 1, Cap60s, jitter: true);
            Assert.True(delay >= TimeSpan.FromMilliseconds(500), $"抖动下界被突破：{delay}");
            Assert.True(delay <= TimeSpan.FromMilliseconds(1500), $"抖动上界被突破：{delay}");
        }
    }

    // ===== 状态化倍增 =====

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    public void NextBackoffSeconds_NoHistory_ReturnsBase(int previous, int expected)
    {
        Assert.Equal(expected, RetryPolicy.NextBackoffSeconds(previous, baseSeconds: 1, maxSeconds: 60));
    }

    [Fact]
    public void NextBackoffSeconds_BaseAboveMax_IsClampedToMax()
    {
        Assert.Equal(10, RetryPolicy.NextBackoffSeconds(0, baseSeconds: 30, maxSeconds: 10));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(16, 32)]
    [InlineData(32, 60)] // 倍增后越界 → 取封顶
    [InlineData(60, 60)]
    [InlineData(int.MaxValue, 60)] // 倍增溢出前必须被挡住
    public void NextBackoffSeconds_DoublesAndCaps(int previous, int expected)
    {
        Assert.Equal(expected, RetryPolicy.NextBackoffSeconds(previous, baseSeconds: 1, maxSeconds: 60));
    }

    // ===== 重试循环 =====

    [Fact]
    public void Retry_TransientFailureThenSuccess_ReturnsValue()
    {
        int calls = 0;
        int result = RetryPolicy.Retry(
            () =>
            {
                calls++;
                if (calls < 3)
                {
                    throw new IOException("文件被占用");
                }

                return 42;
            },
            maxAttempts: 3,
            delayMilliseconds: 1,
            shouldRetry: ex => ex is IOException);

        Assert.Equal(42, result);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void Retry_NonRetryableException_PropagatesWithoutSecondAttempt()
    {
        int calls = 0;
        Assert.Throws<InvalidOperationException>(() => RetryPolicy.Retry<int>(
            () =>
            {
                calls++;
                throw new InvalidOperationException("配置模型不合法");
            },
            maxAttempts: 3,
            delayMilliseconds: 1,
            shouldRetry: ex => ex is IOException));

        Assert.Equal(1, calls);
    }

    [Fact]
    public void Retry_ExhaustsAttempts_RethrowsLastException()
    {
        int calls = 0;
        IOException last = Assert.Throws<IOException>(() => RetryPolicy.Retry<int>(
            () =>
            {
                calls++;
                throw new IOException($"attempt {calls}");
            },
            maxAttempts: 3,
            delayMilliseconds: 1,
            shouldRetry: ex => ex is IOException));

        Assert.Equal(3, calls);
        Assert.Equal("attempt 3", last.Message);
    }

    [Fact]
    public async Task RetryAsync_TransientFailureThenSuccess_ReturnsValue()
    {
        int calls = 0;
        string result = await RetryPolicy.RetryAsync(
            async () =>
            {
                calls++;
                await Task.Yield();
                if (calls < 2)
                {
                    throw new UnauthorizedAccessException("拒绝访问");
                }

                return "ok";
            },
            maxAttempts: 3,
            delayMilliseconds: 1,
            shouldRetry: ex => ex is UnauthorizedAccessException,
            CancellationToken.None);

        Assert.Equal("ok", result);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RetryAsync_CanceledToken_DoesNotKeepRetrying()
    {
        using var cts = new CancellationTokenSource();
        int calls = 0;

        await Assert.ThrowsAsync<IOException>(async () => await RetryPolicy.RetryAsync<int>(
            async () =>
            {
                calls++;
                await Task.Yield();
                cts.Cancel(); // 首轮失败即取消：后续不该再等退避
                throw new IOException("文件被占用");
            },
            maxAttempts: 5,
            delayMilliseconds: 5000,
            shouldRetry: ex => ex is IOException,
            cts.Token));

        Assert.Equal(1, calls);
    }
}
