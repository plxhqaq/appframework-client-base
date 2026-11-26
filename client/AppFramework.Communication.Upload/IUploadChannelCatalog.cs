namespace AppFramework.Communication.Upload;

/// <summary>
/// 上传通道目录：把 DI 中注册的 <see cref="IResultUploadChannel"/> 集合收拢为按标识查询的只读视图。
/// <para>
/// 存在的意义是让「通道集合」成为可扩展的运行期事实，而不是一份硬编码常量表：
/// 装配器据此判断模块编排里的通道是否真实存在，新增通道只需注册实现即可被识别。
/// </para>
/// </summary>
public interface IUploadChannelCatalog
{
    /// <summary>当前已注册的全部通道</summary>
    IReadOnlyList<IResultUploadChannel> All { get; }

    /// <summary>指定标识是否为已注册通道（大小写不敏感）</summary>
    bool IsKnown(string? channelId);

    /// <summary>按标识取通道实例；未注册时返回 false</summary>
    bool TryGet(string? channelId, out IResultUploadChannel channel);
}
