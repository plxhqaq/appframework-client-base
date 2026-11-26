// ============================================================================
//  文件：C2A4DataFrame.cs
//  说明：C2A4 采集卡实时数据帧模型（与 Fy072UdpModels 的 RealtimeDataFrame 对等）。
//        一张物理卡 6 通道（顺序固定：Analog0..3 / Encoder0..1，见 C2A4Channels.All）。
//        单个采样点含 6 通道物理值（采集器按卡侧满量程直出换算 raw/32767*20，编码器为原始计数）
//        与 6 通道原始直出值（供设备功能窗口·通用页读取未换算快照）；
//        一帧承载一次 FIFO 批量读回的多个采样点。
//        通道级 Scale/Zero 由缩放层按 (采集器名, 通道) 发布前统一应用。
//        阶段 2（性能优化 B2）：C2A4Sample 由「含 2 个数组字段的 readonly struct」改为
//        「12 个值字段内联的 readonly struct」，消除 EmitBatch 每采样点 2 次数组分配
//        （原 20000 采样/批 ≈ 1.9MB 分配）。消费端如需按索引读取，用 PhysicalAt/RawAt 方法
//        （越界返回 0，与原 Extract 判空语义一致）。sizeof(C2A4Sample)=72（6×8 + 6×4）。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.C2A4.Models;

/// <summary>
/// 单个实时采样：6 通道（Analog0..3 / Encoder0..1）。
/// <c>A0..A3 / E0..E1</c> 为卡侧直出换算后的物理值；<c>RawA0..RawA3 / RawE0..RawE1</c> 为原生直出值。
/// 字段顺序与 <c>C2A4Channels.All</c> 一致；索引式访问请使用 <see cref="PhysicalAt"/> / <see cref="RawAt"/>。
/// </summary>
public readonly struct C2A4Sample
{
    /// <summary>通道数（6）</summary>
    public const int ChannelCount = 6;

    /// <summary>Analog0 物理值</summary>
    public double A0 { get; init; }
    /// <summary>Analog1 物理值</summary>
    public double A1 { get; init; }
    /// <summary>Analog2 物理值</summary>
    public double A2 { get; init; }
    /// <summary>Analog3 物理值</summary>
    public double A3 { get; init; }
    /// <summary>Encoder0 物理值</summary>
    public double E0 { get; init; }
    /// <summary>Encoder1 物理值</summary>
    public double E1 { get; init; }

    /// <summary>Analog0 原始直出值（未做通道换算）</summary>
    public int RawA0 { get; init; }
    /// <summary>Analog1 原始直出值（未做通道换算）</summary>
    public int RawA1 { get; init; }
    /// <summary>Analog2 原始直出值（未做通道换算）</summary>
    public int RawA2 { get; init; }
    /// <summary>Analog3 原始直出值（未做通道换算）</summary>
    public int RawA3 { get; init; }
    /// <summary>Encoder0 原始直出值（未做通道换算）</summary>
    public int RawE0 { get; init; }
    /// <summary>Encoder1 原始直出值（未做通道换算）</summary>
    public int RawE1 { get; init; }

    /// <summary>按通道索引（0..5，序与 <c>C2A4Channels.All</c> 一致）读取物理值；越界返回 0。</summary>
    public readonly double PhysicalAt(int index) => index switch
    {
        0 => A0,
        1 => A1,
        2 => A2,
        3 => A3,
        4 => E0,
        5 => E1,
        _ => 0,
    };

    /// <summary>按通道索引（0..5，序与 <c>C2A4Channels.All</c> 一致）读取原始直出值；越界返回 0。</summary>
    public readonly int RawAt(int index) => index switch
    {
        0 => RawA0,
        1 => RawA1,
        2 => RawA2,
        3 => RawA3,
        4 => RawE0,
        5 => RawE1,
        _ => 0,
    };
}

/// <summary>一帧实时采集数据（一次 FIFO 批量读回产出的采样组，可含多采样点）。</summary>
public readonly struct C2A4DataFrame
{
    /// <summary>来源从站（采集卡）号</summary>
    public int SlaveNo { get; init; }

    /// <summary>采样组</summary>
    public C2A4Sample[] Samples { get; init; }

    /// <summary>采集时间</summary>
    public DateTime Timestamp { get; init; }

    /// <summary>本帧标称采样率（Hz，供功能页显示；不可得时为 null）</summary>
    public double? SampleRateHz { get; init; }
}
