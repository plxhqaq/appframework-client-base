// ============================================================================
//  文件：IntegrationUse.cs
//  说明：模块绑定声明中「用途」位标志。校验与上传可同时声明，也可只声明其一
//        （如 RightWiper 只声明 MES 过漏站校验）。
// ============================================================================

namespace AppFramework.Module.Integration;

/// <summary>模块对某个集成端点的用途。</summary>
[Flags]
public enum IntegrationUse
{
    /// <summary>测试启动前的准入校验（过漏站/开工检查）。</summary>
    PreTestValidation = 1,

    /// <summary>测试结果的过站/结果上传。</summary>
    ResultUpload = 2,
}
