namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 老程序整机工位面板模板提供者（模块实现，可选能力）。
    /// <para>
    /// <b>只传 string、不传类型</b>：模板模型住在渲染工程里，模块不引用渲染工程，
    /// 依赖方向始终保持 <c>Module → Service</c>（松耦合关键点）。
    /// </para>
    /// </summary>
    public interface ILegacyStationPanelTemplateProvider
    {
        /// <summary>
        /// 老程序整机面板模板 JSON 原文（模块内嵌资源）。框架解析后交给合成器离屏复刻。
        /// </summary>
        string GetLegacyStationPanelTemplateJson();
    }
}
