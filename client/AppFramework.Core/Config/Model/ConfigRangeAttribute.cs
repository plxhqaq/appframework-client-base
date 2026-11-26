namespace AppFramework.Core.Config.Model
{
    /// <summary>
    /// 数字配置属性的取值约束注解。以「可选注解」的方式直接标注在配置类（或任意带注解的 POCO，
    /// 如模块私有档案段）的 numeric 属性上，作为上下限 / 默认值 / 小数位 / 步进量的单一真源：
    /// <list type="bullet">
    /// <item>校验端：<see cref="Service.ConfigRangeValidator"/> 反射读取本注解，在加载后 / 保存前自动判定越界；
    /// 未标注的属性跳过（类型极值 int.MinValue/MaxValue 无实际约束意义）。</item>
    /// <item>UI 端：<c>AppFramework.UI</c> 的 <c>ConfigRangeExtension</c> 标记扩展读取本注解，
    /// 为 <c>hc:NumericUpDown</c> 提供 Minimum/Maximum/DecimalPlaces/Increment 默认值。</item>
    /// </list>
    /// 默认值回退链（见 <see cref="Service.ConfigRangeResolver"/>）：注解 <see cref="DefaultValue"/>
    /// → 属性初始化器（<c>new T()</c> 上该属性的值）→ <c>default(T)</c>（数值为 0）。
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false, AllowMultiple = false)]
    public sealed class ConfigRangeAttribute : Attribute
    {
        /// <summary>取值下限（含）</summary>
        public double Minimum { get; }

        /// <summary>取值上限（含）</summary>
        public double Maximum { get; }

        /// <summary>
        /// 可选：小数位数。C# 不允许注解使用可空值类型作命名实参（CS0655），
        /// 故以哨兵值 <see cref="NoDecimalPlaces"/>（-1）表示「未声明」；未声明时 UI 端回退控件默认（int 型 0 位）。
        /// </summary>
        public int DecimalPlaces { get; set; } = NoDecimalPlaces;

        /// <summary>可选：步进量。以 <see cref="double.NaN"/> 表示「未声明」；未声明时 UI 端回退控件默认 1。</summary>
        public double Increment { get; set; } = double.NaN;

        /// <summary>可选：默认值。以 <see cref="double.NaN"/> 表示「未声明」；未声明时走回退链：属性初始化器 → default(T)。</summary>
        public double DefaultValue { get; set; } = double.NaN;

        /// <summary><see cref="DecimalPlaces"/> 的「未声明」哨兵值。</summary>
        public const int NoDecimalPlaces = -1;

        /// <summary>是否显式声明了小数位。</summary>
        public bool HasDecimalPlaces => DecimalPlaces != NoDecimalPlaces;

        /// <summary>是否显式声明了步进量。</summary>
        public bool HasIncrement => !double.IsNaN(Increment);

        /// <summary>是否显式声明了默认值。</summary>
        public bool HasDefaultValue => !double.IsNaN(DefaultValue);

        public ConfigRangeAttribute(double minimum, double maximum)
        {
            Minimum = minimum;
            Maximum = maximum;
        }
    }
}
