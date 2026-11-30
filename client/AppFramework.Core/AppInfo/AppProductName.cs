using System.IO;
using System.Text.Json;
using AppFramework.Core.Utils;

namespace AppFramework.Core.AppInfo
{
    /// <summary>
    /// 对外产品名（标题栏 / 闪屏 / 托盘提示 / 应用信息卡片）：中文产品名，不含 AppFramework 框架前缀。
    /// <para>
    /// 语义是「这台机器上装的是哪个产品」，由安装事实决定，因此绑定 <see cref="AppBranchIdentity.Current"/>
    /// 而不是运行期的版本分支开关 —— 用户在应用内切换分支只是改变启用的模块/硬件，不该让窗口标题变成另一个产品名。
    /// </para>
    /// <para>
    /// 解析顺序（进程内只解析一次）：
    /// ① 安装器写入的 <c>{app}\VersionBranch.json</c> 的 <c>productName</c>（现场可自定义中文名，最权威）；
    /// ② 按 <see cref="AppBranchIdentity.Current"/> 静态映射（torque/hipot/full）；
    /// ③ 默认「综合测试平台」（旧安装器、独立工具或侧载损坏时）。
    /// 解析失败绝不抛异常：产品名只影响显示，不能拖累启动。
    /// </para>
    /// </summary>
    public static class AppProductName
    {
        /// <summary>无法识别分支时的产品名（与安装器 full 家族一致）。</summary>
        public const string Default = "综合测试平台";

        /// <summary>
        /// 带授权变体的回退名后缀（方案 §15）：侧载 <c>productName</c> 最优先，
        /// 未写入时才用「家族名 + 本后缀」区分同在任务栏里的两个变体。
        /// </summary>
        public const string LicensedNameSuffix = "（授权版）";

        /// <summary>侧载里的产品名字段（与安装器写盘约定一致：camelCase）。</summary>
        private const string ProductNameProperty = "productName";

        private static readonly Lazy<string> LazyProductName = new(Resolve, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>当前安装的产品名（进程生命周期内不变）。</summary>
        public static string Current => LazyProductName.Value;

        /// <summary>
        /// 按分支查静态回退产品名；未知/空返回 null（大小写不敏感）。
        /// 入参可以是产品身份键（<c>full-lic</c>）：先剥掉 <c>-lic</c> 再按家族映射，并追加「（授权版）」。
        /// </summary>
        internal static string? Lookup(string? branch)
        {
            if (string.IsNullOrWhiteSpace(branch))
            {
                return null;
            }

            // GetFamily 内部已 Normalize；这里再统一小写，保证 "HIPOT" / "Hipot" 也能命中
            string? name = AppBranchIdentity.GetFamily(branch).ToLowerInvariant() switch
            {
                "torque" => "扭矩虚位测试",
                "hipot" => "绝缘耐压测试",
                "servopress" => "伺服压机测试",
                "resistance" => "电容电阻测试",
                "motor" => "电机综合测试",
                "full" => Default,
                _ => null,
            };

            if (name is not null && AppBranchIdentity.IsLicensedKey(branch))
            {
                return name + LicensedNameSuffix;
            }

            return name;
        }

        /// <summary>
        /// 解析组合（纯函数测试缝）：侧载值优先，其次按分支映射，最后默认值。
        /// </summary>
        internal static string ResolveFrom(string? sidecarProductName, string? branch)
        {
            if (!string.IsNullOrWhiteSpace(sidecarProductName))
            {
                return sidecarProductName.Trim();
            }

            return Lookup(branch) ?? Default;
        }

        /// <summary>读侧载文件里的 productName；缺失/写坏/无权限一律返回 null（绝不阻断启动）。</summary>
        internal static string? ReadSidecarProductName(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                using FileStream stream = File.OpenRead(path);
                using JsonDocument document = JsonDocument.Parse(stream);
                if (document.RootElement.TryGetProperty(ProductNameProperty, out JsonElement element)
                    && element.ValueKind == JsonValueKind.String)
                {
                    string? value = element.GetString();
                    return string.IsNullOrWhiteSpace(value) ? null : value;
                }
            }
            catch (Exception)
            {
                // 侧载损坏按「未写入」处理，走分支映射回退
            }

            return null;
        }

        private static string Resolve()
        {
            string sidecar = Path.Combine(
                AppContext.BaseDirectory,
                InstallerBranchSelection.VersionBranchFileName);
            return ResolveFrom(ReadSidecarProductName(sidecar), AppBranchIdentity.Current);
        }
    }
}
