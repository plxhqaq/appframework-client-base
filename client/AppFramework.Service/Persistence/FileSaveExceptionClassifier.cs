using AppFramework.Core.Internationalization;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 落盘异常分类器：把写磁盘时抛出的 <see cref="IOException"/>/<see cref="UnauthorizedAccessException"/>
    /// 归为 <see cref="FileSaveFailureKind"/> 并给出已本地化的用户建议文案。
    ///
    /// 【层级约定】仅依赖 Core（<see cref="LanguageManager"/>），无任何 UI 引用，故放在 Service 层，
    /// 供持久化服务与 UI 层共用同一口径分类，UI 只负责把结果渲染成粘滞卡片。
    /// </summary>
    public static class FileSaveExceptionClassifier
    {
        // Win32 错误码（IOException 的 HResult 低 16 位即对应 HRESULT 0x8007XXXX 的 XXXX）
        private const int ErrorDiskFull = 112;          // ERROR_DISK_FULL
        private const int ErrorHandleDiskFull = 51;     // ERROR_HANDLE_DISK_FULL
        private const int ErrorNotEnoughSpace = 113;    // ERROR_NOT_ENOUGH_SPACE
        private const int ErrorSharingViolation = 32;   // ERROR_SHARING_VIOLATION
        private const int ErrorLockViolation = 33;      // ERROR_LOCK_VIOLATION
        private const int ErrorUserMappedView = 1224;   // ERROR_USER_MAPPED_FILE（文件被内存映射占用）
        private const int ErrorAccessDenied = 5;        // ERROR_ACCESS_DENIED

        /// <summary>归类异常（含 unwrap 内部异常），无法识别时归 <see cref="FileSaveFailureKind.Other"/>。</summary>
        public static FileSaveFailureKind Classify(Exception? exception)
        {
            for (Exception? ex = exception; ex is not null; ex = ex.InnerException)
            {
                switch (ex)
                {
                    case UnauthorizedAccessException:
                        return FileSaveFailureKind.Unauthorized;
                    case IOException ioe:
                        int code = Win32Code(ioe.HResult);
                        if (code is ErrorDiskFull or ErrorHandleDiskFull or ErrorNotEnoughSpace)
                        {
                            return FileSaveFailureKind.DiskFull;
                        }

                        if (code is ErrorSharingViolation or ErrorLockViolation or ErrorUserMappedView)
                        {
                            return FileSaveFailureKind.InUse;
                        }

                        // IOException 亦可能承载"访问被拒绝"
                        if (code == ErrorAccessDenied)
                        {
                            return FileSaveFailureKind.Unauthorized;
                        }

                        break;
                }
            }

            return FileSaveFailureKind.Other;
        }

        /// <summary>取该分类对应的已本地化建议文案（键见国际化阶段 ALM_Card_FileSaveFailed_*）。</summary>
        public static string LocalizedMessage(FileSaveFailureKind kind) => kind switch
        {
            FileSaveFailureKind.DiskFull => LanguageManager.Instance["ALM_Card_FileSaveFailed_DiskFull"],
            FileSaveFailureKind.InUse => LanguageManager.Instance["ALM_Card_FileSaveFailed_InUse"],
            FileSaveFailureKind.Unauthorized => LanguageManager.Instance["ALM_Card_FileSaveFailed_Unauthorized"],
            _ => LanguageManager.Instance["ALM_Card_FileSaveFailed_Other"],
        };

        /// <summary>一步取分类 + 本地化文案。</summary>
        public static (FileSaveFailureKind Kind, string Message) Describe(Exception? exception)
        {
            FileSaveFailureKind kind = Classify(exception);
            return (kind, LocalizedMessage(kind));
        }

        private static int Win32Code(int hresult) => hresult & 0xFFFF;
    }
}
