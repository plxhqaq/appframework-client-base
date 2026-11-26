namespace AppFramework.Data.Processing.Abstractions
{
    /// <summary>
    /// 数据处理工具注册表接口。
    /// 集中管理所有可用工具，供流程引擎按 <see cref="IDataProcessingTool.ToolId"/> 解析工具实例。
    /// </summary>
    public interface IDataProcessingToolRegistry
    {
        /// <summary>
        /// 注册工具。ToolId 重复时抛出 <see cref="InvalidOperationException"/>。
        /// </summary>
        /// <param name="tool">工具实例</param>
        void Register(IDataProcessingTool tool);

        /// <summary>
        /// 按 ToolId 获取工具实例
        /// </summary>
        /// <param name="toolId">工具唯一标识</param>
        /// <returns>工具实例，未找到时返回 null</returns>
        IDataProcessingTool? Get(string toolId);

        /// <summary>
        /// 获取全部已注册工具（只读快照）
        /// </summary>
        IReadOnlyList<IDataProcessingTool> GetAll();
    }
}
