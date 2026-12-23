namespace AppFramework.Service.Persistence
{
    /// <summary>模块自定义运行目录布局的运行时上下文（Service 层值对象，由组合根适配到 Module 层）。</summary>
    public sealed record ModuleRunLayoutGenerationContext(
        string RootPath,
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        DateTime RecordTime);
}
