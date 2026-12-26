using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HUDNote.Services;

namespace HUDNote.Views
{
    /// <summary>
    /// 「合并到其他游戏」目标选择窗（v3.5.0）：列出档案里带 exe 路径的其他游戏（排除源自己），
    /// 单选后点「下一步」确认目标，再由调用方弹出核对确认并执行 UsageStore.MergePath。
    /// 独立模态窗口而不是面板内嵌层：列表需要滚动，面板有「无滚动条」布局体检。
    /// </summary>
    public partial class MergeGameWindow : Window
    {
        private readonly List<GameMonthStat> _targets = new List<GameMonthStat>();
        private readonly List<Border> _rows = new List<Border>();
        private readonly ExeIconCache _icons = new ExeIconCache();
        private int _selected = -1;

        /// <summary>确认后选中的目标游戏；取消时为 null。</summary>
        public GameMonthStat Selected { get; private set; }

        private MergeGameWindow(IList<GameMonthStat> games, string sourceExe, string sourceName)
        {
            InitializeComponent();
            TxtHint.Text = UiText.F("L.MergeHint", sourceName ?? "");
            LoadGames(games, sourceExe);
        }

        /// <summary>打开目标选择窗；返回选中的目标游戏（取消或没有可选目标时返回 null）。</summary>
        public static GameMonthStat Pick(Window owner, IList<GameMonthStat> games, string sourceExe, string sourceName)
        {
            var w = new MergeGameWindow(games, sourceExe, sourceName);
            if (owner != null && owner.IsVisible) w.Owner = owner;
            else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            try { w.ShowDialog(); } catch (Exception) { }
            return w.Selected;
        }

        private void LoadGames(IList<GameMonthStat> games, string sourceExe)
        {
            GameList.Children.Clear();
            _targets.Clear();
            _rows.Clear();
            _selected = -1;
            string sourceKey = UsagePathMerge.PathKey(sourceExe);

            if (games != null)
            {
                for (int i = 0; i < games.Count; i++)
                {
                    GameMonthStat g = games[i];
                    if (g == null) continue;
                    string key = UsagePathMerge.PathKey(g.ExePath);
                    if (key.Length == 0) continue;          // 没有 exe 路径的按名记录不能当合并目标
                    if (string.Equals(key, sourceKey, StringComparison.Ordinal)) continue;   // 排除源自己
                    _targets.Add(g);
                }
            }

            for (int i = 0; i < _targets.Count; i++)
            {
                GameMonthStat g = _targets[i];
                var row = new Border
                {
                    MinHeight = 50,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 0, 4),
                    Padding = new Thickness(10, 6, 10, 6),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // 程序图标：取不到 exe 图标时回退首字徽章，与游戏档案列表同款
                FrameworkElement iconEl = _icons.VisualFor(g.ExePath, g.Name, false);
                Grid.SetColumn(iconEl, 0);
                grid.Children.Add(iconEl);

                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var name = new TextBlock
                {
                    Text = g.Name ?? "",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = g.Name ?? ""
                };
                name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                texts.Children.Add(name);
                var path = new TextBlock
                {
                    Text = g.ExePath ?? "",
                    FontSize = 10.5,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = g.ExePath ?? ""
                };
                path.SetResourceReference(TextBlock.ForegroundProperty, "TextHint");
                texts.Children.Add(path);
                Grid.SetColumn(texts, 1);
                grid.Children.Add(texts);

                var meta = new TextBlock
                {
                    Text = UsageCalendar.FormatDuration(g.DurationSec) + " · " + string.Format(UiText.T("L.CalendarRunsUnit"), g.Runs),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                meta.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                Grid.SetColumn(meta, 2);
                grid.Children.Add(meta);

                row.Child = grid;
                int idx = i;
                row.MouseLeftButtonUp += (s, e) => PickIndex(idx);
                _rows.Add(row);
                GameList.Children.Add(row);
            }

            bool any = _targets.Count > 0;
            TxtEmpty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            BtnConfirm.IsEnabled = false;
        }

        private void PickIndex(int idx)
        {
            if (idx < 0 || idx >= _rows.Count) return;
            _selected = idx;
            for (int k = 0; k < _rows.Count; k++)
            {
                Border row = _rows[k];
                if (k == idx)
                {
                    row.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                    row.SetResourceReference(Border.BorderBrushProperty, "SegBorderChecked");
                }
                else
                {
                    row.Background = Brushes.Transparent;
                    row.BorderBrush = Brushes.Transparent;
                }
            }
            BtnConfirm.IsEnabled = true;
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            if (_selected < 0 || _selected >= _targets.Count) return;
            Selected = _targets[_selected];
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Selected = null;
            Close();
        }

        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            try { DragMove(); } catch (Exception) { }
        }
    }
}
