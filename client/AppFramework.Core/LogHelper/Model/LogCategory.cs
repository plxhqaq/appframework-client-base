namespace AppFramework.Core.LogHelper.Model
{
    /// <summary>
    /// 日志分类。与级别正交：级别说明「多严重」，分类说明「属于哪类事」，
    /// 供日志面板与历史日志查询按维度筛选。
    /// 分类固定为八类，不随模块增减——新增业务模块归入既有分类，避免筛选项随模块膨胀。
    /// </summary>
    public enum LogCategory
    {
        /// <summary>
        /// 系统：启动与退出、版本、主题与语言、启动装配、后台服务启停
        /// </summary>
        System = 0,

        /// <summary>
        /// 用户操作：页面导航、界面上的增删改、导入导出、打印、清空等主动行为。
        /// 登录/注销/改密/权限变更归 <see cref="Security"/>，不重复落此分类。
        /// </summary>
        UserAction = 1,

        /// <summary>
        /// 配置变更：配置写入、外部修改、恢复默认、加载失败、配置派生的冲突告警
        /// </summary>
        Config = 2,

        /// <summary>
        /// 外部交互：HTTP 接口、MQTT 发布、结果上传、服务端注册与心跳、更新检查
        /// </summary>
        External = 3,

        /// <summary>
        /// 设备硬件：采集器 / PLC / 仪器 / 扫码枪的连接、采集、报警与状态机降级
        /// </summary>
        Device = 4,

        /// <summary>
        /// 测试执行：一次测试的开始、结束、判定与关键参数下发
        /// </summary>
        Test = 5,

        /// <summary>
        /// 数据档案：建库与播种、档案增删改、历史记录查询导出、备份恢复、文件落盘
        /// </summary>
        Data = 6,

        /// <summary>
        /// 安全账号：登录、注销、切换用户、密码、角色与账号权限
        /// </summary>
        Security = 7
    }
}
