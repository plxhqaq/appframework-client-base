// ============================================================================
//  文件：PythonOperationResult.cs
//  说明：Python 算子子进程调用的统一返回封装。承载 GMM 等算子的执行结果，
//        Success=false 时 Error 描述失败原因（进程错误/协议错误/超时）。
// ============================================================================

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary>Python 算子调用结果</summary>
    /// <typeparam name="T">result 字段反序列化后的类型</typeparam>
    public sealed class PythonOperationResult<T>
    {
        /// <summary>调用是否成功（进程正常退出且协议 ok=true）</summary>
        public bool Success { get; init; }

        /// <summary>成功时的运算结果（失败时为 default）</summary>
        public T? Result { get; init; }

        /// <summary>失败原因（成功时为 null）</summary>
        public string? Error { get; init; }

        /// <summary>构造成功结果</summary>
        public static PythonOperationResult<T> Ok(T result) => new() { Success = true, Result = result };

        /// <summary>构造失败结果</summary>
        public static PythonOperationResult<T> Fail(string error) => new() { Success = false, Error = error };
    }
}
