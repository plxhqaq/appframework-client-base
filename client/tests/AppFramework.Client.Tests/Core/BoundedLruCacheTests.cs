// ============================================================================
//  文件：BoundedLruCacheTests.cs
//  说明：阶段 2（性能优化 B3）——守护 BoundedLruCache 的四条契约：
//        1) 条目数越界 → 最旧 seq 被踢，最新项保留；
//        2) 字节数越界 → 循环淘汰直到回落至上限内；
//        3) Get 命中会刷新 seq → 反复访问的 key 应最后被踢（LRU 语义验证）；
//        4) 多线程并发读写不崩、总字节不越界（Approximate LRU 场景，允许短暂抖动）。
//
//        为什么值得测：BoundedLruCache 替换了无上限的 ConcurrentDictionary，任何
//        "边界判定漂移 / 淘汰死循环 / 计数不回退" 都会静默导致要么缓存失效（命中率归零），
//        要么内存再度无上限增长（P0 隐患复辟）。这类错误不能靠肉眼审代码发现。
// ============================================================================

using System.Collections.Concurrent;
using AppFramework.Core.Collections;

namespace AppFramework.Client.Tests.Core;

public sealed class BoundedLruCacheTests
{
    [Fact]
    public void Ctor_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLruCache<string, int>(maxEntries: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLruCache<string, int>(maxEntries: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedLruCache<string, int>(2, maxTotalBytes: -1));
        // 启用字节上限但未提供 sizeSelector
        Assert.Throws<ArgumentException>(() => new BoundedLruCache<string, int>(2, maxTotalBytes: 100));
    }

    [Fact]
    public void TryGetValue_Miss_ReturnsFalse()
    {
        var cache = new BoundedLruCache<string, int>(maxEntries: 4);
        Assert.False(cache.TryGetValue("nope", out int v));
        Assert.Equal(0, v);
    }

    [Fact]
    public void Add_OverCapacity_EvictsOldestSeq()
    {
        var cache = new BoundedLruCache<string, int>(maxEntries: 3);
        cache.Add("a", 1);
        cache.Add("b", 2);
        cache.Add("c", 3);
        cache.Add("d", 4); // 触发淘汰：a 最旧

        Assert.False(cache.TryGetValue("a", out _));
        Assert.True(cache.TryGetValue("b", out int vb));
        Assert.True(cache.TryGetValue("c", out int vc));
        Assert.True(cache.TryGetValue("d", out int vd));
        Assert.Equal(2, vb);
        Assert.Equal(3, vc);
        Assert.Equal(4, vd);
        Assert.True(cache.Count <= 3, $"条目数应始终 ≤ 上限：{cache.Count}");
    }

    [Fact]
    public void Add_SameKey_OverwritesValue_AndAdjustsTotalBytes()
    {
        var cache = new BoundedLruCache<string, byte[]>(
            maxEntries: 4,
            maxTotalBytes: 1024,
            sizeSelector: b => b.Length);
        cache.Add("k", new byte[100]);
        cache.Add("k", new byte[50]); // 覆盖，总字节应回落到 50
        Assert.Equal(50, cache.TotalBytes);
        Assert.True(cache.TryGetValue("k", out byte[] v));
        Assert.Equal(50, v.Length);
    }

    [Fact]
    public void Add_OverByteBudget_EvictsUntilBackInBounds()
    {
        // 每条 100 字节；上限 250 → 3 条即 300 越界，需淘汰最旧的
        var cache = new BoundedLruCache<string, byte[]>(
            maxEntries: 100,
            maxTotalBytes: 250,
            sizeSelector: b => b.Length);
        cache.Add("a", new byte[100]);
        cache.Add("b", new byte[100]);
        cache.Add("c", new byte[100]); // 触发淘汰 a
        cache.Add("d", new byte[100]); // 触发淘汰 b

        Assert.False(cache.TryGetValue("a", out _));
        Assert.False(cache.TryGetValue("b", out _));
        Assert.True(cache.TryGetValue("c", out _));
        Assert.True(cache.TryGetValue("d", out _));
        Assert.True(cache.TotalBytes <= 250, $"TotalBytes 应始终 ≤ 上限：{cache.TotalBytes}");
    }

