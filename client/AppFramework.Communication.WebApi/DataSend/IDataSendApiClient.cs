using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.DataSend.Models;

namespace AppFramework.Communication.WebApi.DataSend
{
    /// <summary>
    /// 数采数据上报接口（兼容的老数采平台）。
    /// 所有方法均不抛出网络异常，失败信息通过返回的 <see cref="ApiResult{T}"/> 表达；
    /// 仅在调用方主动取消时抛出 <see cref="OperationCanceledException"/>。
    /// 对外只提供异步入口（阶段 4 D1b：已删除同步阻塞包装，全仓零调用者）。
    /// </summary>
    public interface IDataSendApiClient
    {
        /// <summary>
        /// 上报数采数据。该平台按整个列表一次性提交（与 MES 的逐条提交不同）。
        /// Token 缺失或过期时会自动获取 / 刷新并重试一次。
        /// </summary>
        /// <param name="values">上报数据列表</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<DataSendResponse>> SendValuesAsync(IReadOnlyList<DataSendValue> values, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 上报单条数采数据的便捷方法
        /// </summary>
        /// <param name="value">上报数据</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<DataSendResponse>> SendValueAsync(DataSendValue value, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 强制刷新 Token
        /// </summary>
        /// <returns>是否成功取到 Token</returns>
        Task<bool> RefreshTokenAsync(CancellationToken cancellationToken = default);

        // ── 缓存重发 ──

        /// <summary>
        /// 刷新缓存：按时间戳顺序重发所有缓存的上报数据，成功后删除缓存文件
        /// </summary>
        /// <returns>成功发送的条数</returns>
        Task<int> FlushCacheAsync(CancellationToken cancellationToken = default);
    }
}
