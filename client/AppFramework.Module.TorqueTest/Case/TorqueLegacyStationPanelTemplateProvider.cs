using System.Text;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.TorqueTest.Case
{
    /// <summary>
    /// 扭力的老程序整机工位面板模板提供者：把嵌入资源里的模板 JSON 原文交给框架。
    /// <para>
    /// 只传 <see cref="string"/>、不传模板类型：模板模型住在渲染工程，模块不引用渲染工程，
    /// 依赖方向仍是 <c>Module → Service</c>（松耦合关键点）。
    /// </para>
    /// <para>
    /// 模板由 <c>client/tools/transcribe-legacy-panel.ps1</c> 从老工程 <c>Form1.Designer.cs</c>
    /// 机械转录（<c>panel_workstation_1</c>，1905×928），改版式请重跑脚本并同步断言测试。
    /// </para>
    /// </summary>
    public sealed class TorqueLegacyStationPanelTemplateProvider : ILegacyStationPanelTemplateProvider
    {
        /// <summary>模板嵌入资源名</summary>
        public const string ResourceName =
            "AppFramework.Module.TorqueTest.Case.Templates.torque-legacy-panel.json";

        /// <summary>单例（描述符纯委托，无状态）</summary>
        public static TorqueLegacyStationPanelTemplateProvider Instance { get; } = new();

        private readonly Lazy<string> _json = new(LoadJson, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <inheritdoc />
        public string GetLegacyStationPanelTemplateJson() => _json.Value;

        private static string LoadJson()
        {
            using Stream? stream = typeof(TorqueLegacyStationPanelTemplateProvider).Assembly
                .GetManifestResourceStream(ResourceName);
            if (stream is null)
            {
                throw new InvalidOperationException(
                    $"未找到嵌入资源 {ResourceName}：检查模块 csproj 的 EmbeddedResource 登记。");
            }

            using StreamReader reader = new(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
