// ============================================================================
//  文件：Fy072ModbusRtuClient.cs
//  说明：FY072 采集盒子 Modbus-RTU 主站通讯客户端（自 ForceDisplacementBoxTool
//        的 ModbusRtuTool.cs 移植，协议语义保持不变）。
//        - 标准 Modbus-RTU：115200/8/N/1，大端对齐，32 位采用 3412 字交换。
//        - 功能码 03H(读保持寄存器)、06H(写单个寄存器)、10H(写多个寄存器)。
//        - 提供串口助手式的原始收发与高层面业务方法。
//        所有读写方法为同步实现，内部通过串口独占锁(lock)互斥保证线程安全；
//        异步调用方请自行使用 Task.Run 包装。
// ============================================================================

using System.IO.Ports;
using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.DataAcquisition.FY072.Models;

namespace AppFramework.Hardware.DataAcquisition.FY072;

/// <summary>
/// FY072 Modbus-RTU 主站通讯客户端（参数设置通道）。
/// </summary>
public sealed class Fy072ModbusRtuClient : IDisposable
{
    private readonly Fy072ModbusOptions _options;
    private SerialPort? _serialPort;
    private readonly object _lock = new();
    private CancellationTokenSource? _pollCts;

    /// <summary>通讯收发日志（含 TX/RX 十六进制）</summary>
    public event EventHandler<string>? Log;

    /// <summary>轮询到的实时重量数据</summary>
    public event EventHandler<WeightData>? WeightReceived;

    /// <summary>是否已连接</summary>
    public bool IsConnected => _serialPort is { IsOpen: true };

