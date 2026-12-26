using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HUDNote.Services
{
    /// <summary>
    /// 程序图标读取与首字徽章回退（游戏档案、合并目标窗共用）。
    /// 首次成功读到图标后缓存 ImageSource；文件不在或提取失败记入 miss，之后同路径不再碰磁盘。
    /// 一个实例一份缓存，都在 UI 线程使用。
    /// </summary>
    public sealed class ExeIconCache
    {
        private readonly Dictionary<string, ImageSource> _cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _miss = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>读 exe 的程序图标（28px 左右够用）；文件不在或提取失败返回 null，由调用方回退首字徽章。</summary>
        public ImageSource ImageFor(string exePath)
        {
            string p = (exePath ?? "").Trim().Trim('"');
            if (p.Length == 0) return null;
            ImageSource cached;
            if (_cache.TryGetValue(p, out cached)) return cached;
            if (_miss.Contains(p)) return null;
            try
            {
                if (!File.Exists(p)) { _miss.Add(p); return null; }
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(p))
                {
                    if (ico == null) { _miss.Add(p); return null; }
                    using (var bmp = ico.ToBitmap())
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = new MemoryStream(ms.ToArray());
                        bi.EndInit();
                        bi.Freeze();
                        _cache[p] = bi;
                        return bi;
                    }
                }
            }
            catch (Exception) { _miss.Add(p); return null; }
        }

        /// <summary>首字徽章：名称首个字母或数字取大写，其余回落 •；空名用 ?。</summary>
        public static string BadgeLetter(string name)
        {
            string s = (name ?? "").Trim();
            if (s.Length == 0) return "?";
            return char.IsLetterOrDigit(s[0]) ? char.ToUpperInvariant(s[0]).ToString() : "•";
        }

        /// <summary>
        /// 图标控件：取到 exe 图标给 28px 图，否则回退 26px 首字徽章。
        /// selected 只影响徽章底色（选中行背景偏深时换 CardBg），图标本身不随选中变化。
        /// </summary>
        public FrameworkElement VisualFor(string exePath, string name, bool selected)
        {
            ImageSource icon = ImageFor(exePath);
            if (icon != null)
            {
                var img = new Image
                {
                    Source = icon,
                    Width = 28,
                    Height = 28,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }

            var badge = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.SetResourceReference(Border.BackgroundProperty, selected ? "CardBg" : "SegBg");
            badge.SetResourceReference(Border.BorderBrushProperty, "SegBorder");
            var bt = new TextBlock
            {
                Text = BadgeLetter(name),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            bt.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
            badge.Child = bt;
            return badge;
        }
    }
}
