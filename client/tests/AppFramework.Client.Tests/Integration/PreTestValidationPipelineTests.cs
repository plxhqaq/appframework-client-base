using AppFramework.Module.Integration;

namespace AppFramework.Client.Tests.Integration;

/// <summary>
/// <see cref="PreTestValidationPipeline"/> 的 fail-closed 语义：顺序执行、拒绝即中止、
/// 异常/超时/空结果一律折算为拒绝，未启用校验器直接跳过。
/// 为什么值得测：流水线是三个测试模块放行产品的唯一外部闸门，任何「异常当通过」的退化
/// 都会让未过 MES 校验的产品进入测试。
/// </summary>
public sealed class PreTestValidationPipelineTests
{
    private static PreTestValidationRequest NewRequest() =>
        new("1#工位", "工位一", "SN-001");

    private sealed class StubValidator : IPreTestValidator
    {
        private readonly Func<PreTestValidationRequest, CancellationToken, Task<PreTestValidationResult>> _run;

        public StubValidator(
            string validatorId,
            bool isEnabled,
            Func<PreTestValidationRequest, CancellationToken, Task<PreTestValidationResult>> run)
        {
            ValidatorId = validatorId;
            IsEnabled = isEnabled;
            _run = run;
        }

        public string ValidatorId { get; }

        public bool IsEnabled { get; }

        public Task<PreTestValidationResult> ValidateAsync(
            PreTestValidationRequest request,
            CancellationToken cancellationToken = default) => _run(request, cancellationToken);
    }

    private static IEnumerable<IPreTestValidator> Empty => [];

    [Fact]
    public async Task NoValidator_Permits()
    {
        PreTestValidationPipeline pipeline = new(Empty);

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.True(result.IsPermitted);
        Assert.False(pipeline.HasEnabledValidator);
    }

    [Fact]
    public async Task DisabledValidator_IsSkipped()
    {
        int calls = 0;
        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("MES", isEnabled: false, (_, _) =>
            {
                calls++;
                return Task.FromResult(PreTestValidationResult.Reject("MES", "E1", "不应被调用"));
            }),
        ]);

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.True(result.IsPermitted);
        Assert.Equal(0, calls);
        Assert.False(pipeline.HasEnabledValidator);
    }

    [Fact]
    public async Task Validators_RunInRegistrationOrder_AndStopAtFirstReject()
    {
        List<string> ran = [];
        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("FIRST", true, (_, _) =>
            {
                ran.Add("FIRST");
                return Task.FromResult(PreTestValidationResult.Reject("FIRST", "E1", "第一条即拒绝"));
            }),
            new StubValidator("SECOND", true, (_, _) =>
            {
                ran.Add("SECOND");
                return Task.FromResult(PreTestValidationResult.Permit("SECOND"));
            }),
        ]);

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.False(result.IsPermitted);
        Assert.Equal("FIRST", result.ValidatorId);
        Assert.Equal("E1", result.Code);
        Assert.Equal(["FIRST"], ran);
    }

    [Fact]
    public async Task AllValidatorsPermit_Permits()
    {
        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("A", true, (_, _) => Task.FromResult(PreTestValidationResult.Permit("A"))),
            new StubValidator("B", true, (_, _) => Task.FromResult(PreTestValidationResult.Permit("B"))),
        ]);

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.True(result.IsPermitted);
    }

    [Fact]
    public async Task ValidatorThrows_RejectsAsFailClosed()
    {
        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("BROKEN", true, (_, _) =>
                throw new InvalidOperationException("上游炸了")),
        ]);

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.False(result.IsPermitted);
        Assert.Equal("BROKEN", result.ValidatorId);
        Assert.Equal("VALIDATOR_EXCEPTION", result.Code);
        Assert.Contains("上游炸了", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidatorReturnsNull_RejectsAsFailClosed()
    {
        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("NULL", true, (_, _) => Task.FromResult<PreTestValidationResult>(null!)),
        ]);

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.False(result.IsPermitted);
        Assert.Equal("NULL", result.ValidatorId);
        Assert.Equal("VALIDATOR_NO_RESULT", result.Code);
    }

    [Fact]
    public async Task ValidatorTimeout_RejectsAsFailClosed()
    {
        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("SLOW", true, async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return PreTestValidationResult.Permit("SLOW");
            }),
        ],
        TimeSpan.FromMilliseconds(30));

        PreTestValidationResult result = await pipeline.ValidateAsync(NewRequest(), CancellationToken.None);

        Assert.False(result.IsPermitted);
        Assert.Equal("SLOW", result.ValidatorId);
        Assert.Equal("VALIDATOR_TIMEOUT", result.Code);
    }

    [Fact]
    public async Task CallerCancellation_Propagates()
    {
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        PreTestValidationPipeline pipeline = new(
        [
            new StubValidator("MES", true, async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return PreTestValidationResult.Permit("MES");
            }),
        ]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pipeline.ValidateAsync(NewRequest(), cts.Token));
    }

    [Fact]
    public void Constructor_KeepsOnlyNonNullValidators()
    {
        PreTestValidationPipeline pipeline = new(
        [
            null!,
            new StubValidator("MES", true, (_, _) => Task.FromResult(PreTestValidationResult.Permit("MES"))),
        ]);

        Assert.Single(pipeline.Validators);
    }
}