    [Fact]
    public void Get_Hit_RefreshesSeq_MakesItemLastToEvict()
    {
        // 关键 LRU 语义：a 先写入，被反复 Get 后应比 b/c 更"新"；插入 d 触发淘汰时，
        // 应踢最旧的 b 而不是 a。
        var cache = new BoundedLruCache<string, int>(maxEntries: 3);
        cache.Add("a", 1);
        cache.Add("b", 2);
        cache.Add("c", 3);
        Assert.True(cache.TryGetValue("a", out _)); // a 变最新

        cache.Add("d", 4); // 触发淘汰：b（最旧）被踢，a 应保留

        Assert.True(cache.TryGetValue("a", out _), "反复访问的 key 不应被淘汰");
        Assert.False(cache.TryGetValue("b", out _), "最旧的未被再次访问的 key 应被踢");
        Assert.True(cache.TryGetValue("c", out _));
        Assert.True(cache.TryGetValue("d", out _));
    }

    [Fact]
    public void Remove_Explicit_ReturnsTrue_AndAdjustsTotalBytes()
    {
        var cache = new BoundedLruCache<string, byte[]>(
            maxEntries: 4,
            maxTotalBytes: 1024,
            sizeSelector: b => b.Length);
        cache.Add("k", new byte[200]);
        Assert.Equal(200, cache.TotalBytes);
        Assert.True(cache.Remove("k"));
        Assert.Equal(0, cache.TotalBytes);
        Assert.False(cache.Remove("k")); // 二次移除返回 false
    }

    [Fact]
    public void Clear_ResetsCountAndBytes()
    {
        var cache = new BoundedLruCache<string, byte[]>(
            maxEntries: 8,
            maxTotalBytes: 1024,
            sizeSelector: b => b.Length);
        cache.Add("a", new byte[10]);
        cache.Add("b", new byte[10]);
        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.TotalBytes);
    }

    [Fact]
    public void CaseInsensitiveComparer_WorksAsExpected()
    {
        // 与 ImageCache 集成场景一致：路径大小写不敏感（Windows 语义）
        var cache = new BoundedLruCache<string, int>(4, comparer: StringComparer.OrdinalIgnoreCase);
        cache.Add("Foo/Bar", 1);
        Assert.True(cache.TryGetValue("foo/bar", out int v));
        Assert.Equal(1, v);
    }

    [Fact]
    public async Task Concurrent读写_不崩_总量始终不越界()
    {
        // 8 线程各写 500 条 + 各读 500 次，验证：
        // - 无死锁 / 无异常；
        // - 结束时 Count ≤ 上限、TotalBytes ≤ 上限。
        const int maxEntries = 64;
        const long maxBytes = 10_000;
        var cache = new BoundedLruCache<string, byte[]>(
            maxEntries, maxBytes, sizeSelector: b => b.Length);

        var errors = new ConcurrentQueue<Exception>();
        var tasks = new Task[8];
        for (int t = 0; t < tasks.Length; t++)
        {
            int tid = t;
            tasks[t] = Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < 500; i++)
                    {
                        string key = $"k{tid}-{i}";
                        cache.Add(key, new byte[100]);
                        cache.TryGetValue($"k{(tid + 1) % 8}-{i % 500}", out _);
                    }
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex);
                }
            });
        }

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(errors.IsEmpty, string.Join(Environment.NewLine, errors));
        Assert.True(cache.Count <= maxEntries, $"Count {cache.Count} > maxEntries {maxEntries}");
        Assert.True(cache.TotalBytes <= maxBytes + 100, $"TotalBytes {cache.TotalBytes} 越界（允许 1 条抖动）");
    }

    [Fact]
    public void EntryOnlyMode_NoSelector_TotalBytesStaysZero()
    {
        // 未启用字节上限：sizeSelector=null，TotalBytes 恒 0；仅按条目数淘汰
        var cache = new BoundedLruCache<string, object>(maxEntries: 2);
        cache.Add("a", new object());
        cache.Add("b", new object());
        cache.Add("c", new object());
        Assert.Equal(0, cache.TotalBytes);
        Assert.Equal(2, cache.Count);
        Assert.False(cache.TryGetValue("a", out _));
        Assert.True(cache.TryGetValue("b", out _));
        Assert.True(cache.TryGetValue("c", out _));
    }
}
