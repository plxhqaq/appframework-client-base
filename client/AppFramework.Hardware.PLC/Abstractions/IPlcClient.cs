using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;

namespace AppFramework.Hardware.PLC.Abstractions
{
    /// <summary>
    /// 通用 PLC 通讯客户端接口。
    /// 基于统一硬件抽象（<see cref="IHardwareDevice"/>）与压机级读写子集
    /// （<see cref="IServoPressTransport"/>：泛型读/写、批量读、连接状态）；
    /// 本接口在其之上补充 PLC 专用业务方法（位读写/点动/轴复位/报警复位/
    /// 自动手动切换/屏蔽切换/零点设置），具体品牌实现放在
    /// AppFramework.Hardware.PLC.品牌 项目中（如 .Mitsubishi、.Siemens、.Omron）。
    /// 实现类应保证线程安全，内部对连接的互斥访问自行处理。
    /// 手动操作语义方法（JOG/轴复位/报警复位/自动手动切换/屏蔽切换/零点设置）
    /// 所有插件必须实现，无法支持的操作应抛出 <see cref="NotSupportedException"/>
    /// （消息取本地化键 EXC_PlcOperationNotSupported）。
    /// </summary>
    public interface IPlcClient : IHardwareDevice, IServoPressTransport
    {
        /// <summary>
        /// 批量读取连续位寄存器
        /// </summary>
        /// <param name="address">起始地址</param>
        /// <param name="count">读取位数</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>位值数组</returns>
        Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default);

        /// <summary>
        /// 写入单个位寄存器
        /// </summary>
        /// <param name="address">寄存器地址</param>
        /// <param name="value">写入值</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default);

        /// <summary>
        /// 启动点动（JOG）：写手动速度后置方向位，PLC 按指定方向运动。
        /// 实现约定：写速度 → 等待 100ms → 写方向位 = 1。
        /// </summary>
        /// <param name="speedAddress">手动速度寄存器地址</param>
        /// <param name="directionAddress">点动方向寄存器地址（正转或反转）</param>
        /// <param name="speed">手动速度值</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止点动（JOG）：写方向位 = 0。
        /// </summary>
        /// <param name="directionAddress">点动方向寄存器地址（与启动时相同）</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default);

        /// <summary>
        /// 轴复位标志写入：按下（激活）写 1、松开（释放）写 0。
        /// </summary>
        /// <param name="resetAddress">轴复位标志寄存器地址</param>
        /// <param name="active">true = 激活复位；false = 释放复位</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default);

        /// <summary>
        /// 报警复位（脉冲触发）：写 1 → 等待 100ms → 写回 0。
        /// </summary>
        /// <param name="alarmAddress">报警复位寄存器地址</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default);

        /// <summary>
        /// 自动/手动模式切换：读当前值 → 取反（1 ↔ 0）→ 写回 → 返回新值。
        /// </summary>
        /// <param name="autoSwitchAddress">自动切换标志寄存器地址</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>切换后的新值（1 = 自动模式，0 = 手动模式）</returns>
        Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default);

        /// <summary>
        /// 屏蔽开关切换（光栅/扫码共用）：读当前值 → 取反（0 = 启用 ↔ 1 = 屏蔽）→ 写回 → 返回新值。
        /// </summary>
        /// <param name="shieldingAddress">屏蔽标志寄存器地址（光栅或扫码）</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>切换后的新值（0 = 启用，1 = 屏蔽）</returns>
        Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default);

        /// <summary>
        /// 零点设置：读当前位置（浮点）写入零点设置寄存器。
        /// </summary>
        /// <param name="nowPositionAddress">当前位置寄存器地址（浮点）</param>
        /// <param name="zeroPointSetAddress">零点设置寄存器地址（浮点）</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default);
    }
}
