// ============================================================================
//  文件：MiniEcatLib.cs
//  说明：C2A4 采集卡原生库（MiniEcatLib.dll）P/Invoke 互操作层。
//        自老程序 CommonDisplacementForceTest.Utils/Hardware/MiniEcatLib.cs 精简移植，
//        仅保留 C2A4 多网口初始化与模拟量/编码器读取所需的签名。
//        EtherCAT 总线初始化（Mb_InitEcat）为进程级全局：一次枚举整条总线并反馈从站数量，
//        由 C2A4BusManager 统一幂等调用（详见 Manager/C2A4BusManager.cs）。
//        DllImport 声明与 20260805 扭力版一致（驱动仅支持多网口初始化 Mb_SelectNetCardsByString）。
// ============================================================================

using System.Runtime.InteropServices;

namespace AppFramework.Hardware.DataAcquisition.C2A4.Interop;

/// <summary>
/// MiniEcatLib.dll 原生函数托管签名（C2A4 采集卡所需子集）。
/// </summary>
internal static class MiniEcatLib
{
    private const string DllName = "MiniEcatLib.dll";

    /// <summary>
    /// 按字符串选择网口（多网卡描述以 ';' 连接）。多网口初始化的第一步，
    /// 必须在 <see cref="Mb_InitEcat"/> 之前调用。
    /// </summary>
    /// <param name="NetCardNames">网卡描述串（形如 "a;b;c"）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_SelectNetCardsByString(string NetCardNames);

    /// <summary>
    /// 连接模块总线（进程级全局，一次枚举整条 EtherCAT 总线）。
    /// </summary>
    /// <param name="slavenum">反馈的从站（采集卡）数量；0 表示未发现总线</param>
    /// <param name="option">是否开启别名：0-不开启，1-开启</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_InitEcat(ref int slavenum, int option);

    /// <summary>
    /// 初始化模拟量标定（对已枚举的采集卡生效）。
    /// </summary>
    /// <param name="SlaveNo">从站号（本接口用于卡数量，老程序以 Mb_InitEcat 反馈值传入）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_InitAnalogCal(int SlaveNo);

    /// <summary>
    /// 读取编码器当前数值。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    /// <param name="Channel">编码器通道号（自 0 开始）</param>
    /// <param name="EncoderData">编码器数值</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_GetEncoderData(int SlaveNo, int Channel, ref int EncoderData);

    /// <summary>
    /// 读取模拟量输入（力/扭矩原始 16 位有符号值）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    /// <param name="AnalogChn">模拟量通道号</param>
    /// <param name="AnalogInput">原始模拟量值（short）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_GetAnalogInput(int SlaveNo, int AnalogChn, ref short AnalogInput);

    /// <summary>
    /// 设置编码器当前值（硬件清零用）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    /// <param name="Channel">编码器通道号</param>
    /// <param name="EncoderData">设定值</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_SetEncoderData(int SlaveNo, int Channel, int EncoderData);

    /// <summary>
    /// 启动定时器采集模式（按频率持续采样）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    /// <param name="Frequency">采样频率（Hz）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_SetTimerMode(int SlaveNo, int Frequency);

    /// <summary>
    /// 停止定时器采集模式。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_StopTimerMode(int SlaveNo);

    /// <summary>
    /// 启动一次采集（部分驱动需在定时器模式外显式触发；签名对齐老程序）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_StartCol(int SlaveNo);

    /// <summary>
    /// 读取采集 FIFO 中当前已缓存的采样点数（批量读取前的水位判断）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    /// <param name="Count">反馈的 FIFO 采样点数</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_GetFifoCount(int SlaveNo, ref int Count);

    /// <summary>
    /// 重置采集 FIFO（溢出恢复用）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_ResetFifo(int SlaveNo);

    /// <summary>
    /// 批量同步读取一次 FIFO 已缓存的多采样点数据：4 通道模拟量 + 2 通道编码器。
    /// 各 ref 参数以预分配 <c>int[20000]</c> 缓冲的首元素 <c>ref buf[0]</c> 传入，由原生侧按
    /// <paramref name="DataCnt"/> 回填（忠实老程序 a0[0]..p1[0] 手法）。
    /// </summary>
    /// <param name="SlaveNo">从站号（自 1 开始）</param>
    /// <param name="DataCnt">in：请求读取的采样点数；out：实际回填的采样点数</param>
    /// <param name="AnalogCh0">模拟量通道 0 缓冲首元素引用</param>
    /// <param name="AnalogCh1">模拟量通道 1 缓冲首元素引用</param>
    /// <param name="AnalogCh2">模拟量通道 2 缓冲首元素引用</param>
    /// <param name="AnalogCh3">模拟量通道 3 缓冲首元素引用</param>
    /// <param name="Encoder">编码器通道 0 缓冲首元素引用</param>
    /// <param name="Encoder1">编码器通道 1 缓冲首元素引用</param>
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Mb_C2A4_GetSyncColData(
        int SlaveNo, ref int DataCnt,
        ref int AnalogCh0, ref int AnalogCh1, ref int AnalogCh2, ref int AnalogCh3,
        ref int Encoder, ref int Encoder1);
}
