using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.IoT.Models;

namespace AppFramework.Communication.WebApi.IoT
{
    /// <summary>
    /// IoT 平台数据上报接口。该组接口无需 Token。
    /// 所有方法均不抛出网络异常，失败信息通过返回的 <see cref="ApiResult{T}"/> 表达；
    /// 仅在调用方主动取消时抛出 <see cref="OperationCanceledException"/>。
    /// 对外只提供异步入口（阶段 4 D1b：已删除同步阻塞包装，全仓零调用者）。
    /// </summary>
    public interface IIoTApiClient
    {
        /// <summary>
        /// 上报设备监控数据
        /// </summary>
        /// <param name="request">监控数据请求</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<IoTResponse>> SendMonitorAsync(IoTMonitorRequest request, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 上报设备监控数据的便捷方法
        /// </summary>
        /// <param name="deviceEnCode">设备编码</param>
        /// <param name="alarmMessages">报警信息</param>
        /// <param name="updateParams">监控参数列表，可为空</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<IoTResponse>> SendMonitorAsync(
            string deviceEnCode,
            string alarmMessages,
            IEnumerable<IoTParameter>? updateParams = null,
            bool enableCacheRetry = false,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// 上报数据采集（按 SFC）数据
        /// </summary>
        /// <param name="request">数据采集请求</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<IoTResponse>> SendDataCollectAsync(IoTDataCollectRequest request, bool enableCacheRetry = false, CancellationToken cancellationToken = default);

        /// <summary>
        /// 上报数据采集（按 SFC）数据的便捷方法
        /// </summary>
        /// <param name="site">站点</param>
        /// <param name="activityId">活动 ID</param>
        /// <param name="resource">资源（设备 / 产线 / 工位编号）</param>
        /// <param name="dcGroupRevision">数据收集组版本号</param>
        /// <param name="sfc">产品编码</param>
        /// <param name="isOk">测试结果是否 OK</param>
        /// <param name="parametricDataArray">采集参数列表，可为空</param>
        /// <param name="enableCacheRetry">网络失败时是否缓存到磁盘以便后续重发</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task<ApiResult<IoTResponse>> SendDataCollectAsync(
            string site,
            string activityId,
            string resource,
            string dcGroupRevision,
            string sfc,
            bool isOk,
            IEnumerable<IoTParameter>? parametricDataArray = null,
            bool enableCacheRetry = false,
            CancellationToken cancellationToken = default);

        // ── 缓存重发 ──

        /// <summary>
        /// 刷新 Monitor 缓存：按时间戳顺序重发所有缓存的监控数据，成功后删除缓存文件
        /// </summary>
        /// <returns>成功发送的条数</returns>
        Task<int> FlushMonitorCacheAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 刷新 DataCollect 缓存：按时间戳顺序重发所有缓存的采集数据，成功后删除缓存文件
        /// </summary>
        /// <returns>成功发送的条数</returns>
        Task<int> FlushDataCollectCacheAsync(CancellationToken cancellationToken = default);
    }
}
