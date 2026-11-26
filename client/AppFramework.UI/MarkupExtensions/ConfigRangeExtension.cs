using System.Reflection;
using System.Windows.Markup;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Service;

namespace AppFramework.UI.MarkupExtensions
{
    /// <summary>
    /// <see cref="ConfigRangeExtension"/> 取值维度：一次扩展承载上下限 / 默认值 / 小数位 / 步进四个维度，
    /// 避免为每个维度单独开扩展类。
    /// </summary>
    public enum ConfigRangeField
    {
        Minimum,
        Maximum,
        Default,
        DecimalPlaces,
        Increment,
    }

    /// <summary>
    /// 从配置类型（实现 <see cref="IConfigItem"/> 的强类型配置，或任意带 <see cref="ConfigRangeAttribute"/>
    /// 注解的 POCO，如模块私有档案段）的指定属性读取 <see cref="ConfigRangeAttribute"/> 约束，
    /// 为 <c>hc:NumericUpDown</c> 的 Minimum/Maximum/DecimalPlaces/Increment 及默认值提示提供单一真源，
    /// 取代 XAML 里逐处硬编码的上下限。注解未声明的维度回退到控件默认（不限 / null / 1 / 初始化器值）。
    /// 示例：
    /// <code>
    /// Minimum="{utils:ConfigRange ConfigType={x:Type cfg:SoftwareSettings}, Property=FontSizePercentage, Field=Minimum}"
    /// </code>
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class ConfigRangeExtension : MarkupExtension
    {
        /// <summary>配置类（带 [ConfigRange] 注解的属性宿主类型）。</summary>
        public Type? ConfigType { get; set; }

        /// <summary>属性名。</summary>
        public string? Property { get; set; }

        /// <summary>取哪个维度（默认 Minimum）。</summary>
        public ConfigRangeField Field { get; set; } = ConfigRangeField.Minimum;

        public ConfigRangeExtension()
        {
        }

        public ConfigRangeExtension(Type configType, string property)
        {
            ConfigType = configType;
            Property = property;
        }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            if (ConfigType is null || string.IsNullOrEmpty(Property))
            {
                return Fallback();
            }

            PropertyInfo? prop = ConfigType.GetProperty(Property, BindingFlags.Public | BindingFlags.Instance);
            if (prop is null)
            {
                return Fallback();
            }

            ConfigRangeAttribute? range = prop.GetCustomAttribute<ConfigRangeAttribute>(inherit: false);
            return Field switch
            {
                ConfigRangeField.Minimum => (object)(range?.Minimum ?? double.MinValue),
                ConfigRangeField.Maximum => (object)(range?.Maximum ?? double.MaxValue),
                // 步进/小数位以哨兵（NaN / -1）表达「未声明」，未声明时回退控件默认（步进 1、小数位 按类型兜底）
                ConfigRangeField.Increment => (object)(range is { HasIncrement: true } ? range.Increment : 1d),
                // 【浮点显示噪声拦截】hc:NumericUpDown.DecimalPlaces=null 时会回退 Value.ToString() 的
                // shortest-round-trip，累加误差（如 1.1+0.1→ 1.2000000000000002）会直接泄到显示上。旧版本这里
                // 直接返回 null → 没声明 DecimalPlaces 的 double 字段（如 TorqueTestProfileSection.SpeedPos 等）
                // 都会踩坑。改为“按属性类型兜底”：整型→ 0，浮点/decimal→ 6（对 UI 充分，且能盖住 IEEE754 尾差）。
                ConfigRangeField.DecimalPlaces => range is { HasDecimalPlaces: true }
                    ? (object)range.DecimalPlaces
                    : InferDefaultDecimalPlaces(prop.PropertyType) is int dp
                        ? (object)dp
                        : null!,
                ConfigRangeField.Default => (object)ConfigRangeResolver.ResolveDefaultValue(ConfigType, prop, range),
                _ => Fallback(),
            };
        }

        /// <summary>
        /// 未声明 <see cref="ConfigRangeAttribute.DecimalPlaces"/> 时按属性类型兜底：
        /// 整型→ 0，浮点/decimal→ 6，其他→ null（保证非数字属性不当 NumericUpDown 时行为不变）。
        /// 目的与默认 6 的选择参考 hc:NumericUpDown 的 ToString shortest-round-trip 行为：
        /// 6 位以上会泄出 IEEE754 尾差，6 位以内又能盖住常见工程量的精度需求（力矩/角度/转速等）。
        /// </summary>
        private static int? InferDefaultDecimalPlaces(Type propertyType)
        {
            Type t = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            if (t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte)
                || t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte))
                return 0;
            if (t == typeof(double) || t == typeof(float) || t == typeof(decimal))
                return 6;
            return null;
        }

        /// <summary>参数缺失/反射失败时的安全回退：给"等效不限"的值，避免抛异常拖垮整页加载。</summary>
        private object Fallback() => Field switch
        {
            ConfigRangeField.Minimum => (object)double.MinValue,
            ConfigRangeField.Maximum => (object)double.MaxValue,
            ConfigRangeField.Increment => (object)1d,
            ConfigRangeField.DecimalPlaces => null!,
            ConfigRangeField.Default => (object)0d,
            _ => (object)double.MinValue,
        };
    }
}
