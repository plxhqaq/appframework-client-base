namespace AppFramework.Module.Integration
{
    /// <summary>
    /// 测试前校验结论。校验器一律用它表达结果（包括网络失败、超时、上游拒绝），
    /// 调用方只判断 <see cref="IsPermitted"/>，无需区分失败原因。
    /// </summary>
    /// <param name="IsPermitted">是否允许进入测试</param>
    /// <param name="Code">失败码（校验器自定义，如 MES 返回的 ErrorCode；通过时为 null）</param>
    /// <param name="Message">失败说明（用于界面提示；通过时为 null）</param>
    /// <param name="ValidatorId">给出该结论的校验器标识</param>
    public sealed record PreTestValidationResult(
        bool IsPermitted,
        string? Code,
        string? Message,
        string ValidatorId)
    {
        /// <summary>放行</summary>
        public static PreTestValidationResult Permit(string validatorId = "") => new(true, null, null, validatorId);

        /// <summary>拒绝</summary>
        public static PreTestValidationResult Reject(string validatorId, string? code, string? message) =>
            new(false, code, message, validatorId);
    }
}
