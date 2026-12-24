using AppFramework.Core.IO;

namespace AppFramework.Client.Tests;

public sealed class QueuedFileIoTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "af-fileio-" + Guid.NewGuid().ToString("N"));

    public QueuedFileIoTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Writes_OnDifferentPaths_RunInParallel()
    {
        QueuedFileIo io = new();
        string blockedPath = Path.Combine(_root, "a.txt");
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        Task blocked = Task.Run(() => io.WriteStream(blockedPath, stream =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            stream.WriteByte(1);
        }));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Task[] others = Enumerable.Range(0, 8)
            .Select(i => Task.Run(() => io.WriteAllText(Path.Combine(_root, $"b{i}.txt"), $"value-{i}")))
            .ToArray();
        bool completedInParallel = Task.WaitAny([.. others], TimeSpan.FromSeconds(3)) >= 0;
        release.Set();
        Task.WaitAll([blocked, .. others]);

        Assert.True(completedInParallel, "不同路径的写入不应被阻塞");
        for (int i = 0; i < 8; i++)
        {
            Assert.Equal($"value-{i}", File.ReadAllText(Path.Combine(_root, $"b{i}.txt")));
        }
    }

    [Fact]
    public void Writes_OnSamePath_AreSerialized()
    {
        QueuedFileIo io = new();
        string path = Path.Combine(_root, "same.txt");
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        Task first = Task.Run(() => io.WriteStream(path, stream =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            byte[] bytes = "first"u8.ToArray();
            stream.Write(bytes, 0, bytes.Length);
        }));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Task second = Task.Run(() => io.WriteAllText(path, "second"));
        bool completedWhileBlocked = second.Wait(TimeSpan.FromMilliseconds(300));
        release.Set();
        Task.WaitAll(first, second);

        Assert.False(completedWhileBlocked, "同一路径的写入应互斥排队");
        Assert.Equal("second", File.ReadAllText(path));
    }

    [Fact]
    public void Execute_IsExclusiveAcrossPaths_AndReentrantOnSameThread()
    {
        QueuedFileIo io = new();
        string innerPath = Path.Combine(_root, "inner.txt");
        string otherPath = Path.Combine(_root, "other.txt");
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        Task exclusive = Task.Run(() => io.Execute(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            io.WriteAllText(innerPath, "inner");
        }));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Task other = Task.Run(() => io.WriteAllText(otherPath, "other"));
        bool completedWhileExclusive = other.Wait(TimeSpan.FromMilliseconds(300));
        release.Set();
        Task.WaitAll(exclusive, other);

        Assert.False(completedWhileExclusive, "Execute 复合区段应独占全局 IO 锁");
        Assert.Equal("inner", File.ReadAllText(innerPath));
        Assert.Equal("other", File.ReadAllText(otherPath));
    }

    [Fact]
    public void Move_WaitsForOperationOnSource()
    {
        QueuedFileIo io = new();
        string sourcePath = Path.Combine(_root, "source.txt");
        string destinationPath = Path.Combine(_root, "destination.txt");
        using ManualResetEventSlim entered = new(false);
        using ManualResetEventSlim release = new(false);
        Task holdSource = Task.Run(() => io.WriteStream(sourcePath, stream =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            byte[] bytes = "source"u8.ToArray();
            stream.Write(bytes, 0, bytes.Length);
        }));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Task move = Task.Run(() => io.Move(sourcePath, destinationPath));
        bool movedWhileSourceBusy = move.Wait(TimeSpan.FromMilliseconds(300));
        release.Set();
        Task.WaitAll(holdSource, move);

        Assert.False(movedWhileSourceBusy, "Move 应等待源路径上的写入完成");
        Assert.False(File.Exists(sourcePath));
        Assert.Equal("source", File.ReadAllText(destinationPath));
    }
}
