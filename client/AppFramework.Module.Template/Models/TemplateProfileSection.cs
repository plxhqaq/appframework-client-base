// ============================================================================
//  文件：TemplateProfileSection.cs
//  说明：模块私有档案段样例。实现 IModuleProfileSection，使宿主 TestProfile 无需
//        认识本模块字段即可多态承载（依赖倒置锚点）。JSON 序列化以 ModuleId 作判别器，
//        需在描述符 RegisterServices 里 ModuleProfileSectionRegistry.Register(ModuleId, typeof(本类型))。
//  落地：把本模块独有的测试参数逐字段搬进来（参照 TorqueTestProfileSection）。
// ============================================================================

using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.Template.Models
{
    /// <summary>
    /// 模板模块私有档案段（样例）。
    /// </summary>
    public sealed class TemplateProfileSection : IModuleProfileSection
    {
        /// <summary>所属模块 ID（多态序列化判别器，须与描述符 ModuleId 一致）</summary>
        public string ModuleId { get; set; } = TemplateStationRuntime.ModuleIdValue;

        // TODO: 在此声明本模块私有的测试参数字段（给默认值），例如：
        // public double Speed { get; set; } = 600;
        // public int AngleHigh { get; set; } = 170;
        // public bool Enabled { get; set; } = true;
    }
}
