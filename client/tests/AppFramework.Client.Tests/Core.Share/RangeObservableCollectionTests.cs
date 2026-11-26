// ============================================================================
//  文件：RangeObservableCollectionTests.cs
//  说明：阶段 1（性能优化 A3）——守护 RangeObservableCollection 的批量语义：
//        一次批量操作只发 1 次 Reset 通知，而不是 N 次 Add/Remove。
// ============================================================================

using System.Collections.Specialized;
using System.ComponentModel;
using AppFramework.Core.Share.Collections;

namespace AppFramework.Client.Tests.Core.Share;

public sealed class RangeObservableCollectionTests
{
    private sealed class ChangeRecorder
    {
        public List<NotifyCollectionChangedAction> Actions { get; } = [];
        public int PropertyChangedCount { get; private set; }

        public void Attach(RangeObservableCollection<int> collection)
        {
            collection.CollectionChanged += (_, e) => Actions.Add(e.Action);
            ((INotifyPropertyChanged)collection).PropertyChanged += (_, _) => PropertyChangedCount++;
        }
    }

    [Fact]
    public void AddRange_FiresSingleReset()
    {
        var col = new RangeObservableCollection<int>();
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.AddRange([1, 2, 3, 4, 5]);

        Assert.Single(recorder.Actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, recorder.Actions[0]);
        Assert.Equal(5, col.Count);
        Assert.Equal([1, 2, 3, 4, 5], col);
    }

    [Fact]
    public void AddRange_NullItems_Throws()
    {
        var col = new RangeObservableCollection<int>();
        Assert.Throws<ArgumentNullException>(() => col.AddRange(null!));
    }

    [Fact]
    public void RemoveRange_TrimsLeadingCount_FiresSingleReset()
    {
        var col = new RangeObservableCollection<int>([1, 2, 3, 4, 5, 6]);
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.RemoveRange(0, 3);

        Assert.Single(recorder.Actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, recorder.Actions[0]);
        Assert.Equal([4, 5, 6], col);
    }

    [Fact]
    public void RemoveRange_BeyondEnd_TruncatesSilently()
    {
        // 越界不抛，只按可用量删除（与 List<T>.RemoveRange 语义略不同，但更宽容，配合日志超限清理够用）
        var col = new RangeObservableCollection<int>([1, 2]);
        col.RemoveRange(0, 10);
        Assert.Empty(col);
    }

    [Fact]
    public void ReplaceAll_FiresSingleReset()
    {
        var col = new RangeObservableCollection<int>([100, 200]);
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.ReplaceAll([1, 2, 3]);

        Assert.Single(recorder.Actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, recorder.Actions[0]);
        Assert.Equal([1, 2, 3], col);
    }

    [Fact]
    public void BatchUpdate_MultipleMutations_FiresSingleReset()
    {
        var col = new RangeObservableCollection<int>([1, 2, 3]);
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.BatchUpdate(() =>
        {
            col.Clear();
            col.Add(10);
            col.Add(20);
            col.Add(30);
            col.Add(40);
            col.RemoveAt(0);
        });

        Assert.Single(recorder.Actions);
        Assert.Equal([20, 30, 40], col);
    }

    [Fact]
    public void BatchUpdate_Nested_OnlyOuterFiresReset()
    {
        // BatchUpdate 嵌套时只有最外层发一次 Reset，内层不再补发。
        var col = new RangeObservableCollection<int>();
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.BatchUpdate(() =>
        {
            col.Add(1);
            col.BatchUpdate(() =>
            {
                col.Add(2);
                col.Add(3);
            });
            col.Add(4);
        });

        Assert.Single(recorder.Actions);
        Assert.Equal([1, 2, 3, 4], col);
    }

    [Fact]
    public void NormalAdd_StillFiresAdd_NotReset()
    {
        // 未走批量入口时，基类逐条通知行为保持不变（不影响既有绑定语义）。
        var col = new RangeObservableCollection<int>();
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.Add(42);

        Assert.Single(recorder.Actions);
        Assert.Equal(NotifyCollectionChangedAction.Add, recorder.Actions[0]);
    }

    [Fact]
    public void AddRange_RaisesCountPropertyChanged()
    {
        // Reset 通知之外，还要保证 INotifyPropertyChanged(Count) 有对应通知，
        // 供绑定到 Count 的 UI（例如 ScrollViewer 百分比、状态栏徽标）能刷新。
        var col = new RangeObservableCollection<int>();
        var recorder = new ChangeRecorder();
        recorder.Attach(col);

        col.AddRange([1, 2, 3]);

        Assert.True(recorder.PropertyChangedCount >= 1,
            $"AddRange 应至少触发一次 PropertyChanged（Count），实际 {recorder.PropertyChangedCount}");
    }
}
