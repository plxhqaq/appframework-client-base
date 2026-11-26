// ============================================================================
//  文件：C2A4CardPlan.cs
//  说明：C2A4 多卡总线编址计划（纯函数，不触碰原生调用）。
//        EtherCAT 从站号由 Mb_InitEcat 按「网卡拼接顺序」自 1 连续分配，与用户在
//        采集器「从站号」里填的数字没有直接约束关系：配置值只决定各卡在拼接串中的
//        先后。本类把配置列表规范化为「每卡一个 1..N 的实际从站号」，排序键为
//        （配置从站号，配置列表下标），于是：
//          · 正常配置 1..N          → 实际号与配置号一致（行为不变）；
//          · 全部保持默认 1（历史坑）→ 按列表顺序重排为 1..N，不会再所有卡抢读 1 号；
//          · 有重复或缺口           → 同样按键排序后连续分配。
//        协调器据此拼接网口串、启动定时器并登记映射；采集器据实际号发起读取。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.C2A4.Manager;

/// <summary>单张 C2A4 卡的编址输入（来自 CollectorConfig 的快照）。</summary>
/// <param name="Name">采集器名称（全局唯一，数据源过滤键）</param>
/// <param name="ConfiguredSlaveId">配置的从站号（仅作排序依据，允许重复）</param>
/// <param name="NetworkPorts">本卡所选网卡描述串</param>
/// <param name="SampleRateHz">本卡采样率（Hz）</param>
public readonly record struct C2A4CardConfig(
    string Name, int ConfiguredSlaveId, string NetworkPorts, int SampleRateHz);

/// <summary>单张 C2A4 卡的编址结果（实际从站号 + 排序后的配置快照）。</summary>
/// <param name="Name">采集器名称</param>
/// <param name="ConfiguredSlaveId">配置的从站号（用于日志对照）</param>
/// <param name="SlaveNo">总线实际从站号（1 起，连续无重复）</param>
/// <param name="NetworkPorts">本卡所选网卡描述串</param>
/// <param name="SampleRateHz">本卡采样率（Hz）</param>
public readonly record struct C2A4CardSlot(
    string Name, int ConfiguredSlaveId, int SlaveNo, string NetworkPorts, int SampleRateHz);

/// <summary>
/// C2A4 多卡编址计划：把配置从站号规范化为总线实际从站号（1..N）。
/// </summary>
public static class C2A4CardPlan
{
    /// <summary>
    /// 按「配置从站号升序 + 配置列表下标」排序后连续分配 1..N。
    /// 重复值不再互相顶掉：同号卡按列表先后各自拿到不同实际号。
    /// </summary>
    /// <param name="cards">配置快照（顺序 = 采集器列表顺序）</param>
    /// <returns>编址结果（顺序 = 网卡拼接顺序 = 定时器启动顺序）</returns>
    public static IReadOnlyList<C2A4CardSlot> Assign(IReadOnlyList<C2A4CardConfig> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);

        var slots = new List<C2A4CardSlot>(cards.Count);
        IEnumerable<C2A4CardConfig> ordered = cards
            .Select((card, index) => (card, index))
            .OrderBy(item => item.card.ConfiguredSlaveId)
            .ThenBy(item => item.index)
            .Select(item => item.card);

        int nextSlaveNo = 1;
        foreach (C2A4CardConfig card in ordered)
        {
            slots.Add(new C2A4CardSlot(
                card.Name, card.ConfiguredSlaveId, nextSlaveNo++, card.NetworkPorts, card.SampleRateHz));
        }

        return slots;
    }

    /// <summary>配置从站号是否被规范化过（存在重复或缺口，实际号与配置号不一致）。</summary>
    /// <param name="slots">编址结果</param>
    /// <returns>需要提示用户时返回 true</returns>
    public static bool NeedsNormalization(IReadOnlyList<C2A4CardSlot> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        foreach (C2A4CardSlot slot in slots)
        {
            if (slot.ConfiguredSlaveId != slot.SlaveNo)
            {
                return true;
            }
        }

        return false;
    }
}
