using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HUDNote.Services;

namespace HUDNote.Views
{
    public partial class SettingsWindow : Window
    {
        private AppSettings _s = new AppSettings();
        // 必须是 true：XAML 解析期 SldOpacity 设 Maximum 就会触发 ValueChanged，
        // 那一刻其它控件还没构造出来，Collect() 必然 NRE。
        private bool _loading = true;
        private bool _allowClose;
        /// <summary>浮窗此刻是否可见。托盘开关的可用性由它决定（互斥约束）。
        /// 默认 true：面板被单独构造（探针、配图）时不能一上来就是灰的。</summary>
        private bool _overlayVisible = true;
        /// <summary>采集端引用，只用来查 CT 状态和装完驱动后重新探测。</summary>
        private MonitorHost _host;
        /// <summary>配图模式：状态行与按钮改成固定值，避免截图带上本机真实状态。</summary>
        private bool _shotMode;
        /// <summary>面板开着时每秒刷新一次采集状态：恢复过程是动态的，静态文字等于没提示。</summary>
        private DispatcherTimer _statusTimer;

        /// <summary>
        /// 横/竖排按钮的当前形态。按钮的两段文字是靠颜色表达的（当前 = 强调色），
        /// 控件本身没有「选中」这个概念，所以状态存在这里，Bind / Collect 都读它。
        /// </summary>
        private bool _layoutColumn;

        // ---- v1.2.0：显示项模块（整块拖动 + 名称气泡）----
        // 模块只建一次，之后靠调整 MetricHost.Children 的顺序来重排。
        // UniformGrid 是行优先排布，但用户要的列优先顺序（左列 0..4，右列 5..9），
        // 所以 Children 里按「左0 右5 左1 右6 …」交错添加，视觉列才是正确顺序。
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Grid> _modules =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Grid>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Border> _bubbles =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Border>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBlock> _bubbleLabels =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBlock>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBox> _nameEdits =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBox>();
        // 每个 key 的改名窗边框。不再用独立 Popup 窗口 —— 那个是独立 Win32 窗口，
        // 圆角外会露黑底（四角黑块）。改为打开时把边框挂进窗口内嵌浮层 NamePopupShell。
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Border> _namePopups =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Border>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.FrameworkElement> _nameAnchors =
            new System.Collections.Generic.Dictionary<string, System.Windows.FrameworkElement>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Button> _nameSaveButtons =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Button>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Button> _nameResetButtons =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Button>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Button> _nameCancelButtons =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Button>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBlock> _nameTitles =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBlock>();
        // 模块里的「监控项本体」。FT / CT 那两格外面套着 StackPanel（ⓘ / 感叹号），
        // 断言要找的是里面那枚 CheckBox，所以按 key 存一份原始单元。
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.FrameworkElement> _units =
            new System.Collections.Generic.Dictionary<string, System.Windows.FrameworkElement>();
        private bool _modulesReady;

        // ---- v2.4.0：四分组容器 / 分组标题 / 逐项「名称」小开关 ----
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Primitives.UniformGrid> _groupHosts =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Primitives.UniformGrid>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBlock> _groupHeaderLabels =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.TextBlock>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.Border> _groupPills =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.Border>();
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.CheckBox> _labelToggles =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.CheckBox>();
        // v2.4.5：组名右侧的小开关（勾选 = 浮窗上显示该组组名）
        private readonly System.Collections.Generic.Dictionary<string, System.Windows.Controls.CheckBox> _groupToggles =
            new System.Collections.Generic.Dictionary<string, System.Windows.Controls.CheckBox>();
        /// <summary>当前拖动所在的分组容器（UniformGrid）：拖动/落点/重排都只在这一个容器里算。</summary>
        private System.Windows.Controls.Primitives.UniformGrid _dragHost;
        private System.Windows.Point _dragOrigin;      // 按下时的鼠标位置（MetricHost 坐标）
        private string _dragKey;
        private bool _dragArmed;
        private string _clickKey;                     // 按住气泡但没拖动 → 抬手时弹改名小窗
        private System.Windows.DependencyObject _dragSource;
        private System.Windows.Controls.CheckBox _dragCheckbox;
        private bool _dragging;
        private System.Windows.Point _grabOffset;     // 鼠标在模块内的相对位置
        private System.Windows.Point _dragGhost;      // 被拖模块当前想要落到的左上点
        private System.Windows.Point _dragLayoutTopLeft;
        private System.Windows.Media.TranslateTransform _dragTransform;
        private System.Collections.Generic.List<string> _previewOrder;
        private int _dragTarget = -1;
        private bool _committing;

