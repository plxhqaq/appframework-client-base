using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.Mes.Models;

namespace AppFramework.Communication.WebApi.Mes
{
    /// <summary>
    /// MES 数据上传接口。
    /// 所有方法均不抛出网络异常，失败信息通过返回的 <see cref="ApiResult{T}"/> 表达；
    /// 仅在调用方主动取消时抛出 <see cref="OperationCanceledException"/>。
    /// 对外只提供异步入口（阶段 4 D1b：已删除同步阻塞包装，全仓零调用者）。
    /// </summary>
    public interface IMesApiClient
    {
        /// <summary>
        /// 上报单条过站数据。Token 缺失或过期时会自动获取 / 刷新并重试一次。
        /// </summary>
        /// <param name="value">上报数据</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<MesSendResponse>> SendValueAsync(MesSendValue value, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 按 MES 接口约定逐条上报多条过站数据，返回与入参顺序一致的结果集合。
        /// 单条失败不会中断后续条目。
        /// </summary>
        /// <param name="values">上报数据列表</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<IReadOnlyList<ApiResult<MesSendResponse>>> SendValuesAsync(IEnumerable<MesSendValue> values, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 过漏站校验，返回完整响应（含工单信息）
        /// </summary>
        Task<ApiResult<MesTestPermitResponse>> CheckTestPermitAsync(MesTestPermitRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// 过漏站校验，只关心是否允许测试时使用。任何失败均返回 false。
        /// </summary>
        /// <param name="productId">产品编号（SN）</param>
        /// <param name="fixtureId">机台编码</param>
        /// <param name="computerId">机器编号，为空时取本机名称</param>
        /// <param name="userName">用户名，可为空</param>
        /// <param name="password">密码，可为空</param>
        /// <param name="station">工站，可为空</param>
        /// <param name="manufacturingOrder">工单号，可为空</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<bool> IsTestPermittedAsync(
            string productId,
            string fixtureId,
            string? computerId = null,
            string? userName = null,
            string? password = null,
            string? station = null,
            string? manufacturingOrder = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// 上传装备测试结果，返回完整响应（含错误码与错误信息）
        /// </summary>
        /// <param name="request">上传请求</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<MesTestUploadResponse>> UploadTestResultAsync(MesTestUploadRequest request, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 上传装备测试结果，只关心是否上传成功。任何失败均返回 false。
        /// </summary>
        Task<bool> IsTestResultUploadedAsync(MesTestUploadRequest request, CancellationToken cancellationToken = default);

        /// <summary>
        /// 强制刷新 Token
        /// </summary>
        /// <returns>是否成功取到 Token</returns>
        Task<bool> RefreshTokenAsync(CancellationToken cancellationToken = default);

        // ── 缓存重发 ──

        /// <summary>
        /// 刷新 SendValue 缓存：按时间戳顺序重发所有缓存的上报数据，成功后删除缓存文件
        /// </summary>
        /// <returns>成功发送的条数</returns>
        Task<int> FlushSendValueCacheAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 刷新 UploadTestResult 缓存：按时间戳顺序重发所有缓存的测试结果，成功后删除缓存文件
        /// </summary>
        /// <returns>成功发送的条数</returns>
        Task<int> FlushUploadTestResultCacheAsync(CancellationToken cancellationToken = default);
    }
}