    /// <param name="options">串口配置（端口名/波特率/默认从站地址/超时）</param>
    public Fy072ModbusRtuClient(Fy072ModbusOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    #region 连接管理

    /// <summary>打开串口（115200/8/N/1，与采集盒子一致）</summary>
    public bool Connect()
    {
        try
        {
            Disconnect();
            _serialPort = new SerialPort(_options.PortName, _options.BaudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = _options.ReadTimeout,
                WriteTimeout = _options.WriteTimeout,
                Handshake = Handshake.None,
                RtsEnable = false,
                DtrEnable = false,
                Encoding = Encoding.ASCII
            };
            _serialPort.Open();
            RaiseLog(string.Format(LanguageManager.Instance["LOG_SerialOpenSuccess"], _options.PortName, _options.BaudRate));
            return true;
        }
        catch (Exception ex)
        {
            RaiseLog(string.Format(LanguageManager.Instance["LOG_SerialOpenFail"], ex.Message));
            _serialPort = null;
            return false;
        }
    }

    /// <summary>关闭串口</summary>
    public void Disconnect()
    {
        StopPolling();
        if (_serialPort != null)
        {
            try
            {
                if (_serialPort.IsOpen) _serialPort.Close();
                _serialPort.Dispose();
            }
            catch
            {
                // 忽略
            }
            _serialPort = null;
            RaiseLog(LanguageManager.Instance["LOG_SerialClosed"]);
        }
    }

    #endregion

    #region 基础协议(03/06/10)

    /// <summary>读取保持寄存器(功能码 03H)</summary>
    /// <param name="startAddr">起始地址</param>
    /// <param name="count">寄存器数量(1~125)</param>
    /// <param name="timeout">超时(ms)</param>
    /// <param name="slaveId">从站地址(省略时用配置的默认值)</param>
    public ushort[] ReadHoldingRegisters(ushort startAddr, ushort count, int timeout = 1000, byte? slaveId = null)
    {
        if (count < 1 || count > 125) throw new ArgumentOutOfRangeException(nameof(count));
        var pdu = new byte[6];
        pdu[0] = ResolveSlaveId(slaveId);
        pdu[1] = 0x03;
        pdu[2] = (byte)(startAddr >> 8);
        pdu[3] = (byte)(startAddr & 0xFF);
        pdu[4] = (byte)(count >> 8);
        pdu[5] = (byte)(count & 0xFF);
        var frame = BuildFrame(pdu);

        // 响应：1+1+1+2*count+2
        int respLen = 5 + 2 * count;
        var resp = Transaction(frame, respLen, timeout);

        var data = new byte[2 * count];
        Buffer.BlockCopy(resp, 3, data, 0, data.Length);
        var values = new ushort[count];
        for (int i = 0; i < count; i++)
            values[i] = (ushort)((data[2 * i] << 8) | data[2 * i + 1]);
        return values;
    }

    /// <summary>写单个寄存器(功能码 06H)</summary>
    public void WriteSingleRegister(ushort addr, ushort value, int timeout = 1000, byte? slaveId = null)
    {
        var pdu = new byte[6];
        pdu[0] = ResolveSlaveId(slaveId);
        pdu[1] = 0x06;
        pdu[2] = (byte)(addr >> 8);
        pdu[3] = (byte)(addr & 0xFF);
        pdu[4] = (byte)(value >> 8);
        pdu[5] = (byte)(value & 0xFF);
        var frame = BuildFrame(pdu);
        // 响应回显 8 字节
        Transaction(frame, 8, timeout);
    }

    /// <summary>写多个寄存器(功能码 10H)</summary>
    public void WriteMultipleRegisters(ushort startAddr, ushort[] values, int timeout = 1000, byte? slaveId = null)
    {
        if (values.Length == 0 || values.Length > 123) throw new ArgumentOutOfRangeException(nameof(values));
        int byteCount = values.Length * 2;
        var pdu = new byte[7 + byteCount];
        pdu[0] = ResolveSlaveId(slaveId);
        pdu[1] = 0x10;
        pdu[2] = (byte)(startAddr >> 8);
        pdu[3] = (byte)(startAddr & 0xFF);
        pdu[4] = (byte)(values.Length >> 8);
        pdu[5] = (byte)(values.Length & 0xFF);
        pdu[6] = (byte)byteCount;
        for (int i = 0; i < values.Length; i++)
        {
            pdu[7 + 2 * i] = (byte)(values[i] >> 8);
            pdu[8 + 2 * i] = (byte)(values[i] & 0xFF);
        }
        var frame = BuildFrame(pdu);
        // 响应 8 字节
        Transaction(frame, 8, timeout);
    }

    #endregion

    #region Int16 / Int32(字交换) 帮助方法

    /// <summary>读取 Int16 寄存器</summary>
    public short ReadInt16(ushort addr, int timeout = 1000, byte? slaveId = null)
    {
        var v = ReadHoldingRegisters(addr, 1, timeout, slaveId);
        return (short)v[0];
    }

    /// <summary>写入 Int16 寄存器</summary>
    public void WriteInt16(ushort addr, short value, int timeout = 1000, byte? slaveId = null)
    {
        WriteSingleRegister(addr, (ushort)value, timeout, slaveId);
    }

    /// <summary>
    /// 读取 Int32(3412 字交换)：value = (reg[addr+1] &lt;&lt; 16) | reg[addr]
    /// </summary>
    public int ReadInt32(ushort addr, int timeout = 1000, byte? slaveId = null)
    {
        var v = ReadHoldingRegisters(addr, 2, timeout, slaveId);
        // 低字在前，高字在后
        return (v[1] << 16) | v[0];
    }

    /// <summary>
    /// 写入 Int32(3412 字交换)：写 reg[addr]=低字, reg[addr+1]=高字
    /// </summary>
    public void WriteInt32(ushort addr, int value, int timeout = 1000, byte? slaveId = null)
    {
        ushort low = (ushort)(value & 0xFFFF);
        ushort high = (ushort)((value >> 16) & 0xFFFF);
        WriteMultipleRegisters(addr, new[] { low, high }, timeout, slaveId);
    }

    #endregion

    #region 高层面业务方法

    /// <summary>读取显示重量(Int32, 0000H)</summary>
    public int ReadDisplayWeight(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.DisplayWeight, timeout, slaveId);

    /// <summary>读取状态位(Int16, 0002H)</summary>
    public WeightStatus ReadStatus(int timeout = 1000, byte? slaveId = null)
        => new() { Raw = ReadInt16(ModbusRegister.StatusCommand, timeout, slaveId) };

    /// <summary>执行操作命令(写 0002H)：清零/去皮/清皮/X10/毛净切换</summary>
    public void ExecuteOperation(OperationCommand cmd, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.StatusCommand, (short)cmd, timeout, slaveId);

    /// <summary>读取小数点位数(Int16, 0003H)</summary>
    public int ReadDecimalPoint(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.DecimalPoint, timeout, slaveId);

    /// <summary>写入小数点位数(Int16, 0003H)</summary>
    public void WriteDecimalPoint(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.DecimalPoint, (short)value, timeout, slaveId);

    /// <summary>读取毛重(Int32, 0004H)</summary>
    public int ReadGrossWeight(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.GrossWeight, timeout, slaveId);

    /// <summary>读取皮重(Int32, 0006H)</summary>
    public int ReadTareWeight(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.TareWeight, timeout, slaveId);

    /// <summary>写入皮重(Int32, 0006H)</summary>
    public void WriteTareWeight(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.TareWeight, value, timeout, slaveId);

    /// <summary>读取分度值1(Int16, 0008H)</summary>
    public short ReadDivisionValue1(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.DivisionValue1, timeout, slaveId);

    /// <summary>写入分度值1</summary>
    public void WriteDivisionValue1(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.DivisionValue1, value, timeout, slaveId);

    /// <summary>读取分度值2(Int16, 0009H)</summary>
    public short ReadDivisionValue2(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.DivisionValue2, timeout, slaveId);

    /// <summary>写入分度值2</summary>
    public void WriteDivisionValue2(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.DivisionValue2, value, timeout, slaveId);

    /// <summary>读取满量程(Int32, 000AH)</summary>
    public int ReadFullRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.FullRange, timeout, slaveId);

