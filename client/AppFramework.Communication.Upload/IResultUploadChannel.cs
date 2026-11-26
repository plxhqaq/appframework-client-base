using AppFramework.Communication.Upload.Models;

namespace AppFramework.Communication.Upload;

/// <summary>
/// 上传通道抽象：每种协议/平台一个实现。
/// 实现内部负责连接管理、序列化、传输、失败缓存——绝不向调用方抛异常。
/// </summary>
public interface IResultUploadChannel
{
    /// <summary>通道唯一标识（用于配置键与日志）</summary>
    string ChannelId { get; }

    /// <summary>从配置读取后判定本通道是否启用</summary>
    bool IsEnabled { get; }

    /// <summary>
    /// 上传一次测试结果载荷到本通道。
    /// 实现内部处理失败（落盘缓存等），绝不抛异常——异常由调度器兜底捕获。
    /// </summary>
    Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default);
}

/// <summary>
/// 规范模型 → 通道请求对象的映射器。
/// 新增系统只需新增一个 TRequest DTO + 一个映射器实现。
/// </summary>
public interface IUploadPayloadMapper<out TRequest>
{
    /// <summary>把规范模型映射为本通道的请求对象</summary>
    TRequest Map(TestResultUploadPayload payload);
}
