namespace AppFramework.Service.Cache
{
    /// <summary>
    /// 通用磁盘缓存服务接口。
    /// 按 <see cref="DiskCacheItem.Category"/> 隔离存储，线程安全。
    /// </summary>
    public interface IDiskCacheService
    {
        /// <summary>
        /// 将缓存项保存到磁盘。
        /// 文件名格式：{时间戳补零 19 位}_{GUID}.json，保证按文件名排序即为时间戳顺序。
        /// </summary>
        /// <param name="item">缓存项</param>
        /// <returns>缓存文件名</returns>
        string Save(DiskCacheItem item);

        /// <summary>
        /// 加载指定分类的所有缓存项，按时间戳升序排列（先缓存的先发送）
        /// </summary>
        /// <param name="category">缓存分类</param>
        /// <returns>按时间戳排序的缓存项列表</returns>
        List<DiskCacheItem> LoadAll(string category);

        /// <summary>
        /// 删除指定分类下的缓存文件
        /// </summary>
        /// <param name="category">缓存分类</param>
        /// <param name="fileName">缓存文件名</param>
        void Delete(string category, string fileName);

        /// <summary>
        /// 清空指定分类的所有缓存文件
        /// </summary>
        /// <param name="category">缓存分类</param>
        void Clear(string category);

        /// <summary>
        /// 指定分类的缓存数据条数
        /// </summary>
        /// <param name="category">缓存分类</param>
        int Count(string category);
    }
}
