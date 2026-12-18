using System.Globalization;
using System.Text;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Module
{
    /// <summary>
    /// 简单测试项结果 CSV（仅结果值与 OK/NG，无 X/Y/等级等数据链附加列）。
    /// 供单值判定类模块在自定义存盘与历史导出中共用。
    /// </summary>
    public static class SimpleResultCsv
    {
        public const string DefaultRelativePath = "测试结果.csv";

        private static readonly string[] Headers =
        [
            "测试时间", "产品序列号", "工位", "档案", "测试项目",
            "实测值", "单位", "下限", "上限", "结果", "测试总结果"
        ];

        public static byte[] Build(
            string archiveName,
            string serialNumber,
            string stationNumber,
            DateTime recordTime,
            IReadOnlyList<TestItemResult>? items,
            bool overallOk)
        {
            StringBuilder content = new();
            content.Append(Row(Headers)).Append("\r\n");

            string time = recordTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string overall = overallOk ? "OK" : "NG";
            foreach (TestItemResult item in items ?? [])
            {
                content.Append(Row([
                    time,
                    serialNumber ?? string.Empty,
                    stationNumber ?? string.Empty,
                    archiveName ?? string.Empty,
                    item.ItemName,
                    Number(item.Value),
                    item.Unit ?? string.Empty,
                    Number(item.MinValue),
                    Number(item.MaxValue),
                    DescribeResult(item),
                    overall,
                ])).Append("\r\n");
            }

            return new UTF8Encoding(false).GetBytes(content.ToString());
        }

        private static string DescribeResult(TestItemResult item) =>
            !item.IsJudged ? "N/A" : item.IsOk ? "OK" : "NG";

        private static string Number(double? value) =>
            value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

        private static string Row(IEnumerable<string> values) => string.Join(",", values.Select(Escape));

        private static string Escape(string value)
        {
            string safe = value ?? string.Empty;
            return safe.IndexOfAny([',', '"', '\r', '\n']) >= 0
                ? "\"" + safe.Replace("\"", "\"\"") + "\""
                : safe;
        }
    }
}
