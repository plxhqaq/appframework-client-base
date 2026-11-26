namespace AppFramework.Core.Config.Model
{
    /// <summary>
    /// 指定配置类对应的 json 文件名。未标注时使用「类名.json」，
    /// 因此不同配置类天然保存在不同的 json 文件中。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class ConfigFileAttribute : Attribute
    {
        /// <summary>
        /// json 文件名，可省略 .json 后缀
        /// </summary>
        public string FileName { get; }

        public ConfigFileAttribute(string fileName)
        {
            FileName = fileName;
        }
    }
}
