using System;
using System.Text;
using System.Windows;
using System.Windows.Input;
using HUDNote.Services;

namespace HUDNote.Views
{
    /// <summary>关于：显示当前版本与基本信息（不再内置检查更新 / 自动更新）。</summary>
    public partial class AboutWindow : Window
    {
        private readonly string _runtimeStatus;

        /// <summary>诊断用：底部按钮（抓取日志 / 完成），供屏幕审计核对出框与重叠。</summary>
        public System.Windows.FrameworkElement[] ActionButtons()
        {
            return new System.Windows.FrameworkElement[] { BtnFeedback, BtnDone };
        }

        public AboutWindow() : this(null) { }

        /// <summary>
        /// <paramref name="runtimeStatus"/> 是「抓取日志」写进反馈包的当前采集状态
        /// （帧数采集是否运行、采集目标等），不传则环境信息里注明未提供。
        /// </summary>
        public AboutWindow(string runtimeStatus)
        {
            _runtimeStatus = runtimeStatus;
            InitializeComponent();
            TxtVersion.Text = "v" + AppInfo.CurrentVersion;
        }

        private void OnFeedbackClick(object sender, RoutedEventArgs e)
        {
            FeedbackUi.Grab(this, _runtimeStatus);
        }

        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>关于窗口里的仓库链接：用系统默认浏览器打开；失败不抛（无浏览器/被策略拦时静默）。</summary>
        public static void OpenUrl(string url)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception) { }
        }

        private void OnOwnRepoClick(object sender, MouseButtonEventArgs e)
        {
            OpenUrl(LnkOwnRepo.Text);
        }

        private void OnUpstreamRepoClick(object sender, MouseButtonEventArgs e)
        {
            OpenUrl(LnkUpstreamRepo.Text);
        }

        /// <summary>探针用：把窗口挪到屏幕外，不抢焦点也不闪。</summary>
        public void MoveOffscreen()
        {
            Left = -20000;
            Top = -20000;
        }

        /// <summary>探针用：量「完成」按钮位置与是否被压窄。</summary>
        public string GeometryReport()
        {
            var sb = new StringBuilder();
            sb.AppendLine("window = " + ActualWidth.ToString("F1") + " x " + ActualHeight.ToString("F1"));
            var done = Box(BtnDone, this);
            sb.AppendLine("done = [" + done.Left.ToString("F1") + ".." + done.Right.ToString("F1")
                          + "] / top=" + done.Top.ToString("F1"));
            bool inside = done.Left >= -0.5 && done.Right <= ActualWidth + 0.5
                          && done.Bottom <= ActualHeight + 0.5;

            double actual = BtnDone.ActualWidth;
            var margin = BtnDone.Margin;
            BtnDone.Margin = new Thickness(0);
            BtnDone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double need = BtnDone.DesiredSize.Width;
            BtnDone.Margin = margin;
            bool fits = actual + 0.5 >= need;
            sb.AppendLine("btn[" + BtnDone.Content + "] actual=" + actual.ToString("F1")
                          + " need=" + need.ToString("F1")
                          + " => " + (fits ? "OK" : "SQUEEZED"));
            sb.AppendLine("inside = " + (inside ? "OK" : "OVERFLOW"));
            return sb.ToString();
        }

        private static Rect Box(FrameworkElement e, UIElement root)
        {
            var p = e.TranslatePoint(new Point(0, 0), root);
            return new Rect(p.X, p.Y, e.ActualWidth, e.ActualHeight);
        }
    }
}
