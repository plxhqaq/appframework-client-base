using System.Globalization;

namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 范围段（闭/开区间）。
    /// </summary>
    public sealed class RangeSegment
    {
        /// <summary>下界（含符号类型）</summary>
        public double Low { get; init; }

        /// <summary>上界（含符号类型）</summary>
        public double High { get; init; }

        /// <summary>下界是否为闭区间（"["=true，"("=false）</summary>
        public bool LowInclusive { get; init; }

        /// <summary>上界是否为闭区间（"]"=true，")"=false）</summary>
        public bool HighInclusive { get; init; }

        /// <summary>
        /// 判断值是否在本段范围内
        /// </summary>
        public bool IsInRange(double value)
        {
            bool lowOk = LowInclusive ? value >= Low : value > Low;
            bool highOk = HighInclusive ? value <= High : value < High;
            return lowOk && highOk;
        }

        public override string ToString()
        {
            return $"{(LowInclusive ? '[' : '(')}{Low},{High}{(HighInclusive ? ']' : ')')}";
        }
    }

    /// <summary>
    /// 范围集合。移植自旧程序 RangeCollections/NormalUtils：
    /// 解析 "[low,high];[low2,high2]" 格式（分号分隔多段，方/圆括号区分闭/开区间）；
    /// 兼容无括号格式 "low,high"（默认闭区间）。
    /// 任一段命中即判定在范围内。
    /// </summary>
    public sealed class RangeCollection
    {
        /// <summary>
        /// 解析后的范围段列表
        /// </summary>
        public IReadOnlyList<RangeSegment> Segments { get; }

        private RangeCollection(List<RangeSegment> segments)
        {
            Segments = segments;
        }

        /// <summary>
        /// 是否为空集合（无有效段）
        /// </summary>
        public bool IsEmpty => Segments.Count == 0;

        /// <summary>
        /// 解析范围字符串。
        /// 格式："[low,high];[low2,high2]"，段内逗号分隔下界/上界，段间分号分隔；
        /// 无括号时按闭区间处理；无法解析的段自动跳过（与旧程序宽容行为一致）。
        /// </summary>
        /// <param name="rangeStr">范围字符串</param>
        /// <returns>范围集合</returns>
        public static RangeCollection Parse(string? rangeStr)
        {
            List<RangeSegment> segments = [];

            if (!string.IsNullOrWhiteSpace(rangeStr))
            {
                foreach (string part in rangeStr.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (TryParseSegment(part, out RangeSegment? segment))
                    {
                        segments.Add(segment);
                    }
                }
            }

            return new RangeCollection(segments);
        }

        /// <summary>
        /// 判断值是否在任一范围内
        /// </summary>
        public bool IsInRange(double value)
        {
            foreach (RangeSegment segment in Segments)
            {
                if (segment.IsInRange(value))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 整体平移范围边界（移植旧程序 RangeModel.AddOffset：偏移加到上下界上再按原值比较）。
        /// 与「比较时先减偏移」不等价：端点处后者会因浮点尾差漏判/多判。
        /// 旧程序平移后把范围拼回字符串再解析（<c>double.ToString()</c> 在 .NET Framework 默认按
        /// 15 位有效数字输出），因此这里同样把边界收敛到 G15，端点判定才能与老程序逐点对齐。
        /// </summary>
        /// <param name="offset">平移量</param>
        /// <returns>平移后的范围集合（空集合原样返回）</returns>
        public RangeCollection Offset(double offset)
        {
            if (IsEmpty || offset == 0)
            {
                return this;
            }

            return new RangeCollection([.. Segments.Select(segment => new RangeSegment
            {
                Low = ToLegacyBound(segment.Low + offset),
                High = ToLegacyBound(segment.High + offset),
                LowInclusive = segment.LowInclusive,
                HighInclusive = segment.HighInclusive
            })]);
        }

        /// <summary>
        /// 模拟旧程序（.NET Framework 4.8）范围串往返：<c>double.ToString()</c> 默认 G15 → 再解析。
        /// 现场 0.1° 级区间差异即源于此：3.1+0.2 = 3.3000000000000003 往返后回到 3.3，
        /// 开区间端点上的 3.3 才和老程序一样被排除。
        /// </summary>
        private static double ToLegacyBound(double value)
            => double.Parse(
                value.ToString("G15", CultureInfo.InvariantCulture),
                NumberStyles.Float,
                CultureInfo.InvariantCulture);

        public override string ToString()
        {
            return string.Join(";", Segments);
        }

        /// <summary>
        /// 解析单个范围段（编辑期格式校验与运行时解析共用同一口径，避免两处规则漂移）。
        /// 支持 "[低,高]"、"(低,高)"、混合边界 "[低,高)"、"(低,高]" 与无括号 "低,高"（按闭区间）。
        /// </summary>
        /// <param name="text">单段文本（不含分号）</param>
        /// <param name="segment">解析结果（失败为 null）</param>
        /// <returns>是否解析成功</returns>
        public static bool TryParseSegment(string? text, out RangeSegment? segment)
        {
            segment = ParseSegment(text);
            return segment is not null;
        }

        private static RangeSegment? ParseSegment(string? text)
        {
            string trimmed = text?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                return null;
            }

            bool lowInclusive = true;
            bool highInclusive = true;
            string inner = trimmed;

            // 剥离括号符号：下界/上界各自独立（"[0,5)" 这类混合边界合法）
            char first = inner[0];
            if (first is '[' or '(')
            {
                lowInclusive = first == '[';
                inner = inner[1..];
            }

            char last = inner.Length > 0 ? inner[^1] : '\0';
            if (last is ']' or ')')
            {
                highInclusive = last == ']';
                inner = inner[..^1];
            }

            int commaIndex = inner.IndexOf(',');
            if (commaIndex < 0)
            {
                return null;
            }

            string lowStr = inner[..commaIndex].Trim();
            string highStr = inner[(commaIndex + 1)..].Trim();

            if (lowStr.Length == 0 || highStr.Length == 0)
            {
                return null;
            }

            if (!TryParseDouble(lowStr, out double low) || !TryParseDouble(highStr, out double high))
            {
                return null;
            }

            return new RangeSegment
            {
                Low = low,
                High = high,
                LowInclusive = lowInclusive,
                HighInclusive = highInclusive
            };
        }

        private static bool TryParseDouble(string text, out double value)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
