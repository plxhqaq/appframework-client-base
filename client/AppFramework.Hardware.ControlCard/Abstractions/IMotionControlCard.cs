using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.ControlCard.Models;

namespace AppFramework.Hardware.ControlCard.Abstractions
{
    /// <summary>
    /// 通用运动控制卡接口。
    /// 继承 <see cref="IHardwareDevice"/>（F8 §3.9-3）：接入统一硬件体系，享受 State 枚举、
    /// 状态/日志事件、心跳探测、AutoStart/AutoReconnect、地址提供者与 HardwareRegistry 统一管理，
    /// 为将来接入真实控制卡（Leadshine/Googol）铺路——实现类应继承 <see cref="HardwareDeviceBase"/>。
    /// 本接口只声明运动控制特有的动作方法；Name / State / ConnectAsync / DisconnectAsync / Dispose
    /// 等通用生命周期成员由 <see cref="IHardwareDevice"/> 提供。
    /// 实现类应保证线程安全，内部对硬件的互斥访问自行处理。
    /// </summary>
    public interface IMotionControlCard : IHardwareDevice
    {
        /// <summary>
        /// 控制卡支持的轴数量
        /// </summary>
        int AxisCount { get; }

        /// <summary>
        /// 单轴运动
        /// </summary>
        /// <param name="axis">轴序号，从 0 开始</param>
        /// <param name="position">目标位置或偏移量，取决于 <paramref name="mode"/></param>
        /// <param name="speed">运行速度</param>
        /// <param name="mode">运动模式</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task MoveAxisAsync(int axis, double position, double speed, MotionMode mode, CancellationToken cancellationToken = default);

        /// <summary>
        /// 多轴联动运动。各轴同时启动，参数数组长度必须一致
        /// </summary>
        /// <param name="axes">轴序号数组</param>
        /// <param name="positions">各轴目标位置数组</param>
        /// <param name="speeds">各轴速度数组</param>
        /// <param name="mode">运动模式</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task MultiAxisMoveAsync(int[] axes, double[] positions, double[] speeds, MotionMode mode, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止指定轴（减速停止）
        /// </summary>
        /// <param name="axis">轴序号</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopAxisAsync(int axis, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止所有轴（减速停止）
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 急停所有轴（立即停止）
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task EmergencyStopAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 读取指定轴的当前位置
        /// </summary>
        /// <param name="axis">轴序号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>当前位置（用户坐标系）</returns>
        Task<double> GetPositionAsync(int axis, CancellationToken cancellationToken = default);

        /// <summary>
        /// 读取指定轴的完整状态快照
        /// </summary>
        /// <param name="axis">轴序号</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<AxisState> GetAxisStateAsync(int axis, CancellationToken cancellationToken = default);

        /// <summary>
        /// 指定轴回零
        /// </summary>
        /// <param name="axis">轴序号</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task HomeAxisAsync(int axis, CancellationToken cancellationToken = default);

        /// <summary>
        /// 所有轴依次回零
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task HomeAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 清除指定轴的报警
        /// </summary>
        /// <param name="axis">轴序号</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task ClearAlarmAsync(int axis, CancellationToken cancellationToken = default);
    }
}
