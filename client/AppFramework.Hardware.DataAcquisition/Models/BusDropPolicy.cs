namespace AppFramework.Hardware.DataAcquisition.Models
{
    /// <summary>
    /// 数据事件总线的丢帧策略（F7 §3.8-4）。决定"某订阅者自身队列已满"时如何处理新到达的记录，
    /// 每种数据类型、每个订阅者可独立选择。
    /// </summary>
    public enum BusDropPolicy
    {
        /// <summary>
        /// 阻塞等待：队列满时扇出任务等待该订阅者腾出空间。语义等价旧实现的隐式背压——
        /// 保证该订阅者不丢帧，但慢消费者会反压整条扇出（乃至采集循环）。适合必须全量到店的消费方（如持久化）。
        /// </summary>
        Wait,

        /// <summary>
        /// 丢最旧：队列满时丢弃队头最旧记录、写入最新记录，并计入丢弃计数。适合只关心最新值的实时曲线/显示消费方。
        /// </summary>
        DropOldest,

        /// <summary>
        /// 丢最新（丢弃待写入项）：队列满时直接丢弃当前新记录并计入丢弃计数，已排队记录不受影响。
        /// </summary>
        DropWrite,
    }
}
