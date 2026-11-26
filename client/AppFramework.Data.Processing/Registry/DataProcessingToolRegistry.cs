using System.Collections.Concurrent;
using AppFramework.Data.Processing.Abstractions;

namespace AppFramework.Data.Processing.Registry
{
    /// <summary>
    /// 数据处理工具注册表实现。
    /// 线程安全，工具实例无状态可复用（多工位可并行执行同一流程）。
    /// </summary>
    public sealed class DataProcessingToolRegistry : IDataProcessingToolRegistry
    {
        private readonly ConcurrentDictionary<string, IDataProcessingTool> _tools = new(StringComparer.Ordinal);

        /// <inheritdoc />
        public void Register(IDataProcessingTool tool)
        {
            ArgumentNullException.ThrowIfNull(tool);

            if (_tools.TryAdd(tool.ToolId, tool))
            {
                return;
            }

            // 同 ToolId 已存在：
            //  · 同一实现类型的重复登记视为幂等，跳过即可——G6-7 声明式服务贡献后，多个模块各自
            //    把全套内置工具描述符转写进宿主，注册表首次解析会枚举到同一（无状态、可复用）工具的
            //    重复实例，属良性；工具按 ToolId 键入字典，重复登记不改变最终解析结果。
            //  · 仅当「不同实现类型抢占同一 ToolId」才是真实的配置冲突，保持抛错（与原设计一致）。
            IDataProcessingTool existing = _tools[tool.ToolId];
            if (existing.GetType() != tool.GetType())
            {
                throw new InvalidOperationException($"已存在同 ToolId 的数据处理工具：{tool.ToolId}");
            }
        }

        /// <inheritdoc />
        public IDataProcessingTool? Get(string toolId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(toolId);
            return _tools.TryGetValue(toolId, out IDataProcessingTool? tool) ? tool : null;
        }

        /// <inheritdoc />
        public IReadOnlyList<IDataProcessingTool> GetAll()
        {
            return [.. _tools.Values];
        }
    }
}
