namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>
/// 受控测量请求。全部参数由模块档案校验后传入，驱动只按固定序列下发，
/// 不接受自由命令，也不接受「加压后不收尾」的调用方式。
/// </summary>
/// <param name="SourceVoltageV">电压源输出设定值（伏）。</param>
/// <param name="SourceRange">电压源量程：1=−20~20V，2=0~1000V，3=−1000~0V。</param>
/// <param name="SourceOffState">源关闭状态：HIGHZ / NORMAL / ZERO。</param>
/// <param name="GroundMode">接地模式：CCOM / FLOAT。</param>
/// <param name="CurrentLimitResistor">限流电阻：HIGH（20MΩ）/ ZERO。</param>
/// <param name="ResistanceRange">高阻量程：1=自动，2..10=固定档，11=手动。</param>
/// <param name="TestSpeed">测试速度：FAST / MID / SLOW。</param>
/// <param name="CalculationMode">高阻计算模式：VM / VS。</param>
/// <param name="TriggerDelaySeconds">触发延时（秒）。</param>
/// <param name="SourceStartDelaySeconds">源启动延时（秒）。</param>
/// <param name="InterlockRequired">是否要求打开联锁（输出超过 20V 时必须打开）。</param>
public sealed record Th2690MeasurementRequest(
    double SourceVoltageV,
    int SourceRange,
    string SourceOffState,
    string GroundMode,
    string CurrentLimitResistor,
    int ResistanceRange,
    string TestSpeed,
    string CalculationMode,
    double TriggerDelaySeconds,
    double SourceStartDelaySeconds,
    bool InterlockRequired);

/// <summary>
/// 受控测量结果。驱动不解析回包（手册未给出 SCPI 回包样例），
/// 由模块侧解析器按实机样本冻结；这里只带原始文本与前后时间戳供新样本判据使用。
/// </summary>
/// <param name="RawResponse">`FETCH:ALL_S?` 的原始回包。</param>
/// <param name="TimeBefore">加压前 `FETCH:TIME?` 的原始回包。</param>
/// <param name="TimeAfter">取数后 `FETCH:TIME?` 的原始回包。</param>
public sealed record Th2690MeasurementOutcome(
    string RawResponse,
    string TimeBefore,
    string TimeAfter);

/// <summary>自动返回测量请求：设置由调用方先经设置写入器确认，驱动只负责受控加压与收尾。</summary>
public sealed record Th2690AutoReturnRequest(
    double TriggerDelaySeconds,
    double SourceStartDelaySeconds,
    bool InterlockRequired,
    TimeSpan MaxAcquisitionDuration);

/// <summary>自动返回测量原始帧集合；解析与采样策略由模块引擎处理。</summary>
public sealed record Th2690AutoReturnOutcome(IReadOnlyList<string> RawFrames);

/// <summary>TH2690 自动返回测量能力（供模块引擎与测试替身实现）。</summary>
public interface ITh2690AutoReturnDevice : IInstrumentDevice
{
    Task<Th2690AutoReturnOutcome> ExecuteAutoReturnMeasurementAsync(
        Th2690AutoReturnRequest request,
        Func<string, bool>? onFrame = null,
        CancellationToken cancellationToken = default);

    Task ExecuteControlledSafetyStopAsync(CancellationToken cancellationToken = default);
}
