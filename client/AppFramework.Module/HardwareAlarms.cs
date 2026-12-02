namespace AppFramework.Module
{
    /// <summary>
    /// 硬件报警等级（决定呈现层是否需要人工确认）。
    /// 与提示级别（<c>AppMessageLevel</c>）分开定义：本枚举属于「工位硬件报警」领域语义，
    /// 供检测服务与运行时无 UI 依赖地描述一条报警的严重度；配色/交互由表现层自行映射。
    /// </summary>
    public enum HwAlarmLevel
    {
        /// <summary>可自动消失的警告</summary>
        Warning,

        /// <summary>错误级：在屏停留更久，并提供「确认」按钮供人工提前关闭</summary>
        Error,
    }

    /// <summary>
    /// 报警位触发方式：由具体模块按信号语义声明（框架不假定“报警都是上升沿触发”：
    /// 急停一类是保持型电平信号，到位/完成一类是瞬发边沿信号）。
    /// 旧程序 <c>GetPLCAlarm</c> 对四个报警位即“标志为真则每 200ms 持续重投”的电平语义。
    /// </summary>
    public enum HwAlarmTrigger
    {
        /// <summary>上升沿触发一次，下降沿清除（瞬发型故障位）</summary>
        RisingEdge,

        /// <summary>高电平持续触发（急停、伺服报警等保持型：只要为高就每轮重报，靠表现层按键去重把卡片留在屏上）</summary>
        HighLevel,

        /// <summary>低电平持续触发（常闭安全回路断开：线为低即报警）</summary>
        LowLevel,

        /// <summary>下降沿触发（“到位/允许标志消失即报警”这类语义）</summary>
        FallingEdge,
    }

    /// <summary>
    /// 报警位读取方式：默认按线圈/位（Bool）读；若报警位落在字寄存器（如 RightWiper 的 570 字），
    /// 声明为 <see cref="Word"/>，检测服务按 UInt16 读取、非 0 视为高电平成立，避免按线圈读错地址区。
    /// </summary>
    public enum HwAlarmReadKind
    {
        /// <summary>按位/线圈读取（ReadAsync&lt;bool&gt;）</summary>
        Bit,

        /// <summary>按字寄存器读取（ReadAsync&lt;UInt16&gt;，非 0 视为高电平）</summary>
        Word,
    }

    /// <summary>
    /// 单条硬件报警监视点：由实现了 <see cref="IHardwareAlarmProvider"/> 的工位运行时声明，
    /// 检测服务按周期读取 <see cref="Address"/> 对应的 PLC 位，并按 <see cref="Trigger"/> 声明的方式判定报警成立/清除。
    /// </summary>
    /// <param name="Key">稳定标识（去重与状态跟踪主键，如 ServoAlarm；同一工位内唯一）</param>
    /// <param name="Address">PLC 位地址（供 <c>IPlcClient.ReadAsync&lt;bool&gt;</c> 读取）</param>
    /// <param name="Level">报警等级（决定在屏停留时长与是否给出确认按钮）</param>
    /// <param name="Message">展示文本（模块内硬编码、不走国际化，与设备页地址描述口径一致）</param>
    /// <param name="Trigger">触发方式（由模块按信号语义声明；电平型在成立期间每轮重报以续期卡片）</param>
    /// <param name="ReadKind">读取方式（默认位/线圈；字寄存器报警位声明为 <see cref="HwAlarmReadKind.Word"/>）</param>
    public sealed record HardwareAlarmPoint(
        string Key,
        string Address,
        HwAlarmLevel Level,
        string Message,
        HwAlarmTrigger Trigger,
        HwAlarmReadKind ReadKind = HwAlarmReadKind.Bit);

    /// <summary>
    /// 硬件报警监视点提供方（可选接口）：需要向报警框架贡献位报警的工位运行时实现它。
    /// 检测服务经此把「模块专属地址」适配成通用监视点，框架层不硬编码任何具体模块的地址表。
    /// </summary>
    public interface IHardwareAlarmProvider
    {
        /// <summary>
        /// 本工位当前的硬件报警监视点集合。每次读取重新取（地址随热重载改站号后偏移更新）；
        /// 无报警监视的工位返回空集合。
        /// </summary>
        IReadOnlyList<HardwareAlarmPoint> GetHardwareAlarmPoints();
    }
}
