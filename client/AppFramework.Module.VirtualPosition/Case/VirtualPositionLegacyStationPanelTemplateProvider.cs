using System.Text;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.VirtualPosition.Case
{
    /// <summary>
    /// 虚位的老程序整机工位面板模板提供者：把嵌入资源里的模板 JSON 原文交给框架。
    /// <para>
    /// 只传 <see cref="string"/>、不传模板类型：模板模型住在渲染工程，模块不引用渲染工程，
    /// 依赖方向仍是 <c>Module → Service</c>（松耦合关键点）。
    /// </para>
    /// <para>
    /// 模板由 <c>client/tools/transcribe-legacy-panel.ps1</c> 从老工程 <c>Form1.Designer.cs</c>
    /// 机械转录（<c>panel_workstation_1</c>，1905×928）。与扭力各持一份（不跨模块共享资源），
    /// 改一个不影响另一个。
    /// </para>
    /// </summary>
    public sealed class VirtualPositionLegacyStationPanelTemplateProvider : ILegacyStationPanelTemplateProvider
    {
        /// <summary>模板嵌入资源名</summary>
        public const string ResourceName =
            "AppFramework.Module.VirtualPosition.Case.Templates.virtualposition-legacy-panel.json";

        /// <summary>单例（描述符纯委托，无状态）</summary>
        public static VirtualPositionLegacyStationPanelTemplateProvider Instance { get; } = new();

        private readonly Lazy<string> _json = new(LoadJson, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <inheritdoc />
        public string GetLegacyStationPanelTemplateJson() => _json.Value;

        private static string LoadJson()
        {
            using Stream? stream = typeof(VirtualPositionLegacyStationPanelTemplateProvider).Assembly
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
