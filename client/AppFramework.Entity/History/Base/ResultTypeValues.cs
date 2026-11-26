namespace AppFramework.Entity.History.Base
{
    /// <summary>
    /// 测试结果类型的静态数据源
    /// </summary>
    public static class ResultTypeValues
    {
        /// <summary>
        /// 所有测试结果类型的集合
        /// </summary>
        public static readonly List<ResultType> All = new List<ResultType>
        {
            ResultType.NG,
            ResultType.OK,
            ResultType.None
        };

        /// <summary>
        /// 获取结果类型的显示名称
        /// </summary>
        /// <param name="resultType">结果类型</param>
        /// <returns>显示名称</returns>
        public static string GetDisplayName(ResultType resultType)
        {
            switch (resultType)
            {
                case ResultType.NG:
                    return EntityStatics.Localizer("SY_ResultType_NG");
                case ResultType.OK:
                    return EntityStatics.Localizer("SY_ResultType_OK");
                case ResultType.None:
                    return EntityStatics.Localizer("SY_ResultType_None");
                default:
                    return resultType.ToString();
            }
        }

        public static int GetNumberResult(ResultType resultType)
        {
            switch (resultType)
            {
                case ResultType.NG:
                    return 0;
                case ResultType.OK:
                    return 1;
                case ResultType.None:
                    return -1;
                default:
                    return -1;
            }
        }

        public static string ToShowName(this ResultType result)
        {
            return GetDisplayName(result);
        }

        public static int ToNumberResult(this ResultType result)
        {
            return GetNumberResult(result);
        }

        public static string ToNumberStringResult(this ResultType result)
        {
            return GetNumberResult(result) == -1 ? string.Empty : GetNumberResult(result).ToString();
        }
    }
}