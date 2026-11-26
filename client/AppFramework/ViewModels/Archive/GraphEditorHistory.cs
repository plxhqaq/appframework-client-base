using AppFramework.Data.Processing.Models;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 一次结构快照：节点成员、集合顺序、入边、画布坐标、输出管理设置（排序号、总等级来源、参与判定、与/或逻辑）；
    /// 不记录节点内部参数。
    /// </summary>
    public sealed class GraphStructureSnapshot
    {
        /// <summary>
        /// 快照条目：持有 live <see cref="GraphNode"/> 实例引用（被删节点靠它原样恢复，工具参数、
        /// 判定范围、分级等内部字段随之带回，无需二次拷贝）。
        /// </summary>
        public sealed record Entry(
            GraphNode Node, string[] InputIds, double X, double Y, int SortNumber, bool Participate);

        /// <summary>按画布集合顺序排列的节点条目</summary>
        public required List<Entry> Entries { get; init; }

        /// <summary>拍快照时选中节点的 Id（空 = 无选中），用于恢复后尽量还原选中态</summary>
        public string? SelectedId { get; init; }

        /// <summary>图级总等级来源（输出管理设置，与结构一同回退）</summary>
        public string? OverallLevelSourceId { get; init; }

        /// <summary>图级总结果判定逻辑（与/或）</summary>
        public OverallJudgeLogic OverallJudgeLogic { get; init; } = OverallJudgeLogic.And;
    }

    /// <summary>
    /// 结构快照的撤销/重做双栈（有界；任何新操作清空重做栈）。
    /// </summary>
    /// <remarks>
    /// 不做 JSON 深拷贝：快照只存结构字段的值（<see cref="GraphStructureSnapshot.Entry"/> 里的
    /// <c>string[]</c> 与四个值字段）加两个图级设置，整份约「节点数 × 几十字节」，上限内累积可忽略；
    /// 节点内部参数（工具参数、判定范围、分级、名称）按口径不进栈、不被回退。
    /// </remarks>
    public sealed class GraphUndoHistory
    {
        /// <summary>50 步足够一次编辑会话，且上限保证快照累积不失控</summary>
        private const int Limit = 50;

        private readonly List<GraphStructureSnapshot> _undo = [];
        private readonly List<GraphStructureSnapshot> _redo = [];

        public bool CanUndo => _undo.Count > 0;

        public bool CanRedo => _redo.Count > 0;

        /// <summary>记录一次改动前的结构；新操作使重做分支失效</summary>
        public void Push(GraphStructureSnapshot snapshot)
        {
            _undo.Add(snapshot);
            _redo.Clear();
            if (_undo.Count > Limit)
            {
                _undo.RemoveAt(0);
            }
        }

        /// <summary>取上一步快照（当前态作为重做项入栈）；无可撤销时返回 null</summary>
        public GraphStructureSnapshot? TakeUndo(GraphStructureSnapshot current) => Take(_undo, _redo, current);

        /// <summary>取下一步快照（当前态作为撤销项入栈）；无可重做时返回 null</summary>
        public GraphStructureSnapshot? TakeRedo(GraphStructureSnapshot current) => Take(_redo, _undo, current);

        /// <summary>双栈对称：从 <paramref name="source"/> 弹出栈顶、把 <paramref name="current"/> 压入 <paramref name="target"/></summary>
        private static GraphStructureSnapshot? Take(
            List<GraphStructureSnapshot> source, List<GraphStructureSnapshot> target, GraphStructureSnapshot current)
        {
            if (source.Count == 0)
            {
                return null;
            }

            GraphStructureSnapshot snapshot = source[^1];
            source.RemoveAt(source.Count - 1);
            target.Add(current);
            return snapshot;
        }
    }
}
