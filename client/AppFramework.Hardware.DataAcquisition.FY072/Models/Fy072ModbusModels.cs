// ============================================================================
//  文件：Fy072ModbusModels.cs
//  说明：FY072 采集盒子 Modbus-RTU 通讯相关的数据模型、枚举与寄存器地址表。
//        与 Fy072ModbusRtuClient.cs 配套，自 ForceDisplacementBoxTool 的
//        ModbusModels.cs 移植（寄存器语义保持不变）。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.FY072.Models;

/// <summary>重量/计量单位</summary>
public enum WeightUnit : short
{
    /// <summary>千克</summary>
    Kg = 0,
    /// <summary>克</summary>
    G = 1,
    /// <summary>吨</summary>
    T = 2
}

/// <summary>操作命令（写入寄存器 40003/协议地址 0002H）</summary>
public enum OperationCommand : short
{
    /// <summary>无操作</summary>
    None = 0,
    /// <summary>清零</summary>
    Zero = 1,
    /// <summary>去皮</summary>
    Tare = 2,
    /// <summary>清皮</summary>
    ClearTare = 3,
    /// <summary>X10 显示切换</summary>
    X10 = 4,
    /// <summary>毛重/净重模式切换</summary>
    ToggleGrossNet = 5
}

/// <summary>AD 采样速率（寄存器 40097，协议地址 0060H）</summary>
public enum SamplingRate : short
{
    Rate6 = 0,
    Rate12 = 1,
    Rate25 = 2,
    Rate50 = 3,
    Rate100 = 4,
    Rate200 = 5,
    Rate400 = 6,   // 文档原文为“40次/秒”，按性能指标序列应为 400 次/秒
    Rate800 = 7,
    Rate1600 = 8
}

/// <summary>读取寄存器 0002H(40003) 得到的状态位解析结果</summary>
public readonly struct WeightStatus
{
    /// <summary>原始状态字</summary>
    public short Raw { get; init; }

    /// <summary>0=动态；1=稳态</summary>
    public bool IsStable => (Raw & 0x0001) != 0;
    /// <summary>0=非零位；1=零位</summary>
    public bool IsZero => (Raw & 0x0002) != 0;
    /// <summary>0=毛重模式；1=净重模式</summary>
    public bool IsNetMode => (Raw & 0x0004) != 0;
    /// <summary>0=没有上超载；1=上超载</summary>
    public bool IsOverload => (Raw & 0x0008) != 0;
    /// <summary>0=没有下超载；1=下超载</summary>
    public bool IsUnderload => (Raw & 0x0010) != 0;
    /// <summary>0=低位量程内；1=高位量程内（单量程常为1）</summary>
    public bool IsHighRange => (Raw & 0x0020) != 0;
    /// <summary>0=正常显示重量；1=分度值缩小10倍显示</summary>
    public bool IsDivX10 => (Raw & 0x0040) != 0;
}

/// <summary>实时重量数据（显示重量 + 状态 + 毛重 + 皮重）</summary>
public readonly struct WeightData
{
    /// <summary>显示重量（忽略小数点的整数值）</summary>
    public int DisplayWeight { get; init; }
    /// <summary>小数点位数</summary>
    public int DecimalPoint { get; init; }
    /// <summary>状态</summary>
    public WeightStatus Status { get; init; }
    /// <summary>毛重</summary>
    public int GrossWeight { get; init; }
    /// <summary>皮重</summary>
    public int TareWeight { get; init; }

    /// <summary>带小数点的显示重量</summary>
    public double DisplayValue =>
        DecimalPoint > 0 ? DisplayWeight / System.Math.Pow(10, DecimalPoint) : DisplayWeight;
}

/// <summary>
/// Modbus-RTU 寄存器地址表（协议地址，0 起始）。
/// 32 位数据占用相邻两个寄存器，采用“3412”字交换格式：
/// reg[addr]=低字，reg[addr+1]=高字，value=(高字&lt;&lt;16)|低字。
/// </summary>
public static class ModbusRegister
{
    // —— 实时数据 ——
    public const ushort DisplayWeight = 0x0000;   // Int32 只读 显示重量
    public const ushort StatusCommand = 0x0002;   // 读=状态位/写=操作命令 Int16
    public const ushort DecimalPoint = 0x0003;    // Int16 读写 小数点位数(0~4)
    public const ushort GrossWeight = 0x0004;     // Int32 只读 毛重
    public const ushort TareWeight = 0x0006;      // Int32 读写 皮重
    public const ushort DivisionValue1 = 0x0008;  // Int16 读写 分度值1
    public const ushort DivisionValue2 = 0x0009;  // Int16 读写 分度值2
    public const ushort FullRange = 0x000A;       // Int32 读写 满量程(高位)
    public const ushort MidRange = 0x000C;         // Int32 读写 中间量程(低位)
    public const ushort Unit = 0x000E;             // Int16 读写 单位 0=kg/1=g/2=t
    public const ushort PowerOnZeroRange = 0x000F; // Int16 读写 开机清零范围(0~100)%
    public const ushort ManualZeroRange = 0x0010;  // Int16 读写 手动清零范围(0~100)%
    public const ushort ZeroTrackRange = 0x0011;   // Int16 读写 零点跟踪范围
    public const ushort StableRange = 0x0012;     // Int16 读写 稳定显示范围(0~99)
    public const ushort FilterLevel = 0x0013;      // Int16 读写 滤波等级(0~5)
    // —— 标定 ——
    public const ushort CalibPointIndex = 0x0014;  // Int16 读写 校准点序号(0~5,0=零点)
    public const ushort CalibExecute = 0x0015;    // Int16 读写 校准执行/状态
    public const ushort CalibWeight = 0x0016;     // Int32 读写 校准物重量值(砝码)
    public const ushort CalibCode = 0x0018;       // Int32 读写 校准内码值
    public const ushort SensorTotalRange = 0x001A;// Int32 读写 传感器总量程
    public const ushort SensorSensitivity = 0x001C;// Int32 读写 传感器平均灵敏度(200000=2.00000mV/V)
    // —— 设备 ——
    public const ushort SlaveAddress = 0x001E;    // Int16 读写 从机地址(1~32)
    public const ushort SoftwareVersion = 0x001F; // Int16 只读 软件版本号
    public const ushort DeviceSerialNumber = 0x0022;// Int32 只读 设备序列号
    public const ushort AdSamplingRate = 0x0060;  // Int16 读写 AD采样速率
    public const ushort AdInternalCode = 0x0062;  // Int32 只读 AD内码
    // —— 比较值(IO输出) ——
    public const ushort LowCompareValue = 0x0074; // Int32 读写 低端比较值
    public const ushort HighCompareValue = 0x0076;// Int32 读写 高端比较值
}
