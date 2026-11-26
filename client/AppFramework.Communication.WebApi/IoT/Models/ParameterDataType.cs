namespace AppFramework.Communication.WebApi.IoT.Models
{
    /// <summary>
    /// IoT 采集参数的数据类型。序列化为数字，与接口现有约定一致。
    /// </summary>
    public enum ParameterDataType
    {
        /// <summary>
        /// 数值型，如 25.5、100
        /// </summary>
        Number = 0,

        /// <summary>
        /// 文本型，如 "运行中"
        /// </summary>
        Text = 1,

        /// <summary>
        /// 公式型，如 "=A1+B1"
        /// </summary>
        Formula = 2,

        /// <summary>
        /// 布尔型，如 true / false
        /// </summary>
        Boolean = 3
    }
}
