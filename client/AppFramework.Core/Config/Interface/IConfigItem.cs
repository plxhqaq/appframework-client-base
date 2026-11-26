namespace AppFramework.Core.Config.Interface
{
    /// <summary>
    /// 配置项接口。任意 POCO 类都可直接作为配置类使用，
    /// 实现本接口后可额外获得「恢复默认值」、「版本跟踪」与「校验」能力。
    /// </summary>
    public interface IConfigItem
    {
        /// <summary>
        /// 将配置恢复为默认值
        /// </summary>
        void ResetToDefault();

        /// <summary>
        /// C11: 配置结构版本号。加载时若文件中 Version 小于当前类声明版本，走迁移链升级。
        /// 未显式实现时默认返回 1（初始版本）。
        /// </summary>
        int Version
        {
            get => 1;
            set { }
        }

        /// <summary>
        /// C11: 校验配置值合法性。返回错误信息列表，空列表表示通过。
        /// 加载后与保存前各校验一次，失败走与损坏相同的告警路径。
        /// 未显式实现时默认返回空列表（始终通过）。
        /// </summary>
        IEnumerable<string> Validate() => []; // 默认无校验
    }
}
