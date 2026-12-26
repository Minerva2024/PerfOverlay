using System;
using System.Windows;
using System.Windows.Input;
using HUDNote.Services;

namespace HUDNote.Views
{
    /// <summary>
    /// 「抓取日志」的界面收尾：等光标 + 调 <see cref="FeedbackPack.Create"/> + 结果弹窗。
    /// 关于窗口与托盘菜单共用这一处，保证提示文案和打开文件夹的行为一致。
    /// </summary>
    public static class FeedbackUi
    {
        /// <summary>生成反馈包并提示结果。<paramref name="owner"/> 可为 null（托盘菜单触发时）。</summary>
        public static void Grab(Window owner, string runtimeStatus)
        {
            var prevCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            FeedbackPackResult r;
            try
            {
                r = FeedbackPack.Create(runtimeStatus);
            }
            catch (Exception ex)
            {
                r = new FeedbackPackResult { Success = false, Error = ex.Message };
            }
            finally
            {
                Mouse.OverrideCursor = prevCursor;
            }

            string title = UiText.T("L.AppTitle");
            if (!r.Success)
            {
                string err = UiText.F("L.FeedbackFailed", r.Error ?? "");
                if (owner != null) MessageBox.Show(owner, err, title, MessageBoxButton.OK, MessageBoxImage.Error);
                else MessageBox.Show(err, title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string text = UiText.F("L.FeedbackDone", r.ZipPath, r.FileCount, Math.Max(1, r.TotalBytes / 1024));
            if (r.Fallback) text += "\n" + UiText.F("L.FeedbackFallback", r.Dir);
            text += "\n\n" + UiText.T("L.FeedbackOpenAsk");

            MessageBoxResult res = owner != null
                ? MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Information)
                : MessageBox.Show(text, title, MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (res == MessageBoxResult.Yes) RevealInExplorer(r.ZipPath);
        }

        /// <summary>打开资源管理器并选中刚生成的反馈包；失败静默（不影响已生成的文件）。</summary>
        private static void RevealInExplorer(string path)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + path + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception) { }
        }
    }
}
