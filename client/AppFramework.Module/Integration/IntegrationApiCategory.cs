namespace AppFramework.Module.Integration
{
    /// <summary>
    /// 系统集成接口的用途分类。配置界面按此分区，运行时契约亦以此归类
    /// （同类接口共享「什么时候被调用」的语义，便于模块按需消费）。
    /// </summary>
    public enum IntegrationApiCategory
    {
        /// <summary>测试启动前的准入校验（序列号、工装码等）：不通过即不允许测试</summary>
        Validation = 0,

        /// <summary>测试结果 / 过站数据上传</summary>
        Upload = 1,

        /// <summary>从上游系统取数（工单、机型参数等）</summary>
        DataProvider = 2,
    }
}
