using AppFramework.Data.Processing.Abstractions;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 工具箱选项（ToolId + 显示名 + 分区，按分区分组展示）。
    /// </summary>
    public class ToolOptionViewModel
    {
        /// <summary>工具唯一标识</summary>
        public string ToolId { get; init; } = string.Empty;

        /// <summary>工具显示名</summary>
        public string DisplayName { get; init; } = string.Empty;

        /// <summary>工具说明（UI 可显示）</summary>
        public string Description { get; init; } = string.Empty;

        /// <summary>工具所属逻辑分区</summary>
        public ToolCategory Category { get; init; }

        /// <summary>
        /// 是否内置「测试项输出」条目：它不对应注册表里的工具（ToolId 为空），
        /// 但与其它工具箱条目同列同级（可拖拽/双击添加），落为输出节点而非后处理输出节点。
        /// </summary>
        public bool IsBuiltinOutputItem { get; init; }
    }
}
