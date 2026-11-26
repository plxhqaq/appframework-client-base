// ============================================================================
//  文件：StationIdentifyCode.cs
//  说明：工位识别码格式工具。与旧程序完全一致：>!`{GUID}`!<（">!`" 前缀 + GUID + "`!<" 后缀）。
//        特殊字符组合不会出现在正常产品序列号中，配合 ScanManager 的全串精确匹配
//        （Ordinal）与"保留格式过滤"，保证与产品条码不冲突。
//        识别码由系统自动生成并持久化到工位段 StationSettings.Stations[i].StationIdentifyCode
//        （旧程序为 CommunicationScanner.WorkStationIdentifyQRCodes 按工位号存储的字典）。
// ============================================================================

namespace AppFramework.Orchestration.Stations.Models
{
    /// <summary>工位识别码工具（生成/格式判定；格式与旧程序一致）</summary>
    public static class StationIdentifyCode
    {
        /// <summary>识别码前缀（旧程序格式：&gt;!`）</summary>
        private const string Prefix = ">!`";

        /// <summary>识别码后缀（旧程序格式：`!&lt;）</summary>
        private const string Suffix = "`!<";

        /// <summary>生成新工位识别码（&gt;!`{GUID}`!&lt;）</summary>
        public static string Create() => $"{Prefix}{Guid.NewGuid()}{Suffix}";

        /// <summary>
        /// 是否符合识别码保留格式（含前后缀且中间非空）。
        /// 用于过滤"保留格式但未登记"的条码（识别码已刷新失效/配置未同步），
        /// 避免其被误投递为产品条码。
        /// </summary>
        public static bool MatchesFormat(string? value)
            => !string.IsNullOrEmpty(value)
               && value.StartsWith(Prefix, StringComparison.Ordinal)
               && value.EndsWith(Suffix, StringComparison.Ordinal)
               && value.Length > Prefix.Length + Suffix.Length;
    }
}
