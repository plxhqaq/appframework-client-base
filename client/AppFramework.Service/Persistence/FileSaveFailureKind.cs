namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 落盘（写磁盘文件）失败的归类。用于把底层 <see cref="IOException"/>/<see cref="UnauthorizedAccessException"/>
    /// 收敛成"该给用户看哪句建议"的有限几类，供 UI 层弹出可操作的粘滞卡片。
    /// </summary>
    public enum FileSaveFailureKind
    {
        /// <summary>磁盘空间不足</summary>
        DiskFull,
        /// <summary>文件被占用 / 正在被其他进程使用</summary>
        InUse,
        /// <summary>无写入权限（目标路径 ACL 拒绝）</summary>
        Unauthorized,
        /// <summary>其他未归类失败</summary>
        Other,
    }
}
