namespace AppFramework.ViewModels.DataManagement
{
    /// <summary>配置文件列表项（数据管理页配置区展示用）</summary>
    public sealed class ConfigFileItem
    {
        /// <summary>相对配置根目录的文件路径</summary>
        public string FileName { get; init; } = string.Empty;

        /// <summary>文件大小显示文本</summary>
        public string SizeText { get; init; } = string.Empty;

        /// <summary>最后修改时间显示文本</summary>
        public string ModifiedText { get; init; } = string.Empty;
    }
}
