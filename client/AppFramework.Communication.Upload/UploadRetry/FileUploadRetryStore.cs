using System.Text.Json;
using AppFramework.Core.Utils;

namespace AppFramework.Communication.Upload.UploadRetry;

/// <summary>
/// 文件式重发存储：一条记录一个 JSON 文件，写临时文件后原子替换。
/// <para>
/// 刻意不用「整文件重写」的 JSONL：那种写法在重写中途崩溃会丢整批待发数据。
/// 目录放在应用根下（与 Spool 同级），不用 Temp——卸载清理 Temp 会丢待发数据。
/// </para>
/// </summary>
public sealed class FileUploadRetryStore : IUploadRetryStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _rootDirectory;

    /// <summary>默认使用应用根下 UploadRetry；测试可传临时目录。</summary>
    public FileUploadRetryStore(string? rootDirectory = null)
    {
        _rootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(AppPathPlaceholder.AppRootDirectory, "UploadRetry")
            : rootDirectory;
    }

    /// <summary>重发根目录（应用根下 UploadRetry）。</summary>
    public string RootDirectory => _rootDirectory;

    /// <summary>待重发目录。</summary>
    public string PendingDirectory => Path.Combine(_rootDirectory, "pending");

    /// <summary>死信目录。</summary>
    public string DeadDirectory => Path.Combine(_rootDirectory, "dead");

    public async Task SaveAsync(UploadRetryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string directory = Path.Combine(PendingDirectory, Sanitize(entry.ChannelId));
            Directory.CreateDirectory(directory);

            string path = entry.FilePath ?? Path.Combine(
                directory,
                $"{entry.CreatedAt.UtcDateTime:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}.json");
            string temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(entry, SerializerOptions), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            entry.FilePath = path;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<UploadRetryEntry>> LoadDueAsync(
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(PendingDirectory))
            {
                return [];
            }

            List<UploadRetryEntry> due = [];
            foreach (string file in Directory.EnumerateFiles(PendingDirectory, "*.json", SearchOption.AllDirectories)
                         .OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                UploadRetryEntry? entry = await TryReadAsync(file, cancellationToken).ConfigureAwait(false);
                if (entry is null || entry.NextAttemptAt > now)
                {
                    continue;
                }

                entry.FilePath = file;
                due.Add(entry);
            }

            return due;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(UploadRetryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrEmpty(entry.FilePath))
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(entry.FilePath))
            {
                File.Delete(entry.FilePath);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MoveToDeadAsync(UploadRetryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string directory = Path.Combine(DeadDirectory, Sanitize(entry.ChannelId));
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, Path.GetFileName(entry.FilePath ?? $"{Guid.NewGuid():N}.json"));
            if (File.Exists(target))
            {
                target = Path.Combine(directory, $"{Guid.NewGuid():N}.json");
            }

            if (!string.IsNullOrEmpty(entry.FilePath) && File.Exists(entry.FilePath))
            {
                File.Move(entry.FilePath, target, overwrite: true);
            }
            else
            {
                await File.WriteAllTextAsync(target, JsonSerializer.Serialize(entry, SerializerOptions), cancellationToken)
                    .ConfigureAwait(false);
            }

            entry.FilePath = target;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(PendingDirectory))
        {
            return Task.FromResult(0);
        }

        return Task.FromResult(Directory.EnumerateFiles(PendingDirectory, "*.json", SearchOption.AllDirectories).Count());
    }

    private static async Task<UploadRetryEntry?> TryReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            string json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<UploadRetryEntry>(json, SerializerOptions);
        }
        catch (Exception)
        {
            // 损坏文件不阻断扫描；由人工在 pending 目录排查。
            return null;
        }
    }

    private static string Sanitize(string channelId)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            channelId = channelId.Replace(invalid, '_');
        }

        return string.IsNullOrWhiteSpace(channelId) ? "unknown" : channelId;
    }
}
