namespace AppFramework.Data.Service.Base
{
    /// <summary>
    /// 服务层统一返回结果。
    /// 服务方法不向调用方抛出异常，失败原因通过 <see cref="Message"/> 与 <see cref="Exception"/> 表达。
    /// </summary>
    /// <typeparam name="T">结果数据类型</typeparam>
    public class ServiceOperateResult<T>
    {
        /// <summary>
        /// 操作是否成功
        /// </summary>
        public bool IsSuccess { get; set; }

        /// <summary>
        /// 操作结果数据
        /// </summary>
        public T Data { get; set; } = default!;

        /// <summary>
        /// 操作结果信息
        /// </summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// 导致失败的异常。业务性失败（例如记录不存在）时为 null
        /// </summary>
        public Exception? Exception { get; set; }

        /// <summary>
        /// 构造成功结果
        /// </summary>
        public static ServiceOperateResult<T> Success(T data, string message = "")
        {
            return new ServiceOperateResult<T> { IsSuccess = true, Data = data, Message = message };
        }

        /// <summary>
        /// 构造失败结果
        /// </summary>
        public static ServiceOperateResult<T> Failure(string message, Exception? exception = null)
        {
            return new ServiceOperateResult<T> { IsSuccess = false, Message = message, Exception = exception };
        }

        /// <summary>
        /// 由异常构造失败结果
        /// </summary>
        public static ServiceOperateResult<T> FromException(Exception exception)
        {
            return Failure(exception.Message, exception);
        }
    }

    /// <summary>
    /// 无数据体的服务返回结果
    /// </summary>
    public class ServiceOperateResult : ServiceOperateResult<string>
    {
    }
}
