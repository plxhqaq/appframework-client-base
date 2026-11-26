namespace AppFramework.Communication.Upload;

/// <summary>
/// <see cref="IUploadChannelCatalog"/> 的默认实现：由 DI 注入的通道集合建表。
/// 标识重复时保留首个注册项并忽略后续（与调度器遍历顺序保持一致）。
/// </summary>
public sealed class UploadChannelCatalog : IUploadChannelCatalog
{
    private readonly Dictionary<string, IResultUploadChannel> _channels;

    public UploadChannelCatalog(IEnumerable<IResultUploadChannel> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);

        _channels = [];
        foreach (IResultUploadChannel channel in channels)
        {
            if (channel is null || string.IsNullOrWhiteSpace(channel.ChannelId))
            {
                continue;
            }

            _channels.TryAdd(channel.ChannelId, channel);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<IResultUploadChannel> All => [.. _channels.Values];

    /// <inheritdoc />
    public bool IsKnown(string? channelId) =>
        !string.IsNullOrWhiteSpace(channelId) && _channels.ContainsKey(channelId);

    /// <inheritdoc />
    public bool TryGet(string? channelId, out IResultUploadChannel channel)
    {
        if (!string.IsNullOrWhiteSpace(channelId) && _channels.TryGetValue(channelId, out IResultUploadChannel? found))
        {
            channel = found;
            return true;
        }

        channel = null!;
        return false;
    }
}
