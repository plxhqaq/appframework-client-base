using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Utils;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    public class AvatarSettingsViewModel : ViewModelBase
    {
        private readonly ISysUserService? _sysUserService;
        private readonly SysSharedResources? _sysSharedResources;
        private readonly INotificationService _notification;
        private SysUserDto? _currentUser;
        private SysUserDto? _originalUser; // 保存原始用户信息的副本

        // Avatar type selection
        private bool _isRandomAvatarSelected = true;
        private bool _isUploadImageSelected = false;
        private bool _isCustomPathSelected = false;

        // UI state
        private string _userName = string.Empty;
        private string _previewStatusText = string.Empty;
        private string _uploadImagePath = string.Empty;
        private string _customImagePath = string.Empty;

        // Current avatar path for preview
        private string _currentAvatarPath = string.Empty;
        private string _previewAvatarPath = string.Empty;

        // Saved avatars list
        private ObservableCollection<string> _savedAvatarPaths = new ObservableCollection<string>();
        private string _selectedSavedAvatarPath = string.Empty;

        /// <summary>头像文件目录：{app}\Data\Resources\Avatar（随 Data 保留；旧版根目录 Resources 在启动时迁移）。</summary>
        private readonly string resourcesDir = AppPathPlaceholder.DefaultAvatarDirectory;

        public AvatarSettingsViewModel(ISysUserService? sysUserService, SysSharedResources? sysSharedResources, INotificationService notification)
        {
            // G7-2：依赖改为构造函数注入，本 VM 不再从宿主全局容器 pull
            _sysUserService = sysUserService;
            _sysSharedResources = sysSharedResources;
            _notification = notification;

            // 创建用户信息的副本，避免直接修改原始数据
            _originalUser = _sysSharedResources?.NowLoginUser;
            if (_originalUser != null)
            {
                _currentUser = _originalUser.Clone();
            }
            _userName = _originalUser?.ShowUserName ?? string.Empty;
            // Initialize commands
            GenerateRandomGuidCommand = ReactiveCommand.Create(GenerateRandomGuid);
            UploadImageCommand = ReactiveCommand.CreateFromTask(UploadImageAsync);
            BrowsePathCommand = ReactiveCommand.Create(BrowsePath);
            LoadFromPathCommand = ReactiveCommand.CreateFromTask(LoadFromPathAsync);
            SaveCommand = ReactiveCommand.CreateFromTask(SaveAsync);
            CancelCommand = ReactiveCommand.Create(Cancel);
            LoadSavedAvatarsCommand = ReactiveCommand.Create(LoadSavedAvatars);
            SelectSavedAvatarCommand = ReactiveCommand.Create<string>(SelectSavedAvatar);

            // Initialize with current avatar
            InitializeCurrentAvatar();

            // Load saved avatars
            LoadSavedAvatars();
        }

        #region 属性

        public bool IsRandomAvatarSelected
        {
            get => _isRandomAvatarSelected;
            set
            {
                this.RaiseAndSetIfChanged(ref _isRandomAvatarSelected, value);
                if (value) UpdatePreview();
            }
        }

        public bool IsUploadImageSelected
        {
            get => _isUploadImageSelected;
            set
            {
                this.RaiseAndSetIfChanged(ref _isUploadImageSelected, value);
                if (value) UpdatePreview();
            }
        }

        public bool IsCustomPathSelected
        {
            get => _isCustomPathSelected;
            set
            {
                this.RaiseAndSetIfChanged(ref _isCustomPathSelected, value);
                if (value) UpdatePreview();
            }
        }

        public string UserName
        {
            get => _userName;
            private set => this.RaiseAndSetIfChanged(ref _userName, value);
        }

        public string PreviewStatusText
        {
            get => _previewStatusText;
            private set => this.RaiseAndSetIfChanged(ref _previewStatusText, value);
        }

        public string UploadImagePath
        {
            get => _uploadImagePath;
            private set => this.RaiseAndSetIfChanged(ref _uploadImagePath, value);
        }

        public string CustomImagePath
        {
            get => _customImagePath;
            set => this.RaiseAndSetIfChanged(ref _customImagePath, value);
        }



        public string PreviewAvatar
        {
            get => _previewAvatarPath;
            private set => this.RaiseAndSetIfChanged(ref _previewAvatarPath, value);
        }

        public ObservableCollection<string> SavedAvatarPaths
        {
            get => _savedAvatarPaths;
            private set => this.RaiseAndSetIfChanged(ref _savedAvatarPaths, value);
        }

        public string SelectedSavedAvatarPath
        {
            get => _selectedSavedAvatarPath;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedSavedAvatarPath, value);
                if (!string.IsNullOrEmpty(value))
                {
                    SelectSavedAvatar(value);
                }
            }
        }

        public Action? CloseAction { get; set; }

        #endregion

        #region 命令

        public ReactiveCommand<RxVoid, RxVoid> GenerateRandomGuidCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> UploadImageCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> BrowsePathCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> LoadFromPathCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CancelCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> LoadSavedAvatarsCommand { get; }
        public ReactiveCommand<string, RxVoid> SelectSavedAvatarCommand { get; }

        #endregion

        #region 方法

        private void InitializeCurrentAvatar()
        {
            if (_currentUser == null)
            {
                ShowStatus(LanguageManager.Instance["ASV_NoUserAvailable"], isError: true);
                return;
            }

            // 根据头像字段确定当前头像类型
            if (string.IsNullOrEmpty(_currentUser.Avatar))
            {
                // 没有自定义头像，使用Gravatar和Gavatar GUID
                IsRandomAvatarSelected = true;
                IsUploadImageSelected = false;
                IsCustomPathSelected = false;

                // 存储原始Gavatar
                _currentAvatarPath = _currentUser.Gavatar.ToString();
                PreviewStatusText = LanguageManager.Instance["ASV_RandomAvatar"];
            }
            else
            {
                // 有自定义头像，使用Avatar字段
                IsRandomAvatarSelected = false;
                IsUploadImageSelected = true;
                IsCustomPathSelected = false;

                // 存储原始Avatar
                _currentAvatarPath = _currentUser.Avatar;
                PreviewStatusText = string.Format(LanguageManager.Instance["ASV_CustomAvatar"], Path.GetFileName(_currentUser.Avatar));
            }

            // 初始化后更新预览
            UpdatePreview();
        }

        private void GenerateRandomGuid()
        {
            // 清除任何现有的图片选择，确保使用Gravatar
            var newGuid = Guid.NewGuid().ToString();
            _currentAvatarPath = newGuid;
            IsRandomAvatarSelected = true;
            IsUploadImageSelected = false;
            IsCustomPathSelected = false;
            PreviewStatusText = $"{LanguageManager.Instance["ASV_NewRandomAvatar"]}: {newGuid.Substring(0, 8)}...";
            ShowStatus(LanguageManager.Instance["ASV_RandomAvatarGenerated"], isError: false);
            UpdatePreview();
        }

        private async Task UploadImageAsync()
        {
            try
            {
                var openFileDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "Image files (*.jpg;*.jpeg;*.png;*.bmp;*.gif)|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files (*.*)|*.*",
                    Title = LanguageManager.Instance["ASV_SelectImageFile"]
                };

                if (openFileDialog.ShowDialog() == true)
                {
                    var selectedPath = openFileDialog.FileName;
                    var fileName = Path.GetFileName(selectedPath);

                    if (!Directory.Exists(resourcesDir))
                    {
                        Directory.CreateDirectory(resourcesDir);
                    }

                    // 检查文件是否已存在（通过哈希值）
                    var fileHash = ComputeFileHash(selectedPath);
                    var existingFile = FindExistingFileByHash(fileHash, resourcesDir);

                    string destinationPath;
                    if (!string.IsNullOrEmpty(existingFile))
                    {
                        // 使用现有文件避免重复
                        destinationPath = existingFile;
                        ShowStatus(string.Format(LanguageManager.Instance["ASV_DuplicateImageDetected"], Path.GetFileName(existingFile)), isError: false);
                    }
                    else
                    {
                        // 创建新文件，在文件名中包含哈希值以防止重复
                        var extension = Path.GetExtension(selectedPath);
                        var hashPrefix = fileHash.Substring(0, 8);
                        destinationPath = Path.Combine(resourcesDir, $"avatar_{_currentUser?.SysUserId}_{hashPrefix}{extension}");

                        // 复制文件到资源目录
                        File.Copy(selectedPath, destinationPath, true);
                        ShowStatus(LanguageManager.Instance["ASV_ImageUploadSuccess"], isError: false);
                    }

                    UploadImagePath = destinationPath;
                    _currentAvatarPath = destinationPath;
                    PreviewStatusText = $"{LanguageManager.Instance["ASV_ImageUploaded"]}: {fileName}";
                    UpdatePreview();
                }
            }
            catch (Exception ex)
            {
                ShowStatus($"{LanguageManager.Instance["ASV_ImageUploadFailed"]}: {ex.Message}", isError: true);
            }
            finally
            {
                await Task.Yield();
            }
        }

        private void BrowsePath()
        {
            try
            {
                var openFileDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "Image files (*.jpg;*.jpeg;*.png;*.bmp;*.gif)|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files (*.*)|*.*",
                    Title = LanguageManager.Instance["ASV_SelectImageFile"]
                };

                if (openFileDialog.ShowDialog() == true)
                {
                    CustomImagePath = openFileDialog.FileName;
                }
            }
            catch (Exception ex)
            {
                ShowStatus($"{LanguageManager.Instance["ASV_BrowseFailed"]}: {ex.Message}", isError: true);
            }
        }

        private async Task LoadFromPathAsync()
        {
            try
            {
                if (string.IsNullOrEmpty(CustomImagePath))
                {
                    ShowStatus(LanguageManager.Instance["ASV_PathCannotBeEmpty"], isError: true);
                    return;
                }

                string sourcePath;

                // 处理不同类型的路径
                if (CustomImagePath.StartsWith("http://") || CustomImagePath.StartsWith("https://"))
                {
                    // 从URL下载
                    sourcePath = await DownloadImageFromUrlAsync(CustomImagePath);
                }
                else if (File.Exists(CustomImagePath))
                {
                    // 本地文件
                    var fileName = Path.GetFileName(CustomImagePath);

                    if (!Directory.Exists(resourcesDir))
                    {
                        Directory.CreateDirectory(resourcesDir);
                    }

                    // 检查文件是否已存在（通过哈希值）
                    var fileHash = ComputeFileHash(CustomImagePath);
                    var existingFile = FindExistingFileByHash(fileHash, resourcesDir);

                    if (!string.IsNullOrEmpty(existingFile))
                    {
                        // 使用现有文件避免重复
                        sourcePath = existingFile;
                        ShowStatus(string.Format(LanguageManager.Instance["ASV_DuplicateImageDetected"], Path.GetFileName(existingFile)), isError: false);
                    }
                    else
                    {
                        // 创建新文件，在文件名中包含哈希值以防止重复
                        var extension = Path.GetExtension(CustomImagePath);
                        var hashPrefix = fileHash.Substring(0, 8);
                        var destinationPath = Path.Combine(resourcesDir, $"avatar_{_currentUser?.SysUserId}_{hashPrefix}{extension}");

                        // 复制文件到资源目录
                        File.Copy(CustomImagePath, destinationPath, true);
                        sourcePath = destinationPath;
                    }
                }
                else
                {
                    ShowStatus(LanguageManager.Instance["ASV_FileNotFound"], isError: true);
                    return;
                }

                _currentAvatarPath = sourcePath;
                PreviewStatusText = $"{LanguageManager.Instance["ASV_ImageLoaded"]}: {Path.GetFileName(sourcePath)}";
                ShowStatus(LanguageManager.Instance["ASV_ImageLoadSuccess"], isError: false);
                UpdatePreview();
            }
            catch (Exception ex)
            {
                ShowStatus($"{LanguageManager.Instance["ASV_ImageLoadFailed"]}: {ex.Message}", isError: true);
            }
        }

        private async Task<string> DownloadImageFromUrlAsync(string url)
        {
            try
            {
                // 验证URL
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uriResult) ||
                    (uriResult.Scheme != Uri.UriSchemeHttp && uriResult.Scheme != Uri.UriSchemeHttps))
                {
                    ShowStatus(LanguageManager.Instance["ASV_InvalidUrl"], isError: true);
                    return string.Empty;
                }

                using var httpClient = new HttpClient();
                var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                {
                    ShowStatus(string.Format(LanguageManager.Instance["ASV_DownloadFailed"], response.StatusCode), isError: true);
                    return string.Empty;
                }

                // 从内容类型或URL获取文件扩展名
                var contentType = response.Content.Headers.ContentType?.MediaType;
                var extension = GetFileExtensionFromContentType(contentType, url);

                if (!Directory.Exists(resourcesDir))
                {
                    Directory.CreateDirectory(resourcesDir);
                }

                // 先下载到临时目录（{app}\Temp），校验重复后再移入头像目录
                string tempRoot = AppPathPlaceholder.TempRootDirectory;
                Directory.CreateDirectory(tempRoot);
                var tempFileName = $"avatar_{Guid.NewGuid():N}{extension}";
                var tempFilePath = Path.Combine(tempRoot, tempFileName);

                await using (var fileStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write))
                {
                    await response.Content.CopyToAsync(fileStream);
                }

                // 检查文件是否已存在（通过哈希值）
                var fileHash = ComputeFileHash(tempFilePath);
                var existingFile = FindExistingFileByHash(fileHash, resourcesDir);

                if (!string.IsNullOrEmpty(existingFile))
                {
                    // 使用现有文件避免重复
                    File.Delete(tempFilePath); // 清理临时文件
                    ShowStatus(string.Format(LanguageManager.Instance["ASV_DuplicateImageDetected"], Path.GetFileName(existingFile)), isError: false);
                    return existingFile;
                }
                else
                {
                    // 创建新文件，在文件名中包含哈希值以防止重复
                    var hashPrefix = fileHash.Substring(0, 8);
                    var fileName = $"avatar_{_currentUser?.SysUserId}_url_{hashPrefix}{extension}";
                    var filePath = Path.Combine(resourcesDir, fileName);

                    File.Move(tempFilePath, filePath); // 移动临时文件到最终位置
                    return filePath;
                }
            }
            catch (Exception ex)
            {
                ShowStatus(string.Format(LanguageManager.Instance["ASV_DownloadError"], ex.Message), isError: true);
                return string.Empty;
            }
        }

        private async Task SaveAsync()
        {
            try
            {
                if (_currentUser == null)
                {
                    ShowStatus(LanguageManager.Instance["ASV_NoUserAvailable"], isError: true);
                    return;
                }

                // 根据选择更新头像
                if (IsRandomAvatarSelected)
                {
                    // 随机头像：清空头像字段，将Gavatar设置为生成的GUID
                    _currentUser.Avatar = string.Empty; // 清空头像字段
                    if (!string.IsNullOrEmpty(_currentAvatarPath))
                    {
                        _currentUser.Gavatar = Guid.Parse(_currentAvatarPath); // 将Gavatar设置为生成的GUID
                    }
                }
                else if (IsUploadImageSelected || IsCustomPathSelected)
                {
                    if (string.IsNullOrEmpty(_currentAvatarPath))
                    {
                        ShowStatus(LanguageManager.Instance["ASV_NoImageSelected"], isError: true);
                        return;
                    }
                    _currentUser.Avatar = _currentAvatarPath;
                }

                // 保存到数据库
                var result = _sysUserService?.UpdateSysUsers([_currentUser]);
                if (result?.IsSuccess == true)
                {
                    // 更新共享资源 - 现在使用副本重新赋值，确保触发更新通知
                    if (_sysSharedResources?.NowLoginUser?.SysUserId == _currentUser.SysUserId)
                    {
                        _sysSharedResources.NowLoginUser = _currentUser;
                    }

                    ShowStatus(LanguageManager.Instance["ASV_SaveSuccess"], isError: false);
                    await Task.Delay(1000); // 给用户时间查看成功消息
                    CloseAction?.Invoke();
                }
                else
                {
                    ShowStatus($"{LanguageManager.Instance["ASV_SaveFailed"]}: {result?.Message}", isError: true);
                }
            }
            catch (Exception ex)
            {
                ShowStatus($"{LanguageManager.Instance["ASV_SaveFailed"]}: {ex.Message}", isError: true);
            }
        }

        private void Cancel()
        {
            CloseAction?.Invoke();
        }

        private void UpdatePreview()
        {
            // 根据当前选择更新预览
            if (IsRandomAvatarSelected)
            {
                // 随机头像：使用GUID字符串，这样AvatarControl可以显示它
                // 如果我们有新生成的GUID，使用它；否则使用原始的Gavatar
                PreviewAvatar = _currentAvatarPath ?? string.Empty;
            }
            else if (IsUploadImageSelected || IsCustomPathSelected)
            {
                // 自定义图片：使用文件路径
                PreviewAvatar = _currentAvatarPath ?? string.Empty;
            }
            else
            {
                // 默认情况：空字符串显示默认头像
                PreviewAvatar = string.Empty;
            }
        }

        private void ShowStatus(string message, bool isError)
        {
            // 不再往页内专用 Growl 宿主（原 token="ASVMsg"）发提示：统一走 AppMessage，跟随设置的提示通道
            if (isError)
            {
                _notification.Warning(message);
            }
            else
            {
                _notification.Info(message);
            }
        }

        private static string ComputeFileHash(string filePath)
        {
            using var sha256 = SHA256.Create();
            using var fileStream = File.OpenRead(filePath);
            var hashBytes = sha256.ComputeHash(fileStream);
            var sb = new StringBuilder();
            foreach (var b in hashBytes)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }

        private static string FindExistingFileByHash(string targetHash, string resourcesDir)
        {
            if (!Directory.Exists(resourcesDir))
                return string.Empty;

            try
            {
                var files = Directory.GetFiles(resourcesDir, "avatar_*", SearchOption.TopDirectoryOnly);
                foreach (var file in files)
                {
                    try
                    {
                        var fileHash = ComputeFileHash(file);
                        if (fileHash.Equals(targetHash, StringComparison.OrdinalIgnoreCase))
                        {
                            return file;
                        }
                    }
                    catch
                    {
                        // 跳过无法处理的文件
                        continue;
                    }
                }
            }
            catch
            {
                // 目录访问问题
            }
            return string.Empty;
        }

        private void LoadSavedAvatars()
        {
            try
            {
                if (!Directory.Exists(resourcesDir))
                {
                    Directory.CreateDirectory(resourcesDir);
                    return;
                }

                SavedAvatarPaths.Clear();

                // 获取所有头像文件
                var files = Directory.GetFiles(resourcesDir);
                foreach (var file in files)
                {
                    try
                    {
                        // 只添加图片文件
                        var extension = Path.GetExtension(file).ToLower();
                        if (extension == ".jpg" || extension == ".jpeg" || extension == ".png" ||
                            extension == ".bmp" || extension == ".gif")
                        {
                            SavedAvatarPaths.Add(file);
                        }
                    }
                    catch
                    {
                        // 跳过无法处理的文件
                        continue;
                    }
                }
            }
            catch (Exception ex)
            {
                ShowStatus(string.Format(LanguageManager.Instance["ASV_LoadSavedAvatarsFailed"], ex.Message), isError: true);
            }
        }

        private void SelectSavedAvatar(string avatarPath)
        {
            try
            {
                if (File.Exists(avatarPath))
                {
                    _currentAvatarPath = avatarPath;
                    IsRandomAvatarSelected = false;
                    IsUploadImageSelected = true;
                    IsCustomPathSelected = false;
                    PreviewStatusText = string.Format(LanguageManager.Instance["ASV_SavedAvatarSelected"], Path.GetFileName(avatarPath));
                    //ShowStatus(LanguageManager.Instance["ASV_AvatarSelectedSuccess"], isError: false);
                    UpdatePreview();
                }
                else
                {
                    ShowStatus(LanguageManager.Instance["ASV_AvatarFileNotFound"], isError: true);
                    // 如果文件不存在，从列表中移除
                    SavedAvatarPaths.Remove(avatarPath);
                }
            }
            catch (Exception ex)
            {
                ShowStatus(string.Format(LanguageManager.Instance["ASV_SelectAvatarFailed"], ex.Message), isError: true);
            }
        }

        private static string GetFileExtensionFromContentType(string? contentType, string url)
        {
            // 首先尝试内容类型
            if (!string.IsNullOrEmpty(contentType))
            {
                return contentType.ToLower() switch
                {
                    "image/jpeg" or "image/jpg" => ".jpg",
                    "image/png" => ".png",
                    "image/gif" => ".gif",
                    "image/bmp" => ".bmp",
                    "image/webp" => ".webp",
                    "image/svg+xml" => ".svg",
                    _ => ".jpg" // 未知扩展名的默认为jpg
                };
            }

            // 回退到URL扩展名
            var urlExtension = Path.GetExtension(url).ToLower();
            return urlExtension switch
            {
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".svg" => urlExtension,
                _ => ".jpg" // 默认扩展名
            };
        }

        #endregion
    }
}