namespace AppFramework.Module.Integration
{
    /// <summary>
    /// 从上游系统取数的查询（<see cref="IntegrationApiCategory.DataProvider"/> 类接口的入参）。
    /// 本版本只定义契约与配置页占位，尚未接入业务调用。
    /// </summary>
    /// <param name="StationNumber">工位号文本</param>
    /// <param name="StationName">工位名称</param>
    /// <param name="SerialNumber">产品序列号（可为空，例如按工单取数时）</param>
    /// <param name="DataKey">要取的数据标识（由具体取数实现解释）</param>
    /// <param name="Parameters">附加查询参数（可为空）</param>
    public sealed record SystemDataQuery(
        string StationNumber,
        string StationName,
        string? SerialNumber = null,
        string? DataKey = null,
        IReadOnlyDictionary<string, string>? Parameters = null);

    /// <summary>
    /// 取数结果：键值对形式的业务数据，失败时 <see cref="IsSuccess"/> 为 false 并给出说明。
    /// </summary>
    /// <param name="IsSuccess">是否成功取到数据</param>
    /// <param name="Values">取到的键值对（失败时为空表）</param>
    /// <param name="Message">失败说明（成功时为 null）</param>
    public sealed record SystemDataResult(bool IsSuccess, IReadOnlyDictionary<string, string> Values, string? Message)
    {
        /// <summary>取数成功</summary>
        public static SystemDataResult Ok(IReadOnlyDictionary<string, string> values) =>
            new(true, values ?? new Dictionary<string, string>(), null);

        /// <summary>取数失败</summary>
        public static SystemDataResult Fail(string message) =>
            new(false, new Dictionary<string, string>(), message);
    }

    /// <summary>
    /// 系统数据提供者契约。实现同样不得抛异常，失败用 <see cref="SystemDataResult.Fail"/> 表达。
    /// 本版本只落地契约与「数据获取」配置页的空态，暂无实现与调用方。
    /// </summary>
    public interface ISystemDataProvider
    {
        /// <summary>提供者唯一标识</summary>
        string ProviderId { get; }

        /// <summary>当前配置下是否启用</summary>
        bool IsEnabled { get; }

        /// <summary>执行一次取数</summary>
        Task<SystemDataResult> QueryAsync(SystemDataQuery query, CancellationToken cancellationToken = default);
    }
}
