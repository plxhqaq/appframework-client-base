using System.Text;

namespace AppFramework.Core.IO
{
    /// <summary>
    /// 按文件路径串行化的文件 IO：同一路径（以及 Move 的源/目标路径）上的读写操作互斥排队，
    /// 不同路径的操作并行执行；<see cref="Execute(Action)"/> 复合区段独占全局 IO 锁，保证跨文件读-改-写不被插入。
    /// 遇共享冲突（ERROR_SHARING_VIOLATION 32 / ERROR_LOCK_VIOLATION 33 / ERROR_USER_MAPPED_FILE 1224）
    /// 按退避间隔重试，防止实时存盘与汇总追加相互抢占文件。
    /// </summary>
    public sealed class QueuedFileIo : IFileIo
    {
        private const int ErrorSharingViolation = 32;
        private const int ErrorLockViolation = 33;
        private const int ErrorUserMappedFile = 1224;
        private const int StripeCount = 256;

        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
        private static readonly int[] RetryDelaysMs = [20, 50, 100, 200, 300];
        private static readonly StringComparer PathComparer =
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private readonly object[] _stripes = CreateStripes();
        private readonly ReaderWriterLockSlim _exclusiveGate = new(LockRecursionPolicy.SupportsRecursion);

        public void Execute(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            _exclusiveGate.EnterWriteLock();
            try
            {
                action();
            }
            finally
            {
                _exclusiveGate.ExitWriteLock();
            }
        }

        public T Execute<T>(Func<T> action)
        {
            ArgumentNullException.ThrowIfNull(action);
            _exclusiveGate.EnterWriteLock();
            try
            {
                return action();
            }
            finally
            {
                _exclusiveGate.ExitWriteLock();
            }
        }

        public bool Exists(string path)
        {
            string fullPath = NormalizePath(path);
            return WithPath(fullPath, () => File.Exists(fullPath));
        }

        public void CreateDirectory(string path)
        {
            string fullPath = NormalizePath(path);
            WithPath(fullPath, () => EnsureDirectory(fullPath));
        }

        public byte[] ReadAllBytes(string path)
        {
            string fullPath = NormalizePath(path);
            return WithPath(fullPath, () => WithRetry(() => File.ReadAllBytes(fullPath)));
        }

        public string ReadAllText(string path)
        {
            string fullPath = NormalizePath(path);
            return WithPath(fullPath, () => WithRetry(() => File.ReadAllText(fullPath, Utf8NoBom)));
        }

        public string[] ReadAllLines(string path)
        {
            string fullPath = NormalizePath(path);
            return WithPath(fullPath, () => WithRetry(() => File.ReadAllLines(fullPath)));
        }

        public void WriteAllBytes(string path, byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            string fullPath = NormalizePath(path);
            WithPath(fullPath, () =>
            {
                EnsureDirectory(fullPath);
                WithRetry(() => File.WriteAllBytes(fullPath, bytes));
            });
        }

        public void WriteAllText(string path, string content)
        {
            ArgumentNullException.ThrowIfNull(content);
            string fullPath = NormalizePath(path);
            WithPath(fullPath, () =>
            {
                EnsureDirectory(fullPath);
                WithRetry(() => File.WriteAllText(fullPath, content, Utf8NoBom));
            });
        }

        public void AppendAllText(string path, string content)
        {
            ArgumentNullException.ThrowIfNull(content);
            string fullPath = NormalizePath(path);
            WithPath(fullPath, () =>
            {
                EnsureDirectory(fullPath);
                WithRetry(() => File.AppendAllText(fullPath, content, Utf8NoBom));
            });
        }

        public void WriteStream(string path, Action<Stream> write)
        {
            ArgumentNullException.ThrowIfNull(write);
            string fullPath = NormalizePath(path);
            WithPath(fullPath, () =>
            {
                EnsureDirectory(fullPath);
                WithRetry(() =>
                {
                    using FileStream stream = new(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    write(stream);
                });
            });
        }

        public void Move(string sourcePath, string destinationPath)
        {
            string fullSource = NormalizePath(sourcePath);
            string fullDestination = NormalizePath(destinationPath);
            WithPaths(fullSource, fullDestination, () =>
            {
                EnsureDirectory(fullDestination);
                WithRetry(() => File.Move(fullSource, fullDestination));
            });
        }

        public void Delete(string path)
        {
            string fullPath = NormalizePath(path);
            WithPath(fullPath, () => WithRetry(() =>
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }));
        }

        private T WithPath<T>(string fullPath, Func<T> operation)
        {
            _exclusiveGate.EnterReadLock();
            try
            {
                lock (_stripes[StripeIndex(fullPath)])
                {
                    return operation();
                }
            }
            finally
            {
                _exclusiveGate.ExitReadLock();
            }
        }

        private void WithPath(string fullPath, Action operation) =>
            WithPath(fullPath, () =>
            {
                operation();
                return true;
            });

        private T WithPaths<T>(string firstFullPath, string secondFullPath, Func<T> operation)
        {
            int firstStripe = StripeIndex(firstFullPath);
            int secondStripe = StripeIndex(secondFullPath);
            if (firstStripe == secondStripe)
            {
                return WithPath(firstFullPath, operation);
            }

            _exclusiveGate.EnterReadLock();
            try
            {
                object low = _stripes[Math.Min(firstStripe, secondStripe)];
                object high = _stripes[Math.Max(firstStripe, secondStripe)];
                lock (low)
                {
                    lock (high)
                    {
                        return operation();
                    }
                }
            }
            finally
            {
                _exclusiveGate.ExitReadLock();
            }
        }

        private void WithPaths(string firstFullPath, string secondFullPath, Action operation) =>
            WithPaths(firstFullPath, secondFullPath, () =>
            {
                operation();
                return true;
            });

        private int StripeIndex(string fullPath) =>
            (PathComparer.GetHashCode(fullPath) & 0x7FFFFFFF) % StripeCount;

        private static string NormalizePath(string path)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return Path.GetFullPath(path);
        }

        private static object[] CreateStripes()
        {
            object[] stripes = new object[StripeCount];
            for (int i = 0; i < stripes.Length; i++)
            {
                stripes[i] = new object();
            }

            return stripes;
        }

        private static void EnsureDirectory(string path)
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }

        private static void WithRetry(Action operation) =>
            Retry(() =>
            {
                operation();
                return true;
            });

        private static T WithRetry<T>(Func<T> operation) => Retry(operation);

        private static T Retry<T>(Func<T> operation)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return operation();
                }
                catch (IOException ex) when (attempt < RetryDelaysMs.Length && IsSharingViolation(ex))
                {
                    Thread.Sleep(RetryDelaysMs[attempt]);
                }
            }
        }

        private static bool IsSharingViolation(IOException exception)
        {
            int code = exception.HResult & 0xFFFF;
            return code is ErrorSharingViolation or ErrorLockViolation or ErrorUserMappedFile;
        }
    }
}
