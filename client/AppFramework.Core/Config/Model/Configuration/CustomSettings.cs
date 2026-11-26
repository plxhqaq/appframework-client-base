using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 自定义键值对配置，按「区块 - 键 - 值」三级组织，
    /// 独立保存在 CustomSettings.json 中，与各类强类型配置文件互不干扰。
    /// </summary>
    [ConfigFile("CustomSettings")]
    public class CustomSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// 区块名 -> (键 -> 值)
        /// </summary>
        public Dictionary<string, Dictionary<string, object?>> Items { get; set; } = [];

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }
}
