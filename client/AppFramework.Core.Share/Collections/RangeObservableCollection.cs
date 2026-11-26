using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace AppFramework.Core.Share.Collections
{
    /// <summary>
    /// 支持"批量操作只发一次 <see cref="NotifyCollectionChangedAction.Reset"/> 通知"的 <see cref="ObservableCollection{T}"/>。
    /// </summary>
    /// <typeparam name="T">元素类型</typeparam>
    /// <remarks>
    /// 阶段 1（性能优化 A3）：解决高频日志/UI 更新场景下逐条 Add/Remove 淹没 WPF 绑定层的问题。
    /// 语义与 WPF 内置 <c> ObservableCollection.Clear()</c> 一致——只发一次 Reset，UI 层需支持
    /// 处理 Reset（ListBox/DataGrid/ItemsControl 都支持；自定义 ItemsPanel 若被替换为普通
    /// StackPanel 且虚拟化关闭时，Reset 会引发整体重排但功能仍正确）。
    /// <para>
    /// 抑制期间内做的 Add/Remove/Clear 不再逐条广播，最后统一发一次 Reset；外层若同时订阅
    /// PropertyChanged(Count)，只会收到一次。
    /// </para>
    /// </remarks>
    public class RangeObservableCollection<T> : ObservableCollection<T>
    {
        private bool _suppressNotification;

        /// <summary>初始化空集合。</summary>
        public RangeObservableCollection() { }

        /// <summary>以可枚举集合初始化（基类内部会物化为 <see cref="List{T}"/>）。不预置 <see cref="List{T}"/> 重载，以免与集合表达式 <c>[1,2,3]</c> 发生重载二义性。</summary>
        public RangeObservableCollection(IEnumerable<T> collection) : base(collection) { }

        /// <summary>
        /// 批量追加：把 <paramref name="items"/> 逐个加入列表，最终只发一次 Reset。
        /// </summary>
        public void AddRange(IEnumerable<T> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            RunBatched(() =>
            {
                foreach (T item in items)
                {
                    Add(item);
                }
            });
        }

        /// <summary>
        /// 批量移除：从 <paramref name="index"/> 起移除 <paramref name="count"/> 项（越界自动截断），
        /// 最终只发一次 Reset。
        /// </summary>
        public void RemoveRange(int index, int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            RunBatched(() =>
            {
                int actual = Math.Min(count, Math.Max(0, Count - index));
                for (int i = 0; i < actual; i++)
                {
                    RemoveAt(index);
                }
            });
        }

        /// <summary>
        /// 全量替换：先清空再批量追加，最终只发一次 Reset（而不是 1 次 Reset + N 次 Add）。
        /// </summary>
        public void ReplaceAll(IEnumerable<T> items)
        {
            ArgumentNullException.ThrowIfNull(items);
            RunBatched(() =>
            {
                ClearItems();
                foreach (T item in items)
                {
                    Add(item);
                }
            });
        }

        /// <summary>
        /// 把任意一段"多次 Add/Remove/Clear 的组合操作"打包为单次 Reset 通知。
        /// 用于 <c>BuildMenuGroups</c> 这类"Clear + 若干 Group 依次 Add"的既有代码，最小侵入接入批量语义。
        /// </summary>
        public void BatchUpdate(Action mutations)
        {
            ArgumentNullException.ThrowIfNull(mutations);
            RunBatched(mutations);
        }

        /// <inheritdoc />
        protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
        {
            // 抑制期间静默；BatchUpdate/Range* 系列结束时统一发一次 Reset。
            if (_suppressNotification)
            {
                return;
            }

            base.OnCollectionChanged(e);
        }

        private void RunBatched(Action mutations)
        {
            // 非重入：BatchUpdate 内部不应再嵌套 BatchUpdate；若真发生，仅最外层负责发 Reset
            bool isOutermost = !_suppressNotification;
            _suppressNotification = true;
            try
            {
                mutations();
            }
            finally
            {
                if (isOutermost)
                {
                    _suppressNotification = false;
                    // 即使 mutations 期间没有任何实际变更也发 Reset——订阅方按 Reset 语义会重读整表，
                    // 不做 diff 判断，代价可接受（调用方本来就期待批量刷新）。
                    OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
                    OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
                    // 索引器变化也需要通知（WPF ItemsControl 会重取 Items），走基类受保护入口
                    // 由于 Items 属性并非 virtual，此处直接靠 Reset 广播即可，Item[] 通知非必需。
                }
            }
        }
    }
}
