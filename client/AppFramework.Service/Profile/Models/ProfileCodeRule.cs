using System.Text.RegularExpressions;

namespace AppFramework.Service.Profile.Models
{
    /// <summary>
    /// 档案序列号规则校验（对应旧档案 ArchiveModel.CodeRule）：
    /// 空规则 = 放行；正则模式按 <see cref="Regex"/> 匹配；
    /// 通配符模式等长逐位匹配，<c>*</c> 匹配任意字符。
    /// </summary>
    public static class ProfileCodeRule
    {
        /// <summary>按档案规则判断条码是否通过；正则非法时抛出 <see cref="ArgumentException"/>，由调用方按不通过处理。</summary>
        public static bool Matches(string? rule, bool regularExpressionEnable, string barcode)
        {
            if (string.IsNullOrEmpty(rule))
            {
                return true;
            }

            return regularExpressionEnable
                ? Regex.IsMatch(barcode, rule)
                : MatchesWildcard(barcode, rule);
        }

        /// <summary>通配符匹配：长度必须相等，逐位比较，<c>*</c> 匹配任意字符。</summary>
        public static bool MatchesWildcard(string? input, string pattern)
        {
            if (string.IsNullOrEmpty(pattern))
            {
                return true;
            }

            if (input is null || input.Length != pattern.Length)
            {
                return false;
            }

            for (int i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] != '*' && pattern[i] != input[i])
                {
                    return false;
                }
            }

            return true;
        }
    }
}
