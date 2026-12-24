namespace AppFramework.Core.IO
{
    /// <summary>
    /// 框架统一文件 IO 接口：同一文件路径上的读写操作按路径串行排队（不同文件并行执行），
    /// 并对共享冲突（文件被其他句柄短暂占用）做退避重试，避免多工位/多模块并发写同一文件竞争。
    /// </summary>
    public interface IFileIo
    {
        /// <summary>独占全局 IO 锁执行跨文件复合操作（读-改-写整段不被其他文件操作插入）。</summary>
        void Execute(Action action);

        /// <summary>独占全局 IO 锁执行跨文件带返回值的复合操作。</summary>
        T Execute<T>(Func<T> action);

        bool Exists(string path);

        void CreateDirectory(string path);

        byte[] ReadAllBytes(string path);

        string ReadAllText(string path);

        string[] ReadAllLines(string path);

        void WriteAllBytes(string path, byte[] bytes);

        /// <summary>写 UTF-8（无 BOM）文本，覆盖已有内容；自动创建父目录。</summary>
        void WriteAllText(string path, string content);

        /// <summary>追加 UTF-8（无 BOM）文本；自动创建父目录。</summary>
        void AppendAllText(string path, string content);

        /// <summary>独占创建/覆盖文件并经回调写入流（如 GZip 压缩写入）。</summary>
        void WriteStream(string path, Action<Stream> write);

        void Move(string sourcePath, string destinationPath);

        void Delete(string path);
    }
}
