namespace AppFramework.Module.Integration
{
    /// <summary>
    /// 测试前校验请求：扫描到序列号后、正式动作开始前提交给校验器的事实输入。
    /// 校验器只依赖这里显式给出的字段，不自行去读状态机或配置，
    /// 以保持契约与具体模块无关（扭力/虚拟位置/耐压等模块共用同一份形状）。
    /// <para>
    /// 契约里没有工装码/机台码：工位识别码（StationSettings.StationIdentifyCode）是扫码路由码，
    /// 只在本应用内部使用，不能顶替；真正的工装码应由扫码枪逐件录入，
    /// 等接入工装码管理系统的校验接口时再补进本契约。
    /// </para>
    /// </summary>
    /// <param name="StationNumber">工位号文本（如 "1#工位"）</param>
    /// <param name="StationName">工位名称</param>
    /// <param name="SerialNumber">本次扫描到的产品序列号</param>
    /// <param name="OperatorName">当前操作员（可为空）</param>
    /// <param name="ManufacturingOrder">工单号（可为空）</param>
    public sealed record PreTestValidationRequest(
        string StationNumber,
        string StationName,
        string SerialNumber,
        string? OperatorName = null,
        string? ManufacturingOrder = null)
    {
        /// <summary>
        /// 测试模块英文标识（如 InternalResistance、Capacitance）。MES UploadData
        /// 开工检查据此精确选择端点；null/未知模块不借用其它模块配置。
        /// </summary>
        public string? ModuleId { get; init; }
    }
}
