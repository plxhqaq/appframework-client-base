using System.Reflection;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Adapter;
using AppFramework.Data.Processing.Tools.Correction;
using AppFramework.Data.Processing.Tools.Expression;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Geometry;
using AppFramework.Data.Processing.Tools.Inflection;
using AppFramework.Data.Processing.Tools.Output;
using AppFramework.Data.Processing.Tools.Persistence;
using AppFramework.Data.Processing.Tools.Python;
using AppFramework.Data.Processing.Tools.Segmentation;
using AppFramework.Data.Processing.Tools.Statistics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AppFramework.Data.Processing.Extensions
{
    /// <summary>
    /// 数据处理工具链的服务注册扩展方法。
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>
        /// 注册数据处理工具链基础设施（工具注册表 + 流程引擎）。
        /// 注册表在首次解析时枚举全部 <see cref="IDataProcessingTool"/> 完成登记，
        /// 不依赖"启动时显式解析"的时序约定；具体工具经
        /// <see cref="AddDataProcessingTool{TTool}"/> 或 <see cref="AddBuiltinDataProcessingTools"/> 注册。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddDataProcessing(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            services.TryAddSingleton<DataProcessingToolRegistry>(provider =>
            {
                DataProcessingToolRegistry registry = new();
                foreach (IDataProcessingTool tool in provider.GetServices<IDataProcessingTool>())
                {
                    registry.Register(tool);
                }
                return registry;
            });
            services.TryAddSingleton<IDataProcessingToolRegistry>(provider => provider.GetRequiredService<DataProcessingToolRegistry>());
            services.TryAddSingleton<ProcessingGraphEngine>();

            // Python 算子框架（子进程 Runner + 组合阈值分离器）；未配置 PythonPath 时分离器返回 null，拐点走默认 Otsu
            services.TryAddSingleton<IPythonOperatorRunner, PythonOperatorRunner>();
            services.TryAddSingleton<IThresholdSeparator, CompositeThresholdSeparator>();

            return services;
        }

        /// <summary>
        /// 注册一个数据处理工具（同时注册工具类型本身与 IDataProcessingTool 标记）。
        /// 工具应为无状态实现，注册为单例供多流程并行复用。
        /// 注意用 Add 而非 TryAdd 登记 IDataProcessingTool，允许多工具并存。
        /// </summary>
        /// <typeparam name="TTool">工具实现类型</typeparam>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddDataProcessingTool<TTool>(this IServiceCollection services)
            where TTool : class, IDataProcessingTool
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddDataProcessing();

            // 幂等：具体单例与 IDataProcessingTool 标记成对登记，且只登记一次。
            // 多个模块组合根可能各自调用 AddBuiltinDataProcessingTools（例如 TorqueTest 与
            // VirtualPosition 都注册全套内置工具）；若用裸 AddSingleton<IDataProcessingTool>，
            // 同一工具会被登记两次标记描述符，注册表首次解析枚举到同一实例两次并因重复 ToolId 抛异常。
            // 与 AddDataProcessingToolsFromAssembly 的类型存在性守卫保持一致。
            if (services.Any(s => s.ServiceType == typeof(TTool)))
            {
                return services;
            }

            services.AddSingleton<TTool>();
            services.AddSingleton<IDataProcessingTool>(provider => provider.GetRequiredService<TTool>());

            return services;
        }

        /// <summary>
        /// 从程序集反射扫描注册全部数据处理工具（插件程序集免手动逐个注册）。
        /// 扫描非抽象 <see cref="IDataProcessingTool"/> 实现，按与
        /// <see cref="AddDataProcessingTool{TTool}"/> 相同模式注册为单例；
        /// 已注册的工具类型自动跳过（可与手动注册共存）。
        /// </summary>
        /// <param name="services">服务集合</param>
        /// <param name="assembly">插件程序集</param>
        public static IServiceCollection AddDataProcessingToolsFromAssembly(
            this IServiceCollection services,
            Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(assembly);

            Type[] candidateTypes;
            try
            {
                candidateTypes = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // 部分类型加载失败时仅处理已加载部分（插件依赖缺失不阻断启动）
                candidateTypes = ex.Types.Where(t => t is not null).Select(t => t!).ToArray();
            }

            foreach (Type toolType in candidateTypes)
            {
                if (toolType is not { IsClass: true, IsAbstract: false }
                    || !typeof(IDataProcessingTool).IsAssignableFrom(toolType))
                {
                    continue;
                }

                // 跳过已注册的工具类型（避免与 AddDataProcessingTool<TTool> 手动注册重复登记，
                // 注册表对重复 ToolId 会抛异常）
                if (services.Any(s => s.ServiceType == toolType))
                {
                    continue;
                }

                services.AddSingleton(toolType);
                services.AddSingleton(typeof(IDataProcessingTool), provider => provider.GetRequiredService(toolType));
            }

            return services;
        }

        /// <summary>
        /// 注册全部内置数据处理工具（滤波/统计/几何/拐点/Otsu/表达式/曲线输出/数据持久化/曲线数据持久化/数据校正）。
        /// OK/NG 判定职责已移入输出节点判定管线，不再提供独立判定工具。
        /// </summary>
        /// <param name="services">服务集合</param>
        public static IServiceCollection AddBuiltinDataProcessingTools(this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);

            return services
                .AddDataProcessingTool<MovingAverageFilterTool>()
                .AddDataProcessingTool<LowPassFilterTool>()
                .AddDataProcessingTool<ButterworthFilterTool>()
                .AddDataProcessingTool<CurveMergeTool>()
                .AddDataProcessingTool<GetCoordinateTool>()
                .AddDataProcessingTool<GetCoordinateEnhancedTool>()
                .AddDataProcessingTool<InflectionPointTool>()
                .AddDataProcessingTool<LocalExtremaTool>()
                .AddDataProcessingTool<SectionStatisticsTool>()
                .AddDataProcessingTool<SectionStatisticsEnhancedTool>()
                .AddDataProcessingTool<OtsuThresholdTool>()
                .AddDataProcessingTool<MathExpressionTool>()
                .AddDataProcessingTool<CurveDisplayTool>()
                .AddDataProcessingTool<DataPersistenceTool>()
                .AddDataProcessingTool<CurvePersistenceTool>()
                .AddDataProcessingTool<ValueCorrectionTool>()
                .AddDataProcessingTool<PointCorrectionTool>()
                .AddDataProcessingTool<CurveCorrectionTool>();
        }
    }
}
