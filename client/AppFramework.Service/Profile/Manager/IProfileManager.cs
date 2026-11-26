using AppFramework.Service.Profile.Models;

namespace AppFramework.Service.Profile.Manager
{
    /// <summary>
    /// 测试档案管理器接口。
    /// 档案以 JSON 文件持久化（每档案一文件），内存缓存加速读取。
    /// </summary>
    public interface IProfileManager
    {
        /// <summary>
        /// 档案集合变更事件（保存/删除/导入成功后触发，在 IO 锁外调用）。
        /// 订阅方（如工位页档案下拉）据此刷新档案名称列表，
        /// 并在保存后重载当前选中档案实例、非测试中重建占位行；
        /// 测试完成状态每次执行前仍会自动刷新最新档案。
        /// </summary>
        event EventHandler? ProfilesChanged;

        /// <summary>
        /// 档案存储目录（绝对路径）
        /// </summary>
        string ProfilesDirectory { get; }

        /// <summary>
        /// 获取全部档案名称
        /// </summary>
        IReadOnlyList<string> GetAllProfileNames();

        /// <summary>
        /// 获取归属指定模块的档案名称（共享默认主页按工位模块过滤档案下拉）。
        /// <paramref name="moduleId"/> 为空时返回全部；遗留的空 ModuleId 档案对所有模块可见（待重新保存归类）。
        /// </summary>
        IReadOnlyList<string> GetProfileNamesByModule(string moduleId);

        /// <summary>
        /// 获取归属指定模块的档案实例（过滤规则同 <see cref="GetProfileNamesByModule"/>）。
        /// </summary>
        IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId);

        /// <summary>
        /// 按名称获取档案
        /// </summary>
        /// <param name="name">档案名称</param>
        /// <returns>档案实例，未找到时返回 null</returns>
        TestProfile? GetProfile(string name);

        /// <summary>
        /// 保存档案（存在则覆盖并自增版本号，否则新建）
        /// </summary>
        /// <param name="profile">档案实例</param>
        void SaveProfile(TestProfile profile);

        /// <summary>
        /// 新建一个归属指定模块的空白档案（不落盘、不入缓存），预置默认模块档案段。
        /// moduleId 非空时必须为已注册模块，否则抛异常；moduleId 为空表示遗留/未分类档案。
        /// </summary>
        /// <param name="moduleId">归属测试模块 ID</param>
        /// <param name="name">档案名称</param>
        TestProfile Create(string moduleId, string name);

        /// <summary>
        /// 删除档案
        /// </summary>
        /// <param name="name">档案名称</param>
        /// <returns>是否删除成功（不存在时返回 false）</returns>
        bool DeleteProfile(string name);

        /// <summary>
        /// 判断档案是否存在
        /// </summary>
        bool Exists(string name);

        /// <summary>
        /// 从文件读取档案（不落盘、不改缓存）。兼容两种 JSON 格式：
        /// 档案数组（多档案批量导出）与单个档案对象（旧导出 / 单档案文件）。
        /// </summary>
        /// <param name="filePath">JSON 文件路径</param>
        /// <returns>文件中包含的档案列表（至少一条）</returns>
        IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath);

        /// <summary>
        /// 将多个档案打包写入单个 JSON 文件（数组格式；单档案也走此路径，导入侧统一识别）。
        /// </summary>
        /// <param name="names">待导出的档案名称集合</param>
        /// <param name="filePath">目标文件路径</param>
        void ExportProfilesToFile(IReadOnlyList<string> names, string filePath);
    }
}
