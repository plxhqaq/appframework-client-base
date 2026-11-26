namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// <see cref="ITestResultPersistenceService.SaveAsync"/> 的返回结果：持久化"绝不打断测试"的契约不变
    /// （仍不抛异常），但把成功/失败面暴露给调用方，由 UI 层决定是否弹粘滞卡片上报落盘失败。
    /// </summary>
    public sealed class PersistenceSaveResult
    {
        /// <summary>是否因"无有效测试数据"而跳过（跳过的正常路径，UI 不告警）</summary>
        public bool Skipped { get; init; }

        /// <summary>数据库入库是否成功</summary>
        public bool DatabaseSaved { get; init; }

        /// <summary>磁盘文件写入是否成功（未开启实时存盘时视为 true）</summary>
        public bool FileWriteOk { get; init; }

        /// <summary>落盘失败归类（仅当 <see cref="FileWriteOk"/> 为 false 时有值）</summary>
        public FileSaveFailureKind? FileFailure { get; init; }

        /// <summary>落盘失败的已本地化建议文案</summary>
        public string? FileMessage { get; init; }

        /// <summary>本轮序列号（卡片去重键与展示用；可能为空）</summary>
        public string? SerialNumber { get; init; }

        /// <summary>无任何失败的成功/跳过结果。</summary>
        public static PersistenceSaveResult Ok(string? serialNumber, bool skipped = false) => new()
        {
            Skipped = skipped,
            DatabaseSaved = true,
            FileWriteOk = true,
            SerialNumber = serialNumber,
        };
    }
}
