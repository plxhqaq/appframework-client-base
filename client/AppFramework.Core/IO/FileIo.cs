namespace AppFramework.Core.IO
{
    /// <summary>
    /// 框架默认文件 IO 入口（静态便捷门面）：全部落盘统一走 <see cref="QueuedFileIo"/>，
    /// 同路径操作串行、不同路径并行并带共享冲突重试；各模块/服务写文件应优先使用本门面而非直接 File.*。
    /// </summary>
    public static class FileIo
    {
        private static readonly QueuedFileIo SharedInstance = new();

        /// <summary>共享实例（供 DI 注册或需要直接注入 <see cref="IFileIo"/> 的场景）。</summary>
        public static IFileIo Shared => SharedInstance;

        public static void Execute(Action action) => SharedInstance.Execute(action);

        public static T Execute<T>(Func<T> action) => SharedInstance.Execute(action);

        public static bool Exists(string path) => SharedInstance.Exists(path);

        public static void CreateDirectory(string path) => SharedInstance.CreateDirectory(path);

        public static byte[] ReadAllBytes(string path) => SharedInstance.ReadAllBytes(path);

        public static string ReadAllText(string path) => SharedInstance.ReadAllText(path);

        public static string[] ReadAllLines(string path) => SharedInstance.ReadAllLines(path);

        public static void WriteAllBytes(string path, byte[] bytes) => SharedInstance.WriteAllBytes(path, bytes);

        public static void WriteAllText(string path, string content) => SharedInstance.WriteAllText(path, content);

        public static void AppendAllText(string path, string content) => SharedInstance.AppendAllText(path, content);

        public static void WriteStream(string path, Action<Stream> write) => SharedInstance.WriteStream(path, write);

        public static void Move(string sourcePath, string destinationPath) => SharedInstance.Move(sourcePath, destinationPath);

        public static void Delete(string path) => SharedInstance.Delete(path);
    }
}
