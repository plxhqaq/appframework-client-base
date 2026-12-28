namespace AppFramework.Module
{
    /// <summary>
    /// 可选扩展：档案段编辑器需要在设置步序/测试参数时读取/修改同一档案的数据链（如范围同步）。
    /// 宿主在创建段编辑器并 Load 之后调用 <see cref="AttachDataGraph"/>；编辑器修改共享图对象后调用
    /// graphChanged 标脏。未实现本接口的模块零改动。
    /// </summary>
    public interface IGraphAwareProfileSectionEditor
    {
        void AttachDataGraph(AppFramework.Data.Processing.Models.ProcessingGraphDefinition graph, Action graphChanged);
    }
}