    /// <summary>写入满量程</summary>
    public void WriteFullRange(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.FullRange, value, timeout, slaveId);

    /// <summary>读取中间量程(Int32, 000CH)</summary>
    public int ReadMidRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.MidRange, timeout, slaveId);

    /// <summary>写入中间量程</summary>
    public void WriteMidRange(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.MidRange, value, timeout, slaveId);

    /// <summary>读取单位(Int16, 000EH)</summary>
    public WeightUnit ReadUnit(int timeout = 1000, byte? slaveId = null)
        => (WeightUnit)ReadInt16(ModbusRegister.Unit, timeout, slaveId);

    /// <summary>写入单位</summary>
    public void WriteUnit(WeightUnit unit, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.Unit, (short)unit, timeout, slaveId);

    /// <summary>读取开机清零范围(Int16, 000FH, 0~100%)</summary>
    public short ReadPowerOnZeroRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.PowerOnZeroRange, timeout, slaveId);

    /// <summary>写入开机清零范围</summary>
    public void WritePowerOnZeroRange(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.PowerOnZeroRange, value, timeout, slaveId);

    /// <summary>读取手动清零范围(Int16, 0010H, 0~100%)</summary>
    public short ReadManualZeroRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.ManualZeroRange, timeout, slaveId);

    /// <summary>写入手动清零范围</summary>
    public void WriteManualZeroRange(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.ManualZeroRange, value, timeout, slaveId);

    /// <summary>读取零点跟踪范围(Int16, 0011H)</summary>
    public short ReadZeroTrackRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.ZeroTrackRange, timeout, slaveId);

    /// <summary>写入零点跟踪范围</summary>
    public void WriteZeroTrackRange(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.ZeroTrackRange, value, timeout, slaveId);

    /// <summary>读取稳定显示范围(Int16, 0012H, 0~99)</summary>
    public short ReadStableRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.StableRange, timeout, slaveId);

    /// <summary>写入稳定显示范围</summary>
    public void WriteStableRange(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.StableRange, value, timeout, slaveId);

    /// <summary>读取滤波等级(Int16, 0013H, 0~5)</summary>
    public short ReadFilterLevel(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.FilterLevel, timeout, slaveId);

    /// <summary>写入滤波等级</summary>
    public void WriteFilterLevel(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.FilterLevel, value, timeout, slaveId);

    // —— 标定 ——
    /// <summary>选择校准点序号(Int16, 0014H, 0=零点,1~5=标定点)</summary>
    public void SelectCalibPoint(short index, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.CalibPointIndex, index, timeout, slaveId);

    /// <summary>执行校准(写 0015H=1)</summary>
    public void ExecuteCalib(int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.CalibExecute, 1, timeout, slaveId);

    /// <summary>读取校准状态(读 0015H,0=完成,-1=失败,其它=倒计时)</summary>
    public short ReadCalibStatus(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.CalibExecute, timeout, slaveId);

    /// <summary>写入校准砝码重量(Int32, 0016H)</summary>
    public void WriteCalibWeight(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.CalibWeight, value, timeout, slaveId);

    /// <summary>写入校准内码值(Int32, 0018H)</summary>
    public void WriteCalibCode(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.CalibCode, value, timeout, slaveId);

    // —— 设备 ——
    /// <summary>读取从机地址(Int16, 001EH, 1~32)</summary>
    public short ReadSlaveAddress(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.SlaveAddress, timeout, slaveId);

    /// <summary>写入从机地址</summary>
    public void WriteSlaveAddress(short value, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.SlaveAddress, value, timeout, slaveId);

    /// <summary>读取软件版本(Int16, 001FH)</summary>
    public short ReadSoftwareVersion(int timeout = 1000, byte? slaveId = null)
        => ReadInt16(ModbusRegister.SoftwareVersion, timeout, slaveId);

    /// <summary>读取设备序列号(Int32, 0022H)</summary>
    public int ReadSerialNumber(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.DeviceSerialNumber, timeout, slaveId);

    /// <summary>读取AD采样速率(Int16, 0060H)</summary>
    public SamplingRate ReadSamplingRate(int timeout = 1000, byte? slaveId = null)
        => (SamplingRate)ReadInt16(ModbusRegister.AdSamplingRate, timeout, slaveId);

    /// <summary>写入AD采样速率</summary>
    public void WriteSamplingRate(SamplingRate rate, int timeout = 1000, byte? slaveId = null)
        => WriteInt16(ModbusRegister.AdSamplingRate, (short)rate, timeout, slaveId);

    /// <summary>读取AD内码(Int32, 0062H)</summary>
    public int ReadAdInternalCode(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.AdInternalCode, timeout, slaveId);

    /// <summary>读取传感器总量程(Int32, 001AH)</summary>
    public int ReadSensorTotalRange(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.SensorTotalRange, timeout, slaveId);

    /// <summary>写入传感器总量程</summary>
    public void WriteSensorTotalRange(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.SensorTotalRange, value, timeout, slaveId);

    /// <summary>读取传感器平均灵敏度(Int32, 001CH, 200000=2.00000mV/V)</summary>
    public int ReadSensorSensitivity(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.SensorSensitivity, timeout, slaveId);

    /// <summary>写入传感器平均灵敏度</summary>
    public void WriteSensorSensitivity(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.SensorSensitivity, value, timeout, slaveId);

    // —— 比较值(IO输出) ——
    /// <summary>读取低端比较值(Int32, 0074H)</summary>
    public int ReadLowCompareValue(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.LowCompareValue, timeout, slaveId);

    /// <summary>写入低端比较值</summary>
    public void WriteLowCompareValue(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.LowCompareValue, value, timeout, slaveId);

    /// <summary>读取高端比较值(Int32, 0076H)</summary>
    public int ReadHighCompareValue(int timeout = 1000, byte? slaveId = null)
        => ReadInt32(ModbusRegister.HighCompareValue, timeout, slaveId);

    /// <summary>写入高端比较值</summary>
    public void WriteHighCompareValue(int value, int timeout = 1000, byte? slaveId = null)
        => WriteInt32(ModbusRegister.HighCompareValue, value, timeout, slaveId);

    /// <summary>一次性读取实时重量数据(显示重量+小数点+状态+毛重+皮重)</summary>
    public WeightData ReadWeightData(int timeout = 1000, byte? slaveId = null)
    {
        // 一次性读取 0000H~0007H(8个寄存器)：显示重量(2)+状态(1)+小数点(1)+毛重(2)+皮重(2)
        var regs = ReadHoldingRegisters(ModbusRegister.DisplayWeight, 8, timeout, slaveId);
        return new WeightData
        {
            DisplayWeight = (regs[1] << 16) | regs[0],          // 0000H/0001H
            Status = new WeightStatus { Raw = (short)regs[2] },  // 0002H
            DecimalPoint = regs[3],                              // 0003H
            GrossWeight = (regs[5] << 16) | regs[4],             // 0004H/0005H
            TareWeight = (regs[7] << 16) | regs[6]               // 0006H/0007H
        };
    }

    /// <summary>标定零点流程：选择零点→执行校准</summary>
    public void CalibrateZero(int timeout = 1000, byte? slaveId = null)
    {
        SelectCalibPoint(0, timeout, slaveId);
        ExecuteCalib(timeout, slaveId);
    }

    /// <summary>标定量程流程：选择1点→写入砝码重量→执行校准</summary>
    public void CalibrateSpan(int weight, int timeout = 1000, byte? slaveId = null)
    {
        SelectCalibPoint(1, timeout, slaveId);
        WriteCalibWeight(weight, timeout, slaveId);
        ExecuteCalib(timeout, slaveId);
    }

    #endregion

    #region 轮询(连续读取实时重量)

    /// <summary>开始周期性轮询实时重量（使用配置的默认从站地址）</summary>
    /// <param name="intervalMs">轮询间隔(ms)</param>
    public void StartPolling(int intervalMs = 200)
    {
        StopPolling();
        _pollCts = new CancellationTokenSource();
        var token = _pollCts.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (IsConnected)
                    {
                        var data = ReadWeightData();
                        WeightReceived?.Invoke(this, data);
                    }
                }
                catch (Exception ex)
                {
                    RaiseLog(string.Format(LanguageManager.Instance["LOG_PollException"], ex.Message));
                }
                try { await Task.Delay(intervalMs, token); } catch { /* 取消 */ }
            }
        }, token);
    }

    /// <summary>停止轮询</summary>
    public void StopPolling()
    {
        if (_pollCts != null)
        {
            _pollCts.Cancel();
            _pollCts.Dispose();
            _pollCts = null;
        }
    }

    #endregion

    #region 串口助手(原始收发)

    /// <summary>串口助手：发送十六进制字节并读取响应（基于空闲判帧）</summary>
    /// <param name="hex">十六进制字符串(空格分隔)，如 "01 03 00 00 00 02 C4 0B"</param>
    /// <param name="timeoutMs">总超时(ms)</param>
    /// <param name="idleMs">帧间空闲判定(ms)，无新数据即认为帧结束</param>
    /// <returns>响应的十六进制字符串</returns>
    public string SendRawHex(string hex, int timeoutMs = 1000, int idleMs = 40)
    {
        var bytes = ParseHex(hex);
        var resp = SendRaw(bytes, timeoutMs, idleMs);
        return ToHex(resp);
    }

    /// <summary>串口助手：发送字节并读取响应（基于空闲判帧）</summary>
    public byte[] SendRaw(byte[] frame, int timeoutMs = 1000, int idleMs = 40)
    {
        EnsureOpen();
        lock (_lock)
        {
            var port = _serialPort!;
            port.DiscardInBuffer();
            port.Write(frame, 0, frame.Length);
            RaiseLog($"TX: {ToHex(frame)}");

            var resp = ReadUntilIdle(port, timeoutMs, idleMs);
            RaiseLog($"RX: {ToHex(resp)}");
            return resp;
        }
    }

    #endregion

    #region 内部实现

    private byte ResolveSlaveId(byte? slaveId) => slaveId ?? _options.SlaveId;

    private byte[] BuildFrame(byte[] pdu)
    {
        var frame = new byte[pdu.Length + 2];
        Buffer.BlockCopy(pdu, 0, frame, 0, pdu.Length);
        var crc = CalcCrc(pdu);
        frame[pdu.Length] = (byte)(crc & 0xFF);     // CRC 低字节在前
        frame[pdu.Length + 1] = (byte)((crc >> 8) & 0xFF);
        return frame;
    }

    private byte[] Transaction(byte[] request, int responseLength, int timeout)
    {
        EnsureOpen();
        lock (_lock)
        {
            var port = _serialPort!;
            port.DiscardInBuffer();
            port.Write(request, 0, request.Length);
            RaiseLog($"TX: {ToHex(request)}");

            var resp = ReadExact(port, responseLength, timeout);
            RaiseLog($"RX: {ToHex(resp)}");
            ValidateResponse(resp, request);
            return resp;
        }
    }

    private void ValidateResponse(byte[] resp, byte[] request)
    {
        if (resp.Length < 4)
            throw new InvalidOperationException(LanguageManager.Instance["EXC_ResponseIncomplete"]);

        // CRC 校验
        var payload = new byte[resp.Length - 2];
        Buffer.BlockCopy(resp, 0, payload, 0, payload.Length);
        var crc = CalcCrc(payload);
        var recvCrc = (ushort)(resp[^2] | (resp[^1] << 8));
        if (crc != recvCrc)
            throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_CrcCheckFail"], recvCrc, crc));

        // 从站地址应一致
        if (resp[0] != request[0])
            throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_SlaveAddrMismatch"], resp[0], request[0]));

        // 异常响应
        if ((resp[1] & 0x80) != 0)
            throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_ModbusException"], resp[2]));

        // 功能码应一致
        if (resp[1] != request[1])
            throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_FuncCodeMismatch"], resp[1], request[1]));
    }

    /// <summary>精确读取指定长度的响应</summary>
    private byte[] ReadExact(SerialPort port, int length, int timeout)
    {
        var buf = new byte[length];
        int total = 0;
        var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
        while (total < length && DateTime.UtcNow < deadline)
        {
            if (port.BytesToRead > 0)
            {
                int read = port.Read(buf, total, length - total);
                total += read;
            }
            else
            {
                Thread.Sleep(5);
            }
        }
        if (total < length)
            throw new TimeoutException(string.Format(LanguageManager.Instance["EXC_ReadTimeout"], total, length));
        return buf;
    }

    /// <summary>基于空闲的帧读取（用于串口助手原始模式）</summary>
    private byte[] ReadUntilIdle(SerialPort port, int timeoutMs, int idleMs)
    {
        using var ms = new MemoryStream();
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        int lastCount = 0;
        var lastRecv = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            int available = port.BytesToRead;
            if (available > 0)
            {
                var tmp = new byte[available];
                int read = port.Read(tmp, 0, available);
                ms.Write(tmp, 0, read);
                lastCount += read;
                lastRecv = DateTime.UtcNow;
            }
            else
            {
                if (lastCount > 0 && (DateTime.UtcNow - lastRecv).TotalMilliseconds >= idleMs)
                    break;
                Thread.Sleep(5);
            }
        }
        return ms.ToArray();
    }

    private void EnsureOpen()
    {
        if (!IsConnected)
            throw new InvalidOperationException(LanguageManager.Instance["EXC_SerialNotOpen"]);
    }

    /// <summary>CRC-16/MODBUS：多项式 0x8005(反射 0xA001)，初值 0xFFFF，输入输出反转</summary>
    private static ushort CalcCrc(byte[] data)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int j = 0; j < 8; j++)
            {
                if ((crc & 0x0001) != 0)
                    crc = (ushort)((crc >> 1) ^ 0xA001);
                else
                    crc = (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    /// <summary>字节转十六进制字符串(空格分隔大写)</summary>
    public static string ToHex(byte[] data)
    {
        if (data.Length == 0) return string.Empty;
        var sb = new StringBuilder(data.Length * 3);
        for (int i = 0; i < data.Length; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>十六进制字符串(空格分隔)转字节</summary>
    public static byte[] ParseHex(string hex)
    {
        hex = hex.Replace(" ", "").Replace(",", "").Replace("\r", "").Replace("\n", "");
        if (hex.Length % 2 != 0)
            throw new FormatException(LanguageManager.Instance["EXC_HexLengthOdd"]);
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }

    private void RaiseLog(string msg) => Log?.Invoke(this, msg);

    #endregion

    /// <summary>释放资源</summary>
    public void Dispose()
    {
        Disconnect();
    }
}
