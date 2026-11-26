// ============================================================================
//  文件：IPythonOperatorRunner.cs
//  说明：通用 Python 算子执行器接口。以子进程方式调用 Python 脚本
//        （stdin 写请求 JSON / stdout 读结果 JSON），供 GMM 阈值分离等算子使用。
//        IsAvailable = PythonPath 已配置且可用；不可用时调用方应回退原生实现。
// ============================================================================

namespace AppFramework.Data.Processing.Tools.Python
{
    /// <summary>Python 算子执行器（子进程调用）。</summary>
    public interface IPythonOperatorRunner
    {
        /// <summary>Python 运行时是否可用（PythonPath 非空且解释器可执行）。</summary>
        bool IsAvailable { get; }

        /// <summary>
        /// 执行一次 Python 算子调用。
        /// </summary>
        /// <param name="scriptFileName">PythonScripts 目录下的脚本文件名（如 gmm_helper.py）</param>
        /// <param name="functionName">脚本内待调度的函数名（如 separate_by_gmm）</param>
        /// <param name="payload">函数参数对象（序列化为 args 字段）</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <typeparam name="T">result 字段的目标类型</typeparam>
        /// <returns>调用结果（Success=false 时 Error 描述失败原因，不抛异常）</returns>
        PythonOperationResult<T> Execute<T>(string scriptFileName, string functionName, object payload, CancellationToken cancellationToken = default);
    }
}