        // 状态点三色。缓存成静态画刷：每秒 new 一个 SolidColorBrush 是白扔 GC。
        private static readonly Brush StatusOk = Frozen(Color.FromRgb(0x2C, 0xBF, 0x6E));
        private static readonly Brush StatusWarn = Frozen(Color.FromRgb(0xF5, 0xA6, 0x23));
        private static readonly Brush StatusBad = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D));

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public event EventHandler<AppSettings> SettingsChanged;
        /// <summary>0=左上 1=中上 2=右上。参数是选中的档位。</summary>
        public event EventHandler<int> PositionPicked;
        /// <summary>参数是目标屏幕序号（0 基）。</summary>
        public event EventHandler<int> ScreenPicked;
        public event EventHandler ExitRequested;

        public SettingsWindow()
        {
            InitializeComponent();

            // 标题栏上的产品名后面挂版本号：出问题时一眼知道在跑哪一版
            RefreshProductTag();

            // logo 要按当前有效主题取深浅两套；构造期 DPI 还不可靠，Loaded 时再校准一次
            ApplyLogo();
            Loaded += (s, a) =>
            {
                ApplyLogo();
                InitResizableBounds();
            };

            // 采集状态是活的：自动恢复会在后台把「恢复中 → 采集中」走一遍，
            // 面板必须自己跟着变，否则用户盯着一个「采集中」看不出程序到底有没有在救。
            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _statusTimer.Tick += (s, a) =>
            {
                if (!IsVisible) { _statusTimer.Stop(); return; }
                UpdateFrameStatus(_host);
            };
            IsVisibleChanged += (s, a) =>
            {
                if (IsVisible) _statusTimer.Start();
                else _statusTimer.Stop();
            };

            // 改名窗是内嵌浮层，点气泡外/浮层外都要关。浮层自身的空白由 OnNamePopupLayerDown 处理；
            // 这里管窗口其余区域。点气泡本身不关（要走 MouseUp 的打开逻辑），点窗内不关。
            PreviewMouseDown += (s, e) =>
            {
                if (NamePopupLayer.Visibility != Visibility.Visible) return;
                var src = e.OriginalSource as System.Windows.DependencyObject;
                if (src != null)
                {
                    foreach (var kv in _bubbles) if (IsInside(src, kv.Value)) return;
                    if (IsInside(src, NamePopupShell)) return;
                }
                CloseNamePopup(_activeNameKey);
            };

            // 拖动用窗口级鼠标事件统一收口：抓到模块后鼠标可能移出模块甚至移出面板，
            // 挂在单个 Grid 上会丢 MouseMove，表现为「拖到一半卡住」。
            PreviewMouseMove += OnMetricDragMove;
            PreviewMouseLeftButtonUp += OnMetricDragUp;

            // 显示项模块只搭一次骨架；顺序与名称每次 Bind 时再刷。
            InitMetricModules();
            RebuildMetricOrder();

            // 玻璃试验版：只换「有实体底」的面板外观，不碰任何设置逻辑。
            // 原版 / 自检探针里 GlassUi.Enabled=false，这段完全空转，几何与对比度零回归。
            if (GlassUi.Enabled)
            {
                // 程序化高斯模糊光晕背景：一次生成、尺寸变化时重画。
                // 它是窗口自己的内容（离屏 render 的位图），因此随窗口移动天然跟随，
                // 不再抓屏、不再有「背景定格成截图」的问题，也没有高频抓屏的闪烁。
                Loaded += (s, a) =>
                {
                    GlassUi.SettleVisible(ContentRoot);
                    ApplyGlassChrome();
                    RefreshFrost();
                };
                SizeChanged += (s, a) => { ApplyGlassRoundOnly(); RefreshFrost(); };
            }
        }

        // ---------------- 玻璃试验版：面板 ----------------

        /// <summary>
        /// 按当前窗口尺寸生成高斯模糊光晕底图。只在尺寸变化时重画，
        /// 不抓屏、不透视桌面 —— 背景是抽象柔光，属于窗口内容，移动时自然跟随。
        /// </summary>
        private void RefreshFrost()
        {
            if (!GlassUi.Enabled) return;
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) { w = Width; h = 620; }
            var brush = GlassUi.CreateAuroraBrush(w, h);
            if (brush != null)
                Background = brush;
            else if (!(Background is ImageBrush))
                Background = new SolidColorBrush(GlassUi.GlassFill());
        }

        private bool _glassChromeApplied;

        /// <summary>
        /// 把面板内的实体块换成玻璃质感：四张卡片套 GlassCard，
        /// 标题栏底色改半透明 —— 让窗口背景那层高斯模糊光晕透上来。
        /// 只做一次（样式是 DynamicResource，切主题会自己跟随，不必重设）。
        /// </summary>
        private void ApplyGlassChrome()
        {
            if (_glassChromeApplied) return;
            _glassChromeApplied = true;
            try
            {
                var cardStyle = TryFindResource("GlassCard") as Style;
                if (cardStyle != null)
                {
                    CardDisplay.Style = cardStyle;
                    CardAppearance.Style = cardStyle;
                    CardBehavior.Style = cardStyle;
                    CardFrame.Style = cardStyle;
                }
                // 标题栏换半透明玻璃色，光晕从底下透上来
                var glassFill = TryFindResource("GlassCardFill") as Brush;
                if (glassFill != null) TitleBarRoot.Background = glassFill;

                // 主按钮换玻璃按钮：遍历可视树，把用 PrimaryButton 的 Button 换掉。
                // 用 Style key 比对（TryFindResource 取原样式），覆盖 XAML 里的两个主按钮
                // 以及代码动态创建的改名窗按钮。
                var oldStyle = TryFindResource("PrimaryButton") as Style;
                var glassStyle = TryFindResource("GlassPrimaryButton") as Style;
                if (oldStyle != null && glassStyle != null)
                    SwapButtonStyle(this, oldStyle, glassStyle);
            }
            catch (Exception) { }
        }

        private static void SwapButtonStyle(DependencyObject root, Style from, Style to)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var btn = child as System.Windows.Controls.Button;
                if (btn != null && ReferenceEquals(btn.Style, from)) btn.Style = to;
                SwapButtonStyle(child, from, to);
            }
        }

        private void ApplyGlassToPanel()
        {
            RefreshFrost();
            ApplyGlassRoundOnly();
        }

        private void ApplyGlassRoundOnly()
        {
            if (!GlassUi.Enabled) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) GlassUi.ApplyRoundRegion(hwnd, 14);
        }

        /// <summary>主题切换后由 App 调用：换主题要重画光晕底图的配色（ImageBrush 不吃 DynamicResource）。</summary>
        public void RefreshGlassTheme()
        {
            if (!GlassUi.Enabled) return;
            ApplyGlassToPanel();
        }

        // ==================================================================
        // 显示项模块：整块可拖 / 名称气泡点开小窗改
        //
        // 为什么不重建 CheckBox：它们带着 OnAnyOptionChanged、ToolTip、语言资源，
        // 在 XAML 里写一份就够了。这里只做「搬运 + 包装」。
        // 上一版的三横线手柄又丑又拖不动，这次直接去掉 —— 按住名称气泡就能拖，
        // 同一位置轻点（位移 < 5 DIP）则弹改名小窗，靠位移阈值区分点击与拖动。
        // ==================================================================

        private static bool IsInside(System.Windows.DependencyObject node, System.Windows.DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        private static bool IsCheckBox(System.Windows.DependencyObject node)
        {
            while (node != null)
            {
                if (node is System.Windows.Controls.CheckBox) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }

        private void InitMetricModules()
        {
            if (_modulesReady) return;
            _modulesReady = true;

            // key → 原始单元。fps / ft / gen 外面套着 StackPanel（CheckBox + ⓘ 说明），
            // 这里把 CheckBox 和 ⓘ 拆开：开关只占固定 40 宽的列，ⓘ 放进固定 18 宽的提示列，
            // 剩下的宽度全部给名称列，所有行的开关、名称、ⓘ、眼睛才能在各自的竖线上对齐。
            var units = new System.Collections.Generic.Dictionary<string, System.Windows.FrameworkElement>();
            units["fps"] = ChkFps.Parent as System.Windows.FrameworkElement;
            units["low"] = ChkLow;
            units["ft"] = ChkFrameTime.Parent as System.Windows.FrameworkElement;
            units["cpu"] = ChkCpu;
            units["mem"] = ChkMem;
            units["vram"] = ChkVram;
            units["gpu"] = ChkGpu;
            units["ct"] = ChkCpuTemp;
            units["gt"] = ChkGpuTemp;
            units["clock"] = ChkClock;
            units["uptime"] = ChkUptime;
            units["gen"] = ChkGenFps.Parent as System.Windows.FrameworkElement;
            units["cpup"] = ChkCpuPower;
            units["gpup"] = ChkGpuPower;

            // 温度感叹号是分组标题行里的按钮，先从池子的 StackPanel 上摘下来。
            var warnHost = BtnTempWarn.Parent as System.Windows.Controls.Panel;
            if (warnHost != null) warnHost.Children.Remove(BtnTempWarn);

            var checkBoxes = new System.Collections.Generic.Dictionary<string, System.Windows.Controls.CheckBox>();
            var infoTips = new System.Collections.Generic.Dictionary<string, System.Windows.FrameworkElement>();

            foreach (var kv in units)
            {
                string key = kv.Key;
                var unit = kv.Value;
                if (unit == null) continue;

                var cb = unit as System.Windows.Controls.CheckBox;
                System.Windows.FrameworkElement info = null;
                if (cb == null)
                {
                    cb = FindChild<System.Windows.Controls.CheckBox>(unit);
                    var panel = unit as System.Windows.Controls.Panel;
                    if (panel != null)
                    {
                        foreach (System.Windows.UIElement child in panel.Children)
                        {
                            var b = child as System.Windows.Controls.Border;
                            if (b != null && !ReferenceEquals(b, cb)) { info = b; break; }
                        }
                    }
                }
                if (cb == null) continue;

                var cbParent = cb.Parent as System.Windows.Controls.Panel;
                if (cbParent != null) cbParent.Children.Remove(cb);
                if (info != null)
                {
                    var infoParent = info.Parent as System.Windows.Controls.Panel;
                    if (infoParent != null) infoParent.Children.Remove(info);
                }

                cb.Content = null;                 // 名称只显示一次（在名称气泡里），开关只留滑轨
                cb.Width = 40;
                cb.Margin = new Thickness(0);
                cb.HorizontalAlignment = HorizontalAlignment.Left;
                cb.VerticalAlignment = VerticalAlignment.Center;

                checkBoxes[key] = cb;
                if (info != null) infoTips[key] = info;
            }
            MetricPool.Children.Clear();

            foreach (var kv in checkBoxes)
            {
                string key = kv.Key;
                var cb = kv.Value;
                System.Windows.FrameworkElement info;
                infoTips.TryGetValue(key, out info);

                // 四列固定：开关(40+6 隙) | 名称(*) | 提示(18) | 眼睛(18)。同一列里四个控件的
                // 左缘/右缘由 Grid 列宽统一决定，横平竖直，不会随名字长短左右漂移。
                var grid = new System.Windows.Controls.Grid
                {
                    Margin = new Thickness(0, 0, 7, 10),
                    Tag = key
                };
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(46) });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(18) });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(18) });

                System.Windows.Controls.Grid.SetColumn(cb, 0);
                grid.Children.Add(cb);

                // 名称：唯一一处显示；左对齐、超长省略号；点击改名，按住整行空白/名称可拖动。
                var label = new System.Windows.Controls.TextBlock
                {
                    FontSize = 13,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Text = _s.DisplayName(key)
                };
                label.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextPrimary");

                var bubble = new System.Windows.Controls.Border
                {
                    Style = TryFindResource("NameBubble") as Style,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    ToolTip = UiText.T("L.MetricNameTip"),
                    Child = label
                };
                System.Windows.Controls.Grid.SetColumn(bubble, 1);
                grid.Children.Add(bubble);

                if (info != null)
                {
                    info.HorizontalAlignment = HorizontalAlignment.Center;
                    info.VerticalAlignment = VerticalAlignment.Center;
                    info.Margin = new Thickness(0);
                    System.Windows.Controls.Grid.SetColumn(info, 2);
                    grid.Children.Add(info);
                }

                // 名称前缀小开关（v2.4.5 眼睛版）：睁开 = 显示该项前缀，划斜线 = 只显示数值。
                var toggle = new System.Windows.Controls.CheckBox
                {
                    Style = TryFindResource("MiniToggle") as Style,
                    Tag = key,
                    IsChecked = !_s.IsLabelHidden(key),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0)
                };
                toggle.Checked += OnLabelToggleChanged;
                toggle.Unchecked += OnLabelToggleChanged;
                System.Windows.Controls.Grid.SetColumn(toggle, 3);
                grid.Children.Add(toggle);
                _labelToggles[key] = toggle;

                _modules[key] = grid;
                _bubbles[key] = bubble;
                _bubbleLabels[key] = label;
                _units[key] = cb;

                BuildNamePopup(key, bubble);

                grid.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    if (_dragging) return;
                    var src = e.OriginalSource as System.Windows.DependencyObject;
                    if (IsOnSwitchTrack(src)) return;
                    if (IsInside(src, toggle)) return;
                    if (info != null && IsInside(src, info)) return;
                    if (IsInside(src, BtnTempWarn)) return;
                    _dragKey = key;
                    _dragSource = src;
                    _dragCheckbox = FindAncestor<System.Windows.Controls.CheckBox>(src);
                    _dragHost = _groupHosts[AppSettings.GroupOf(key)];
                    _dragOrigin = e.GetPosition(_dragHost);
                    _clickKey = IsInside(src, bubble) ? key : null;
                    _dragArmed = true;
                };
            }

            BuildGroupSections();
        }

        /// <summary>
        /// 四个固定分组小节（v2.4.0）：组名胶囊（点击改名）+ 细线 + 两列项模块容器。
        /// 组顺序固定为 帧数 → CPU → GPU → 其他，不可拖动换组；组内项仍可拖动排序。
        /// </summary>
        private void BuildGroupSections()
        {
            MetricHost.Children.Clear();
            _groupHosts.Clear();
            _groupHeaderLabels.Clear();
            _groupPills.Clear();
            _groupToggles.Clear();

            foreach (string g in AppSettings.GroupKeys)
            {
                var section = new System.Windows.Controls.StackPanel
                {
                    Margin = new System.Windows.Thickness(0, 0, 0, 6),
                    Tag = "gsec:" + g
                };

                var row = new System.Windows.Controls.Grid
                {
                    // 右缘与项模块同样留 7 DIP：组名行的眼睛才能和右列项的眼睛落在同一条竖线上。
                    Margin = new System.Windows.Thickness(0, 0, 7, 4),
                    Tag = "ghead:" + g
                };
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(1, System.Windows.GridUnitType.Star) });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });

                var label = new System.Windows.Controls.TextBlock
                {
                    Text = _s.GroupDisplayName(g),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center
                };
                label.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextSecondary");

                var pill = new System.Windows.Controls.Border
                {
                    CornerRadius = new System.Windows.CornerRadius(8),
                    Padding = new System.Windows.Thickness(8, 2, 8, 2),
                    BorderThickness = new System.Windows.Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = UiText.T("L.GroupRenameTip"),
                    Child = label,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left
                };
                pill.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SegBg");
                pill.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "SegBorder");
                string popupKey = "grp:" + g;
                pill.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    e.Handled = true;
                    OpenNamePopup(popupKey);
                };
                BuildNamePopup(popupKey, pill);
                System.Windows.Controls.Grid.SetColumn(pill, 0);
                row.Children.Add(pill);

                // CPU 温度缺驱动/缺权限时的感叹号挂在 CPU 分组标题行里（v2.4.0）：
                // 模块行多了「名称」小开关后放不下，挂在组头既不挤项名又仍然一眼关联到 CPU 组。
                if (g == "cpu")
                {
                    BtnTempWarn.HorizontalAlignment = HorizontalAlignment.Left;
                    BtnTempWarn.VerticalAlignment = System.Windows.VerticalAlignment.Center;
                    BtnTempWarn.Margin = new System.Windows.Thickness(3, 0, 0, 0);
                    System.Windows.Controls.Grid.SetColumn(BtnTempWarn, 1);
                    row.Children.Add(BtnTempWarn);
                }

                var line = new System.Windows.Controls.Border
                {
                    Height = 1,
                    Margin = new System.Windows.Thickness(6, 0, 6, 0),
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Opacity = 0.55
                };
                line.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SegBorder");
                System.Windows.Controls.Grid.SetColumn(line, 2);
                row.Children.Add(line);

                // v2.4.5：组名右侧无字小开关，控制该组组名是否在浮窗显示（组内各项不受影响）。
                var groupToggle = new System.Windows.Controls.CheckBox
                {
                    Style = TryFindResource("MiniToggle") as Style,
                    Tag = g,
                    IsChecked = !_s.IsGroupLabelHidden(g),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Margin = new System.Windows.Thickness(0),
                    ToolTip = UiText.T("L.GroupShowLabelTip")
                };
                groupToggle.Checked += OnGroupLabelToggleChanged;
                groupToggle.Unchecked += OnGroupLabelToggleChanged;
                System.Windows.Controls.Grid.SetColumn(groupToggle, 3);
                row.Children.Add(groupToggle);
                _groupToggles[g] = groupToggle;

                section.Children.Add(row);

                var host = new System.Windows.Controls.Primitives.UniformGrid
                {
                    Columns = 2,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center,
                    Tag = "ghost:" + g
                };
                section.Children.Add(host);
                MetricHost.Children.Add(section);

                _groupHosts[g] = host;
                _groupHeaderLabels[g] = label;
                _groupPills[g] = pill;
            }
        }

        // ------------------------------------------------------------------
        // 实时挤压式拖动
        //
        // 旧做法：5 DIP 阈值 → DoDragDrop → 松手才重排。既只有气泡能起手，
        // 中间又没有任何反馈，手感很僵。现在：按下即记起点，超过 3 DIP 进入拖动，
        // 被拖模块跟着鼠标走，其余模块被「挤开」并滑到新位置，松手落位。
        // ------------------------------------------------------------------

        private static T FindAncestor<T>(System.Windows.DependencyObject node) where T : System.Windows.DependencyObject
        {
            while (node != null)
            {
                var t = node as T;
                if (t != null) return t;
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        /// <summary>开关轨道（40×22 那块）与滑块要能正常点击，不能当把手。</summary>
        private static bool IsOnSwitchTrack(System.Windows.DependencyObject node)
        {
            var cb = FindAncestor<System.Windows.Controls.CheckBox>(node);
            if (cb == null || cb.Template == null) return false;
            var track = cb.Template.FindName("Track", cb) as System.Windows.FrameworkElement;
            var knob = cb.Template.FindName("Knob", cb) as System.Windows.FrameworkElement;
            return (track != null && IsInside(node, track)) || (knob != null && IsInside(node, knob));
        }

        // ------------------------------------------------------------------
        // 真实拖动留痕（--drag-live 专用；正常运行 DragTracePath 为 null，零开销）
        //
        // 前三轮都是在离屏探针里「喂坐标」，探针里一切自洽，真实窗口里却错位 ——
        // 说明分歧发生在探针与真实输入之间（GetPosition 的坐标空间、DPI、格子尺寸、
        // 动画中途的实际布局）。所以这里只记录、不判定，让真实鼠标跑一遍再定案。
        // ------------------------------------------------------------------
        public static string DragTracePath;

        private static void DragLog(string line)
        {
            if (DragTracePath == null) return;
            try { System.IO.File.AppendAllText(DragTracePath, line + Environment.NewLine); }
            catch (Exception) { }
        }

        public static void DragTraceStatic(string line) { DragLog(line); }

        /// <summary>把每个分组容器与模块的 DIP 矩形与屏幕坐标写进日志，供外部真鼠标定位。</summary>
        public void DragLogGeometry(string stage)
        {
            if (DragTracePath == null) return;
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            foreach (var gh in _groupHosts)
            {
                string group = gh.Key;
                var host = gh.Value;
                var hs = host.PointToScreen(new System.Windows.Point(0, 0));
                DragLog(string.Format(
                    "[{0}] group={1} dip={2:0.0}x{3:0.0} screenTL=({4:0},{5:0}) dpi={6:0.00}x{7:0.00} n={8} cell={9:0.0}x{10:0.0}",
                    stage, group, host.ActualWidth, host.ActualHeight, hs.X, hs.Y,
                    dpi.DpiScaleX, dpi.DpiScaleY, host.Children.Count,
                    host.ActualWidth / 2.0,
                    host.ActualHeight / MetricRows(host.Children.Count)));
                foreach (var kv in _modules)
                {
                    if (AppSettings.GroupOf(kv.Key) != group) continue;
                    var fe = kv.Value;
                    var tl = fe.TranslatePoint(new System.Windows.Point(0, 0), host);
                    var sc = fe.PointToScreen(new System.Windows.Point(0, 0));
                    DragLog(string.Format("  mod {0,-5} dip=({1:0.0},{2:0.0}) {3:0.0}x{4:0.0} screen=({5:0},{6:0})",
                        kv.Key, tl.X, tl.Y, fe.ActualWidth, fe.ActualHeight, sc.X, sc.Y));
                }
            }
        }

        private void OnMetricDragMove(object sender, MouseEventArgs e)
        {
            if (!_dragArmed || _dragKey == null || _dragHost == null) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                // 抬起事件可能被更里层的控件吃掉（开关、气泡、改名浮层都会各管一段），
                // 一旦漏收，拖动就会停在「已排好序但没落地」的半截状态。这里兜底：
                // 还在拖就按预览顺序落地，别让整段拖动白做。
                if (_dragging) CommitDrag("move");
                else CancelDrag();
                return;
            }

            var p = e.GetPosition(_dragHost);
            if (DragTracePath != null)
            {
                var inWin = e.GetPosition(this);
                DragLog(string.Format("[move] key={0} ptr=({1:0.0},{2:0.0}) win=({3:0.0},{4:0.0}) dragging={5} target={6}",
                    _dragKey, p.X, p.Y, inWin.X, inWin.Y, _dragging, _dragTarget));
            }
            if (!_dragging)
            {
                // 3 DIP 就够：鼠标按下时的轻微抖动不该触发拖动，但也不该让用户觉得「拽不动」。
                if (Math.Abs(p.X - _dragOrigin.X) < 3 && Math.Abs(p.Y - _dragOrigin.Y) < 3) return;
                BeginDrag(p);
            }

            _dragGhost = new System.Windows.Point(p.X - _grabOffset.X, p.Y - _grabOffset.Y);
            MoveGhost();

            // 落点按**指针所在的格子**算，与用户看到的画面同一锚点。
            // 前两版分别用指针+错误修正、格心推导，都会出现「没碰到就动 / 错位」。
            int target = MetricDropIndexByPointer(p);
            if (target == _dragTarget) return;
            _dragTarget = target;
            _previewOrder = Reordered(_previewOrder, _dragKey, target);
            SetPreviewOrder(_previewOrder);
            if (DragTracePath != null)
            {
                DragLog(string.Format("[swap] ptr=({0:0.0},{1:0.0}) -> target={2} order=[{3}]",
                    p.X, p.Y, target, string.Join(",", _previewOrder)));
            }
        }

        private void BeginDrag(System.Windows.Point p, bool capture = true)
        {
            var src = _modules[_dragKey];
            _dragging = true;
            _clickKey = null;
            // 起手顺序取**面板当前显示的顺序**，不取配置里的 ItemOrder。
            // 两者一旦不同步（任何一次没落地成功的拖动都会造成这种局面），
            // 用配置重建就会在第一次换位时把整块面板弹回配置的顺序 —— 用户看到的是
            // 「我一拖，别的项全跳回原位」。面板是用户眼前的真相，以它为准。
            _previewOrder = HostLogicalOrder(_dragHost);
            if (_previewOrder.Count == 0) _previewOrder = _s.OrderedKeysInGroup(AppSettings.GroupOf(_dragKey));
            _dragTarget = _previewOrder.IndexOf(_dragKey);

            _dragLayoutTopLeft = src.TranslatePoint(new System.Windows.Point(0, 0), _dragHost);
            _grabOffset = new System.Windows.Point(_dragOrigin.X - _dragLayoutTopLeft.X,
                                                   _dragOrigin.Y - _dragLayoutTopLeft.Y);
            _dragGhost = new System.Windows.Point(p.X - _grabOffset.X, p.Y - _grabOffset.Y);

            if (DragTracePath != null)
            {
                DragLog(string.Format(
                    "[begin] key={0} origin=({1:0.0},{2:0.0}) layoutTL=({3:0.0},{4:0.0}) grab=({5:0.0},{6:0.0}) idx={7} order=[{8}]",
                    _dragKey, _dragOrigin.X, _dragOrigin.Y, _dragLayoutTopLeft.X, _dragLayoutTopLeft.Y,
                    _grabOffset.X, _grabOffset.Y, _dragTarget, string.Join(",", _previewOrder)));
                DragLogGeometry("begin");
            }

            _dragTransform = new System.Windows.Media.TranslateTransform();
            src.RenderTransform = _dragTransform;
            System.Windows.Controls.Panel.SetZIndex(src, 50);
            src.Opacity = 0.92;
            // 捕获在宿主上而不是被拖模块上：重排会 Clear/Add 子元素，
            // 捕获落在子项上会随移除一起丢掉，拖到一半就收不到 MouseMove。
            if (capture && _dragHost != null) Mouse.Capture(_dragHost, CaptureMode.Element);
        }

        private void MoveGhost()
        {
            if (_dragTransform == null || _dragKey == null) return;
            System.Windows.Controls.Grid src;
            if (!_modules.TryGetValue(_dragKey, out src)) return;
            _dragTransform.X = _dragGhost.X - _dragLayoutTopLeft.X;
            _dragTransform.Y = _dragGhost.Y - _dragLayoutTopLeft.Y;
        }

        /// <summary>
        /// 把预览顺序落地并清干净拖动状态。
        ///
        /// 顺序：**先落地，再复位视觉**。落地是这次拖动的全部意义，后面几步纯属收尾，
        /// 任何一步抛异常都不该把顺序吞掉 —— v1.2.0 就是死在收尾那句
        /// <c>IsPressedProperty</c> 上（只读 DP，外部 SetValue 必抛），结果异常发生在
        /// <c>SetOrder</c> 之前：不落盘、不重建、拖动状态不清，用户看到的就是
        /// 「抓一下松开，别的项乱动，顺序还不生效」，而面板里那句判定怎么改都没用。
        /// </summary>
        private void CommitDrag(string why)
        {
            // 重入保护：下面释放捕获会重入输入处理，排队的 MouseMove 会立刻回进
            // OnMetricDragMove，看到按键已松又调一次 CommitDrag —— 同一次拖动会落地两遍、
            // 重建两遍面板（视觉上闪一下）。
            if (_committing || !_dragging || _dragKey == null) return;
            _committing = true;
            try
            {
                var order = _previewOrder;
                string key = _dragKey;
                var box = _dragCheckbox;

                // 先落地：把本组的新顺序合并回全局 ItemOrder（组间顺序固定，只改组内相对顺序）
                _s.SetOrder(MergeGroupOrder(AppSettings.GroupOf(key), order));
                DragLog(string.Format("[commit:{0}] order=[{1}]", why, string.Join(",", _s.OrderedKeys())));

                // IsPressed 是注册时带 DependencyPropertyKey 的只读属性，外部 SetValue 必抛
                // InvalidOperationException（v1.2.0 就是死在这行，而且异常发生在 SetOrder 之前）。
                // 合法复位：让它自己走一遍「捕获丢失」—— ButtonBase.OnLostMouseCapture 会把它置回 false。
                try
                {
                    if (box != null && box.IsPressed)
                    {
                        box.CaptureMouse();
                        box.ReleaseMouseCapture();
                    }
                }
                catch (Exception) { }

                try
                {
                    System.Windows.Controls.Grid src;
                    if (_modules.TryGetValue(key, out src))
                    {
                        src.RenderTransform = null;
                        src.Opacity = 1.0;
                        System.Windows.Controls.Panel.SetZIndex(src, 0);
                    }
                }
                catch (Exception) { }

                // 捕获的释放交给 CancelDrag：这里再放一次会让输入处理重入。
                CancelDrag();
                RebuildMetricOrder();
                Emit();
            }
            finally { _committing = false; }
        }

        private void OnMetricDragUp(object sender, MouseButtonEventArgs e)
        {
            if (DragTracePath != null)
                DragLog(string.Format("[up] dragging={0} armed={1} key={2} box={3} pressed={4}",
                    _dragging, _dragArmed, _dragKey, _dragCheckbox == null ? "-" : "y",
                    _dragCheckbox == null ? "-" : _dragCheckbox.IsPressed.ToString()));
            if (!_dragging)
            {
                if (_dragArmed)
                {
                    string click = _clickKey;
                    CancelDrag();
                    if (click != null) OpenNamePopup(click);
                }
                return;
            }

            // 从 CheckBox 文字区起手拖完，必须吃掉这次 MouseUp，否则开关被顺手切换。
            e.Handled = true;
            CommitDrag("up");
        }

        private void CancelDrag()
        {
            if (_dragging && _dragKey != null)
            {
                System.Windows.Controls.Grid src;
                if (_modules.TryGetValue(_dragKey, out src))
                {
                    src.RenderTransform = null;
                    src.Opacity = 1.0;
                    System.Windows.Controls.Panel.SetZIndex(src, 0);
                }
                if (Mouse.Captured == _dragHost) Mouse.Capture(null);
            }
            _dragging = false;
            _dragArmed = false;
            _dragKey = null;
            _dragHost = null;
            _dragSource = null;
            _dragCheckbox = null;
            _clickKey = null;
            _previewOrder = null;
            _dragTarget = -1;
            _dragTransform = null;
        }

        /// <summary>拖放与自检共用同一份重排规则，避免「验的是另一份代码」。</summary>
        private static System.Collections.Generic.List<string> Reordered(
            System.Collections.Generic.IList<string> source, string key, int target)
        {
            var order = new System.Collections.Generic.List<string>(source);
            int from = order.IndexOf(key);
            if (from < 0) return order;
            // target 是「被拖项要占据的格子下标」，不是「在原数组里的插入点」。
            // RemoveAt 已经把 from 之后的元素整体前移一位，Insert(target) 正好让它落到目标格。
            // 以前这里多减一次 target：往上拖没问题（target < from），但鼠标扫过更上方再回到
            // 目标格时（target > from），减完会插到前一格，导致「上面的上面」跟着错位、回不去。
            order.RemoveAt(from);
            if (target < 0) target = 0;
            if (target > order.Count) target = order.Count;
            order.Insert(target, key);
            return order;
        }

        /// <summary>按预览顺序重挂当前分组容器里的模块；被挤开的模块从当前视觉位置平滑滑到新格。</summary>
        private void SetPreviewOrder(System.Collections.Generic.List<string> order)
        {
            var host = _dragHost;
            if (host == null) return;

            var visual = new System.Collections.Generic.Dictionary<string, System.Windows.Point>();
            foreach (string k in order)
            {
                System.Windows.Controls.Grid gm;
                if (_modules.TryGetValue(k, out gm))
                    visual[k] = gm.TranslatePoint(new System.Windows.Point(0, 0), host);
            }

            foreach (string k in order)
            {
                System.Windows.Controls.Grid gm;
                if (_modules.TryGetValue(k, out gm)) gm.RenderTransform = null;
            }

            host.Children.Clear();
            int half = (order.Count + 1) / 2;
            for (int r = 0; r < half; r++)
            {
                AddChildToHost(host, order[r]);
                int right = r + half;
                if (right < order.Count) AddChildToHost(host, order[right]);
            }
            host.UpdateLayout();

            foreach (string k in order)
            {
                System.Windows.Controls.Grid gm;
                if (!_modules.TryGetValue(k, out gm)) continue;
                var now = gm.TranslatePoint(new System.Windows.Point(0, 0), host);
                double dx = visual[k].X - now.X;
                double dy = visual[k].Y - now.Y;
                if (k == _dragKey)
                {
                    // 被拖项换了格子，补掉「格子跳变」，让它继续跟在鼠标下。
                    _dragLayoutTopLeft = now;
                    gm.RenderTransform = _dragTransform;
                    MoveGhost();
                    continue;
                }
                if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;
                var t = new System.Windows.Media.TranslateTransform(dx, dy);
                gm.RenderTransform = t;
                Slide(t, System.Windows.Media.TranslateTransform.XProperty, 0);
                Slide(t, System.Windows.Media.TranslateTransform.YProperty, 0);
            }

            if (DragTracePath != null)
            {
                var sb = new System.Text.StringBuilder("[layout]");
                for (int i = 0; i < host.Children.Count; i++)
                {
                    var fe = host.Children[i] as System.Windows.FrameworkElement;
                    if (fe == null) continue;
                    var tt = fe.RenderTransform as System.Windows.Media.TranslateTransform;
                    double ox = tt == null ? 0 : tt.Value.OffsetX;
                    double oy = tt == null ? 0 : tt.Value.OffsetY;
                    sb.AppendFormat(" {0}@p{1}({2:0.0},{3:0.0})", fe.Tag, i, ox, oy);
                }
                DragLog(sb.ToString());
            }
        }

        /// <summary>某分组容器当前的视觉顺序（列优先）：左列自上而下，再右列自上而下。</summary>
        private static System.Collections.Generic.List<string> HostLogicalOrder(System.Windows.Controls.Primitives.UniformGrid host)
        {
            var list = new System.Collections.Generic.List<string>();
            if (host == null) return list;
            var kids = host.Children;
            for (int i = 0; i < kids.Count; i += 2) AddTag(list, kids[i]);
            for (int i = 1; i < kids.Count; i += 2) AddTag(list, kids[i]);
            return list;
        }

        /// <summary>
        /// 把某组的新顺序合并回全局顺序：四个分组按 GroupKeys 固定顺序拼接，
        /// 其余组沿用 _s.OrderedKeys() 里的组内相对顺序。
        /// </summary>
        private System.Collections.Generic.List<string> MergeGroupOrder(string group, System.Collections.Generic.List<string> groupOrder)
        {
            var cur = _s.OrderedKeys();
            var result = new System.Collections.Generic.List<string>();
            foreach (string g in AppSettings.GroupKeys)
            {
                if (g == group && groupOrder != null)
                {
                    for (int i = 0; i < groupOrder.Count; i++)
                    {
                        string k = groupOrder[i];
                        if (AppSettings.GroupOf(k) == g && !result.Contains(k)) result.Add(k);
                    }
                }
                for (int i = 0; i < cur.Count; i++)
                {
                    string k = cur[i];
                    if (AppSettings.GroupOf(k) == g && !result.Contains(k)) result.Add(k);
                }
            }
            return result;
        }

        private static void Slide(System.Windows.Media.TranslateTransform t,
                                  System.Windows.DependencyProperty prop, double to)
        {
            var a = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(150));
            a.EasingFunction = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
            };
            t.BeginAnimation(prop, a);
        }

        /// <summary>气泡点击后弹出的小窗：改名字 / 恢复默认 / 取消。Esc 也能关。</summary>
        private void BuildNamePopup(string key, System.Windows.Controls.Border anchor)
        {
            var stack = new System.Windows.Controls.StackPanel { Margin = new Thickness(11, 9, 11, 9) };
            var title = new System.Windows.Controls.TextBlock
            {
                Text = UiText.T(IsGroupKey(key) ? "L.GroupEditTitle" : "L.MetricNameEditTitle"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6)
            };
            title.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextPrimary");
            stack.Children.Add(title);

            var edit = new System.Windows.Controls.TextBox
            {
                Text = CurrentName(key),
                FontSize = 12,
                MaxLength = 12,
                Height = 26,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(5, 0, 5, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            edit.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { ApplyNameEdit(key, edit.Text, false); e.Handled = true; }
                else if (e.Key == Key.Escape) { CloseNamePopup(key); e.Handled = true; }
            };
            stack.Children.Add(edit);

            // 三枚按钮沿用面板自己的 PrimaryButton / GhostButton 模板，
            // 不写裸 Button：裸按钮是系统灰方块，跟这张卡的圆角语言完全对不上。
            var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var save = PopupButton("PrimaryButton", "L.MetricNameSave", 58, new Thickness(0, 0, 6, 0));
            save.Click += (s, e) => ApplyNameEdit(key, edit.Text, false);
            var reset = PopupButton("GhostButton", "L.MetricNameResetDefault", 80, new Thickness(0, 0, 6, 0));
            reset.Click += (s, e) => ApplyNameEdit(key, "", true);
            var cancel = PopupButton("GhostButton", "L.MetricNameCancel", 58, new Thickness(0));
            cancel.Click += (s, e) => CloseNamePopup(key);
            row.Children.Add(save);
            row.Children.Add(reset);
            row.Children.Add(cancel);
            stack.Children.Add(row);

            // 改名窗是窗口内嵌浮层（NamePopupLayer/NamePopupShell），不是独立 Popup 窗口。
            // 独立 Popup 四角会露 Win32 黑底；内嵌则圆角外自然透明。
            // 框只有一层，就画在这里；宿主 NamePopupShell 是透明的定位容器，不再画框。
            // （以前宿主和内容各画一套 Border+圆角，两道 1px 边贴在一起就是「双框」。）
            var shell = new System.Windows.Controls.Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = stack
            };
            // 用动态资源而不是 Res()：切主题时底色/边线要跟着变，一次性刷子做不到。
            shell.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "InputBg");
            shell.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "WindowBorder");
            _nameEdits[key] = edit;
            _nameAnchors[key] = anchor;
            _namePopups[key] = shell;
            _nameSaveButtons[key] = save;
            _nameResetButtons[key] = reset;
            _nameCancelButtons[key] = cancel;
            _nameTitles[key] = title;
        }

        /// <summary>小窗按钮：复用面板的按钮模板，只按内容把内边距收紧到 28 DIP 高。</summary>
        private System.Windows.Controls.Button PopupButton(string styleKey, string langKey,
                                                           double width, Thickness margin)
        {
            var b = new System.Windows.Controls.Button
            {
                Content = UiText.T(langKey),
                Width = width,
                Height = 28,
                Margin = margin,
                Padding = new Thickness(6, 0, 6, 0),
                FontSize = 12
            };
            var style = TryFindResource(styleKey) as Style;
            if (style != null) b.Style = style;
            return b;
        }

        private void OpenNamePopup(string key)
        {
            System.Windows.Controls.Border shell;
            System.Windows.Controls.TextBox edit;
            System.Windows.FrameworkElement anchor;
            if (!_namePopups.TryGetValue(key, out shell) || !_nameEdits.TryGetValue(key, out edit)
                || !_nameAnchors.TryGetValue(key, out anchor)) return;
            edit.Text = CurrentName(key);
            // 同一时刻只挂一个内容；NamePopupLayer 显隐即开窗/关窗。
            _activeNameKey = key;
            NamePopupShell.Child = shell;
            NamePopupLayer.Visibility = Visibility.Visible;
            PositionNamePopup(anchor);
            UpdateLayout();
            edit.Focus();
            edit.SelectAll();
        }

        /// <summary>把浮层宿主摆到气泡正下方；贴近右/下边界时往内收，别超出窗口。</summary>
        private void PositionNamePopup(System.Windows.FrameworkElement anchor)
        {
            var p = anchor.TransformToAncestor(this).Transform(new System.Windows.Point(0, anchor.ActualHeight));
            double left = p.X;
            double top = p.Y + 4;
            NamePopupShell.Margin = new Thickness(0);
            NamePopupLayer.UpdateLayout();
            double w = NamePopupShell.ActualWidth, h = NamePopupShell.ActualHeight;
            if (w <= 0 || h <= 0) { NamePopupShell.Margin = new Thickness(left, top, 0, 0); return; }
            if (left + w > ActualWidth - 6) left = System.Math.Max(6, ActualWidth - 6 - w);
            if (top + h > ActualHeight - 6) top = System.Math.Max(6, p.Y - h - 4);
            NamePopupShell.Margin = new Thickness(left, top, 0, 0);
        }

        private void CloseNamePopup(string key)
        {
            NamePopupLayer.Visibility = Visibility.Collapsed;
            NamePopupShell.Child = null;
        }

        /// <summary>点浮层空白（圆角外的 Transparent 区域）关掉小窗。</summary>
        private void OnNamePopupLayerDown(object sender, MouseButtonEventArgs e)
        {
            if (NamePopupLayer.Visibility != Visibility.Visible) return;
            var src = e.OriginalSource as System.Windows.DependencyObject;
            if (src != null && IsInside(src, NamePopupShell)) return;
            e.Handled = true;
            CloseNamePopup(_activeNameKey);
        }

        private string _activeNameKey;

        private static bool IsGroupKey(string key)
        {
            return key != null && key.StartsWith("grp:", StringComparison.Ordinal);
        }

        private string CurrentName(string key)
        {
            return IsGroupKey(key) ? _s.GroupDisplayName(key.Substring(4)) : _s.DisplayName(key);
        }

        /// <summary>保存 / 恢复默认共用一个入口，自检也走这里，不另写一份。兼容分组名（key = "grp:xxx"）。</summary>
        private void ApplyNameEdit(string key, string text, bool resetToDefault)
        {
            CloseNamePopup(key);
            if (_loading) return;

            if (IsGroupKey(key))
            {
                string g = key.Substring(4);
                if (!resetToDefault)
                {
                    string v = (text ?? "").Trim();
                    if (v.Length > 12) v = v.Substring(0, 12);
                    if (v == CurrentName(key)) return;
                    _s.SetGroupName(g, v);
                }
                else
                {
                    if (_s.RawGroupName(g).Length == 0) return;
                    _s.SetGroupName(g, "");
                }
                System.Windows.Controls.TextBlock gl;
                if (_groupHeaderLabels.TryGetValue(g, out gl)) gl.Text = _s.GroupDisplayName(g);
                Emit();
                return;
            }

            if (!resetToDefault)
            {
                string v = (text ?? "").Trim();
                if (v.Length > 12) v = v.Substring(0, 12);
                if (v == _s.DisplayName(key)) return;
                _s.SetDisplayName(key, v);
            }
            else
            {
                if (_s.RawName(key).Length == 0) return;
                _s.SetDisplayName(key, "");
            }
            System.Windows.Controls.TextBlock label;
            if (_bubbleLabels.TryGetValue(key, out label)) label.Text = _s.DisplayName(key);
            Emit();
        }

        private void CommitMetricName(string key, System.Windows.Controls.TextBox box)
        {
            ApplyNameEdit(key, box == null ? "" : box.Text, false);
        }

        private void RefreshMetricNames()
        {
            foreach (var kv in _bubbleLabels)
                kv.Value.Text = _s.DisplayName(kv.Key);
            foreach (var kv in _groupHeaderLabels)
                kv.Value.Text = _s.GroupDisplayName(kv.Key);
        }

        /// <summary>
        /// 逻辑顺序 0..9 = 左列自上而下 0..4，右列自上而下 5..9。
        /// UniformGrid 按行优先摆放 Children，所以这里必须交错添加：
        /// 物理 #0=逻辑0(左行0) / #1=逻辑5(右行0) / #2=逻辑1(左行1) / #3=逻辑6(右行1) …
        /// </summary>
        private void RebuildMetricOrder()
        {
            InitMetricModules();
            foreach (string g in AppSettings.GroupKeys)
            {
                System.Windows.Controls.Primitives.UniformGrid host;
                if (!_groupHosts.TryGetValue(g, out host)) continue;
                host.Children.Clear();
                var keys = _s.OrderedKeysInGroup(g);
                int half = (keys.Count + 1) / 2;
                for (int r = 0; r < half; r++)
                {
                    AddChildToHost(host, keys[r]);
                    int right = r + half;
                    if (right < keys.Count) AddChildToHost(host, keys[right]);
                }
            }
        }

        private void AddChildToHost(System.Windows.Controls.Primitives.UniformGrid host, string key)
        {
            System.Windows.Controls.Grid g;
            if (host != null && _modules.TryGetValue(key, out g)) host.Children.Add(g);
        }

        /// <summary>UniformGrid 物理下标 → 用户可理解的逻辑顺序下标（列优先）。</summary>
        private static int PhysicalToLogical(int physical, int n)
        {
            int half = (n + 1) / 2;
            return physical % 2 == 0 ? physical / 2 : half + physical / 2;
        }

        /// <summary>
        /// 落点 → 逻辑插入下标（列优先）。按 UniformGrid 的**格子**算，而不是按模块的
        /// 当前位置算 —— 拖动时被拖项跟着鼠标跑、其他项正在滑动，量它们的 rect 会自己追自己。
        /// </summary>
        private int MetricDropIndex(System.Windows.Point p)
        {
            if (_dragHost == null) return 0;
            int n = _dragHost.Children.Count;
            if (n == 0) return 0;
            double cellW = _dragHost.ActualWidth / 2.0;
            int rows = MetricRows(n);
            double cellH = _dragHost.ActualHeight / rows;
            if (cellW <= 0 || cellH <= 0) return n;
            int col = p.X < cellW ? 0 : 1;
            int row = (int)System.Math.Floor(p.Y / cellH);
            if (row < 0) row = 0;
            if (row > rows - 1) row = rows - 1;
            int physical = row * 2 + col;
            if (physical >= n) physical = n - 1;
            return PhysicalToLogical(physical, n);
        }

        /// <summary>
        /// 实时拖动的落点：**指针所在的格子**（不是模块中心、也不是内容边距推算）。
        ///
        /// 为什么最终选这个锚点 —— 前两版都失败，失败原因不同但同源：都想用「模块几何」
        /// 去猜用户的意图，而用户的判断依据其实是光标压到了哪。
        ///   · 版本 A 用指针 → 但 Reordered 多减了一次 target，往返会钉在上一格（已修）。
        ///   · 版本 B 用格心 → 模块在格内贴顶、又带 10 DIP 底距（cellH=32、内容 22），
        ///     上移半格就换格，可见内容离目标还差 58 DIP，表现为「没碰到就动」。
        /// 指针锚点没有中间变量，用户看到光标进入哪一格就换到哪一格，与画面一致。
        ///
        /// 5 DIP 死区按行、列分别算：贴着格线抖动时不来回换序。
        /// </summary>
        private int MetricDropIndexByPointer(System.Windows.Point p)
        {
            if (_dragHost == null) return _dragTarget < 0 ? 0 : _dragTarget;
            int n = _dragHost.Children.Count;
            if (n == 0) return 0;
            double cellW = _dragHost.ActualWidth / 2.0;
            int rows = MetricRows(n);
            double cellH = _dragHost.ActualHeight / rows;
            if (cellW <= 0 || cellH <= 0) return _dragTarget < 0 ? 0 : _dragTarget;

            int row = (int)System.Math.Floor(p.Y / cellH);
            if (row < 0) row = 0;
            if (row > rows - 1) row = rows - 1;
            int col = p.X < cellW ? 0 : 1;

            if (_dragTarget < 0) return PhysicalToLogical(Math_Clamp(row * 2 + col, n), n);

            int half = (n + 1) / 2;
            int curPhys = _dragTarget < half ? _dragTarget * 2 : (_dragTarget - half) * 2 + 1;
            int curRow = curPhys / 2, curCol = curPhys % 2;

            const double deadband = 5.0;
            if (row != curRow)
            {
                double edge = row > curRow ? row * cellH : (row + 1) * cellH;
                if (System.Math.Abs(p.Y - edge) < deadband) row = curRow;
            }
            if (col != curCol)
            {
                double edge = col > curCol ? col * cellW : (col + 1) * cellW;
                if (System.Math.Abs(p.X - edge) < deadband) col = curCol;
            }
            int res = PhysicalToLogical(Math_Clamp(row * 2 + col, n), n);
            if (DragTracePath != null)
                DragLog(string.Format("[cell] ptr=({0:0.0},{1:0.0}) cell={2:0.0}x{3:0.0} r={4} c={5} cur(r={6},c={7}) tgt={8} prev={9}",
                    p.X, p.Y, cellW, cellH, row, col, curRow, curCol, res, _dragTarget));
            return res;
        }

        private static int Math_Clamp(int physical, int n)
        {
            if (physical < 0) return 0;
            if (physical >= n) return n - 1;
            return physical;
        }

        /// <summary>
        /// 两列模块网格的行数：UniformGrid 行优先补位，左列 (n+1)/2 项即行数。
        /// 不能写死 5 —— 那只在 10 项时成立；v1.3 加到 11 项后是 6 行，
        /// 格高、行钳制、落点换算都必须跟着 n 走（写死 5 会让底部一行永远判成第 4 行）。
        /// </summary>
        private static int MetricRows(int n) { return n <= 0 ? 1 : (n + 1) / 2; }

        /// <summary>自检也走这个入口；与实时拖动共用 Reordered。</summary>
        private void ApplyMetricDrop(string key, int target)
        {
            string group = AppSettings.GroupOf(key);
            var order = _s.OrderedKeysInGroup(group);
            _s.SetOrder(MergeGroupOrder(group, Reordered(order, key, target)));
            RebuildMetricOrder();
            Emit();
        }

        // ---- 诊断用：模块数量 / 当前顺序 / 模式 ----
        public int MetricModuleCount
        {
            get
            {
                int n = 0;
                foreach (var kv in _groupHosts) n += kv.Value.Children.Count;
                return n;
            }
        }

        public System.Windows.FrameworkElement MetricHostElement { get { return MetricHost; } }

        /// <summary>诊断用：某分组的项容器。</summary>
        public System.Windows.FrameworkElement GroupHostForAudit(string group)
        {
            System.Windows.Controls.Primitives.UniformGrid host;
            return _groupHosts.TryGetValue(group, out host) ? host : null;
        }

        /// <summary>诊断用：某分组的标题胶囊文字。</summary>
        public string GroupHeaderTextForAudit(string group)
        {
            System.Windows.Controls.TextBlock tb;
            return _groupHeaderLabels.TryGetValue(group, out tb) ? (tb.Text ?? "") : "";
        }

        /// <summary>诊断用：某分组的标题胶囊（点它改名）。</summary>
        public System.Windows.FrameworkElement GroupPillForAudit(string group)
        {
            System.Windows.Controls.Border b;
            return _groupPills.TryGetValue(group, out b) ? b : null;
        }

        /// <summary>诊断用：某分组标题右侧的组名显示开关。</summary>
        public System.Windows.Controls.CheckBox GroupLabelToggleForAudit(string group)
        {
            System.Windows.Controls.CheckBox cb;
            return _groupToggles.TryGetValue(group, out cb) ? cb : null;
        }

        /// <summary>诊断用：某显示项的「名称」小开关。</summary>
        public System.Windows.Controls.CheckBox LabelToggleForAudit(string key)
        {
            System.Windows.Controls.CheckBox cb;
            return _labelToggles.TryGetValue(key, out cb) ? cb : null;
        }

        /// <summary>诊断用：某分组容器当前的视觉逻辑顺序（列优先）。</summary>
        public string[] GroupOrderForAudit(string group)
        {
            System.Windows.Controls.Primitives.UniformGrid host;
            if (!_groupHosts.TryGetValue(group, out host)) return new string[0];
            return HostLogicalOrder(host).ToArray();
        }

        /// <summary>诊断用：某显示项在所属分组内的逻辑顺序下标（找不到 = -1）。</summary>
        public int GroupIndexForAudit(string key)
        {
            System.Windows.Controls.Primitives.UniformGrid host;
            if (!_groupHosts.TryGetValue(AppSettings.GroupOf(key), out host)) return -1;
            return HostLogicalOrder(host).IndexOf(key);
        }

        /// <summary>逻辑顺序：四个分组按固定顺序拼接，组内左列自上而下、再右列自上而下。</summary>
        public string[] MetricOrderForAudit
        {
            get
            {
                var list = new System.Collections.Generic.List<string>();
                foreach (string g in AppSettings.GroupKeys)
                {
                    System.Windows.Controls.Primitives.UniformGrid host;
                    if (_groupHosts.TryGetValue(g, out host)) list.AddRange(HostLogicalOrder(host));
                }
                return list.ToArray();
            }
        }

        private static void AddTag(System.Collections.Generic.List<string> list, object child)
        {
            var fe = child as System.Windows.FrameworkElement;
            if (fe != null && fe.Tag != null) list.Add(fe.Tag.ToString());
        }

        /// <summary>自检用：某 key 当前落在所属分组 UniformGrid 的第几个物理格里。</summary>
        public int MetricPhysicalIndexForAudit(string key)
        {
            System.Windows.Controls.Primitives.UniformGrid host;
            if (!_groupHosts.TryGetValue(AppSettings.GroupOf(key), out host)) return -1;
            for (int i = 0; i < host.Children.Count; i++)
            {
                var fe = host.Children[i] as System.Windows.FrameworkElement;
                if (fe != null && fe.Tag != null && fe.Tag.ToString() == key) return i;
            }
            return -1;
        }

        /// <summary>自检用：界面上还有没有上一版那种三横线手柄（应为 0）。</summary>
        public int MetricGripCount
        {
            get
            {
                int n = 0;
                CountCursor(MetricHost, ref n);
                return n;
            }
        }

        private static void CountCursor(System.Windows.DependencyObject root, ref int n)
        {
            var fe = root as System.Windows.FrameworkElement;
            if (fe != null && fe.Cursor == Cursors.SizeAll) n++;
            int c = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < c; i++) CountCursor(VisualTreeHelper.GetChild(root, i), ref n);
        }

        /// <summary>
        /// 自检专用：走真实拖拽重排链路（同一个 BeginDrag / SetPreviewOrder / Reordered）。
        /// 鼠标事件本身没法在离屏探针里合成到指定坐标，所以这里喂坐标，
        /// 覆盖的是「拖动到底有没有按列优先落位」这一条。
        /// </summary>
        public string[] LiveDragForAudit(string key, System.Windows.Point from, System.Windows.Point to)
        {
            _dragKey = key;
            _dragHost = _groupHosts[AppSettings.GroupOf(key)];
            _dragArmed = true;
            _dragOrigin = from;
            BeginDrag(to, false);
            _dragArmed = false;      // 离屏探针没有真实按键，别让窗口级 MouseMove 走 CancelDrag
            _dragGhost = new System.Windows.Point(to.X - _grabOffset.X, to.Y - _grabOffset.Y);
            MoveGhost();
            _dragTarget = MetricDropIndexByPointer(to);
            _previewOrder = Reordered(_previewOrder, key, _dragTarget);
            SetPreviewOrder(_previewOrder);
            _s.SetOrder(MergeGroupOrder(AppSettings.GroupOf(key), _previewOrder));
            CancelDrag();
            RebuildMetricOrder();
            UpdateLayout();
            return MetricOrderForAudit;
        }

        /// <summary>
        /// 自检专用：一次拖动里的多次 Move —— 鼠标先扫过更上方的格子，再回到目标格。
        /// 回归用：旧版 Reordered 在 target>from 时多减一次，扫过去再回来会被钉在上一格，
        /// 表现为「我想拖到 X 上面，X 上面的 Y 却动了」。points 全是 MetricHost 坐标。
        /// </summary>
        public string[] LiveDragSequenceForAudit(string key, System.Windows.Point[] points,
                                                  System.Windows.Point grabOffset)
        {
            if (points == null || points.Length == 0) return MetricOrderForAudit;
            _dragKey = key;
            _dragHost = _groupHosts[AppSettings.GroupOf(key)];
            _dragArmed = true;
            _dragOrigin = new System.Windows.Point(points[0].X + grabOffset.X,
                                                   points[0].Y + grabOffset.Y);
            BeginDrag(_dragOrigin, false);
            _dragArmed = false;
            // 探针里 points 是**指针位置**（与真实拖动同一锚点）：ghost 用来摆视觉，
            // 落点只看指针在哪一格 —— 两者都用调用方给的坐标，不依赖离屏后可能过期的布局。
            _grabOffset = grabOffset;
            for (int i = 0; i < points.Length; i++)
            {
                _dragGhost = new System.Windows.Point(points[i].X - grabOffset.X,
                                                      points[i].Y - grabOffset.Y);
                MoveGhost();
                _dragTarget = MetricDropIndexByPointer(points[i]);
                _previewOrder = Reordered(_previewOrder, key, _dragTarget);
                SetPreviewOrder(_previewOrder);
            }
            _s.SetOrder(MergeGroupOrder(AppSettings.GroupOf(key), _previewOrder));
            CancelDrag();
            RebuildMetricOrder();
            UpdateLayout();
            return MetricOrderForAudit;
        }

        /// <summary>
        /// 自检专用：走**真实的收尾链路**（CommitDrag），并且故意让起手落在 CheckBox 上。
        ///
        /// 回归用：v1.2.0 在抬起里写 <c>ButtonBase.IsPressedProperty</c>（只读 DP，
        /// 外部 SetValue 必抛 InvalidOperationException），而异常发生在 <c>SetOrder</c> 之前，
        /// 于是每次拖动都「排好了序却不落地」，面板还被留在半截状态。
        /// 这个异常会被 AppDomain 处理器吞掉 —— 光看「程序没崩」永远发现不了，
        /// 必须在这里主动调一遍并把结果回给断言。
        ///
        /// 返回值：<c>ok|顺序|状态|粘滞</c>，全部命中才算过。
        /// </summary>
        public string CommitDragForAudit(string key, System.Windows.Point from, System.Windows.Point to)
        {
            string before = string.Join(",", _s.OrderedKeys());

            _dragKey = key;
            _dragHost = _groupHosts[AppSettings.GroupOf(key)];
            _dragArmed = true;
            _dragOrigin = from;
            BeginDrag(from, false);
            _dragArmed = false;
            _dragCheckbox = MetricSwitchFor(key) as System.Windows.Controls.CheckBox;

            _dragGhost = new System.Windows.Point(to.X - _grabOffset.X, to.Y - _grabOffset.Y);
            MoveGhost();
            int t = MetricDropIndexByPointer(to);
            if (t != _dragTarget)
            {
                _dragTarget = t;
                _previewOrder = Reordered(_previewOrder, key, t);
                SetPreviewOrder(_previewOrder);
            }

            string err = null;
            try { CommitDrag("probe"); }
            catch (Exception ex) { err = ex.GetType().Name; }

            string after = string.Join(",", _s.OrderedKeys());
            return string.Format("{0}|{1}|{2}|{3}|changed={4}",
                err == null ? "ok" : "throw:" + err,
                after,
                _dragging ? "dragging" : "idle",
                _dragKey == null ? "clean" : "sticky",
                before != after);
        }

        /// <summary>
        /// 诊断专用：把一次拖动按密集步长走一遍，只在 target 变化时记录
        /// 「模块左上 y / target / 当时的完整顺序」。用来定案「没碰到 X 却动了 Y」
        /// 到底发生在哪一格边界，避免靠截图或手感猜。
        /// </summary>
        public string DragTraceForAudit(string key, double x, double fromY, double toY,
                                        double stepY, System.Windows.Point grabOffset)
        {
            _dragKey = key;
            _dragHost = _groupHosts[AppSettings.GroupOf(key)];
            _dragArmed = true;
            _dragOrigin = new System.Windows.Point(x + grabOffset.X, fromY + grabOffset.Y);
            BeginDrag(_dragOrigin, false);
            _dragArmed = false;
            _grabOffset = grabOffset;

            var host = _dragHost;
            double cellW = host.ActualWidth / 2.0,
                   cellH = host.ActualHeight / MetricRows(host.Children.Count);
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat("cell={0:0.0}x{1:0.0} host={2:0.0}x{3:0.0} ",
                cellW, cellH, host.ActualWidth, host.ActualHeight);
            for (double y = fromY; y >= toY - 0.01; y -= stepY)
            {
                var ptr = new System.Windows.Point(x, y);
                _dragGhost = new System.Windows.Point(ptr.X - grabOffset.X, ptr.Y - grabOffset.Y);
                MoveGhost();
                int t = MetricDropIndexByPointer(ptr);
                if (t != _dragTarget)
                {
                    _dragTarget = t;
                    _previewOrder = Reordered(_previewOrder, key, t);
                    SetPreviewOrder(_previewOrder);
                    sb.AppendFormat("| y={0:0.0} t={1} [{2}] ", y, t,
                        string.Join(",", _previewOrder));
                }
            }
            CancelDrag();
            RebuildMetricOrder();
            UpdateLayout();
            return sb.ToString();
        }

        /// <summary>
        /// 自检专用：改名窗走窗口内嵌浮层（圆角外透明，杜绝四角黑块），不再是独立 Popup。
        /// 验证：浮层背景 Transparent、内容边框是圆角、且内容挂得到宿主上。
        /// </summary>
        public bool NamePopupLayeredForAudit(string key)
        {
            System.Windows.Controls.Border shell;
            if (!_namePopups.TryGetValue(key, out shell)) return false;
            var layerBg = NamePopupLayer.Background as System.Windows.Media.SolidColorBrush;
            if (layerBg == null || layerBg.Color.A != 0) return false;
            // 框只能有一层：内容容器带 1px 边框 + 7 圆角，宿主只做透明定位。
            // 两道 1px 线贴在一起就是用户看到的「双框」。
            if (shell.BorderThickness.Left <= 0) return false;
            if (shell.CornerRadius.TopLeft <= 0) return false;
            if (NamePopupShell.BorderThickness.Left != 0) return false;
            if (NamePopupShell.CornerRadius.TopLeft != 0) return false;
            // 真开一次：内容必须挂到宿主 Border 上，且浮层可见。
            OpenNamePopup(key);
            bool ok = ReferenceEquals(NamePopupShell.Child, shell)
                      && NamePopupLayer.Visibility == Visibility.Visible;
            CloseNamePopup(key);
            return ok;
        }

        /// <summary>自检专用：左侧名称能起拖、开关轨道不能起拖。</summary>
        public string DragHandleProbeForAudit(string key)
        {
            var cb = MetricSwitchFor(key) as System.Windows.Controls.CheckBox;
            if (cb == null || cb.Template == null) return "no-checkbox";
            var track = cb.Template.FindName("Track", cb) as System.Windows.DependencyObject;
            System.Windows.Controls.TextBlock label;
            _bubbleLabels.TryGetValue(key, out label);
            bool trackBlocked = track != null && IsOnSwitchTrack(track);
            bool labelAllowed = label != null && !IsOnSwitchTrack(label);
            return (trackBlocked && labelAllowed) ? "ok" : "track=" + trackBlocked + ",label=" + labelAllowed;
        }

        /// <summary>自检专用：面板正在编辑的那份设置（浮窗断言要用同一份实例）。</summary>
        public AppSettings SettingsForAudit { get { return _s; } }

        /// <summary>诊断用：三个位置按钮，供「等宽、不越界」的断言。</summary>
        public System.Windows.FrameworkElement[] PositionButtons()
        {
            return new System.Windows.FrameworkElement[] { PosLeft, PosCenter, PosRight };
        }

        /// <summary>诊断用：取三档按钮模板里那圈 Border 的实际参数与位置。</summary>
        public string PosBorderDebug()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var b in PositionButtons())
            {
                var ctrl = b as System.Windows.Controls.Control;
                var bd = ctrl == null ? null : ctrl.Template.FindName("Bd", ctrl) as System.Windows.Controls.Border;
                var p = b.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0));
                sb.Append(b.Name).Append(":x=").Append(p.X.ToString("0.0"))
                  .Append(",w=").Append(b.ActualWidth.ToString("0.0"))
                  .Append(",r=").Append(bd == null ? "?" : bd.CornerRadius.ToString())
                  .Append(",t=").Append(bd == null ? "?" : bd.BorderThickness.ToString())
                  .Append("  ");
            }
            double kids = 0;
            foreach (var c in PosRow.Children)
            {
                var fe = c as System.Windows.FrameworkElement;
                if (fe == null) continue;
                kids += fe.ActualWidth + fe.Margin.Left + fe.Margin.Right;
            }
            sb.Append(" | PosRow:x=").Append(PosRow.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0)).X.ToString("0.0"))
              .Append(",w=").Append(PosRow.ActualWidth.ToString("0.0"))
              .Append(",kids=").Append(kids.ToString("0.0"))
              .Append(",align=").Append(PosRow.HorizontalAlignment);
            return sb.ToString();
        }

        /// <summary>
        /// 诊断用：按钮组的「富余宽度」= PosRow 实际宽 - 三枚按钮含外边距的总宽。
        ///
        /// 判断首枚按钮的左边框会不会被裁，靠的不是 HorizontalAlignment 枚举值，
        /// 而是**列到底够不够宽**：富余为负就说明按钮组溢出容器，
        /// WPF 会把贴着边界那一侧（首枚）的 1px 边框和圆角裁掉。
        /// 这条比「对齐方式是不是 Left」更能反映真实原因 —— 换成 Stretch 也能过。
        /// </summary>
        public double PosRowSlack
        {
            get
            {
                double kids = 0;
                foreach (var c in PosRow.Children)
                {
                    var fe = c as System.Windows.FrameworkElement;
                    if (fe == null) continue;
                    kids += fe.ActualWidth + fe.Margin.Left + fe.Margin.Right;
                }
                return PosRow.ActualWidth - kids;
            }
        }

        /// <summary>诊断用：位置按钮组必须左对齐，右对齐会裁掉首枚按钮的左边框。</summary>
        public System.Windows.HorizontalAlignment PosRowAlignment { get { return PosRow.HorizontalAlignment; } }

        /// <summary>诊断用：整排「位置」行（含最左边的屏幕切换段）。</summary>
        public System.Windows.FrameworkElement PosRowElement { get { return PosRow; } }

        /// <summary>诊断用：「文字颜色 / Text color」文字末尾到第一个色块左边缘的间距。</summary>
        public double ColorLabelGap()
        {
            var r = TxtTextColor.TransformToAncestor(this).Transform(new System.Windows.Point(TxtTextColor.ActualWidth, 0));
            var s = Sw0.TransformToAncestor(this).Transform(new System.Windows.Point(0, 0));
            return s.X - r.X;
        }

        /// <summary>诊断用：四张卡片的实际布局矩形，供「是否对齐」的数值断言。</summary>
        public System.Windows.FrameworkElement[] Cards()
        {
            return new System.Windows.FrameworkElement[] { CardDisplay, CardAppearance, CardBehavior, CardFrame };
        }

        /// <summary>
        /// 诊断用：四张卡的标题，顺序与 <see cref="Cards"/> 一一对应。
        /// 标题「在不在卡内左上」不能靠看截图 —— 四张卡等高而内容高矮不同，
        /// 只要外面套了 VerticalAlignment=Center，标题就会被推到中间，
        /// 肉眼看像是"稍微靠下"，量出来能差三十多个 DIP。
        /// </summary>
        public System.Windows.FrameworkElement[] Titles()
        {
            return new System.Windows.FrameworkElement[] { TxtTitleDisplay, TxtTitleAppearance, TxtTitleBehavior, TxtTitleFrame };
        }

        /// <summary>诊断用：CT 行（开关 + 感叹号）。感叹号平时是 Collapsed，断言要临时点亮它。</summary>
        public System.Windows.FrameworkElement[] TempRow()
        {
            return new System.Windows.FrameworkElement[] { ChkCpuTemp, BtnTempWarn };
        }

        /// <summary>
        /// 诊断用：把温度感叹号强制点亮。真实状态是 Collapsed（本机装过驱动）时，
        /// 想看它和气泡的间距只能这么做 —— 出图与几何断言都靠它。
        /// </summary>
        public void ForceTempWarn()
        {
            if (BtnTempWarn == null) return;
            BtnTempWarn.ToolTip = UiText.T("L.TempNeedDriver");
            BtnTempWarn.Visibility = Visibility.Visible;
            UpdateLayout();
        }

        /// <summary>
        /// 诊断用：显示项目卡里的十个开关，顺序 = 面板上实际从左上到右下的顺序
        /// （v1.2.0 起可以拖动排序，写死下标等于把断言焊在默认布局上）。
        /// </summary>
        public System.Windows.FrameworkElement[] MetricSwitches()
        {
            var list = new System.Collections.Generic.List<System.Windows.FrameworkElement>();
            foreach (string g in AppSettings.GroupKeys)
            {
                System.Windows.Controls.Primitives.UniformGrid host;
                if (!_groupHosts.TryGetValue(g, out host)) continue;
                foreach (object c in host.Children)
                {
                    var fe = c as System.Windows.FrameworkElement;
                    if (fe == null || fe.Tag == null) continue;
                    var cb = MetricSwitchFor(fe.Tag.ToString());
                    if (cb != null) list.Add(cb);
                }
            }
            return list.ToArray();
        }

        // ---- 诊断用：模块化之后按 key 取件，不必再猜下标 ----

        /// <summary>显示项模块，顺序 = 面板上实际顺序。Tag 就是指标 key。</summary>
        public System.Windows.FrameworkElement[] MetricModules()
        {
            var list = new System.Collections.Generic.List<System.Windows.FrameworkElement>();
            foreach (string g in AppSettings.GroupKeys)
            {
                System.Windows.Controls.Primitives.UniformGrid host;
                if (!_groupHosts.TryGetValue(g, out host)) continue;
                foreach (object c in host.Children)
                {
                    var fe = c as System.Windows.FrameworkElement;
                    if (fe != null) list.Add(fe);
                }
            }
            return list.ToArray();
        }

        public string MetricKeyOf(System.Windows.FrameworkElement module)
        {
            return module == null || module.Tag == null ? "" : module.Tag.ToString();
        }

        /// <summary>反过来：这枚开关属于哪个指标。</summary>
        public string MetricKeyFor(System.Windows.FrameworkElement switchFe)
        {
            if (switchFe == null) return "";
            foreach (var kv in _units)
            {
                if (ReferenceEquals(kv.Value, switchFe)) return kv.Key;
                if (ReferenceEquals(MetricSwitchFor(kv.Key), switchFe)) return kv.Key;
            }
            return "";
        }

        /// <summary>模块里的监控项本体（FT / CT 是 StackPanel，取里面的 CheckBox）。</summary>
        public System.Windows.FrameworkElement MetricSwitchFor(string key)
        {
            System.Windows.FrameworkElement unit;
            if (!_units.TryGetValue(key, out unit) || unit == null) return null;
            var cb = unit as System.Windows.Controls.CheckBox;
            if (cb != null) return cb;
            return FindChild<System.Windows.Controls.CheckBox>(unit);
        }

        /// <summary>
        /// 模块里那条「监控项名称」的文字块（开关右侧的 ContentPresenter 内）。
        /// 量名称与气泡之间到底隔了多少 DIP 只能拿它 —— 量 CheckBox 的外框没用，
        /// 它是 Stretch 撑满整列的，右沿永远贴着气泡。
        /// </summary>
        public System.Windows.Controls.TextBlock MetricNameLabelFor(string key)
        {
            System.Windows.Controls.TextBlock label;
            return _bubbleLabels.TryGetValue(key, out label) ? label : null;
        }

        /// <summary>这一项的模块容器（每行 = 开关 + 气泡那一格），量「气泡离模块右沿多远」要用。</summary>
        public System.Windows.FrameworkElement MetricModuleFor(string key)
        {
            System.Windows.Controls.Grid g;
            return _modules.TryGetValue(key, out g) ? g : null;
        }

        /// <summary>模块右侧的名称气泡（时间块也有一枚，只是不弹改名小窗）。</summary>
        public System.Windows.FrameworkElement MetricNameBoxFor(string key)
        {
            System.Windows.Controls.Border bubble;
            return _bubbles.TryGetValue(key, out bubble) ? bubble : null;
        }

        /// <summary>气泡里的文字，改名后必须跟着变。</summary>
        public string MetricBubbleTextFor(string key)
        {
            if (IsGroupKey(key))
            {
                System.Windows.Controls.TextBlock gl;
                return _groupHeaderLabels.TryGetValue(key.Substring(4), out gl) ? (gl.Text ?? "") : "";
            }
            System.Windows.Controls.TextBlock label;
            return _bubbleLabels.TryGetValue(key, out label) ? label.Text ?? "" : "";
        }

        /// <summary>自检用：点气泡是否弹出了改名小窗（内嵌浮层可见且挂的是该 key 的内容）。</summary>
        public bool NamePopupOpenForAudit(string key)
        {
            System.Windows.Controls.Border shell;
            return _namePopups.TryGetValue(key, out shell)
                   && NamePopupLayer.Visibility == Visibility.Visible
                   && ReferenceEquals(NamePopupShell.Child, shell);
        }

        /// <summary>自检用：模拟用户点气泡，返回小窗是否真的弹出来。</summary>
        public bool OpenNamePopupForAudit(string key)
        {
            OpenNamePopup(key);
            return NamePopupOpenForAudit(key);
        }

        public void CloseNamePopupForAudit(string key) { CloseNamePopup(key); }

        /// <summary>开关模板里那条轨道（判「左右两列开关是否真的齐」只能量它）。</summary>
        public System.Windows.FrameworkElement MetricTrackFor(string key)
        {
            var cb = MetricSwitchFor(key) as System.Windows.Controls.Control;
            if (cb == null || cb.Template == null) return null;
            return cb.Template.FindName("Track", cb) as System.Windows.FrameworkElement;
        }

        /// <summary>自检专用：把某个指标拖到第 target 位（走与拖放完全相同的一条路）。</summary>
        public string[] MoveMetricForAudit(string key, int target)
        {
            ApplyMetricDrop(key, target);
            UpdateLayout();
            return MetricOrderForAudit;
        }

        /// <summary>配图用：取名窗的可视树，单独出图核对按钮样式。</summary>
        public System.Windows.FrameworkElement NamePopupVisualForAudit(string key)
        {
            System.Windows.Controls.Border shell;
            if (!_namePopups.TryGetValue(key, out shell)) return null;
            // 出图截的是内容容器 —— 框画在它身上，宿主只是透明定位壳。
            if (NamePopupShell.Child == null) OpenNamePopup(key);
            return shell;
        }

        /// <summary>自检专用：点气泡 → 在小窗里敲名字 → 点保存，走真实链路。</summary>
        public string CommitMetricNameForAudit(string key, string text)
        {
            System.Windows.Controls.Button save;
            System.Windows.Controls.TextBox edit;
            if (!_nameSaveButtons.TryGetValue(key, out save) || !_nameEdits.TryGetValue(key, out edit)) return "";
            OpenNamePopup(key);
            edit.Text = text;
            save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            return MetricBubbleTextFor(key);
        }

        /// <summary>自检专用：点气泡 → 点「恢复默认」。</summary>
        public string ResetMetricNameForAudit(string key)
        {
            System.Windows.Controls.Button reset;
            if (!_nameResetButtons.TryGetValue(key, out reset)) return "";
            OpenNamePopup(key);
            reset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            return MetricBubbleTextFor(key);
        }

        /// <summary>自检专用：改完设置后把面板重排回去（探针还原时要让界面跟着回到原样）。</summary>
        public void RebuildMetricOrderForAudit()
        {
            RebuildMetricOrder();
            UpdateLayout();
        }

        public void RefreshMetricNamesForAudit()
        {
            RefreshMetricNames();
            UpdateLayout();
        }

        public void RefreshLabelTogglesForAudit()
        {
            RefreshLabelToggles();
            UpdateLayout();
        }

        private static T FindChild<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                var hit = c as T;
                if (hit != null) return hit;
                var deep = FindChild<T>(c);
                if (deep != null) return deep;
            }
            return null;
        }

        /// <summary>
        /// 诊断用：「行为」卡里的开关，顺序是行优先（左、右、左、右）。
        /// v2.1 起四项，两列两行（开机自启 / 托盘图标、跟随采集目标 / 白名单）；
        /// 两列是否对齐、文字是否被压窄、同一行是否顶对齐都必须能量。
        /// </summary>
        public System.Windows.FrameworkElement[] BehaviorSwitches()
        {
            return new System.Windows.FrameworkElement[] { ChkStartup, ChkTray, ChkFollowTarget, ChkDesktopMonitor };
        }

        /// <summary>诊断用：底栏（关于 / 恢复默认 / 完成）。</summary>
        public System.Windows.FrameworkElement FooterRowElement { get { return FooterRow; } }

        /// <summary>诊断用：底栏三个按钮，顺序 = 关于 / 恢复默认 / 完成。</summary>
        public System.Windows.FrameworkElement[] FooterButtons()
        {
            return new System.Windows.FrameworkElement[] { BtnAbout, BtnDefaults, BtnDone };
        }

        /// <summary>
        /// 诊断用：开关的「轨道」矩形 —— 光比 CheckBox 的 Top 是不够的。
        /// CheckBox 高度由内容撑开，同一行左右两个高度不等时（文字换行）Top 相同
        /// 而轨道中心差一截，肉眼就是「左右两列开关没对齐」。
        /// v1.2.0 起显示项目改成可拖动模块，轨道按 key 单独取（见 MetricTrackFor），
        /// 这里只留「行为」四枚，顺序仍是左列 2 个 + 右列 2 个。
        /// </summary>
        public System.Windows.FrameworkElement[] SwitchTracks()
        {
            var list = new System.Collections.Generic.List<System.Windows.FrameworkElement>();
            foreach (var fe in BehaviorSwitches())
            {
                var cb = fe as System.Windows.Controls.Control;
                if (cb == null) continue;
                var track = cb.Template == null ? null : cb.Template.FindName("Track", cb) as System.Windows.FrameworkElement;
                list.Add(track);
            }
            return list.ToArray();
        }

        /// <summary>诊断用：横/竖排按钮的两段文字（字色互换 = 当前形态的表达方式）。</summary>
        public System.Windows.Controls.TextBlock[] LayoutSegments()
        {
            return new System.Windows.Controls.TextBlock[] { TxtLayoutRow, TxtLayoutCol };
        }

        /// <summary>
        /// 诊断用：走真实点击链路切一次横/竖排，返回切换后的形态。
        /// 必须点真控件 —— 直接改字段测不出「按钮有没有接线」。
        /// </summary>
        /// <summary>诊断用：当前形态（true = 竖排）。探针要先读它，不能假设一定是横排 ——
        /// 用户点过竖排之后 settings.json 里就是 true，硬假设横排会把正常的切换判成 FAIL。</summary>
        public bool ColumnLayoutForAudit { get { return _layoutColumn; } }

        public bool ToggleLayoutForAudit()
        {
            OnLayoutClick(BtnLayout, new RoutedEventArgs());
            UpdateLayout();
            return _layoutColumn;
        }

        /// <summary>诊断用：标题栏左侧 logo 与它右边的标题文字，用来验「画出来了且没压字」。</summary>
        public System.Windows.FrameworkElement[] HeaderLogoRow()
        {
            return new System.Windows.FrameworkElement[] { ImgLogo, TxtTitle };
        }

        /// <summary>诊断用：标题文字的原文与右侧版本标签的原文，用来验「产品名不重复」。</summary>
        public string[] HeaderTexts()
        {
            return new[] { TxtTitle.Text, TxtProduct.Text };
        }

        /// <summary>诊断用：「以管理员身份启动」（未授权时才显示，测量时要临时点亮它）。</summary>
        public System.Windows.FrameworkElement ElevateButtonElement { get { return BtnElevate; } }

        /// <summary>诊断用：帧数采集卡里那条实时状态文字与它的圆点。</summary>
        public System.Windows.FrameworkElement[] FrameStatusRow()
        {
            return new System.Windows.FrameworkElement[] { DotStatus, TxtFrameStatus };
        }

        /// <summary>诊断用：内容区根（不含标题栏），按钮越界检查以它为右边界。</summary>
        public System.Windows.FrameworkElement ContentArea { get { return ContentRoot; } }

        /// <summary>
        /// 诊断用：主题三档（浅色 / 深色 / 跟随系统）。带上缩略图后这一排变宽不少，
        /// 是最容易被挤窄或顶出卡片右界的一行，必须有 rect 可量。
        /// </summary>
        public System.Windows.FrameworkElement[] ThemeSegments()
        {
            return new System.Windows.FrameworkElement[] { SegThemeLight, SegThemeDark, SegThemeAuto };
        }

        /// <summary>
        /// 诊断用：外观卡片最后一行 —— 描边开关 + 横/竖排按钮。
        /// 按钮是贴右的新控件，最容易在英文下顶出卡片内右界，或与开关文字压在一起。
        /// </summary>
        public System.Windows.FrameworkElement[] OutlineRow()
        {
            return new System.Windows.FrameworkElement[] { ChkOutline, BtnLayout };
        }

        /// <summary>
        /// 诊断用：内容在给定宽度下需要多高。窗口是 SizeToContent=Height，
        /// 所以这个值应当等于 ActualHeight；两者一致就说明没有被裁掉、
        /// 也不需要滚动条。
        /// </summary>
        public Size MeasureContentHeight()
        {
            var root = Content as FrameworkElement;
            if (root == null) return new Size(0, 0);
            root.Measure(new Size(Width, double.PositiveInfinity));
            return root.DesiredSize;
        }

        /// <summary>
        /// 诊断用：把窗口挪到屏幕外。配合 PrintWindow 抓图，
        /// 测试期间不在用户眼前闪一下、也不抢焦点。
        /// </summary>
        public void MoveOffscreen()
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -4200;
            Top = 0;
        }

        /// <summary>把配置灌进控件（不触发保存）。</summary>
        public void Bind(AppSettings settings)
        {
            _s = settings.Clone();
            _loading = true;

            // logo 固定蓝底（不随主题换），这里重取一次只为跟着 DPI 走
            ApplyLogo();

            ChkCpu.IsChecked = _s.ShowCpu;
            ChkMem.IsChecked = _s.ShowMemory;
            ChkFps.IsChecked = _s.ShowFps;
            ChkLow.IsChecked = _s.ShowLowFps;
            ChkFrameTime.IsChecked = _s.ShowFrameTime;
            ChkVram.IsChecked = _s.ShowVram;
            ChkClock.IsChecked = _s.ShowClock;
            ChkUptime.IsChecked = _s.ShowUptime;
            ChkGpu.IsChecked = _s.ShowGpu;
            ChkCpuTemp.IsChecked = _s.ShowCpuTemp;
            ChkGpuTemp.IsChecked = _s.ShowGpuTemp;
            ChkGenFps.IsChecked = _s.ShowGenFps;
            ChkCpuPower.IsChecked = _s.ShowCpuPower;
            ChkGpuPower.IsChecked = _s.ShowGpuPower;

            if (_s.SizeMode == "S") SegS.IsChecked = true;
            else if (_s.SizeMode == "L") SegL.IsChecked = true;
            else SegM.IsChecked = true;

            if (_s.RefreshMs <= 250) SegR250.IsChecked = true;
            else if (_s.RefreshMs <= 500) SegR500.IsChecked = true;
            else if (_s.RefreshMs <= 1000) SegR1000.IsChecked = true;
            else SegR2000.IsChecked = true;

            string theme = ThemeManager.Resolve(_s.Theme);
            bool isAuto = string.Equals((_s.Theme ?? "").Trim(), ThemeManager.Auto, StringComparison.OrdinalIgnoreCase);
            if (isAuto) SegThemeAuto.IsChecked = true;
            else if (theme == ThemeManager.Dark) SegThemeDark.IsChecked = true;
            else SegThemeLight.IsChecked = true;

            SldOpacity.Value = _s.Opacity;
            TxtOpacity.Text = ((int)Math.Round(_s.Opacity * 100)).ToString() + "%";

            SelectColor(_s.TextColor);
            ChkOutline.IsChecked = _s.ShowOutline;

            _layoutColumn = _s.ColumnLayout;


            ChkTray.IsChecked = _s.ShowTrayIcon;
            ChkFollowTarget.IsChecked = _s.FollowTargetWindow;
            ChkDesktopMonitor.IsChecked = _s.DesktopMonitorEnabled;
            ShowHotkey(_s.Hotkey, false, null);
            SetPositionMode(-1);

            // 显示项：先按配置重排模块，再把自定义名称灌回输入框。
            // 顺序与名称都存在 _s 里，Bind 是唯一能把它们同步到界面的入口。
            RebuildMetricOrder();
            RefreshMetricNames();
            RefreshLabelToggles();

            // 以计划任务实际状态为准：用户可能在任务计划程序里删过任务
            ChkStartup.IsChecked = StartupTask.IsEnabled();

            // v3.2.0：游戏日历记录保留月数（0 = 不限）
            int rm = _s.UsageRetentionMonths;
            CalRet6.IsChecked = rm == 6;
            CalRet12.IsChecked = rm == 12;
            CalRet24.IsChecked = rm == 24;
            CalRetAll.IsChecked = !(rm == 6 || rm == 12 || rm == 24);

            // v3.2.x：游戏统计区间每次 Bind 回到「本月」；档案页回到默认未选、首月为本月
            _calStatsRange = StatsRange.Month;
            CalRangeMonth.IsChecked = true;
            _archivePage = 0;
            _archSessPage = 0;
            _archSelExe = "";
            _archSelName = "";
            _archHasSel = false;
            _archiveMonthYear = 0;
            _archiveMonthMonth = 0;
            _archiveAll = new List<UsageSession>();
            _archiveGames = new List<GameMonthStat>();
            _archSessions = new List<UsageSession>();

            _overlayVisible = _s.OverlayVisible;
            _loading = false;
            RefreshPrivilegeUi();
            RefreshLayoutUi();
            ApplyTrayLock();
        }

        /// <summary>
        /// 互斥约束：浮窗隐藏时，托盘图标是唯一入口，开关不允许关。
        ///
        /// 以前只在 App 层做「两个都关了就把托盘再打开」的兜底 ——
        /// 面板上勾选会被 Bind 重刷弹回去，用户看到的是「点了没反应」，
        /// 而不是「这里不允许」。现在把约束放到界面本身：开关灰掉 + tooltip 说明原因。
        /// 兜底仍然保留，覆盖「配置被手改」和「先关托盘再按热键」这两条界面拦不住的路径。
        /// </summary>
        private void ApplyTrayLock()
        {
            // Bind 早期或控件尚未构造完成时 ChkTray 可能还是 null，判空放这里更可靠。
            if (ChkTray == null) return;
            bool overlayVisible = _overlayVisible;
            ChkTray.IsEnabled = overlayVisible;
            ChkTray.ToolTip = UiText.T(overlayVisible ? "L.TrayIconTip" : "L.TrayIconLocked");
        }

        /// <summary>
        /// 浮窗可见性变了（面板开着时按热键、点托盘菜单都会走到这里）。
        /// 不刷新的话，面板上的托盘开关还停在打开前的状态，用户会在一个已经失效的开关上点来点去。
        /// </summary>
        public void SetOverlayVisible(bool visible)
        {
            _overlayVisible = visible;
            if (!IsLoaded) return;
            ApplyTrayLock();
        }

        /// <summary>
        /// 外部（全局白名单快捷键）改了白名单后同步面板内部状态。
        /// 不同步的话，面板里下一次任何改动都会用打开时的旧快照把名单覆盖回去。
        /// 白名单恒开（v3.2.x），只需回写名单。
        /// </summary>
        public void SyncWhitelist(string processes)
        {
            _s.WhitelistProcesses = processes ?? "";
        }

        /// <summary>诊断用：托盘开关此刻是否可操作。</summary>
        public bool TraySwitchEnabledForAudit { get { return ChkTray.IsEnabled; } }

        /// <summary>诊断用：托盘开关当前的 tooltip 文案（随可见性在两句之间切换）。</summary>
        public string TrayTipForAudit { get { return ChkTray.ToolTip == null ? "" : ChkTray.ToolTip.ToString(); } }

        /// <summary>诊断用：把浮窗可见性状态灌进面板（等价于浮窗被隐藏/显示）。</summary>
        public void ApplyOverlayVisibilityForAudit(bool visible)
        {
            SetOverlayVisible(visible);
            ApplyTrayLock();
        }

        /// <summary>
        /// 配图专用：把面板里两处「读系统真实状态」的地方改成固定值 ——
        /// 开机自启（注册表）与帧数采集（实时探测结果）。否则 README 截图里会带上
        /// 本机是否已授权、是否已设自启的痕迹，而且每次生成还不一样。
        /// 只在 ReadmeShot 里调用，正常运行路径不受影响。
        /// </summary>
        internal void ApplyShotState(bool startupEnabled)
        {
            _shotMode = true;
            ChkStartup.IsChecked = startupEnabled;

            DotStatus.Fill = StatusOk;
            TxtFrameStatus.Text = UiText.T("L.StCapturing");
            TxtTarget.Text = "msedge.exe  (12044)";
            BtnElevate.Visibility = Visibility.Collapsed;
            BtnRecover.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// 刷新「帧数采集」卡的状态。
        ///
        /// 这里读的是**采集管道**的健康度（host.FramesHealth），不是「当前画面有没有帧」：
        /// 后者在桌面上静止时本来就是 0，用它做状态会让人以为程序坏了。
        /// 文案按状态给下一步：能自己好的说「正在恢复」，救不回来的才让用户点「恢复」。
        /// </summary>
        public void UpdateFrameStatus(MonitorHost host)
        {
            if (host == null) return;

            _host = host;

            bool can = PrivilegeHelper.CanCaptureFrames;
            string health = host.FramesHealth ?? "";
            string note = host.FramesHealthNote ?? "";

            // 采集目标：实时显示采集器锁定的进程（名字 + PID），没有目标时直说原因。
            // 每秒刷新，所以前台一换窗口这里就跟着变；PID 露出来是为了和任务管理器对得上。
            string tgt = host.FramesTarget ?? "";
            int tgtPid = host.FramesTargetPid;
            if (tgt.Length == 0)
                TxtTarget.Text = UiText.T("L.TargetNone");
            else
                TxtTarget.Text = tgtPid > 0 ? (tgt + "  (" + tgtPid + ")") : tgt;

            if (!host.Frames.PresentMonFound)
            {
                SetStatus(StatusBad, UiText.T("L.StNoPresentMon"));
            }
            else if (!can)
            {
                SetStatus(StatusWarn, UiText.T("L.StNoAuth"));
            }
            else if (health == "ok")
            {
                SetStatus(StatusOk, UiText.T("L.StCapturing"));
            }
            else if (health == "starting")
            {
                SetStatus(StatusWarn, UiText.T("L.StStarting"));
            }
            else if (health == "recovering")
            {
                SetStatus(StatusWarn, UiText.T("L.StRecovering"));
            }
            else if (health == "whitelist")
            {
                // 白名单启用且当前程序不在名单内：帧数采集是程序主动停的，不是故障，不应引导「恢复」。
                SetStatus(StatusWarn, UiText.T("L.StWhitelistPaused"));
            }
            else if (health == "starved" || health == "stalled")
            {
                SetStatus(StatusWarn, UiText.F("L.StAutoRecover", note.Length > 0 ? note : UiText.T("L.StNoOutput")));
            }
            else if (health == "exhausted")
            {
                // 自动恢复已经连着失败多次：退避到 60 秒一轮，别让用户干等，直接给按钮
                SetStatus(StatusBad, UiText.F("L.StRetry", note.Length > 0 ? note : UiText.T("L.StExhausted")));
            }
            else
            {
                // 兜底：健康度还没算出来（启动最初的一瞬）
                SetStatus(host.FramesRunning ? StatusOk : StatusBad,
                          host.FramesRunning ? UiText.T("L.StCapturing") : UiText.F("L.StStartFailed", host.FramesDiagnostic));
            }

            RefreshPrivilegeUi();
            RefreshTempUi();
        }

        private void SetStatus(Brush dot, string text)
        {
            DotStatus.Fill = dot;
            TxtFrameStatus.Text = text;
        }

        private void RefreshPrivilegeUi()
        {
            if (_shotMode) return;

            bool can = PrivilegeHelper.CanCaptureFrames;

            // 有采集权限时「以管理员身份启动」就没有意义了，那个位置让给「恢复」；
            // 没权限时反过来——恢复按钮点了也建不起会话，只会让人白点一次。
            BtnElevate.IsEnabled = !PrivilegeHelper.IsElevated;
            BtnElevate.Visibility = can ? Visibility.Collapsed : Visibility.Visible;
            BtnRecover.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
            SyncMinHeightToContent();
        }

        /// <summary>
        /// 手动恢复采集。只置一个请求标志：真正拆会话/重建采集的动作在采样线程上做，
        /// 采集对象的生命周期归那条线程管，UI 线程直接动手会和它抢。
        /// </summary>
        private void OnRecoverClick(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;

            _host.RequestRecovery();
            SetStatus(StatusWarn, UiText.T("L.StRecovering"));

            // 恢复本身很快，但按钮要按住两秒：否则连点会把刚建起来的会话又拆掉
            BtnRecover.IsEnabled = false;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (s, a) =>
            {
                t.Stop();
                BtnRecover.IsEnabled = true;
            };
            t.Start();
        }

        /// <summary>
        /// 温度项的感叹号只在「组件确实没装」时出现 —— 那才是用户需要动手装东西的状态。
        ///
        /// no_access（装好了、但当前进程不是管理员）不再挂感叹号：组件已经在了，
        /// 用户装过一次就不该继续被提醒，而且面板底部「帧数、1% Low 与 CPU 温度需要
        /// 管理员权限」那句已经说清楚了，再挂一枚等于重复报警。
        /// 其它状态（读得到、架构不支持、装了也读不到）一律不打扰 —— 原因写在浮窗 tooltip 里。
        /// </summary>
        private void RefreshTempUi()
        {
            if (BtnTempWarn == null) return;

            if (_host == null || ChkCpuTemp.IsChecked != true)
            {
                BtnTempWarn.Visibility = Visibility.Collapsed;
                return;
            }

            if (_host.CpuTempState == "not_installed")
            {
                BtnTempWarn.Visibility = Visibility.Visible;
                BtnTempWarn.ToolTip = UiText.T("L.TempNeedDriver");
            }
            else
            {
                BtnTempWarn.Visibility = Visibility.Collapsed;
            }
        }

        private void OnTempWarnClick(object sender, RoutedEventArgs e)
        {
            if (_host == null) return;

            var mode = _host.CpuTempState == "no_access"
                ? DriverPromptWindow.Mode.Elevate
                : DriverPromptWindow.Mode.Install;

            DriverPromptWindow.ShowPrompt(this, mode, delegate
            {
                _host.ResetCpuTempProbe();
                RefreshTempUi();
            });

            RefreshTempUi();
        }

        // ==================================================================

        private void Collect()
        {
            _s.ShowCpu = ChkCpu.IsChecked == true;
            _s.ShowMemory = ChkMem.IsChecked == true;
            _s.ShowFps = ChkFps.IsChecked == true;
            _s.ShowLowFps = ChkLow.IsChecked == true;
            _s.ShowFrameTime = ChkFrameTime.IsChecked == true;
            _s.ShowVram = ChkVram.IsChecked == true;
            _s.ShowClock = ChkClock.IsChecked == true;
            _s.ShowUptime = ChkUptime.IsChecked == true;
            _s.ShowGpu = ChkGpu.IsChecked == true;
            _s.ShowCpuTemp = ChkCpuTemp.IsChecked == true;
            _s.ShowGpuTemp = ChkGpuTemp.IsChecked == true;
            _s.ShowGenFps = ChkGenFps.IsChecked == true;
            _s.ShowCpuPower = ChkCpuPower.IsChecked == true;
            _s.ShowGpuPower = ChkGpuPower.IsChecked == true;

            if (SegS.IsChecked == true) _s.SizeMode = "S";
            else if (SegL.IsChecked == true) _s.SizeMode = "L";
            else _s.SizeMode = "M";

            if (SegR250.IsChecked == true) _s.RefreshMs = 250;
            else if (SegR500.IsChecked == true) _s.RefreshMs = 500;
            else if (SegR1000.IsChecked == true) _s.RefreshMs = 1000;
            else _s.RefreshMs = 2000;

            if (SegThemeDark.IsChecked == true) _s.Theme = ThemeManager.Dark;
            else if (SegThemeAuto.IsChecked == true) _s.Theme = ThemeManager.Auto;
            else _s.Theme = ThemeManager.Light;

            _s.Opacity = SldOpacity.Value;
            _s.ShowOutline = ChkOutline.IsChecked == true;
            _s.ColumnLayout = _layoutColumn;

            var picked = CheckedColor();
            if (picked != null) _s.TextColor = picked;
            _s.ShowTrayIcon = ChkTray.IsChecked == true;
            _s.FollowTargetWindow = ChkFollowTarget.IsChecked == true;
            _s.DesktopMonitorEnabled = ChkDesktopMonitor.IsChecked == true;
            // WhitelistProcesses 由两个白名单按钮直接写进 _s（不再有输入框，不能在这里覆盖）
            _s.StartWithWindows = ChkStartup.IsChecked == true;
            // ItemOrder / NameXxx 不在这里读：它们由拖动与改名事件直接写进 _s，
            // 这里再读一遍反而会拿到界面初始化时的旧值。
        }

        private void Emit()
        {
            // 解析期与绑定期一律不回调，避免半构造状态下取值
            if (_loading || !IsLoaded) return;
            Collect();
            var h = SettingsChanged;
            if (h != null) h(this, _s.Clone());
        }

        private void OnAnyOptionChanged(object sender, RoutedEventArgs e) { Emit(); RefreshTempUi(); }

        /// <summary>逐项「名称」小开关：勾选 = 显示该显示项的前缀名，取消 = 只显示数值。</summary>
        private void OnLabelToggleChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var cb = sender as System.Windows.Controls.CheckBox;
            if (cb == null || cb.Tag == null) return;
            string key = cb.Tag.ToString();
            bool show = cb.IsChecked == true;
            bool hidden = _s.IsLabelHidden(key);
            if (show == !hidden) { Emit(); return; }
            _s.SetLabelHidden(key, !show);
            Emit();
        }

        private void OnGroupLabelToggleChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var cb = sender as System.Windows.Controls.CheckBox;
            if (cb == null || cb.Tag == null) return;
            string group = cb.Tag.ToString();
            bool show = cb.IsChecked == true;
            if (show == !_s.IsGroupLabelHidden(group)) { Emit(); return; }
            _s.SetGroupLabelHidden(group, !show);
            Emit();
        }

        private void RefreshLabelToggles()
        {
            bool old = _loading;
            _loading = true;
            try
            {
                foreach (var kv in _labelToggles)
                    kv.Value.IsChecked = !_s.IsLabelHidden(kv.Key);
                foreach (var kv in _groupToggles)
                    kv.Value.IsChecked = !_s.IsGroupLabelHidden(kv.Key);
            }
            finally { _loading = old; }
        }

        /// <summary>白名单管理：弹窗展示全部白名单程序（首字母正序、可逐项删除）。</summary>
        private void OnWhitelistManageClick(object sender, RoutedEventArgs e)
        {
            string current = (_s.WhitelistProcesses ?? "").Trim();
            string result = WhitelistManageWindow.Manage(this, current);
            if (result == null) return;
            if (result == current) return;
            _s.WhitelistProcesses = result;
            Emit();
        }

        /// <summary>快捷添加：弹出当前运行程序选择窗，确认后把选中的程序并入白名单（排序去重）。</summary>
        private void OnWhitelistPickClick(object sender, RoutedEventArgs e)
        {
            string current = (_s.WhitelistProcesses ?? "").Trim();
            string[] picked = WhitelistPickerWindow.Pick(this, current);
            if (picked == null || picked.Length == 0) return;

            string merged = ProcessWhitelist.Merge(current, picked);
            if (merged == current) return;
            _s.WhitelistProcesses = merged;
            Emit();
        }

        private void OnColorChanged(object sender, RoutedEventArgs e) { Emit(); }

        /// <summary>把配置里的颜色映射到对应色块；不在预设里就回落到白色。</summary>
        private void SelectColor(string hex)
        {
            string want = (hex ?? "").Trim().ToUpperInvariant();
            bool hit = false;
            foreach (var rb in AllSwatches())
            {
                string tag = ((string)rb.Tag ?? "").ToUpperInvariant();
                if (!hit && tag == want) { rb.IsChecked = true; hit = true; }
            }
            if (!hit) Sw0.IsChecked = true;
        }

        private string CheckedColor()
        {
            foreach (var rb in AllSwatches())
            {
                if (rb.IsChecked == true) return (string)rb.Tag;
            }
            return null;
        }

        private System.Windows.Controls.RadioButton[] AllSwatches()
        {
            return new[] { Sw0, Sw1, Sw2, Sw3, Sw4, Sw5 };
        }

        private void OnSizeChanged(object sender, RoutedEventArgs e) { Emit(); }

        private void OnRateChanged(object sender, RoutedEventArgs e) { Emit(); }

        /// <summary>
        /// 主题切换。这里立刻换，不等 SettingsChanged 绕回 App —— 否则「点了没反应」
        /// 的感觉非常明显（尤其是面板自己是浅色、用户正要点深色）。
        /// 托盘菜单是 WinForms，WPF 资源管不到，由 App.ApplySettings 里的同名判断补一次。
        /// </summary>
        private void OnThemeChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            ThemeManager.Apply(CollectTheme());
            // logo 固定用蓝底那版，不随主题换；这里重取只是为了 DPI 可能变了（换显示器后）
            ApplyLogo();
            Emit();
        }

        /// <summary>
        /// 横排 / 竖排一键切换。当前形态用强调色标出来，另一半用 hint 色，
        /// 不用读文字也知道自己现在在哪一档。
        /// </summary>
        private void OnLayoutClick(object sender, RoutedEventArgs e)
        {
            _layoutColumn = !_layoutColumn;
            RefreshLayoutUi();
            Emit();
        }

        /// <summary>
        /// 刷新横/竖排按钮两段文字的字色与提示语（字色表达当前形态）。
        /// 按钮宽度由 XAML 的 MinWidth 定死，切换形态时不动。
        /// </summary>
        private void RefreshLayoutUi()
        {
            if (TxtLayoutRow == null || TxtLayoutCol == null) return;
            TxtLayoutRow.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, _layoutColumn ? "TextHint" : "AccentText");
            TxtLayoutCol.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, _layoutColumn ? "AccentText" : "TextHint");
            if (BtnLayout != null) BtnLayout.ToolTip = UiText.T("L.LayoutTip");
        }

        /// <summary>标题右侧的版本标签：中文标题是「性能浮窗」，带上产品名才说得清是什么软件。</summary>
        private void RefreshProductTag()
        {
            if (TxtProduct == null) return;
            TxtProduct.Text = "HUDNote v" + AppInfo.CurrentVersion;
        }

        /// <summary>
        /// 标题栏 logo。资源是内嵌的 ico —— 和托盘、exe 文件图标同一份，不另画 PNG，
        /// 避免哪天又和文件图标长得不一样。
        ///
        /// **固定用蓝底那套，不跟主题换**：近黑底版压在深色标题栏上会整块融进背景，
        /// 只剩一根白线，看着像图标没加载；蓝底在浅色和深色标题栏上都立得住。
        /// 取帧按**物理像素**挑（150% 缩放下用 24px 帧而非 16px 拉伸），
        /// 否则白折线的边会糊成一条灰带。
        /// </summary>
        private void ApplyLogo()
        {
            const double side = 16;

            double dpi = 1.0;
            try { dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch (Exception) { }
            if (dpi <= 0) dpi = 1.0;

            ImgLogo.Source = IconAssets.Logo(false, (int)Math.Ceiling(side * dpi));
        }

        /// <summary>诊断用：当前标题栏 logo 的位图（验「深色主题下仍是蓝底」用）。</summary>
        public ImageSource LogoSource { get { return ImgLogo.Source; } }

        private string CollectTheme()
        {
            if (SegThemeDark.IsChecked == true) return ThemeManager.Dark;
            if (SegThemeAuto.IsChecked == true) return ThemeManager.Auto;
            return ThemeManager.Light;
        }


        private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtOpacity != null)
                TxtOpacity.Text = ((int)Math.Round(e.NewValue * 100)).ToString() + "%";
            Emit();
        }

        private void OnStartupChanged(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool want = ChkStartup.IsChecked == true;
            bool ok = StartupTask.Apply(want);

            if (!ok)
            {
                // 建 / 删任务失败就把界面拨回真实状态，不留下"看起来开了其实没开"的假象
                _loading = true;
                ChkStartup.IsChecked = StartupTask.IsEnabled();
                _loading = false;
                MessageBox.Show(this, UiText.T("L.ErrStartupWrite"),
                    UiText.T("L.AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Emit();
        }

        /// <summary>把位置档位点亮，-1 = 当前位置不在三档上（用户拖过）。</summary>
        public void SetPositionMode(int mode)
        {
            PosLeft.IsChecked = mode == 0;
            PosCenter.IsChecked = mode == 1;
            PosRight.IsChecked = mode == 2;
        }

        private void OnPositionPicked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            int mode = sender == PosLeft ? 0 : sender == PosCenter ? 1 : 2;
            SetPositionMode(mode);
            var h = PositionPicked;
            if (h != null) h(this, mode);
        }

        // ==================================================================
        // 屏幕切换（「左上」左边那枚小显示器）
        //
        // 为什么要有它：靠拖把浮窗挪到副屏，在混合 DPI 下最难做对，也最难用 ——
        // 用户想要的是「去 2 号屏」这个动作，不是一次精确拖拽。
        // 段数按实际屏数生成，单屏时整块隐藏（一枚按钮点了没反应比没有更糟）。
        // ==================================================================

        private string[] _screens = new string[0];

        /// <summary>诊断用：切换器本体与它的各段按钮。</summary>
        public FrameworkElement ScreenSegElement { get { return ScreenSeg; } }

        public FrameworkElement[] ScreenSegments()
        {
            var list = new System.Collections.Generic.List<FrameworkElement>();
            foreach (object c in ScreenHost.Children)
            {
                var fe = c as FrameworkElement;
                if (fe != null) list.Add(fe);
            }
            return list.ToArray();
        }

        /// <summary>按实际屏数重建切换器；current 是浮窗现在停在第几块（0 基）。</summary>
        public void SetScreens(string[] names, int current)
        {
            // 面板要能自己撑住：探针、单测都会直接建面板，不会先问浮窗要屏幕清单。
            if (names == null || names.Length == 0) names = QueryScreens();
            _screens = names ?? new string[0];

            // 超过 4 块屏就不再堆按钮了：4 段已经是这排能放下的上限，
            // 再多就溢出卡片。第 5 块屏及以后仍可以拖过去，只是这里不列。
            int count = Math.Min(_screens.Length, 4);

            ScreenHost.Children.Clear();
            ScreenSeg.Visibility = count >= 2 ? Visibility.Visible : Visibility.Collapsed;
            if (count < 2) return;

            for (int i = 0; i < count; i++) ScreenHost.Children.Add(BuildScreenSegment(i, i == current));
        }

        private static string[] QueryScreens()
        {
            try
            {
                var list = new System.Collections.Generic.List<string>();
                foreach (var sc in System.Windows.Forms.Screen.AllScreens) list.Add(sc.DeviceName);
                return list.ToArray();
            }
            catch (Exception) { return new string[0]; }
        }

        private System.Windows.Controls.Button BuildScreenSegment(int index, bool current)
        {
            // 传 key 而不是刷子：小显示器是逐层拼出来的（框、数字、支架、底座），
            // 每一层都要自己挂资源引用才能在换主题时一起变色。取一把刷子再分发下去，
            // 四层会同时冻在旧主题色上（v1.2.3 修）。
            string fgKey = current ? "AccentText" : "TextHint";

            var btn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("ScreenSegButton"),
                Tag = index,
                Content = MonitorGlyph(index + 1, fgKey, current),
                ToolTip = UiText.F("L.ScreenSwitchTip", index + 1),
            };
            if (current) btn.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentSoft");
            btn.Click += OnScreenPicked;
            return btn;
        }

        /// <summary>
        /// 小显示器图标：屏幕框里写着屏号，底下两根线当支架。
        /// 不用字体里的符号（🖥 / ▣）：那些字符在精简系统上会缺字形，
        /// 缺字形时 WPF 会回落到别的字体，尺寸和基线全变。
        /// </summary>
        private static FrameworkElement MonitorGlyph(int number, string fgKey, bool current)
        {
            var g = new System.Windows.Controls.Grid { Width = 16, Height = 14 };
            g.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(10.5) });
            g.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1.8) });
            g.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1.2) });

            var screen = new System.Windows.Controls.Border
            {
                BorderThickness = new Thickness(current ? 1.4 : 1.0),
                CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Top,
            };
            screen.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, fgKey);

            var num = new System.Windows.Controls.TextBlock
            {
                Text = number.ToString(),
                FontSize = 7.5,
                FontWeight = current ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
            };
            num.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, fgKey);
            screen.Child = num;
            System.Windows.Controls.Grid.SetRow(screen, 0);

            var stand = new System.Windows.Controls.Border
            {
                Width = 1.4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stand.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, fgKey);
            System.Windows.Controls.Grid.SetRow(stand, 1);

            var foot = new System.Windows.Controls.Border
            {
                Width = 7,
                Height = 1.2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            foot.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, fgKey);
            System.Windows.Controls.Grid.SetRow(foot, 2);

            g.Children.Add(screen);
            g.Children.Add(stand);
            g.Children.Add(foot);
            return g;
        }

        private void OnScreenPicked(object sender, RoutedEventArgs e)
        {
            var btn = sender as System.Windows.Controls.Button;
            if (btn == null || _loading) return;
            int index = btn.Tag is int ? (int)btn.Tag : 0;

            var h = ScreenPicked;
            if (h != null) h(this, index);
        }

        // ==================================================================
        // 显示 / 隐藏浮窗的全局热键
        //
        // 冲突检测靠系统：RegisterHotKey 失败就是 1409（已被占用），
        // 不需要自己维护一张「哪些软件用了哪些键」的表 —— 那种表永远不全。
        // ==================================================================

        private bool _capturingHotkey;

        /// <summary>诊断用：热键框与它当前显示的文字，供布局断言。</summary>
        public System.Windows.FrameworkElement HotkeyBoxElement { get { return HotkeyBox; } }
        public string HotkeyText { get { return TxtHotkey.Text; } }

        /// <summary>
        /// 诊断用：热键这一整行（输入框 + 右侧「常显 / 自动」）。
        /// v1.2.0 加了模式段之后，输入框不再与上面那排按钮右端重合 ——
        /// 对齐的判据要落到这一行整体上，不然改对了布局反而报错。
        /// </summary>
        public System.Windows.FrameworkElement HotkeyRowElement { get { return HotkeyRow; } }

        /// <summary>按主题取色：错误红与聚焦蓝都由主题决定，深色下用更亮的红才看得清。</summary>
        private void ShowHotkey(string spec, bool error, string errorText)
        {
            if (error)
            {
                TxtHotkey.Text = errorText;
                TxtHotkey.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Danger");
                HotkeyBox.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "Danger");
                return;
            }

            // 空闲态与文字色都走资源引用，而不是 new 一个固定画刷：
            // 换主题时这两处会自己跟着变，不用再手动回填（固定画刷是「切了主题还留一条浅蓝边」的元凶）。
            HotkeyBox.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "WindowBorder");
            if (string.IsNullOrEmpty(spec))
            {
                TxtHotkey.Text = UiText.T("L.HotkeyNone");
                TxtHotkey.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextSecondary");
            }
            else
            {
                TxtHotkey.Text = HotkeyService.Pretty(spec);
                TxtHotkey.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextPrimary");
            }
        }

        private void OnHotkeyBoxClick(object sender, MouseButtonEventArgs e)
        {
            if (_loading) return;
            _capturingHotkey = true;
            TxtHotkey.Text = UiText.T("L.HotkeyPressing");
            TxtHotkey.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextSecondary");
            HotkeyBox.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "Accent");
            Keyboard.Focus(HotkeyBox);
            e.Handled = true;
        }

        private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
        {
            if (!_capturingHotkey) return;
            e.Handled = true;

            // 按住 Alt 时 WPF 给的是 Key.System，真正的主键在 SystemKey 里
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape) { EndHotkeyCapture(); return; }
            if (key == Key.Back || key == Key.Delete) { SetHotkey(""); return; }

            // 只按了修饰键，继续等主键
            if (!HotkeyService.IsRealKey(key)) return;

            ModifierKeys mods = Keyboard.Modifiers;
            if (!HotkeyService.IsAcceptable(mods, key))
            {
                // 纯字母/数字会抢走全局输入，必须带修饰键
                EndHotkeyCapture();
                MessageBox.Show(this, UiText.T("L.ErrNeedModifier"),
                                UiText.T("L.HotkeyLabel"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SetHotkey(HotkeyService.Format(mods, key));
        }

        private void OnHotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            // 点到别处就等于放弃这次修改，不要把半截状态留在界面上
            if (_capturingHotkey) EndHotkeyCapture();
        }

        private void EndHotkeyCapture()
        {
            _capturingHotkey = false;
            Keyboard.ClearFocus();
            ShowHotkey(_s.Hotkey, false, null);
        }

        private void SetHotkey(string spec)
        {
            string old = HotkeyService.Current;
            string err;
            if (HotkeyService.Apply(spec, out err))
            {
                _s.Hotkey = spec;
                _capturingHotkey = false;
                Keyboard.ClearFocus();
                ShowHotkey(spec, false, null);
                Emit();
                MessageBox.Show(this,
                    string.IsNullOrEmpty(spec) ? UiText.T("L.HotkeyClear")
                                               : UiText.F("L.HotkeySet", HotkeyService.Pretty(spec)),
                    UiText.T("L.HotkeyLabel"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 注册失败时旧键已经被解掉了，必须抢回来：
            // 否则用户只是「试一下别的键」，原来能用的热键就没了。
            if (!string.IsNullOrEmpty(old))
            {
                string ignored;
                HotkeyService.Apply(old, out ignored);
            }
            _capturingHotkey = false;
            Keyboard.ClearFocus();
            ShowHotkey(_s.Hotkey, false, null);
            MessageBox.Show(this, err, UiText.T("L.HotkeyLabel"),
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void OnElevateClick(object sender, RoutedEventArgs e)
        {
            // --takeover：提权后的新进程要等旧实例释放单实例互斥体再继续，
            // 否则它会误判「已有实例」并立刻退出（表现为点了 UAC 之后什么都没发生）。
            string err = PrivilegeHelper.RestartElevated("--startup --takeover");
            if (err == null)
            {
                TxtFrameStatus.Text = UiText.T("L.ElevateRestart");
                var h = ExitRequested;
                if (h != null) h(this, EventArgs.Empty);
            }
            else
            {
                TxtFrameStatus.Text = err;
                MessageBox.Show(this, UiText.F("L.ElevateManual", err),
                    UiText.T("L.AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnResetDefaults(object sender, RoutedEventArgs e)
        {
            var d = new AppSettings { FirstRunDone = true };
            Bind(d);
            var h = SettingsChanged;
            if (h != null) h(this, d.Clone());
        }

        private void OnAboutClick(object sender, RoutedEventArgs e)
        {
            // 模态子窗：版本信息是个「看一眼就走」的小面板，没必要管理多实例。
            // Owner 指到本窗口，跟随居中；主面板此时不可点，避免把子窗盖到后面找不着。
            var w = new AboutWindow { Owner = this };
            w.ShowDialog();
        }

        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        // ---- v2.4.5：窗口可手动拉伸，但不允许小于首次显示时的固定尺寸 ----
        private bool _boundsFrozen;
        private double _baseMinHeight;
        private bool _syncingMinHeight;

        /// <summary>
        /// 首次 Loaded 时把 SizeToContent=Height 量出来的内容高度冻结成 MinHeight，再切回手动尺寸。
        /// 之后用户可拉大窗口，但宽度/高度都不会低于这一刻的大小；不冻结的话 SizeToContent
        /// 会一直按内容改高度，从底边往下拉也拉不动。
        /// </summary>
        private void InitResizableBounds()
        {
            if (_boundsFrozen) return;
            _boundsFrozen = true;
            double w = Math.Ceiling(ActualWidth);
            // 用内容期望高度而不是此刻的 ActualHeight：Loaded 时窗口可能还带着一帧过渡尺寸，
            // 旧固定窗的基准高度应以 MeasureContentHeight 算出的值为准。
            double h = Math.Ceiling(ActualHeight);
            var root = Content as FrameworkElement;
            if (root != null)
            {
                root.Measure(new Size(Math.Max(Width, w), double.PositiveInfinity));
                h = Math.Ceiling(root.DesiredSize.Height);
            }
            _baseMinHeight = h;
            MinWidth = Math.Max(MinWidth, w);
            MinHeight = Math.Max(MinHeight, h);
            SizeToContent = SizeToContent.Manual;
            Width = w;
            Height = h;
        }

        /// <summary>
        /// 内容变高（例如未提权时多出「以管理员身份启动」按钮）时同步抬高最小高度并撑开窗口，
        /// 避免冻结高度后内容被裁掉。只在需要变高时动，不缩小 MinHeight。
        /// </summary>
        private void SyncMinHeightToContent()
        {
            if (!_boundsFrozen || _syncingMinHeight) return;
            var root = Content as FrameworkElement;
            if (root == null) return;
            _syncingMinHeight = true;
            try
            {
                double w = Math.Max(MinWidth, ActualWidth);
                root.Measure(new Size(w, double.PositiveInfinity));
                double need = Math.Ceiling(root.DesiredSize.Height);
                double target = Math.Max(_baseMinHeight, need);
                if (target > MinHeight + 0.5)
                {
                    MinHeight = target;
                    if (ActualHeight < target - 0.5) Height = target;
                }
            }
            catch (Exception) { }
            finally { _syncingMinHeight = false; }
        }

        /// <summary>诊断用：内容变高后按真实路径重算最小高度（等价于 RefreshPrivilegeUi 末尾那次调用）。</summary>
        public void FitHeightToContentForAudit()
        {
            SyncMinHeightToContent();
            UpdateLayout();
        }

        /// <summary>诊断用：是否已切换成可手动拉伸（SizeToContent=Manual + MinWidth/MinHeight 已冻结）。</summary>
        public bool ResizableForAudit { get { return _boundsFrozen && SizeToContent == SizeToContent.Manual && MinWidth >= 940; } }
        public double MinWidthForAudit { get { return MinWidth; } }
        public double MinHeightForAudit { get { return MinHeight; } }

        // ================= v3.1.0：双 Tab 与游戏日历 =================

        private int _calYear = DateTime.Now.Year;
        private int _calMonth = DateTime.Now.Month;
        private RunCountMode _calMode = RunCountMode.ByStart;
        private int _activeTab;                // 0 监控设置 / 1 日历总览 / 2 游戏档案
        private MonthSummary _lastCalSummary;
        private List<UsageSession> _lastCalSessions = new List<UsageSession>();
        private StatsRange _calStatsRange = StatsRange.Month;
        private DateTime? _calSelected;
        private DateTime _calClearArmedUntil = DateTime.MinValue;
        private DispatcherTimer _calClearTimer;

        /// <summary>标题栏主 Tab 切换：监控设置 / 日历总览 / 游戏档案（只改三块内容的可见性，不新建窗口）。</summary>
        private void OnTabChecked(object sender, RoutedEventArgs e)
        {
            if (TabArchive == null || TabCalendar == null || ContentRoot == null) return;
            int tab = TabArchiveBtn != null && TabArchiveBtn.IsChecked == true ? 2
                    : TabCalendarBtn != null && TabCalendarBtn.IsChecked == true ? 1 : 0;
            if (tab == _activeTab) return;
            _activeTab = tab;
            if (!string.IsNullOrEmpty(_activeNameKey)) CloseNamePopup(_activeNameKey);
            CancelDrag();
            ContentRoot.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
            TabCalendar.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
            TabArchive.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
            if (tab == 1) RefreshCalendar();
            if (tab == 2) RefreshArchive();
            UpdateLayout();
            SyncMinHeightToContent();
        }

        private void OnCalendarModeChanged(object sender, RoutedEventArgs e)
        {
            if (CalModeStart == null || CalModeActive == null || _activeTab != 1) return;
            _calMode = CalModeActive.IsChecked == true ? RunCountMode.ByActiveDay : RunCountMode.ByStart;
            RefreshCalendar();
        }

        private void OnCalendarPrevMonth(object sender, RoutedEventArgs e) { ShiftCalendarMonth(-1); }
        private void OnCalendarNextMonth(object sender, RoutedEventArgs e) { ShiftCalendarMonth(1); }
        private void OnCalendarPrevYear(object sender, RoutedEventArgs e) { ShiftCalendarYear(-1); }
        private void OnCalendarNextYear(object sender, RoutedEventArgs e) { ShiftCalendarYear(1); }

        private void ShiftCalendarMonth(int delta)
        {
            var d = new DateTime(_calYear, _calMonth, 1).AddMonths(delta);
            _calYear = d.Year;
            _calMonth = d.Month;
            RefreshCalendar();
        }

        private void ShiftCalendarYear(int delta)
        {
            int y = _calYear + delta;
            if (y < 1990) y = 1990;
            if (y > 2100) y = 2100;
            if (y == _calYear) return;
            _calYear = y;
            RefreshCalendar();
        }

        private void RefreshCalendar()
        {
            if (TxtCalMonth == null || CalGrid == null) return;
            List<UsageSession> all;
            try { all = UsageStore.ReadSessions(); }
            catch (Exception) { all = new List<UsageSession>(); }
            _lastCalSessions = all;
            MonthSummary sum;
            try
            {
                sum = UsageCalendar.Build(all, _calYear, _calMonth, _calMode);
            }
            catch (Exception)
            {
                sum = UsageCalendar.Build(new List<UsageSession>(), _calYear, _calMonth, _calMode);
            }
            _lastCalSummary = sum;
            _calSelected = null;
            DisarmCalendarClear();
            if (CalendarMonthPane != null) CalendarMonthPane.Visibility = Visibility.Visible;
            if (CalendarDayPane != null) CalendarDayPane.Visibility = Visibility.Collapsed;
            TxtCalMonth.Text = string.Format(UiText.T("L.CalendarMonthFormat"), sum.Year, sum.Month);
            TxtCalTotalDur.Text = sum.TotalDurationSec > 0 ? UsageCalendar.FormatDuration(sum.TotalDurationSec) : "—";
            TxtCalRuns.Text = sum.TotalRuns.ToString();
            TxtCalDays.Text = sum.ActiveDays.ToString();
            TxtCalEnergy.Text = sum.TotalEnergyWh.HasValue ? UsageCalendar.FormatEnergyWh(sum.TotalEnergyWh.Value) : "—";
            BuildCalCells(sum);
            BuildCalStats(sum);
        }

        private static double HeatOpacity(int level)
        {
            switch (level)
            {
                case 1: return 0.12;
                case 2: return 0.24;
                case 3: return 0.38;
                case 4: return 0.56;
                default: return 0;
            }
        }

        private static string ShortDuration(double sec)
        {
            if (sec <= 0) return "";
            if (sec >= 3600) return string.Format("{0:0.#} 小时", sec / 3600.0);
            if (sec >= 60) return string.Format("{0:0} 分", sec / 60.0);
            return string.Format("{0:0} 秒", sec);
        }

        private TextBlock CalendarHint(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            return tb;
        }

        private void BuildCalCells(MonthSummary sum)
        {
            CalGrid.Children.Clear();
            if (sum.Days.Count == 0) return;
            int lead = ((int)sum.Days[0].Date.DayOfWeek + 6) % 7;   // 周一起始
            for (int i = 0; i < 42; i++)
            {
                int idx = i - lead;
                int row = i / 7, col = i % 7;
                if (idx < 0 || idx >= sum.Days.Count)
                {
                    var blank = new Border { Margin = new Thickness(3) };
                    Grid.SetRow(blank, row);
                    Grid.SetColumn(blank, col);
                    CalGrid.Children.Add(blank);
                    continue;
                }
                CalendarDay d = sum.Days[idx];
                bool has = d.DurationSec > 0;
                var cell = new Border
                {
                    Margin = new Thickness(3),
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Transparent
                };
                cell.SetResourceReference(Border.BackgroundProperty, "SoftBox");
                if (has) cell.ToolTip = string.Format(UiText.T("L.CalendarDayTip"), sum.Month, d.Date.Day,
                    UsageCalendar.FormatDuration(d.DurationSec), d.Runs) + (string.IsNullOrEmpty(d.Games) ? "" : "\n" + d.Games);
                bool selected = _calSelected.HasValue && _calSelected.Value == d.Date.Date;
                if (selected || d.Date.Date == DateTime.Today) cell.SetResourceReference(Border.BorderBrushProperty, "Accent");
                DateTime cellDate = d.Date.Date;
                cell.Cursor = Cursors.Hand;
                cell.MouseLeftButtonUp += (s, ee) => OnCalendarDayClick(cellDate);

                var g = new Grid();
                if (has)
                {
                    var heat = new Border { CornerRadius = new CornerRadius(7), Opacity = HeatOpacity(d.HeatLevel) };
                    heat.SetResourceReference(Border.BackgroundProperty, "Accent");
                    g.Children.Add(heat);
                }
                var num = new TextBlock
                {
                    Text = d.Date.Day.ToString(),
                    FontSize = 12,
                    FontWeight = has ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(7, 5, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
                num.SetResourceReference(TextBlock.ForegroundProperty, has ? "TextPrimary" : "TextSecondary");
                g.Children.Add(num);
                if (has)
                {
                    var dur = new TextBlock
                    {
                        Text = ShortDuration(d.DurationSec),
                        FontSize = 10.5,
                        Margin = new Thickness(7, 0, 0, 5),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    dur.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                    g.Children.Add(dur);
                }
                cell.Child = g;
                if (cell.ToolTip != null) ToolTipService.SetInitialShowDelay(cell, 250);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                CalGrid.Children.Add(cell);
            }
        }

        private void BuildCalStats(MonthSummary sum)
        {
            CalStatsHost.Children.Clear();
            List<GameMonthStat> games;
            try
            {
                games = UsageCalendar.GameStats(_lastCalSessions ?? new List<UsageSession>(),
                    _calYear, _calMonth, _calStatsRange, _calMode);
            }
            catch (Exception) { games = new List<GameMonthStat>(); }
            if (games.Count == 0)
            {
                CalStatsHost.Children.Add(CalendarHint(UiText.T("L.CalendarNoData")));
                return;
            }
            int n = Math.Min(6, games.Count);
            for (int i = 0; i < n; i++)
            {
                GameMonthStat gm = games[i];
                var block = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 0) };
                var head = new Grid();
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = new TextBlock
                {
                    Text = gm.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 8, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = gm.Name
                };
                name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                string durText = UsageCalendar.FormatDuration(gm.DurationSec) + " · "
                                 + string.Format(UiText.T("L.CalendarRunsUnit"), gm.Runs);
                if (gm.EnergyWh.HasValue) durText += " · " + EnergyPart(gm.EnergyWh);
                var dur = new TextBlock
                {
                    Text = durText,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                dur.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                Grid.SetColumn(name, 0);
                Grid.SetColumn(dur, 1);
                head.Children.Add(name);
                head.Children.Add(dur);
                block.Children.Add(head);

                var fpsParts = new List<string>();
                AddMetricPart(fpsParts, AvgMetricLabel("fps"), gm.AvgFps, "0.0", "");
                AddMetricPart(fpsParts, AvgMetricLabel("low"), gm.Low1Pct, "0.0", "");
                AddMetricPart(fpsParts, AvgMetricLabel("ft"), gm.AvgFrameTimeMs, "0.0", " ms");
                if (fpsParts.Count > 0) block.Children.Add(DayDetailLine(string.Join(" · ", fpsParts.ToArray())));

                var useParts = new List<string>();
                AddMetricPart(useParts, AvgMetricLabel("cpu"), gm.AvgCpuPct, "0", "%");
                AddMetricPart(useParts, AvgMetricLabel("gpu"), gm.AvgGpuPct, "0", "%");
                if (useParts.Count > 0) block.Children.Add(DayDetailLine(string.Join(" · ", useParts.ToArray())));

                var powParts = new List<string>();
                AddMetricPart(powParts, AvgMetricLabel("cpup"), gm.AvgCpuPowerW, "0.0", " W");
                AddMetricPart(powParts, AvgMetricLabel("gpup"), gm.AvgGpuPowerW, "0.0", " W");
                if (powParts.Count > 0) block.Children.Add(DayDetailLine(string.Join(" · ", powParts.ToArray())));
                CalStatsHost.Children.Add(block);
            }
            if (games.Count > n)
            {
                var more = CalendarHint(string.Format(UiText.T("L.CalendarStatsMore"), games.Count - n));
                more.Margin = new Thickness(0, 6, 0, 0);
                CalStatsHost.Children.Add(more);
            }
        }

        private void OnCalendarRangeChanged(object sender, RoutedEventArgs e)
        {
            if (_loading || CalRangeMonth == null) return;
            _calStatsRange = CalRange3M.IsChecked == true ? StatsRange.Last3Months
                          : CalRangeYear.IsChecked == true ? StatsRange.Year
                          : CalRangeAll.IsChecked == true ? StatsRange.All : StatsRange.Month;
            if (_activeTab == 1 && _lastCalSummary != null) BuildCalStats(_lastCalSummary);
        }

        // ---- v3.2.0：按日期明细回看 + 记录保留 / 清空 ----

        private void OnCalendarDayClick(DateTime date)
        {
            if (_lastCalSummary == null) return;
            _calSelected = date.Date;
            BuildCalCells(_lastCalSummary);
            BuildDayDetail(date.Date);
            CalendarMonthPane.Visibility = Visibility.Collapsed;
            CalendarDayPane.Visibility = Visibility.Visible;
        }

        private void OnCalendarDayBackClick(object sender, RoutedEventArgs e)
        {
            _calSelected = null;
            if (_lastCalSummary != null) BuildCalCells(_lastCalSummary);
            CalendarDayPane.Visibility = Visibility.Collapsed;
            CalendarMonthPane.Visibility = Visibility.Visible;
        }

        private static string ClockOf(string text)
        {
            DateTime t;
            if (UsageTime.TryParseLocal(text, out t)) return t.ToString("HH:mm");
            return "";
        }

        private static void AddMetricPart(List<string> parts, string label, double? v, string fmt, string unit)
        {
            if (!v.HasValue) return;
            parts.Add(label + " " + v.Value.ToString(fmt) + unit);
        }

        private TextBlock DayDetailLine(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            return tb;
        }

        private sealed class CalDayEntry
        {
            public DateTime Start;
            public UsageSession Session;
            public double DayDuration;
        }

        private void BuildDayDetail(DateTime date)
        {
            List<UsageSession> all;
            try { all = UsageStore.ReadSessions(); }
            catch (Exception) { all = new List<UsageSession>(); }
            double dayDur = 0;
            double dayEnergy = 0;
            bool dayEnergyAny = false;
            var list = new List<CalDayEntry>();
            for (int i = 0; i < all.Count; i++)
            {
                UsageSession s = all[i];
                if (s == null) continue;
                double dur = 0;
                try
                {
                    var parts = UsageTime.SplitByLocalDay(s);
                    for (int k = 0; k < parts.Count; k++)
                        if (parts[k].Key.Date == date) dur += parts[k].Value;
                }
                catch (Exception) { continue; }
                if (dur <= 0) continue;
                dayDur += dur;
                double? en = UsageCalendar.EstimateEnergyWh(s.AvgCpuPowerW, s.AvgGpuPowerW, dur);
                if (en.HasValue) { dayEnergy += en.Value; dayEnergyAny = true; }
                DateTime st;
                if (!UsageTime.TryParseLocal(s.StartLocal, out st)) st = DateTime.MinValue;
                list.Add(new CalDayEntry { Start = st, Session = s, DayDuration = dur });
            }
            list.Sort((a, b) => b.Start.CompareTo(a.Start));        // 最近的排前面
            TxtCalDayTitle.Text = string.Format(UiText.T("L.CalendarDayTitle"), date.Month, date.Day);
            if (list.Count == 0)
            {
                TxtCalDaySub.Text = UiText.T("L.CalendarDayNoData");
            }
            else
            {
                string sub = string.Format(UiText.T("L.CalendarDaySub"), list.Count, UsageCalendar.FormatDuration(dayDur));
                if (dayEnergyAny) sub += " · " + EnergyPart(dayEnergy);
                TxtCalDaySub.Text = sub;
            }
            CalDayHost.Children.Clear();
            int show = Math.Min(6, list.Count);
            for (int i = 0; i < show; i++) CalDayHost.Children.Add(BuildSessionCard(list[i].Session, list[i].DayDuration));
            if (list.Count > show)
            {
                var more = CalendarHint(string.Format(UiText.T("L.CalendarDayMore"), list.Count - show));
                more.Margin = new Thickness(0, 2, 0, 0);
                CalDayHost.Children.Add(more);
            }
        }

        private FrameworkElement BuildSessionCard(UsageSession s, double dayDuration)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "SoftBox");
            card.SetResourceReference(Border.BorderBrushProperty, "SegBorder");
            var sp = new StackPanel();

            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            string name = ProcessWhitelist.Normalize(s.Name);
            if (name.Length == 0 && !string.IsNullOrEmpty(s.ExePath))
            {
                try { name = ProcessWhitelist.Normalize(Path.GetFileName(s.ExePath)); } catch (Exception) { }
            }
            var title = new TextBlock
            {
                Text = name.Length > 0 ? name : "—",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            string from = ClockOf(s.StartLocal), to = ClockOf(s.EndLocal);
            string rightText = (from.Length > 0 ? from + (to.Length > 0 ? "–" + to : "") + " · " : "")
                               + UsageCalendar.FormatDuration(dayDuration);
            double? fee = UsageCalendar.EstimateEnergyWh(s.AvgCpuPowerW, s.AvgGpuPowerW, dayDuration);
            if (fee.HasValue) rightText += " · " + EnergyPart(fee);
            var right = new TextBlock { Text = rightText, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            right.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            Grid.SetColumn(title, 0);
            Grid.SetColumn(right, 1);
            head.Children.Add(title);
            head.Children.Add(right);
            sp.Children.Add(head);

            var fpsParts = new List<string>();
            AddMetricPart(fpsParts, AvgMetricLabel("fps"), s.AvgFps, "0.0", "");
            AddMetricPart(fpsParts, AvgMetricLabel("low"), s.Low1Pct, "0.0", "");
            AddMetricPart(fpsParts, AvgMetricLabel("ft"), s.AvgFrameTimeMs, "0.0", " ms");
            if (fpsParts.Count > 0) sp.Children.Add(DayDetailLine(string.Join(" · ", fpsParts.ToArray())));

            var useParts = new List<string>();
            AddMetricPart(useParts, AvgMetricLabel("cpu"), s.AvgCpuPct, "0", "%");
            AddMetricPart(useParts, AvgMetricLabel("gpu"), s.AvgGpuPct, "0", "%");
            if (useParts.Count > 0) sp.Children.Add(DayDetailLine(string.Join(" · ", useParts.ToArray())));

            var powParts = new List<string>();
            AddMetricPart(powParts, AvgMetricLabel("cpup"), s.AvgCpuPowerW, "0.0", " W");
            AddMetricPart(powParts, AvgMetricLabel("gpup"), s.AvgGpuPowerW, "0.0", " W");
            if (powParts.Count > 0) sp.Children.Add(DayDetailLine(string.Join(" · ", powParts.ToArray())));

            card.Child = sp;
            return card;
        }

        private void OnCalendarRetentionChanged(object sender, RoutedEventArgs e)
        {
            if (_loading || CalRet6 == null || _s == null) return;
            int months = CalRet6.IsChecked == true ? 6
                       : CalRet12.IsChecked == true ? 12
                       : CalRet24.IsChecked == true ? 24 : 0;
            if (_s.UsageRetentionMonths == months) return;
            _s.UsageRetentionMonths = months;
            if (months > 0)
            {
                int removed = 0;
                try { removed = UsageStore.Prune(months, DateTime.Now); } catch (Exception) { }
                if (removed > 0)
                {
                    Emit();
                    RefreshCalendar();
                    return;
                }
            }
            Emit();
        }

        private void OnCalendarClearClick(object sender, RoutedEventArgs e)
        {
            if (DateTime.Now <= _calClearArmedUntil)
            {
                DisarmCalendarClear();
                try { UsageStore.ClearAll(); } catch (Exception) { }
                RefreshCalendar();
                return;
            }
            _calClearArmedUntil = DateTime.Now.AddSeconds(3.5);
            BtnCalClear.Content = UiText.T("L.CalendarClearConfirm");
            BtnCalClear.SetResourceReference(Control.ForegroundProperty, "Danger");
            if (_calClearTimer == null)
            {
                _calClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _calClearTimer.Tick += (s2, e2) => { if (DateTime.Now > _calClearArmedUntil) DisarmCalendarClear(); };
            }
            _calClearTimer.Start();
        }

        private void DisarmCalendarClear()
        {
            _calClearArmedUntil = DateTime.MinValue;
            if (_calClearTimer != null) _calClearTimer.Stop();
            if (BtnCalClear != null)
            {
                BtnCalClear.ClearValue(Control.ForegroundProperty);
                BtnCalClear.Content = UiText.T("L.CalendarClear");
            }
        }

        /// <summary>诊断用：切到游戏日历页（等同点标题栏的「游戏日历」）。</summary>
        public void ShowCalendarForAudit()
        {
            if (TabCalendarBtn == null) return;
            TabCalendarBtn.IsChecked = true;
            if (_activeTab != 1) OnTabChecked(TabCalendarBtn, null);
            UpdateLayout();
        }

        /// <summary>诊断用：切换游戏统计的时间范围（走与点 Seg 相同的 Checked 事件链）。</summary>
        public void ShowCalendarStatsRangeForAudit(StatsRange range)
        {
            if (CalRangeMonth == null) return;
            if (range == StatsRange.Last3Months) CalRange3M.IsChecked = true;
            else if (range == StatsRange.Year) CalRangeYear.IsChecked = true;
            else if (range == StatsRange.All) CalRangeAll.IsChecked = true;
            else CalRangeMonth.IsChecked = true;
            UpdateLayout();
        }

        /// <summary>诊断用：打开某一天的明细（等同点热力图格子）；date 不在当前显示月份时先切过去。</summary>
        public void ShowCalendarDayForAudit(DateTime date)
        {
            if (_activeTab != 1) ShowCalendarForAudit();
            if (date.Year != _calYear || date.Month != _calMonth)
            {
                _calYear = date.Year;
                _calMonth = date.Month;
                RefreshCalendar();
            }
            OnCalendarDayClick(date.Date);
            UpdateLayout();
        }

        /// <summary>诊断用：当日明细可见性、条目数与边界检查。</summary>
        public string CalendarDayAuditReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Format("dayPane={0}  monthPane={1}  dayRows={2}  title={3}  sub={4}",
                CalendarDayPane.Visibility, CalendarMonthPane.Visibility, CalDayHost.Children.Count,
                TxtCalDayTitle.Text, TxtCalDaySub.Text));
            double hostBottom = CalDayHost.TranslatePoint(new Point(0, CalDayHost.ActualHeight), this).Y;
            double paneBottom = CalendarDayPane.TranslatePoint(new Point(0, CalendarDayPane.ActualHeight), this).Y;
            bool ok = hostBottom <= paneBottom + 1.0 && paneBottom <= ActualHeight + 1.0
                      && CalendarDayPane.Visibility == Visibility.Visible;
            sb.AppendLine(string.Format("dayBounds: hostBottom={0:0.0} paneBottom={1:0.0} windowH={2:0.0} => {3}",
                hostBottom, paneBottom, ActualHeight, ok ? "OK" : "FAIL"));
            return sb.ToString();
        }

        /// <summary>诊断用：当前 Tab、日历数据与边界检查。</summary>
        public string CalendarAuditReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Format("tab={0}  window={1:0.0} x {2:0.0}  min={3:0.0} x {4:0.0}  needH={5:0.0}",
                _activeTab == 1 ? "calendar" : _activeTab == 2 ? "archive" : "monitor",
                ActualWidth, ActualHeight, MinWidth, MinHeight,
                MeasureContentHeight().Height));
            sb.AppendLine(string.Format("month={0}  total={1}  runs={2}  days={3}  mode={4}",
                TxtCalMonth.Text, TxtCalTotalDur.Text, TxtCalRuns.Text, TxtCalDays.Text,
                _calMode == RunCountMode.ByActiveDay ? "active-day" : "start"));
            sb.AppendLine(string.Format("cells={0}  statRows={1}  range={2}",
                CalGrid.Children.Count, CalStatsHost.Children.Count, _calStatsRange));
            double gridBottom = CalGrid.TranslatePoint(new Point(0, CalGrid.ActualHeight), this).Y;
            double cardBottom = CardCalendar.TranslatePoint(new Point(0, CardCalendar.ActualHeight), this).Y;
            double calRight = TabCalendar.TranslatePoint(new Point(TabCalendar.ActualWidth, 0), this).X;
            bool ok = gridBottom <= cardBottom + 1.0 && cardBottom <= ActualHeight + 1.0 && calRight <= ActualWidth + 1.0;
            sb.AppendLine(string.Format("bounds: gridBottom={0:0.0} cardBottom={1:0.0} windowH={2:0.0}  calendarRight={3:0.0} windowW={4:0.0} => {5}",
                gridBottom, cardBottom, ActualHeight, calRight, ActualWidth, ok ? "OK" : "FAIL"));
            return sb.ToString();
        }

        // ================= v3.2.0 第三页：游戏档案 =================

        private const int ArchivePageSize = 8;
        private const int ArchiveSessionPageSize = 4;
        private const int ArchiveTrendMonths = 6;
        private List<UsageSession> _archiveAll = new List<UsageSession>();
        private List<GameMonthStat> _archiveGames = new List<GameMonthStat>();
        private int _archivePage;
        private string _archSelExe = "";
        private string _archSelName = "";
        private bool _archHasSel;
        private int _archiveMonthYear;
        private int _archiveMonthMonth;
        private List<UsageSession> _archSessions = new List<UsageSession>();
        private int _archSessPage;

        private static bool SameArchiveGame(string exeA, string nameA, string exeB, string nameB)
        {
            string ea = (exeA ?? "").Trim(), eb = (exeB ?? "").Trim();
            if (ea.Length > 0 || eb.Length > 0) return string.Equals(ea, eb, StringComparison.OrdinalIgnoreCase);
            return ProcessWhitelist.Normalize(nameA) == ProcessWhitelist.Normalize(nameB);
        }

        private void RefreshArchive()
        {
            if (ArchiveGameHost == null) return;
            List<UsageSession> all;
            try { all = UsageStore.ReadSessions(); }
            catch (Exception) { all = new List<UsageSession>(); }
            _archiveAll = all;
            List<GameMonthStat> games;
            try
            {
                games = UsageCalendar.GameStats(all, DateTime.Today.Year, DateTime.Today.Month, StatsRange.All, _calMode);
            }
            catch (Exception) { games = new List<GameMonthStat>(); }
            _archiveGames = games;

            int sel = -1;
            for (int i = 0; i < games.Count; i++)
                if (SameArchiveGame(games[i].ExePath, games[i].Name, _archSelExe, _archSelName)) { sel = i; break; }
            if (sel < 0)
            {
                sel = games.Count > 0 ? 0 : -1;
                _archSelExe = sel >= 0 ? (games[sel].ExePath ?? "") : "";
                _archSelName = sel >= 0 ? (games[sel].Name ?? "") : "";
                _archSessPage = 0;
            }
            _archHasSel = sel >= 0;
            int pages = Math.Max(1, (games.Count + ArchivePageSize - 1) / ArchivePageSize);
            if (_archivePage >= pages) _archivePage = pages - 1;
            if (_archivePage < 0) _archivePage = 0;
            if (_archiveMonthYear == 0)
            {
                _archiveMonthYear = _calYear;
                _archiveMonthMonth = _calMonth;
            }
            BuildArchiveGameList();
            BuildArchiveDetail();
        }

        /// <summary>聚合/场次均值指标的显示标签：平均 + 默认项名（1% Low 前留一个空格）。</summary>
        private static string AvgMetricLabel(string key)
        {
            return UiText.T("L.MetricAvgPrefix") + (key == "low" ? " " : "") + AppSettings.DefaultMetricName(key);
        }

        private static string EnergyPart(double? wh)
        {
            return wh.HasValue
                ? string.Format(UiText.T("L.CalendarEnergyPrefix"), UsageCalendar.FormatEnergyWh(wh.Value))
                : "";
        }

        private readonly Dictionary<string, ImageSource> _exeIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _exeIconMiss = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>读 exe 的程序图标（28px 左右够用）；文件不在或提取失败返回 null，由调用方回退首字徽章。</summary>
        private ImageSource ExeIconFor(string exePath)
        {
            string p = (exePath ?? "").Trim().Trim('"');
            if (p.Length == 0) return null;
            ImageSource cached;
            if (_exeIconCache.TryGetValue(p, out cached)) return cached;
            if (_exeIconMiss.Contains(p)) return null;
            try
            {
                if (!File.Exists(p)) { _exeIconMiss.Add(p); return null; }
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(p))
                {
                    if (ico == null) { _exeIconMiss.Add(p); return null; }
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
                        _exeIconCache[p] = bi;
                        return bi;
                    }
                }
            }
            catch (Exception) { _exeIconMiss.Add(p); return null; }
        }

        private static string ArchiveBadge(string name)
        {
            string s = (name ?? "").Trim();
            if (s.Length == 0) return "?";
            return char.IsLetterOrDigit(s[0]) ? char.ToUpperInvariant(s[0]).ToString() : "•";
        }

        private void BuildArchiveGameList()
        {
            ArchiveGameHost.Children.Clear();
            int n = _archiveGames.Count;
            double total = 0;
            for (int i = 0; i < n; i++) total += _archiveGames[i].DurationSec;
            TxtArchiveTotal.Text = n > 0
                ? string.Format(UiText.T("L.ArchiveCountSummary"), n, UsageCalendar.FormatDuration(total))
                : UiText.T("L.ArchiveEmpty");
            int pages = Math.Max(1, (n + ArchivePageSize - 1) / ArchivePageSize);
            if (_archivePage >= pages) _archivePage = pages - 1;
            if (_archivePage < 0) _archivePage = 0;
            BtnArchivePrevPage.IsEnabled = _archivePage > 0;
            BtnArchiveNextPage.IsEnabled = _archivePage < pages - 1;
            TxtArchivePage.Text = (_archivePage + 1) + " / " + pages;
            if (n == 0)
            {
                ArchiveGameHost.Children.Add(CalendarHint(UiText.T("L.ArchiveEmpty")));
                return;
            }
            int start = _archivePage * ArchivePageSize;
            int end = Math.Min(n, start + ArchivePageSize);
            for (int i = start; i < end; i++)
            {
                GameMonthStat g = _archiveGames[i];
                bool sel = SameArchiveGame(g.ExePath, g.Name, _archSelExe, _archSelName);
                var row = new Border
                {
                    Height = 46,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 0, 4),
                    Padding = new Thickness(10, 0, 8, 0),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent
                };
                if (sel)
                {
                    row.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
                    row.SetResourceReference(Border.BorderBrushProperty, "SegBorderChecked");
                }
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                // 真实程序图标：成功就显示 exe 图标；取不到才回退首字徽章
                FrameworkElement iconEl;
                ImageSource icon = ExeIconFor(g.ExePath);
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
                    iconEl = img;
                }
                else
                {
                    var badge = new Border
                    {
                        Width = 26,
                        Height = 26,
                        CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(1),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.SetResourceReference(Border.BackgroundProperty, sel ? "CardBg" : "SegBg");
                    badge.SetResourceReference(Border.BorderBrushProperty, "SegBorder");
                    var bt = new TextBlock
                    {
                        Text = ArchiveBadge(g.Name),
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    bt.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
                    badge.Child = bt;
                    iconEl = badge;
                }

                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var name = new TextBlock
                {
                    Text = g.Name,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = g.Name
                };
                name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                var meta = new TextBlock
                {
                    Text = UsageCalendar.FormatDuration(g.DurationSec) + " · "
                           + string.Format(UiText.T("L.CalendarRunsUnit"), g.Runs),
                    FontSize = 10.5,
                    Margin = new Thickness(0, 2, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                meta.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                info.Children.Add(name);
                info.Children.Add(meta);

                Grid.SetColumn(iconEl, 0);
                Grid.SetColumn(info, 1);
                grid.Children.Add(iconEl);
                grid.Children.Add(info);
                row.Child = grid;
                string exe = g.ExePath ?? "", nm = g.Name ?? "";
                row.MouseLeftButtonUp += (s, ee) => OnArchivePick(exe, nm);
                ArchiveGameHost.Children.Add(row);
            }
        }

        private void OnArchivePick(string exe, string name)
        {
            if (SameArchiveGame(exe, name, _archSelExe, _archSelName)) return;
            _archSelExe = exe ?? "";
            _archSelName = name ?? "";
            _archSessPage = 0;
            BuildArchiveGameList();
            BuildArchiveDetail();
        }

        /// <summary>
        /// 合并到其他游戏（v3.5.0）：选目标 → 核对确认 → 改账本里的 exe 路径 → 刷新档案并选中目标。
        /// 记录因游戏搬到别的盘/目录而分成多条时，把旧路径那条并到新路径；只改 ExePath，时长与均值不变。
        /// </summary>
        private void OnArchiveMergeClick(object sender, RoutedEventArgs e)
        {
            if (!_archHasSel) return;
            GameMonthStat src = null;
            for (int i = 0; i < _archiveGames.Count; i++)
                if (SameArchiveGame(_archiveGames[i].ExePath, _archiveGames[i].Name, _archSelExe, _archSelName))
                { src = _archiveGames[i]; break; }
            if (src == null) return;

            if (UsagePathMerge.PathKey(src.ExePath).Length == 0)
            {
                MessageBox.Show(this, UiText.T("L.MergeNoPath"), UiText.T("L.MergeTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            GameMonthStat target = MergeGameWindow.Pick(this, _archiveGames, src.ExePath, src.Name);
            if (target == null) return;
            if (UsagePathMerge.PathKey(target.ExePath).Length == 0) return;

            string body = UiText.F("L.MergeConfirmBody",
                src.Name, target.Name,
                src.ExePath ?? "", src.Sessions, UsageCalendar.FormatDuration(src.DurationSec), src.Runs,
                target.ExePath ?? "", target.Sessions, UsageCalendar.FormatDuration(target.DurationSec), target.Runs);
            MessageBoxResult ans = MessageBox.Show(this, body, UiText.T("L.MergeTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (ans != MessageBoxResult.Yes) return;

            PathMergeResult res = UsageStore.MergePath(src.ExePath, target.ExePath);
            if (!res.Success)
            {
                string msg = res.Busy ? UiText.F("L.MergeBusy", src.Name) : UiText.F("L.MergeFailed", res.Error);
                MessageBox.Show(this, msg, UiText.T("L.MergeTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                RefreshArchive();
                return;
            }
            if (res.Changed == 0)
            {
                MessageBox.Show(this, UiText.T("L.MergeNothing"), UiText.T("L.MergeTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshArchive();
                return;
            }

            // 合并后选中目标游戏（按路径匹配新列表），整页重算
            _archSelExe = (target.ExePath ?? "").Trim();
            _archSelName = target.Name ?? "";
            _archSessPage = 0;
            RefreshArchive();
            MessageBox.Show(this, UiText.F("L.MergeDone", res.Changed, target.Name, res.BackupPath),
                UiText.T("L.MergeTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BuildArchiveDetail()
        {
            ArchCalGrid.Children.Clear();
            ArchTrendHost.Children.Clear();
            ArchSessionHost.Children.Clear();
            if (!_archHasSel)
            {
                TxtArchName.Text = "—";
                TxtArchPath.Text = "";
                BtnArchMerge.IsEnabled = false;
                TxtArchTotal.Text = "—";
                TxtArchRuns.Text = "—";
                TxtArchDays.Text = "—";
                TxtArchEnergy.Text = "—";
                TxtArchMetricFps.Text = "";
                TxtArchMetricRes.Text = "";
                TxtArchMetricFps.Visibility = Visibility.Collapsed;
                TxtArchMetricRes.Visibility = Visibility.Collapsed;
                TxtArchCalTitle.Text = string.Format(UiText.T("L.ArchiveMonthTitle"), "—");
                TxtArchCalMonth.Text = "";
                TxtArchTrendSub.Text = "";
                TxtArchSessPage.Text = "";
                BtnArchSessPrev.IsEnabled = false;
                BtnArchSessNext.IsEnabled = false;
                ArchTrendHost.Children.Add(CalendarHint(UiText.T("L.ArchiveEmpty")));
                ArchSessionHost.Children.Add(CalendarHint(UiText.T("L.ArchivePickHint")));
                return;
            }
            GameMonthStat g = null;
            for (int i = 0; i < _archiveGames.Count; i++)
                if (SameArchiveGame(_archiveGames[i].ExePath, _archiveGames[i].Name, _archSelExe, _archSelName))
                { g = _archiveGames[i]; break; }
            if (g == null) return;

            TxtArchName.Text = g.Name;
            TxtArchPath.Text = g.ExePath ?? "";
            BtnArchMerge.IsEnabled = true;
            TxtArchTotal.Text = UsageCalendar.FormatDuration(g.DurationSec);
            TxtArchRuns.Text = g.Runs.ToString();
            TxtArchEnergy.Text = g.EnergyWh.HasValue ? UsageCalendar.FormatEnergyWh(g.EnergyWh.Value) : "—";

            List<UsageSession> selSessions;
            try { selSessions = UsageCalendar.GameSessionList(_archiveAll, _archSelExe, _archSelName); }
            catch (Exception) { selSessions = new List<UsageSession>(); }
            _archSessions = selSessions;
            TxtArchDays.Text = CountActiveDays(selSessions).ToString();

            var fpsParts = new List<string>();
            AddMetricPart(fpsParts, AvgMetricLabel("fps"), g.AvgFps, "0.0", "");
            AddMetricPart(fpsParts, AvgMetricLabel("low"), g.Low1Pct, "0.0", "");
            AddMetricPart(fpsParts, AvgMetricLabel("ft"), g.AvgFrameTimeMs, "0.0", " ms");
            TxtArchMetricFps.Text = string.Join(" · ", fpsParts.ToArray());
            TxtArchMetricFps.Visibility = fpsParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var resParts = new List<string>();
            AddMetricPart(resParts, AvgMetricLabel("cpu"), g.AvgCpuPct, "0", "%");
            AddMetricPart(resParts, AvgMetricLabel("gpu"), g.AvgGpuPct, "0", "%");
            AddMetricPart(resParts, AvgMetricLabel("cpup"), g.AvgCpuPowerW, "0.0", " W");
            AddMetricPart(resParts, AvgMetricLabel("gpup"), g.AvgGpuPowerW, "0.0", " W");
            TxtArchMetricRes.Text = string.Join(" · ", resParts.ToArray());
            TxtArchMetricRes.Visibility = resParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            TxtArchCalTitle.Text = string.Format(UiText.T("L.ArchiveMonthTitle"), g.Name);
            TxtArchCalTitle.ToolTip = TxtArchCalTitle.Text;
            TxtArchCalMonth.Text = string.Format(UiText.T("L.CalendarMonthFormat"), _archiveMonthYear, _archiveMonthMonth);
            BuildArchiveCal();
            BuildArchiveTrend();
            BuildArchiveSessions();
        }

        private static int CountActiveDays(List<UsageSession> sessions)
        {
            var days = new HashSet<DateTime>();
            for (int i = 0; i < sessions.Count; i++)
            {
                UsageSession s = sessions[i];
                if (s == null) continue;
                try
                {
                    var parts = UsageTime.SplitByLocalDay(s);
                    for (int k = 0; k < parts.Count; k++)
                        if (parts[k].Value > 0) days.Add(parts[k].Key.Date);
                }
                catch (Exception) { }
            }
            return days.Count;
        }

        private static string ArchiveCellDuration(double sec)
        {
            if (sec <= 0) return "";
            if (sec >= 3600) return string.Format("{0:0.#} 小时", sec / 3600.0);
            if (sec >= 60) return string.Format("{0:0} 分", sec / 60.0);
            return string.Format("{0:0} 秒", sec);
        }

        private void BuildArchiveCal()
        {
            ArchCalGrid.Children.Clear();
            GameMonthDetail detail;
            try
            {
                detail = UsageCalendar.GameCalendar(_archiveAll, _archiveMonthYear, _archiveMonthMonth,
                    _archSelExe, _archSelName, _calMode);
            }
            catch (Exception) { return; }
            if (detail == null || detail.Days.Count == 0) return;
            int lead = ((int)detail.Days[0].Date.DayOfWeek + 6) % 7;
            for (int i = 0; i < 42; i++)
            {
                int idx = i - lead;
                int row = i / 7, col = i % 7;
                if (idx < 0 || idx >= detail.Days.Count)
                {
                    var blank = new Border { Margin = new Thickness(1) };
                    Grid.SetRow(blank, row);
                    Grid.SetColumn(blank, col);
                    ArchCalGrid.Children.Add(blank);
                    continue;
                }
                CalendarDay d = detail.Days[idx];
                bool has = d.DurationSec > 0;
                var cell = new Border
                {
                    Margin = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Transparent
                };
                cell.SetResourceReference(Border.BackgroundProperty, "SegBg");
                if (has)
                    cell.ToolTip = string.Format(UiText.T("L.CalendarDayTip"), detail.Month, d.Date.Day,
                        UsageCalendar.FormatDuration(d.DurationSec), d.Runs);
                var gg = new Grid();
                if (has)
                {
                    var heat = new Border { CornerRadius = new CornerRadius(5), Opacity = HeatOpacity(d.HeatLevel) };
                    heat.SetResourceReference(Border.BackgroundProperty, "Accent");
                    gg.Children.Add(heat);
                }
                var num = new TextBlock
                {
                    Text = d.Date.Day.ToString(),
                    FontSize = 10,
                    FontWeight = has ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(5, 3, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top
                };
                num.SetResourceReference(TextBlock.ForegroundProperty, has ? "TextPrimary" : "TextSecondary");
                gg.Children.Add(num);
                if (has)
                {
                    var dur = new TextBlock
                    {
                        Text = ArchiveCellDuration(d.DurationSec),
                        FontSize = 8.5,
                        Margin = new Thickness(5, 0, 0, 2),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    dur.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                    gg.Children.Add(dur);
                }
                cell.Child = gg;
                if (has) ToolTipService.SetInitialShowDelay(cell, 250);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                ArchCalGrid.Children.Add(cell);
            }
        }

        private void BuildArchiveTrend()
        {
            ArchTrendHost.Children.Clear();
            List<GameMonthPoint> pts;
            try
            {
                pts = UsageCalendar.GameMonthlyTrend(_archiveAll, _archiveMonthYear, _archiveMonthMonth,
                    ArchiveTrendMonths, _archSelExe, _archSelName, _calMode);
            }
            catch (Exception) { pts = new List<GameMonthPoint>(); }
            TxtArchTrendSub.Text = string.Format(UiText.T("L.ArchiveTrendMonths"), pts.Count);
            if (pts.Count == 0)
            {
                ArchTrendHost.Children.Add(CalendarHint(UiText.T("L.ArchiveEmpty")));
                return;
            }
            double max = 0;
            for (int i = 0; i < pts.Count; i++)
                if (pts[i].DurationSec > max) max = pts[i].DurationSec;
            for (int i = 0; i < pts.Count; i++)
            {
                GameMonthPoint p = pts[i];
                var block = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 8, 0, 0) };
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var m = new TextBlock
                {
                    Text = string.Format(UiText.T("L.CalendarMonthFormat"), p.Year, p.Month),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold
                };
                m.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                string right = p.DurationSec > 0
                    ? UsageCalendar.FormatDuration(p.DurationSec) + " · "
                      + string.Format(UiText.T("L.CalendarRunsUnit"), p.Runs)
                    : UiText.T("L.ArchiveNoRecord");
                var val = new TextBlock
                {
                    Text = right,
                    FontSize = 10.5,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                val.SetResourceReference(TextBlock.ForegroundProperty, p.DurationSec > 0 ? "TextPrimary" : "TextSecondary");
                Grid.SetColumn(m, 0);
                Grid.SetColumn(val, 1);
                top.Children.Add(m);
                top.Children.Add(val);
                block.Children.Add(top);

                var bar = new Grid { Height = 7, Margin = new Thickness(0, 4, 0, 0) };
                if (p.DurationSec > 0 && max > 0)
                {
                    double r = Math.Max(0.04, Math.Min(1.0, p.DurationSec / max));
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(r, GridUnitType.Star) });
                    bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - r, GridUnitType.Star) });
                    var track = new Border { CornerRadius = new CornerRadius(4) };
                    track.SetResourceReference(Border.BackgroundProperty, "TrackBg");
                    Grid.SetColumnSpan(track, 2);
                    var fill = new Border { CornerRadius = new CornerRadius(4), Opacity = 0.78 };
                    fill.SetResourceReference(Border.BackgroundProperty, "Accent");
                    Grid.SetColumn(fill, 0);
                    bar.Children.Add(track);
                    bar.Children.Add(fill);
                }
                else
                {
                    var track = new Border { CornerRadius = new CornerRadius(4) };
                    track.SetResourceReference(Border.BackgroundProperty, "TrackBg");
                    bar.Children.Add(track);
                }
                block.Children.Add(bar);
                ArchTrendHost.Children.Add(block);
            }
        }

        private static string ArchiveSessionHeading(UsageSession s)
        {
            DateTime st, en;
            bool hasSt = UsageTime.TryParseLocal(s.StartLocal, out st);
            bool hasEn = UsageTime.TryParseLocal(s.EndLocal, out en);
            string head = hasSt
                ? string.Format("{0}月{1}日 {2}", st.Month, st.Day, st.ToString("HH:mm"))
                  + (hasEn ? "–" + en.ToString("HH:mm") : "")
                : (s.StartLocal ?? "");
            string dur = UsageCalendar.FormatDuration(s.DurationSec);
            return (head.Length > 0 ? head + " · " : "") + dur;
        }

        private void BuildArchiveSessions()
        {
            ArchSessionHost.Children.Clear();
            int n = _archSessions.Count;
            int pages = Math.Max(1, (n + ArchiveSessionPageSize - 1) / ArchiveSessionPageSize);
            if (_archSessPage >= pages) _archSessPage = pages - 1;
            if (_archSessPage < 0) _archSessPage = 0;
            TxtArchSessPage.Text = n > 0
                ? string.Format(UiText.T("L.ArchiveSessionsPage"), n, _archSessPage + 1, pages)
                : "";
            BtnArchSessPrev.IsEnabled = _archSessPage > 0;
            BtnArchSessNext.IsEnabled = _archSessPage < pages - 1;
            if (n == 0)
            {
                ArchSessionHost.Children.Add(CalendarHint(UiText.T("L.ArchiveSessionsEmpty")));
                return;
            }
            int start = _archSessPage * ArchiveSessionPageSize;
            int end = Math.Min(n, start + ArchiveSessionPageSize);
            for (int i = start; i < end; i++)
            {
                UsageSession s = _archSessions[i];
                var block = new StackPanel();
                if (i > start)
                {
                    var sep = new Border { Height = 1, Margin = new Thickness(0, 5, 0, 5) };
                    sep.SetResourceReference(Border.BackgroundProperty, "MenuSeparator");
                    block.Children.Add(sep);
                }
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new TextBlock
                {
                    Text = ArchiveSessionHeading(s),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                left.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                var fpsParts = new List<string>();
                AddMetricPart(fpsParts, AvgMetricLabel("fps"), s.AvgFps, "0.0", "");
                AddMetricPart(fpsParts, AvgMetricLabel("low"), s.Low1Pct, "0.0", "");
                AddMetricPart(fpsParts, AvgMetricLabel("ft"), s.AvgFrameTimeMs, "0.0", " ms");
                var right = new TextBlock
                {
                    Text = string.Join(" · ", fpsParts.ToArray()),
                    FontSize = 10.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                right.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                Grid.SetColumn(left, 0);
                Grid.SetColumn(right, 1);
                top.Children.Add(left);
                top.Children.Add(right);
                block.Children.Add(top);

                var resParts = new List<string>();
                AddMetricPart(resParts, AvgMetricLabel("cpu"), s.AvgCpuPct, "0", "%");
                AddMetricPart(resParts, AvgMetricLabel("gpu"), s.AvgGpuPct, "0", "%");
                AddMetricPart(resParts, AvgMetricLabel("cpup"), s.AvgCpuPowerW, "0.0", " W");
                AddMetricPart(resParts, AvgMetricLabel("gpup"), s.AvgGpuPowerW, "0.0", " W");
                double? sessEnergy = UsageCalendar.EstimateEnergyWh(s.AvgCpuPowerW, s.AvgGpuPowerW, s.DurationSec);
                if (sessEnergy.HasValue) resParts.Add(EnergyPart(sessEnergy));
                if (resParts.Count > 0)
                {
                    var res = new TextBlock
                    {
                        Text = string.Join(" · ", resParts.ToArray()),
                        FontSize = 10.5,
                        Margin = new Thickness(0, 2, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    res.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                    block.Children.Add(res);
                }
                ArchSessionHost.Children.Add(block);
            }
        }

        private void OnArchivePrevPage(object sender, RoutedEventArgs e)
        {
            if (_archivePage <= 0) return;
            _archivePage--;
            BuildArchiveGameList();
        }

        private void OnArchiveNextPage(object sender, RoutedEventArgs e)
        {
            int pages = Math.Max(1, (_archiveGames.Count + ArchivePageSize - 1) / ArchivePageSize);
            if (_archivePage >= pages - 1) return;
            _archivePage++;
            BuildArchiveGameList();
        }

        private void OnArchiveSessPrev(object sender, RoutedEventArgs e)
        {
            if (_archSessPage <= 0) return;
            _archSessPage--;
            BuildArchiveSessions();
        }

        private void OnArchiveSessNext(object sender, RoutedEventArgs e)
        {
            int pages = Math.Max(1, (_archSessions.Count + ArchiveSessionPageSize - 1) / ArchiveSessionPageSize);
            if (_archSessPage >= pages - 1) return;
            _archSessPage++;
            BuildArchiveSessions();
        }

        private void OnArchivePrevMonth(object sender, RoutedEventArgs e) { ShiftArchiveMonth(-1); }
        private void OnArchiveNextMonth(object sender, RoutedEventArgs e) { ShiftArchiveMonth(1); }
        private void OnArchivePrevYear(object sender, RoutedEventArgs e) { ShiftArchiveYear(-1); }
        private void OnArchiveNextYear(object sender, RoutedEventArgs e) { ShiftArchiveYear(1); }

        private void ShiftArchiveMonth(int delta)
        {
            if (_archiveMonthYear == 0) return;
            var d = new DateTime(_archiveMonthYear, _archiveMonthMonth, 1).AddMonths(delta);
            _archiveMonthYear = d.Year;
            _archiveMonthMonth = d.Month;
            if (_archHasSel) BuildArchiveDetail();
        }

        private void ShiftArchiveYear(int delta)
        {
            if (_archiveMonthYear == 0) return;
            int y = _archiveMonthYear + delta;
            if (y < 1990) y = 1990;
            if (y > 2100) y = 2100;
            if (y == _archiveMonthYear) return;
            _archiveMonthYear = y;
            if (_archHasSel) BuildArchiveDetail();
        }

        /// <summary>诊断用：切到游戏档案页（等同点「游戏档案」）。</summary>
        public void ShowArchiveForAudit()
        {
            if (TabArchiveBtn == null) return;
            TabArchiveBtn.IsChecked = true;
            if (_activeTab != 2) OnTabChecked(TabArchiveBtn, null);
            UpdateLayout();
        }

        /// <summary>诊断用：游戏档案页数据与边界检查。</summary>
        public string ArchiveAuditReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Format("tab={0}  window={1:0.0} x {2:0.0}  games={3}  sel={4}  calTitle={5}  trendItems={6}  sessItems={7}  page={8}",
                _activeTab == 2 ? "archive" : _activeTab == 1 ? "calendar" : "monitor",
                ActualWidth, ActualHeight, _archiveGames.Count, TxtArchName.Text,
                TxtArchCalTitle.Text, ArchTrendHost.Children.Count, ArchSessionHost.Children.Count, TxtArchSessPage.Text));
            double lastSessBottom = 0, lastTrendBottom = 0;
            if (ArchSessionHost.Children.Count > 0)
            {
                var fe = ArchSessionHost.Children[ArchSessionHost.Children.Count - 1] as FrameworkElement;
                if (fe != null) lastSessBottom = fe.TranslatePoint(new Point(0, fe.ActualHeight), this).Y;
            }
            if (ArchTrendHost.Children.Count > 0)
            {
                var fe = ArchTrendHost.Children[ArchTrendHost.Children.Count - 1] as FrameworkElement;
                if (fe != null) lastTrendBottom = fe.TranslatePoint(new Point(0, fe.ActualHeight), this).Y;
            }
            double cardSessBottom = CardArchSessions.TranslatePoint(new Point(0, CardArchSessions.ActualHeight), this).Y;
            double cardTrendBottom = CardArchTrend.TranslatePoint(new Point(0, CardArchTrend.ActualHeight), this).Y;
            bool ok = lastSessBottom <= cardSessBottom + 1.0 && cardSessBottom <= ActualHeight + 1.0
                      && lastTrendBottom <= cardTrendBottom + 1.0 && _activeTab == 2;
            sb.AppendLine(string.Format("archiveBounds: sessBottom={0:0.0} cardBottom={1:0.0} trendBottom={2:0.0} trendCard={3:0.0} windowH={4:0.0} => {5}",
                lastSessBottom, cardSessBottom, lastTrendBottom, cardTrendBottom, ActualHeight, ok ? "OK" : "FAIL"));
            return sb.ToString();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Hide();
        }

        public void CloseForShutdown()
        {
            _allowClose = true;
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowClose)
            {
                // 点右上角 × 只是收起面板，程序继续在后台跑
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }
    }
}
