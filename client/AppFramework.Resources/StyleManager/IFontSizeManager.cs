using System.ComponentModel;

namespace AppFramework.Resources.StyleManager
{
    /// <summary>
    /// 全局字体大小管理抽象（G7-4）。
    /// <para>
    /// 用途：让消费方（ViewModel 等）通过依赖注入获得字体档位服务，而不必直接引用静态门面的具体类型；
    /// 单元测试可注入假实现。容器注册的始终是 <see cref="FontSizeManager.Instance"/> 同一进程级实例，
    /// 以保证与 XAML 侧绑定源保持同一对象、行为中性。
    /// </para>
    /// </summary>
    public interface IFontSizeManager : INotifyPropertyChanged
    {
        /// <summary>当前字体大小百分比（50%-500%）</summary>
        double FontSizePercentage { get; set; }

        /// <summary>正文字体大小</summary>
        double BodyFontSize { get; }

        /// <summary>标题字体大小（正文字体大小的 125%）</summary>
        double TitleFontSize { get; }

        /// <summary>注释字体大小（正文字体大小的 90%）</summary>
        double CommentFontSize { get; }

        /// <summary>75% 字体大小</summary>
        double FontSize75 { get; }

        /// <summary>70% 字体大小（密集区小字台阶）</summary>
        double FontSize70 { get; }

        /// <summary>60% 字体大小（密集区字号，默认 12）</summary>
        double FontSize60 { get; }

        /// <summary>50% 字体大小（徽章/角标字号，默认 10）</summary>
        double FontSize50 { get; }

        /// <summary>自适应行高（正文字体的 3 倍）</summary>
        double RowHeightAuto { get; }

        /// <summary>报警卡片标题栏高度（正文字体的 2 倍，默认 40）</summary>
        double AlarmHeaderHeight { get; }

        /// <summary>水印字号</summary>
        double WarkmarkFontSize { get; }

        /// <summary>通过百分比调整正文字体大小（50%-500%）</summary>
        /// <param name="percentage">百分比值</param>
        void ChangeFontSize(double percentage);
    }
}
