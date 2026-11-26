namespace AppFramework.Service.Profile.Models
{
    /// <summary>
    /// 模块私有档案段标记接口。<see cref="TestProfile.ModuleSection"/> 以其实现类型承载各测试模块
    /// 独有的参数段（如扭力测试段），使 <c>AppFramework.Service</c> 无需引用任何具体模块（依赖倒置锚点）。
    /// JSON 多态序列化以 <see cref="ModuleId"/> 属性作判别器（不落 CLR 类型名），
    /// 由 <c>ModuleProfileSectionConverter</c> 结合 <c>ModuleProfileSectionRegistry</c> 解析具体类型。
    /// </summary>
    public interface IModuleProfileSection
    {
        /// <summary>
        /// 所属测试模块 ID（同时作为多态序列化判别器，需与 <see cref="TestProfile.ModuleId"/> 一致）。
        /// set 供反序列化回填。
        /// </summary>
        string ModuleId { get; set; }
    }
}
