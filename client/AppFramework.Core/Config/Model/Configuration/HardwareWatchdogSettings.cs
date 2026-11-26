using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 硬件看门狗调参（阶段 4 D3）：把原先写死在服务代码里的 <c>private const</c> 节奏参数集中到配置文件。
    /// 覆盖两个后台服务——<c>HardwareReconnectService</c>（统一重连 + 心跳）与
    /// <c>HardwareAlarmMonitorService</c>（报警位巡检）——共 10 个参数。
    /// <para>
    /// 本设置<b>不进设置页</b>：它是运维现场调参（几秒一探、并发几路），不是操作员日常配置；
    /// 直接改 <c>HardwareWatchdog.json</c> 后重启应用生效（两个服务在构造时各读一次并缓存到字段，
    /// 避免每 tick 走一次深拷贝，也避免运行中途改节奏让在飞的探测与字典状态错位）。
    /// </para>
    /// 默认值与收口前的常量逐一对齐，本类只是将取值搬家、不改行为。
    /// </summary>
    [ConfigFile("HardwareWatchdog")]
    public class HardwareWatchdogSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        // ── 统一重连 + 心跳（HardwareReconnectService） ──

        /// <summary>心跳探测的并发上限（C1 阶段 3：10 台设备串行最坏 20s，限流并发后约 2s）</summary>
        [ConfigRange(1, 32, DecimalPlaces = 0, Increment = 1)]
        public int HardwareParallelism { get; set; } = 3;

        /// <summary>主循环 tick 间隔(ms)</summary>
        [ConfigRange(50, 60000, DecimalPlaces = 0, Increment = 50)]
        public int TickIntervalMs { get; set; } = 1000;

        /// <summary>心跳探测周期（tick 数，5 = 每 5 秒探测一次已连接设备）</summary>
        [ConfigRange(1, 600, DecimalPlaces = 0, Increment = 1)]
        public int HeartbeatEveryTicks { get; set; } = 5;

        /// <summary>连续探测失败判失联的次数（3 次 = 15s 容错）</summary>
        [ConfigRange(1, 100, DecimalPlaces = 0, Increment = 1)]
        public int HeartbeatFailThreshold { get; set; } = 3;

        /// <summary>单次心跳探测超时(ms)</summary>
        [ConfigRange(100, 60000, DecimalPlaces = 0, Increment = 100)]
        public int ProbeTimeoutMs { get; set; } = 2000;

        /// <summary>自动重连指数退避的起始秒（设备未配重连间隔时使用）</summary>
        [ConfigRange(1, 600, DecimalPlaces = 0, Increment = 1)]
        public int BackoffBaseSeconds { get; set; } = 1;

        /// <summary>自动重连指数退避的封顶秒</summary>
        [ConfigRange(1, 3600, DecimalPlaces = 0, Increment = 5)]
        public int BackoffMaxSeconds { get; set; } = 60;

        // ── 报警位巡检（HardwareAlarmMonitorService） ──

        /// <summary>报警位轮询间隔(ms)</summary>
        [ConfigRange(50, 60000, DecimalPlaces = 0, Increment = 50)]
        public int AlarmPollIntervalMs { get; set; } = 300;

        /// <summary>报警位按工位并行读的并发上限（C2 阶段 3：4 工位串行各 50ms = 200ms，并发后约 50ms）</summary>
        [ConfigRange(1, 32, DecimalPlaces = 0, Increment = 1)]
        public int AlarmStationParallelism { get; set; } = 4;

        /// <summary>单个报警位读取超时(ms)：防止某个 PLC 读取挂死整轮巡检</summary>
        [ConfigRange(50, 60000, DecimalPlaces = 0, Increment = 50)]
        public int AlarmBitReadTimeoutMs { get; set; } = 1000;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);

        public IEnumerable<string> Validate()
        {
            if (BackoffMaxSeconds < BackoffBaseSeconds)
                yield return "重连退避封顶秒不能小于起始秒";
        }
    }
}
