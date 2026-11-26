namespace AppFramework.Core.Config.Model
{
    /// <summary>
    /// 配置文件被外部修改（或创建、删除）时触发的事件参数
    /// </summary>
    public class ConfigChangedEventArgs : EventArgs
    {
        /// <summary>
        /// 配置类型。若该文件尚未被读取过、无法关联到具体类型，则为 null
        /// </summary>
        public Type? ConfigType { get; }

        /// <summary>
        /// 配置文件完整路径
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// 配置文件名
        /// </summary>
        public string FileName => Path.GetFileName(FilePath);

        public ConfigChangedEventArgs(Type? configType, string filePath)
        {
            ConfigType = configType;
            FilePath = filePath;
        }
    }

    /// <summary>
    /// 配置读取失败（文件损坏、反序列化异常、IO 异常等）时触发的事件参数。
    /// 失败后会回退为默认配置实例，不会抛出异常中断调用方。
    /// </summary>
    public class ConfigLoadFailedEventArgs : EventArgs
    {
        /// <summary>
        /// 配置类型
        /// </summary>
        public Type ConfigType { get; }

        /// <summary>
        /// 配置文件完整路径
        /// </summary>
        public string FilePath { get; }

        /// <summary>
        /// 失败原因
        /// </summary>
        public Exception Exception { get; }

        public ConfigLoadFailedEventArgs(Type configType, string filePath, Exception exception)
        {
            ConfigType = configType;
            FilePath = filePath;
            Exception = exception;
        }
    }
}
