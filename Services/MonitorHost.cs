using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace HUDNote.Services
{
    public sealed class MetricsSnapshot
    {
        public double CpuPercent;
        public bool CpuOk;

        public double MemoryPercent;
        public ulong MemoryUsed;
        public ulong MemoryTotal;

        public double Fps;
        public double LowFps;
        public bool FpsOk;
        public int FrameCount;
        public string FpsMessage = "";
        public string TargetProcess = "";

        public double VramPercent;
        public ulong VramUsed;
        public ulong VramBudget;
        public bool VramOk;

        // ---- 0.9.4 新增（默认关闭）----
        /// <summary>时:分。空串表示不显示时间。</summary>
        public string ClockText = "";

        /// <summary>运行时长（当前采集程序的采集时长），时:分:秒。空串表示不显示。</summary>
        public string UptimeText = "";

        /// <summary>帧数采集目标 PID（前台程序，每轮更新；0 = 还没有目标）。</summary>
        public int TargetPid;

        /// <summary>
        /// 帧数采集是否就绪：帧数显示项开着 + PresentMon 在运行 + 健康状态不是失败。
        /// 浮窗「跟随采集目标窗口」用它判断该贴到目标窗口内（true）还是回落屏幕定位（false）。
        /// </summary>
        public bool FollowCaptureReady;

        /// <summary>
        /// 进程白名单是否放行（false = 当前前台程序不在白名单内，浮窗不显示、帧数采集已暂停）。
        /// 默认 true：探针/构造快照不以白名单为由隐藏浮窗；MonitorHost.Build 会按实际状态覆盖。
        /// </summary>
        public bool WhitelistAllowed = true;

        public double GpuPercent;
        public bool GpuOk;
        public string GpuDetail = "";

        /// <summary>CT = CPU 温度（驱动优先；驱动不可用或读数成死值时回退 ACPI 热区）。</summary>
        public double TempCpuC;
        public bool TempCpuOk;
        public string TempCpuDetail = "";

        /// <summary>上一帧 CT 实际用的来源："pawn"（SMN/MSR）或 "acpi"（热区）。空 = 没读到。</summary>
        public string TempCpuSource = "";
        /// <summary>该来源的读数是否已被判定为「长时间不变」。UI 不用它，留给 --selftest 与排障。</summary>
        public bool TempCpuSuspect;

        /// <summary>
        /// CT 的取数状态，只给界面判断要不要弹「安装温度组件」用：
        /// not_installed / no_access / unsupported / read_failed / 空=正常或未开。
        /// </summary>
        public string CpuTempState = "";

        /// <summary>GT = GPU 温度（优先 NVML，读不到再用 LibreHardwareMonitor 的 GPU Core）。</summary>
        public double TempGpuC;
        public bool TempGpuOk;
        public string TempGpuDetail = "";

        // ---- FT 帧时（默认关闭，用户自己在面板里勾）----
        /// <summary>中位帧时（毫秒）：相邻两次 Present 的间隔，取 1 秒窗口的中位数。</summary>
        public double FrameTimeMs;
        /// <summary>最慢 5% 帧的帧时，给 tooltip 用；浮窗上只显示中位数。</summary>
        public double FrameTimeP95Ms;
        public bool FrameTimeOk;
        public int FrameTimeSamples;
        public string FrameTimeDetail = "";

        // ---- v3.0.0 会话账本用（与显示开关无关）----
        /// <summary>引擎本轮的帧时中位数（帧时显示项没勾时 FrameTimeOk 为 false，这里仍有原始值）。</summary>
        public double RawFrameTimeMs;
        public bool RawFrameTimeOk;

        // ---- 帧生成（DLSS；默认关闭，新增显示项「生成帧」）----
        // 由 PresentMonEngine 按 PresentId 出屏翻转计数识别，只有识别到稳定倍率才为 true；
        // 识别不到时界面隐藏该项（不显示 0、不显示 N/A）。
        public bool FrameGenOk;
        public double FrameGenMultiplier;  // 平均出屏倍率（1.5..6.5，允许小数）
        public double GenFps;      // 开启帧生成后的总出屏帧率（真实帧 + 生成帧）

        // ---- v2.4.0 功耗（W，默认关闭）----
        /// <summary>CPU 封装功耗（RAPL，PawnIO）：读不到就整项隐藏。</summary>
        public double CpuPowerW;
        public bool CpuPowerOk;
        public string CpuPowerDetail = "";
        /// <summary>GPU 板卡功耗（NVML）：N 卡可读，其余整项隐藏。</summary>
        public double GpuPowerW;
        public bool GpuPowerOk;
        public string GpuPowerDetail = "";
    }

    /// <summary>
    /// 采集调度：单条后台线程串行采样，避免定时器并发与 COM 归属漂移。
    /// UI 线程只消费快照，不做任何测量。
    /// </summary>
    public sealed class MonitorHost : IDisposable
    {
        private Thread _thread;
        private volatile bool _stop;
        private AppSettings _settings;
        private readonly object _settingsGate = new object();

        public readonly SystemMetricsProvider Sys = new SystemMetricsProvider();
        public readonly GpuMemoryProbe Gpu = new GpuMemoryProbe();
        public readonly PresentMonEngine Frames;

        // GPU 利用率：PDH「GPU Engine」计数器，A/N/I 通用，与任务管理器同源。
        private PdhGpuUsage _pdhUsage;
        // GPU 温度：WDDM 适配器性能数据，免驱动免权限，A/N 通用。
        private WddmGpuTemp _wddmTemp;
        // NVML 降为兜底：只有上面两条路都失败（或非 Windows 常见显卡）时才去加载 nvml.dll。
        private NvmlProbe _nvml;
        private bool _nvmlTried;
        // GPU 功耗：NVML 只认 N 卡；读不到时回退 ADL 读 AMD 整卡功耗（随 AMD 驱动安装）。
        private AdlGpuPowerProbe _adlPower;
        // CPU 温度：第一级读 ACPI 热区（系统自带 WMI，零驱动零安装）。
        private AcpiTempProbe _temp;
        /// <summary>ACPI 兜底路径的「读数是否长时间不动」监控（见 FreezeWatch）。</summary>
        private readonly FreezeWatch _acpiFreeze = new FreezeWatch();
        /// <summary>驱动路径的同一套监视：驱动也可能坏成「每次都回同一个值」。</summary>
        private readonly FreezeWatch _pawnFreeze = new FreezeWatch();
        /// <summary>上一帧选中的取数来源（"pawn" / "acpi"），用于切换后的保持期。</summary>
        private string _tempChoice = "";
        private int _tempChoiceAt;
        /// <summary>ACPI 每 2 秒才真读一次：WMI 查询比一次 SMN 读慢两个数量级，没必要每帧都做。</summary>
        private int _acpiLastRead;
        private double _acpiCachedC;
        private bool _acpiCachedOk;
        private bool _acpiFrozenState;

        // CPU 温度：第二级 PawnIO + AMDFamily17 读 SMN。只要架构在支持范围内就建起来试一次
        // （不能等 ACPI 失败才建，否则 BIOS 给个恒定占位值时驱动永远轮不到）。
        private PawnIoCpuTemp _pawnTemp;
        /// <summary>保护 _pawnTemp 的创建/替换/释放：采样线程与 UI 线程都会碰它。</summary>
        private readonly object _tempGate = new object();

        // CPU 功耗（v2.4.0）：RAPL 能量计数差分，开关打开时才创建
        private CpuPowerProbe _cpuPower;

        private bool _framesStarted;
        private string _framesWhy = "";
        private readonly int _selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>白名单当前是否放行（前台程序在名单内）。false = 浮窗隐藏；v1.4 起不再因此停采集。</summary>
        private volatile bool _whitelistAllowed;
        /// <summary>帧采集是否被白名单暂停（仅当白名单内没有任何运行中的程序时暂停）。</summary>
        private bool _framesPausedByWhitelist;
        // v1.4 多目标采集：所有正在运行（有可见窗口）的白名单程序都同时采集；
        // 前台在白名单内时主显示目标是前台程序，否则沿用上一个主目标（后台继续采集与计时）。
        private int _primaryPid;
        private string _primaryName = "";
        // v3.2.0 桌面监控：白名单没有运行中的游戏时临时盯住的桌面程序（仅显示/采集，不进账本）
        private int _desktopPid;
        private string _desktopName = "";
        private List<RunningApp> _wlTargets = new List<RunningApp>();
        // v3.0.0 会话账本：与采集目标同一份名单驱动（采样线程独占 Tick/CloseAll）
        private UsageRecorder _usage = new UsageRecorder();
        private List<CaptureTarget> _lastTargets = new List<CaptureTarget>();
        private string _wlCacheList = null;
        private double _wlCacheAt = -999;

        // ==================================================================
        // 采集自恢复（0.9.10）
        //
        // 原来的两条自愈各管一半：EnsureFramesAlive 只管「进程还在不在」，
        // RecycleIfStarved 只在「进程活着但队列 60 秒无帧」时重建一次。两个都没管到
        // 真正最常见的故障：**进程活着、会话被顶掉、stdout 恒 0 行**（lines=0），
        // 而且重建一次不成功就再等 60 秒，用户看到的是「长期 --」。
        //
        // 现在统一成一个健康监视器，判定依据是 **PresentMon 的 stdout 有没有新行**，
        // 而不是「当前画面有没有帧」—— 后者在桌面静止时本来就该是 0，拿它当故障证据
        // 会让人在空闲时反复重建会话。
        //
        //   lines=0 且启动超过 8 秒        → 会话没建起来（被占/被拦/被顶）→ 重建
        //   lines>0 但 30 秒没新行，且本次出过帧 → 会话僵死 → 重建
        //   lines>0 且没新行，但本次没出过帧   → 桌面静止，不动它
        //   重建后 12 秒内没有新行           → 记一次失败，退避 8/16/32/60 秒重试
        //
        // 退避是为了别把「反作弊真的拦住了」变成每 5 秒建一次会话的风暴；
        // 手动恢复按钮不受退避限制，随时可以强来一次。
        // ==================================================================
        private static readonly System.Diagnostics.Stopwatch HealthClock = System.Diagnostics.Stopwatch.StartNew();
        private static double NowSec() { return HealthClock.Elapsed.TotalSeconds; }

        /// <summary>启动后这么久还一行输出都没有，判定会话没建起来。</summary>
        private const double NoOutputGraceSeconds = 8;
        /// <summary>有输出但这么久没新行、且此前确实出过帧 → 判定采集停摆。</summary>
        private const double StallSeconds = 30;
        /// <summary>重建后等这么久评估成效（有没有新行）。</summary>
        private const double RecoverVerdictSeconds = 12;

        private bool _hadFramesThisRun;
        private long _linesSeen;
        private double _linesChangedAt = NowSec();
        private double _lastRecoverAt = -999;
        private double _pendingAt = double.NaN;
        private long _pendingLines;
        private int _recoverFails;
        private int _recoverCount;
        private volatile bool _recoveryRequested;
        private volatile string _health = "starting";
        private volatile string _healthNote = "";

        /// <summary>
        /// 采集链路健康状态，给设置面板显示：
        /// ok / starting / starved / stalled / recovering / exhausted / nopriv / missing。
        /// 注意它描述的是**采集管道**，不是「当前画面有没有帧」。
        /// </summary>
        public string FramesHealth { get { return _health; } }

        /// <summary>健康状态的补充说明（"自动恢复 3 次仍未成功"之类）。</summary>
        public string FramesHealthNote { get { return _healthNote; } }

        /// <summary>本次运行一共自动恢复了几次。</summary>
        public int RecoveryCount { get { return _recoverCount; } }

        /// <summary>连续恢复失败次数（有新行就清零）。</summary>
        public int RecoveryFailures { get { return _recoverFails; } }

        /// <summary>
        /// 手动恢复：清残留会话 → 停掉当前采集 → 等会话真的消失 → 重建。
        /// 只置一个标志，真正的动作在采样线程上做（采集对象的生命周期归那条线程管）。
        /// </summary>
        public void RequestRecovery()
        {
            _recoveryRequested = true;
        }

        /// <summary>
        /// 打开帧采集现场日志（每 5 秒一行）。默认关闭：
        /// 常态运行没必要每 5 秒开一次文件，也没必要把「前台在用什么程序」写进 %TEMP%。
        /// 排障时用 --diag 启动即可。
        /// </summary>
        public bool Diagnostic { get; set; }

        private string _frameDiagPath;

        /// <summary>排障日志出口（由 App 接到 hudnote-error.log）。未接时静默。</summary>
        public Action<string> Trace;

        /// <summary>在后台线程触发。</summary>
        public event EventHandler<MetricsSnapshot> Updated;

        public MonitorHost(string presentMonPath)
        {
            Frames = new PresentMonEngine(presentMonPath);
        }

        public string FramesDiagnostic
        {
            get
            {
                if (_framesWhy.Length > 0) return _framesWhy;
                if (!Frames.PresentMonFound) return "缺少 PresentMon.exe（程序目录 tools 下）";
                if (!PrivilegeHelper.CanCaptureFrames) return "帧数采集需要管理员权限，或把自己加入「Performance Log Users」组";
                if (!Frames.IsRunning) return "PresentMon 未运行" + (Frames.LastError.Length > 0 ? "：" + Frames.LastError : "");
                return "正常";
            }
        }

        public bool FramesRunning { get { return Frames.IsRunning; } }

        /// <summary>白名单当前是否放行（false = 浮窗隐藏且帧数采集已暂停）。</summary>
        public bool WhitelistAllowed { get { return _whitelistAllowed; } }

        /// <summary>正在采集的进程名，面板上显示「采集目标」用。空串表示还没有目标。</summary>
        public string FramesTarget { get { return Frames.TargetName; } }

        /// <summary>正在采集的进程 PID（0 = 还没锁定目标）。面板上与进程名一起显示。</summary>
        public int FramesTargetPid { get { return Frames.TargetPid; } }

        /// <summary>
        /// 抓取日志（反馈包）里的「当前运行状态」段：采集是否在运行、目标、白名单放行、温度状态。
        /// 只读这几个属性，不触发任何采集动作。
        /// </summary>
        public string BuildStatusReport()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                sb.AppendLine("帧数采集: " + (FramesRunning ? "运行中" : "未运行") + "（" + FramesDiagnostic + "）");
                sb.AppendLine("采集目标: " + (string.IsNullOrEmpty(FramesTarget)
                    ? "（无）" : FramesTarget + "，PID " + FramesTargetPid));
                sb.AppendLine("白名单放行: " + (WhitelistAllowed ? "是" : "否"));
                sb.AppendLine("CPU 温度状态: " + CpuTempState);
            }
            catch (Exception ex)
            {
                sb.AppendLine("读取状态异常: " + ex.Message);
            }
            return sb.ToString();
        }

        /// <summary>
        /// CT 当前的取数状态，给设置面板判断要不要显示感叹号。
        /// 只读，不会触发安装 —— 驱动不在就是 not_installed，仅此而已。
        ///
        /// 语义是**「CT 读不到可信温度」**，不是「你还没装我的驱动」：
        ///   · 读到可信值 → ready（BIOS 热区正常工作的机器上不该弹「去装组件」）；
        ///   · 只有一路能读、但那一路是恒定死值（典型：固件 28℃ 占位）→ 报装驱动能解决的状态，
        ///     因为这时候用户看到的数就是假的，提示才有意义。
        /// </summary>
        public string CpuTempState
        {
            get
            {
                if (_cpuTempState != null) return _cpuTempState;
                if (_temp != null && _temp.Probe()) return "ready";
                return PawnIoCpuTemp.IsSupportedCpu ? "not_installed" : "unsupported";
            }
        }

        /// <summary>上一帧的 CT 取数状态（由采样线程写入）。null = 还没采过。</summary>
        private volatile string _cpuTempState;

        /// <summary>装完驱动后调用：让温度探针重新走一遍（包括重新打开设备）。</summary>
        public void ResetCpuTempProbe()
        {
            // 采样线程正在用 _pawnTemp 时不能把它换掉：句柄释放到一半会被读到，结果是
            // ObjectDisposedException（会被吞掉，但那一轮 CT 就变 -- 了）。
            lock (_tempGate)
            {
                if (_pawnTemp != null)
                {
                    _pawnTemp.Reset();
                }
                else if (PawnIoCpuTemp.IsSupportedCpu)
                {
                    _pawnTemp = new PawnIoCpuTemp();
                }
                if (_pawnTemp != null) _pawnTemp.Probe();
            }

            // 刚装完驱动，之前的「恒定值」结论全部作废：不重置的话，新装的驱动要等
            // 监视窗口（4 分钟）走完才可能被选中，用户会以为「装了没用」。
            _pawnFreeze.Reset();
            _acpiFreeze.Reset();
            _tempChoice = "";
            _tempChoiceAt = 0;
            _acpiLastRead = 0;
            _cpuTempState = null;
        }

        public void Start(AppSettings settings)
        {
            lock (_settingsGate) { _settings = settings.Clone(); }
            Frames.CaptureFrameGen = WantsFrameGen(_settings);

            // 显存 probe 建立一次对象，之后只轮询
            Gpu.Initialize();

            // 帧诊断日志：同样交给 LogFile 轮转（按天切分、单份 4 MB、只留 3 份）。
            // 早先是「超 512 KB 就删」，跟 error.log 犯的是同一个毛病 ——
            // 帧数掉零往往要回看几小时前的采集现场，删了就只能等下次复现。
            _frameDiagPath = Path.Combine(Path.GetTempPath(), "hudnote-frames.log");
            if (Diagnostic) LogFile.PruneExisting(_frameDiagPath);

            // 权限够才启动 PresentMon：否则子进程会立刻报 access denied 并刷屏
            if (Frames.PresentMonFound && PrivilegeHelper.CanCaptureFrames)
            {
                ClearResidualSessions("启动前");
                // 0.9.8 起界面不再提供出屏延迟，只解析帧时（与 FPS 同一批样本，零额外开销）。
                Frames.CaptureLatency = false;
                _framesStarted = Frames.Start();
                if (!_framesStarted && Frames.LastError.Length > 0) _framesWhy = Frames.LastError;
            }

            // 健康监视器的起点：从「刚起、还没输出」开始算宽限期，
            // 否则它会在第一轮就把全新的采集当成故障重建一次。
            _linesSeen = 0;
            _linesChangedAt = NowSec();
            _lastRecoverAt = -999;
            _pendingAt = double.NaN;
            _hadFramesThisRun = false;

            // v3.0.0：启动时把上次没收尾的心跳记录结账（崩溃/断电后按最后心跳补进 usage.json）
            try
            {
                int recovered = UsageStore.RecoverOpen();
                if (recovered > 0)
                {
                    var t0 = Trace;
                    if (t0 != null)
                    {
                        try { t0("使用记录：上次未收尾会话 " + recovered + " 条，已按最后心跳结账"); }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            _lastTargets = new List<CaptureTarget>();
            _usage = new UsageRecorder();
            _desktopPid = 0;
            _desktopName = "";

            _stop = false;
            _thread = new Thread(Loop) { IsBackground = true, Name = "HUDNote.Sampler" };
            _thread.Start();
        }

        public void ApplySettings(AppSettings settings)
        {
            lock (_settingsGate) { _settings = settings.Clone(); }
            // 帧生成识别（真实帧 / 生成帧）只在对应显示项打开时才采，关着时零开销。
            Frames.CaptureFrameGen = WantsFrameGen(_settings);
            // 0.9.8 起不再解析出屏延迟（msUntilDisplayed）：它在独立翻转 / 全屏独占下
            // 系统本来就不上报，留着只是每帧白切一次列。帧时取自 msBetweenPresents，
            // 是 FPS 已经在读的那一列，不需要开关。
            Frames.CaptureLatency = false;
        }

        private void Loop()
        {
            int tick = 0;
            while (!_stop)
            {
                AppSettings s;
                lock (_settingsGate) { s = _settings; }
                int interval = s != null ? s.RefreshMs : 500;
                if (interval < 100) interval = 100;

                try
                {
                    Sys.Sample();

                    int fgPid = ForegroundWatcher.CurrentPid;
                    if (fgPid == _selfPid)
                    {
                        // 自己在前台时保持上一个目标，避免点开浮窗后数字掉成 "—"
                        fgPid = 0;
                    }
                    // 白名单（v1.3 / v1.4）：解析所有运行中的白名单窗口作为多目标同时采集；
                    // 前台不在名单内只隐藏浮窗，不再停止采集。
                    ApplyWhitelist(s, fgPid);

                    if (tick % 20 == 0) Frames.SweepQueues();

                    // 温度 / GPU 利用率：开关关着就什么都不做（连 dll 都不加载）
                    EnsureProbes(s);

                    var snap = Build(s);

                    // v3.0.0 会话账本：维护每程序会话并做采样间隔加权累加（纯内存 + 会话结束写一次盘）
                    try { _usage.Tick(_lastTargets, snap, NowSec(), DateTime.Now); }
                    catch (Exception ex) { Diag("Usage", "会话记账异常：" + ex.Message); }

                    // 每 ~5 秒把帧采集现场写一行日志：目标 PID、PresentMon 存活、
                    // 队列里各 PID 的帧数、失败原因。排障全靠这一行。
                    if (tick % 10 == 0) WriteFrameDiag(snap);

                    // 采集自愈：进程掉了、会话没建起来、或建起来却不出数，统一走这一个入口。
                    // 每一轮都过一遍（只是读几个字段），手动恢复按钮才能在最坏 250ms 内生效。
                    // 白名单「无目标暂停」期间（PresentMon 是我们主动停的）不能走自愈，否则会马上被重建回来。
                    // 前台不在白名单但后台仍有白名单程序运行时，采集仍在进行，健康监视照常跑。
                    if (!_framesPausedByWhitelist) TickFramesHealth(snap);

                    var h = Updated;
                    if (h != null)
                    {
                        try { h(this, snap); } catch (Exception) { }
                    }
                }
                catch (Exception) { }

                tick++;
                try { Thread.Sleep(interval); } catch (Exception) { }
            }
        }

        /// <summary>
        /// 按开关管理探针生命周期。三个指标各有一条「普适」主路径，全部不依赖厂商 SDK：
        ///   GPU 利用率 → PDH GPU Engine（任务管理器同源）
        ///   GPU 温度   → WDDM 适配器性能数据（免驱动免权限）
        ///   CPU 温度   → ACPI 热区，读不到再上 LHM + PawnIO
        /// 开关全关时立刻 Dispose —— 「默认关闭不占内存」不是口号，
        /// 关掉后进程里不应该留下 nvml.dll、监控 dll 和它的驱动句柄。
        /// </summary>
        private void EnsureProbes(AppSettings s)
        {
            if (s == null) return;

            // ---- GPU 利用率 ----
            if (s.ShowGpu)
            {
                if (_pdhUsage == null)
                {
                    _pdhUsage = new PdhGpuUsage();
                    _pdhUsage.SetAdapter(Gpu.AdapterLuid);
                }
                _pdhUsage.EnsureOpen();
            }
            else if (_pdhUsage != null)
            {
                _pdhUsage.Dispose();
                _pdhUsage = null;
            }

            // ---- GPU 温度 ----
            if (s.ShowGpuTemp)
            {
                if (_wddmTemp == null)
                {
                    _wddmTemp = new WddmGpuTemp();
                    _wddmTemp.Attach(Gpu.AdapterLuid);
                }
            }
            else if (_wddmTemp != null)
            {
                _wddmTemp.Dispose();
                _wddmTemp = null;
            }

            // ---- CPU 温度 ----
            if (s.ShowCpuTemp)
            {
                if (_temp == null) _temp = new AcpiTempProbe();

                // 驱动这条线只要架构在支持范围内就建起来试一次 —— **不能等 ACPI 失败才建**。
                // 0.9.6 之前正是那样写的，后果很隐蔽：BIOS 一旦提供了热区（哪怕是恒定 28℃
                // 的占位值），_pawnTemp 就永远为 null，用户装了驱动也一次都不会被调用。
                //
                // 注意这里 **不会** 触发安装：驱动不存在时 PawnIoBridge 打开设备会立刻失败
                // （ERROR_FILE_NOT_FOUND），结论由 Probe() 缓存，之后每帧只是一次 bool 返回。
                if (PawnIoCpuTemp.IsSupportedCpu)
                {
                    lock (_tempGate)
                    {
                        if (_pawnTemp == null) _pawnTemp = new PawnIoCpuTemp();
                        _pawnTemp.Probe();
                    }
                }

                // ACPI 这一路现在**始终探一次**（不只是驱动失败时）：它是判定「驱动读数是不是
                // 死值」的对照样本 —— 没有第二路的值，就无从知道某一路的恒定是异常还是空闲。
                // 代价只有每 2 秒一次 WMI 查询（见 FillCpuTemp 里的采样节流）。
                _temp.Probe();
            }
            else
            {
                if (_temp != null)
                {
                    _temp.Dispose();
                    _temp = null;
                }
                // 关掉后把「死值」结论一起清掉：下次再打开时重新观察，
                // 不能拿上次会话的冻结状态去判定新会话（时间戳对不上）。
                _acpiFreeze.Reset();
                _pawnFreeze.Reset();
                _acpiLastRead = 0;
                _acpiCachedOk = false;
                _acpiFrozenState = false;
                _tempChoice = "";
                _tempChoiceAt = 0;
                _cpuTempState = null;
                lock (_tempGate)
                {
                    if (_pawnTemp != null)
                    {
                        _pawnTemp.Dispose();
                        _pawnTemp = null;
                    }
                }
            }

            // ---- CPU 功耗（RAPL，PawnIO）----
            if (s.ShowCpuPower)
            {
                if (_cpuPower == null) _cpuPower = new CpuPowerProbe();
                _cpuPower.Probe();
            }
            else if (_cpuPower != null)
            {
                _cpuPower.Dispose();
                _cpuPower = null;
            }

            // 两条普适路径都关掉时，NVML 缓存也一并退掉
            if (!s.ShowGpu && !s.ShowGpuTemp && !s.ShowGpuPower && _nvml != null)
            {
                _nvml.Dispose();
                _nvml = null;
                _nvmlTried = false;
            }
            // GPU 功耗关掉时释放 ADL 上下文
            if (!s.ShowGpuPower && _adlPower != null)
            {
                _adlPower.Dispose();
                _adlPower = null;
            }
        }

        /// <summary>
        /// 时钟显示格式：时:分:秒（v1.3 起统一到秒；之前只有时:分）。
        /// 抽成纯函数，让 --selftest 能直接钉住格式，不必起采集线程。
        /// </summary>
        internal static string FormatClock(DateTime t)
        {
            return t.ToString("HH:mm:ss");
        }

        private MetricsSnapshot Build(AppSettings s)
        {
            var snap = new MetricsSnapshot
            {
                CpuPercent = Sys.CpuPercent,
                CpuOk = Sys.CpuAvailable,
                MemoryPercent = Sys.MemoryPercent,
                MemoryUsed = Sys.MemoryUsedBytes,
                MemoryTotal = Sys.MemoryTotalBytes
            };

            if (s != null && s.ShowClock) snap.ClockText = FormatClock(DateTime.Now);
            // 运行时长：按当前采集目标 PID 读取进程启动至今的时长（任务管理器口径）
            if (s != null && s.ShowUptime) snap.UptimeText = ProcessUptime.FormatForPid(_primaryPid);

            snap.WhitelistAllowed = _whitelistAllowed;

            // 跟随采集目标窗口：目标 PID 随前台切换而变，必须每轮填。
            // 「就绪」要求确实在采帧数（开了任一帧数项 + PresentMon 进程活着 + 健康状态不是失败）——
            // 未开帧数 / 未提权 / 被拦截 / 采集失败时，浮窗按约定回落到屏幕定位。
            snap.TargetPid = Frames.TargetPid;
            bool framesWanted = s != null && (s.ShowFps || s.ShowLowFps || s.ShowFrameTime);
            snap.FollowCaptureReady = framesWanted && Frames.IsRunning
                && _health != "starved" && _health != "exhausted"
                && _health != "missing" && _health != "nopriv";
            if (s != null && s.ShowGpu) FillGpuUsage(snap);
            if (s != null && s.ShowGpuTemp) FillGpuTemp(snap);
            if (s != null && s.ShowCpuTemp) FillCpuTemp(snap);
            if (s != null && s.ShowCpuPower) FillCpuPower(snap);
            if (s != null && s.ShowGpuPower) FillGpuPower(snap);

            ulong used, total;
            if (Gpu.TrySample(out used, out total))
            {
                snap.VramOk = total > 0;
                snap.VramUsed = used;
                snap.VramBudget = total;
                snap.VramPercent = total > 0 ? (used * 100.0 / total) : 0;
                if (snap.VramPercent > 100) snap.VramPercent = 100;
            }

            var f = Frames.Snapshot();
            snap.RawFrameTimeOk = f.Available && snap.FpsOk && f.FrameTimeMs > 0;
            snap.RawFrameTimeMs = f.FrameTimeMs;
            snap.Fps = f.Fps;
            snap.LowFps = f.LowFps;
            snap.FrameCount = f.FrameCount;
            snap.FpsOk = f.Available && PrivilegeHelper.CanCaptureFrames && Frames.IsRunning;
            snap.TargetProcess = f.TargetProcess;
            snap.FpsMessage = f.Message;
            if (!snap.FpsOk && snap.FpsMessage.Length == 0) snap.FpsMessage = FramesDiagnostic;

            // FT 帧时：与 FPS 同源（同一个 1 秒窗口里的帧间隔），所以全屏独占 / 独立翻转
            // 一样有值 —— 这正是它取代出屏延迟的原因。拿不到时把同一句失败原因给出去。
            if (s != null && s.ShowFrameTime)
            {
                bool ok = f.Available && snap.FpsOk && f.FrameTimeMs > 0;
                snap.FrameTimeOk = ok;
                snap.FrameTimeMs = f.FrameTimeMs;
                snap.FrameTimeP95Ms = f.FrameTimeP95Ms;
                snap.FrameTimeSamples = f.FrameTimeSamples;

                snap.FrameTimeDetail = ok
                    ? string.Format(
                        "帧时：相邻两次 Present 的间隔，中位数 {0:0.0} ms（≈{1:0} FPS）&#10;"
                        + "最慢 5% 帧 {2:0.0} ms · 窗口内 {3} 帧&#10;"
                        + "参考：≤6.9 很顺(144+) · ≤11.1 顺(90+) · ≤16.7 够用(60) · ≤33.3 能感到节奏(30) · >50 明显卡",
                        f.FrameTimeMs, f.FrameTimeMs > 0 ? 1000.0 / f.FrameTimeMs : 0,
                        f.FrameTimeP95Ms, f.FrameTimeSamples)
                    : snap.FpsMessage;
            }

            // 帧生成（DLSS）：只在「生成帧」显示项打开时给出；识别不到稳定倍率就保持
            // FrameGenOk=false，界面整项隐藏。显示值 = 开启帧生成后的总出屏帧率（真实帧+生成帧）。
            if (s != null && s.ShowGenFps)
            {
                bool ok = snap.FpsOk && f.FrameGenOk && f.FrameGenMultiplier >= FrameGen.MinRatio && f.TotalFps > 0;
                snap.FrameGenOk = ok;
                if (ok)
                {
                    snap.FrameGenMultiplier = f.FrameGenMultiplier;
                    snap.GenFps = f.TotalFps;
                }
            }

            return snap;
        }

        /// <summary>
        /// 是否需要采集帧生成识别：只要「真实帧」或「FPS（生成帧）」任一开着就要采。
        /// 生成帧占独立 Present 行时（FSR / XeSS / 新版 DLSS），行速率本身就是总出屏；
        /// 「真实帧」项要显示真正渲染的帧率，就得靠这一路识别把倍率除回去 ——
        /// 只在「FPS」项打开时才采的话，只开真实帧（默认）的人会把总出屏当成真实帧，还会记进账本均值。
        /// 两项都关（只剩 1% Low / 帧时）时不采，保持零开销。
        /// </summary>
        internal static bool WantsFrameGen(AppSettings s)
        {
            return s != null && (s.ShowFps || s.ShowGenFps);
        }

        /// <summary>
        /// GPU 利用率：主路 PDH（\GPU Engine，任务管理器同源，A/N/I 通用，取最忙引擎）；
        /// 只有 PDH 不可用时才退到 NVML（N 卡专有）。
        /// </summary>
        private void FillGpuUsage(MetricsSnapshot snap)
        {
            if (_pdhUsage != null)
            {
                double pct;
                if (_pdhUsage.TrySample(out pct))
                {
                    snap.GpuOk = true;
                    snap.GpuPercent = pct;
                    string card = Gpu.AdapterName;
                    snap.GpuDetail = (card.Length > 0 ? card + " " : "") + "整体利用率（"
                                     + (_pdhUsage.Detail.Length > 0 ? _pdhUsage.Detail : "最忙引擎") + "）";
                    return;
                }

                snap.GpuDetail = _pdhUsage.Status;
            }

            // 兜底：NVML
            double temp, util;
            bool tempOk, utilOk;
            if (TryNvml(out temp, out util, out tempOk, out utilOk) && utilOk)
            {
                snap.GpuOk = true;
                snap.GpuPercent = util;
                snap.GpuDetail = (_nvml.DeviceName.Length > 0 ? _nvml.DeviceName + " 整体利用率（NVML）" : "GPU 整体利用率（NVML）");
            }
            else if (snap.GpuDetail.Length == 0)
            {
                snap.GpuDetail = "GPU 利用率不可用";
            }
        }

        /// <summary>
        /// GPU 温度：主路 WDDM（KMTQAITYPE_ADAPTERPERFDATA，免驱动免权限，A/N 通用），
        /// 失败再退 NVML。虚拟机 / 无传感器显卡会两者都失败，原因写进 tooltip。
        /// </summary>
        private void FillGpuTemp(MetricsSnapshot snap)
        {
            if (_wddmTemp != null)
            {
                double t;
                if (_wddmTemp.TryRead(out t))
                {
                    snap.TempGpuOk = true;
                    snap.TempGpuC = t;
                    string card = Gpu.AdapterName;
                    snap.TempGpuDetail = (card.Length > 0 ? card + " " : "") + "核心温度（WDDM）";
                    return;
                }
                snap.TempGpuDetail = _wddmTemp.Status;
            }

            double temp, util;
            bool tempOk, utilOk;
            if (TryNvml(out temp, out util, out tempOk, out utilOk) && tempOk)
            {
                snap.TempGpuOk = true;
                snap.TempGpuC = temp;
                snap.TempGpuDetail = _nvml.DeviceName.Length > 0
                    ? _nvml.DeviceName + " 核心温度（NVML）"
                    : "GPU 核心温度（NVML）";
            }
            else if (snap.TempGpuDetail.Length == 0)
            {
                snap.TempGpuDetail = "GPU 温度不可用";
            }
        }

        /// <summary>
        /// CPU 温度：两路取数（PawnIO 读 SMN/MSR、ACPI 读热区），**驱动优先、ACPI 兜底**，
        /// 并按「读数是否成了死值」自动切换来源。
        ///
        /// 三条设计约束，都是踩出来的：
        ///
        /// 1) 顺序必须是驱动优先。ACPI 热区是固件转述的数，大量台式板/笔记本 BIOS 直接回
        ///    一个恒定占位值（用户实测恒为 28℃，装完驱动也一次没被调用过 —— 因为老实现
        ///    只要 ACPI 有值就 return）。用户装驱动的目的就是要真 die 读数，那就该 SMN 先答。
        ///
        /// 2) 恒定值本身是异常信号。两路都读得到时，如果一路连续 4 分钟一字不差、
        ///    而另一路确实会变（历史读数里出现过 ≥2 个不同值），就把死值那一路降级 ——
        ///    这正是「装了驱动仍显示 28℃」与「驱动坏成固定值」的共同特征。
        ///    两路都死时留在驱动：真 die 传感器即使空闲也不该比固件占位值更可疑。
        ///
        /// 3) 切换要有保持期（HoldMs）。否则一路在临界点抖动时读数会每 0.5 秒跳一次，
        ///    比不切换还难读。
        ///
        /// ACPI 每 2 秒才真读一次（WMI 查询比一次 SMN 读慢两个数量级）；驱动每帧都读。
        /// 两条都失败时把结论写进快照，UI 据此决定要不要给感叹号：
        ///   not_installed / no_access / module_failed / read_failed —— 见 PawnIoCpuTemp.DriverState
        ///   unsupported —— 架构不在支持范围，且 ACPI 也没有
        /// </summary>
        private void FillCpuTemp(MetricsSnapshot snap)
        {
            int now = Environment.TickCount;

            // ---- 第一路：PawnIO（读 die 内温度传感器）----
            double pawnC = 0;
            bool pawnOk = false;
            string pawnWhy = "";
            string pawnState = "";

            lock (_tempGate)
            {
                if (_pawnTemp != null)
                {
                    _pawnTemp.Probe();
                    pawnOk = _pawnTemp.TryRead(out pawnC, out pawnWhy);
                    if (!pawnOk)
                    {
                        pawnWhy = _pawnTemp.Status;
                        pawnState = _pawnTemp.DriverState;
                    }
                }
            }

            // ---- 第二路：ACPI 热区（零依赖，但可能是固件固定值）----
            double acpiC = 0;
            bool acpiOk = false;
            if (_temp != null)
            {
                if (_acpiLastRead == 0 || unchecked(now - _acpiLastRead) >= 2000)
                {
                    string why;
                    _acpiLastRead = now;
                    _acpiCachedOk = _temp.TryRead(out _acpiCachedC, out why);
                    // 只有真读到新值才喂监视器：把缓存值反复喂进去会把「没读到」算成「没变化」，
                    // 那样的冻结判定是假的。
                    if (_acpiCachedOk) _acpiFrozenState = _acpiFreeze.Add(_acpiCachedC);
                }
                acpiOk = _acpiCachedOk;
                acpiC = _acpiCachedC;
            }

            // ---- 冻结判定 ----
            bool pawnFrozen = pawnOk && _pawnFreeze.Add(pawnC);
            bool acpiFrozen = acpiOk && _acpiFrozenState;

            // 只有「另一路确实会变」时，才敢说这一路的恒定是异常
            bool pawnSuspect = pawnFrozen && _acpiFreeze.Distinct >= 2;
            bool acpiSuspect = acpiFrozen && _pawnFreeze.Distinct >= 2;

            string pick = DecideTempSource(pawnOk, pawnSuspect, acpiOk, acpiSuspect);

            // 保持期：刚切过去的那一路，只要还能读就再待一会儿
            if (pick.Length > 0 && _tempChoice.Length > 0 && unchecked(now - _tempChoiceAt) < HoldMs)
            {
                if (_tempChoice == "pawn" && pawnOk) pick = "pawn";
                else if (_tempChoice == "acpi" && acpiOk) pick = "acpi";
            }

            if (pick != _tempChoice)
            {
                _tempChoice = pick;
                _tempChoiceAt = now;
                if (pick.Length > 0)
                {
                    Diag("CpuTemp", string.Format(
                        "来源切换为 {0}（pawn {1:0.00}℃ ok={2} 冻结={3} ／ acpi {4:0.00}℃ ok={5} 冻结={6}）",
                        pick, pawnC, pawnOk, pawnFrozen, acpiC, acpiOk, acpiFrozen));
                }
            }

            // ---- 出数 ----
            if (pick == "pawn")
            {
                snap.TempCpuOk = true;
                snap.TempCpuC = pawnC;
                snap.TempCpuSource = "pawn";
                snap.TempCpuSuspect = pawnSuspect;
                snap.TempCpuDetail = "CPU 温度（SMN 寄存器，PawnIO"
                    + (acpiSuspect ? "；ACPI 热区读数长时间未变，已改用驱动直读" : "")
                    + (pawnSuspect ? "；此读数已 " + (FreezeWindowMs / 60000) + " 分钟未变化，另一路在变" : "")
                    + "）";
                snap.CpuTempState = "ready";
                _cpuTempState = "ready";
                return;
            }

            if (pick == "acpi")
            {
                snap.TempCpuOk = true;
                snap.TempCpuC = acpiC;
                snap.TempCpuSource = "acpi";
                snap.TempCpuSuspect = acpiSuspect;
                snap.TempCpuDetail = "CPU 温度（ACPI 热区"
                    + (_temp.SensorName.Length > 0 ? "：" + _temp.SensorName : "")
                    + (acpiSuspect ? "；驱动读数已 " + (FreezeWindowMs / 60000) + " 分钟未变化，已临时回退" : "")
                    + (acpiFrozen && !acpiSuspect ? "；读数已长时间未变化，多为固件固定值" : "")
                    + "）";
                snap.CpuTempState = acpiSuspect
                    ? (PawnIoCpuTemp.IsSupportedCpu ? "not_installed" : "unsupported")
                    : "ready";
                _cpuTempState = snap.CpuTempState;
                if (acpiSuspect) snap.TempCpuDetail += "；建议装一次温度组件读真实值";
                return;
            }

            // ---- 两路都没走通 ----
            string acpiWhy = "";
            if (_temp != null && !acpiOk)
            {
                double ignoredT;
                _temp.TryRead(out ignoredT, out acpiWhy);
            }

            string state = pawnState.Length > 0
                ? pawnState
                : (PawnIoCpuTemp.IsSupportedCpu ? "not_installed" : "unsupported");

            _cpuTempState = state;
            snap.CpuTempState = state;
            snap.TempCpuSource = "";

            if (pawnWhy.Length > 0) snap.TempCpuDetail = pawnWhy;
            else if (acpiWhy.Length > 0) snap.TempCpuDetail = acpiWhy;
        }

        /// <summary>
        /// CPU 功耗（RAPL 封装功耗）：优先 Windows 11 EMI，失败回退 PawnIO 读 MSR。
        /// 两条路都不通就保持 CpuPowerOk=false，界面整项隐藏。
        /// </summary>
        private void FillCpuPower(MetricsSnapshot snap)
        {
            double w;
            string why = "";
            if (_cpuPower != null && _cpuPower.TryRead(out w, out why))
            {
                snap.CpuPowerOk = true;
                snap.CpuPowerW = w;
                snap.CpuPowerDetail = "CPU 封装功耗（RAPL）";
                return;
            }
            snap.CpuPowerOk = false;
            snap.CpuPowerDetail = !string.IsNullOrEmpty(why)
                ? why
                : (_cpuPower != null && !string.IsNullOrEmpty(_cpuPower.Status) ? _cpuPower.Status : "CPU 功耗不可用");
        }

        /// <summary>GPU 板卡功耗：先 NVML（N 卡），读不到回退 ADL（AMD 卡）。两者都不行整项隐藏。</summary>
        private void FillGpuPower(MetricsSnapshot snap)
        {
            double w;
            string why = "";
            if (TryNvmlPower(out w, out why))
            {
                snap.GpuPowerOk = true;
                snap.GpuPowerW = w;
                snap.GpuPowerDetail = _nvml != null && _nvml.DeviceName.Length > 0
                    ? _nvml.DeviceName + " 板卡功耗（NVML）"
                    : "GPU 板卡功耗（NVML）";
                return;
            }
            if (TryAdlPower(out w, out why))
            {
                snap.GpuPowerOk = true;
                snap.GpuPowerW = w;
                snap.GpuPowerDetail = "AMD 显卡板卡功耗（ADL）";
                return;
            }
            snap.GpuPowerOk = false;
            snap.GpuPowerDetail = !string.IsNullOrEmpty(why) ? why : "GPU 功耗不可用";
        }

        private bool TryAdlPower(out double watts, out string why)
        {
            watts = 0;
            if (_adlPower == null) _adlPower = new AdlGpuPowerProbe();
            return _adlPower.TryRead(out watts, out why);
        }

        private bool TryNvmlPower(out double watts, out string why)
        {
            watts = 0;
            why = "";
            if (_nvml == null && !_nvmlTried)
            {
                _nvmlTried = true;
                _nvml = new NvmlProbe();
                _nvml.EnsureInit();
            }
            if (_nvml == null)
            {
                why = "NVML 不可用";
                return false;
            }
            return _nvml.TryReadPower(out watts, out why);
        }

        /// <summary>
        /// 取数来源决策（纯函数，好测）。
        /// pawnSuspect / acpiSuspect 的语义是「这一路读数已经是死值，而另一路确实会变」，
        /// 判定在调用方做（要喂历史读数），这里只负责选择。
        ///
        /// 两路都可疑、或都正常时选驱动：真 die 传感器即使空闲也不该比固件占位值更可疑。
        /// </summary>
        internal static string DecideTempSource(bool pawnOk, bool pawnSuspect, bool acpiOk, bool acpiSuspect)
        {
            if (pawnOk && acpiOk)
            {
                if (acpiSuspect && !pawnSuspect) return "pawn";
                if (pawnSuspect && !acpiSuspect) return "acpi";
                return "pawn";
            }
            if (pawnOk) return "pawn";
            if (acpiOk) return "acpi";
            return "";
        }

        /// <summary>切源后的保持时长：够久到读数稳定，又不至于把用户锁在错的来源上。</summary>
        private const int HoldMs = 60000;

        /// <summary>冻结判定窗口：连续 4 分钟一字不差才算死值。</summary>
        private const int FreezeWindowMs = 240000;

        /// <summary>给自检/探针报告用的秒数（规则只有一处定义，报告不能再抄一份数字）。</summary>
        public static int FreezeWindowSeconds { get { return FreezeWindowMs / 1000; } }
        public static int HoldSeconds { get { return HoldMs / 1000; } }

        /// <summary>温度来源切换留痕（只在这命 --diag 时写盘）。</summary>
        private void Diag(string stage, string message)
        {
            if (!Diagnostic) return;
            LogFile.Append(ErrorLogPath,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [INF][" + stage + "] " + message
                + Environment.NewLine);
        }

        /// <summary>本流写 error.log 的固定路径（与 App 侧同一份，轮转由 LogFile 统一负责）。</summary>
        private static readonly string ErrorLogPath =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hudnote-error.log");

        /// <summary>
        /// 读数冻结监控（每一路一个）。
        ///
        /// 判定「死值」看两件事：
        ///   · Frozen  —— 连续 FreezeWindowMs 一字不差（用 TickCount，天然处理 49 天回绕）；
        ///   · Distinct —— 自程序启动以来见过几个不同读数。Distinct ≥ 2 说明这一路**会变**，
        ///     于是另一路的「不变」才是可疑的；两路都不变就没有信息量，不能拿来判罪。
        ///
        /// 窗口取 4 分钟而不是 3 分钟：die 传感器分辨率 0.125℃，空闲时确实可能长时间同值，
        /// 窗口太短会把正常空闲误判成死值。
        /// </summary>
        private sealed class FreezeWatch
        {
            private double _last = double.NaN;
            private int _since;
            private int _distinct;
            private bool _frozen;

            /// <summary>见过的不同读数个数（≥2 表示这一路会变）。</summary>
            public int Distinct { get { return _distinct; } }

            /// <summary>上一次 Add 的结论：该值是否已连续一个窗口没有变化。</summary>
            public bool Frozen { get { return _frozen; } }

            public bool Add(double v)
            {
                int now = Environment.TickCount;
                if (double.IsNaN(_last) || Math.Abs(v - _last) > 0.0001)
                {
                    _last = v;
                    _since = now;
                    _distinct++;
                    _frozen = false;
                    return false;
                }
                // TickCount 约 49 天回绕一次，unchecked 让差值自然处理符号
                _frozen = unchecked(now - _since) > FreezeWindowMs;
                return _frozen;
            }

            public void Reset()
            {
                _last = double.NaN;
                _since = 0;
                _distinct = 0;
                _frozen = false;
            }
        }

        /// <summary>
        /// NVML 懒加载：只在 PDH / WDDM 都失败时才碰 nvml.dll，
        /// 这样 N 卡用户走新路径时进程里根本不会出现这个 dll。
        /// </summary>
        private bool TryNvml(out double temp, out double util, out bool tempOk, out bool utilOk)
        {
            temp = util = 0;
            tempOk = utilOk = false;

            if (_nvml == null && !_nvmlTried)
            {
                _nvmlTried = true;
                _nvml = new NvmlProbe();
                _nvml.EnsureInit();
            }
            if (_nvml == null) return false;

            return _nvml.TryRead(out temp, out util, out tempOk, out utilOk);
        }

        /// <summary>
        /// 采集健康监视器：判断当前链路是活着、在起、还是已经停摆，并在必要时重建。
        ///
        /// 判定只用三样东西：PresentMon 进程在不在、stdout 有多少行、离上次有新行多久。
        /// **不**看「用户当前画面有没有帧」—— 桌面静止时那个值本来就该是 0，
        /// 拿它当故障证据会让人在空闲时反复重建会话（每次重建都要拆一条系统级 ETW 会话）。
        /// </summary>
        /// <summary>
        /// 进程白名单（v1.3 / v1.4 多目标）：
        ///   · 关闭：不限制，只采集当前前台程序（旧行为）；
        ///   · 开启：枚举所有正在运行、有可见窗口的白名单程序作为采集目标 —— 多个白名单窗口
        ///     同时运行时全部同时采集，且窗口切到后台也不停止采集、采集时长继续计时；
        ///   · 前台程序在名单内 → 主显示目标是前台程序；前台不在名单 → 浮窗隐藏，但后台
        ///     白名单程序的采集与计时继续；
        ///   · 名单内没有任何运行中的程序 → 暂停帧采集（PresentMon 停止），恢复后重启；
        ///   · 本程序窗口在前台（fgPid=0）时保持上一次的浮窗放行状态。
        /// </summary>
        /// <summary>设置采集目标并同步一份给会话账本：目标变化 = 会话起止的唯一来源。</summary>
        private void SetCaptureTargets(List<CaptureTarget> frameTargets, List<CaptureTarget> ledgerTargets)
        {
            Frames.SetTargets(frameTargets);
            _lastTargets = ledgerTargets != null ? new List<CaptureTarget>(ledgerTargets) : new List<CaptureTarget>();
        }

        private void SetCaptureTargets(List<CaptureTarget> targets)
        {
            SetCaptureTargets(targets, targets);
        }

        private void ApplyWhitelist(AppSettings s, int fgPid)
        {
            string list = s != null ? (s.WhitelistProcesses ?? "") : "";
            bool desktop = s != null && s.DesktopMonitorEnabled;

            // 白名单恒开（v3.2.0 起没有关闭入口）：每秒重扫一次「正在运行且有窗口的白名单程序」，名单变化立即重扫
            double now = NowSec();
            if (_wlCacheList != list || now - _wlCacheAt >= 1.0)
            {
                _wlCacheAt = now;
                _wlCacheList = list;
                var found = new List<RunningApp>();
                List<RunningApp> all = RunningApps.EnumerateProcesses();
                for (int i = 0; i < all.Count; i++)
                {
                    if (ProcessWhitelist.IsAllowed(true, list, all[i].ProcessName)) found.Add(all[i]);
                }
                _wlTargets = found;
            }

            string fgName = "";
            bool fgAllowed = false;
            if (fgPid > 0)
            {
                fgName = ForegroundWatcher.ProcessNameOf(fgPid);
                fgAllowed = ProcessWhitelist.IsAllowed(true, list, fgName);
                _whitelistAllowed = fgAllowed;
            }

            if (_wlTargets.Count == 0 && !(fgPid > 0 && fgAllowed))
            {
                // 桌面监控：白名单内没有任何运行中的游戏时，只盯当前前台桌面程序（含资源管理器）。
                // 采集与显示照常，但不进账本（ledgerTargets 为空）；白名单游戏一启动就走下面的白名单模式。
                if (desktop)
                {
                    int dp; string dn;
                    if (fgPid > 0) { dp = fgPid; dn = fgName; _desktopPid = dp; _desktopName = dn; }
                    else { dp = _desktopPid; dn = _desktopName; }
                    if (dp > 0)
                    {
                        _primaryPid = dp;
                        _primaryName = dn;
                        _whitelistAllowed = true;
                        var deskTargets = new List<CaptureTarget> { new CaptureTarget { Pid = dp, Name = dn } };
                        SetCaptureTargets(deskTargets, new List<CaptureTarget>());
                        ResumeFramesIfPausedByWhitelist();
                        return;
                    }
                }
                // 白名单内没有任何运行中的程序且无桌面监控目标：暂停采集、隐藏浮窗
                _desktopPid = 0;
                _desktopName = "";
                _whitelistAllowed = false;
                _primaryPid = 0;
                _primaryName = "";
                SetCaptureTargets(null, new List<CaptureTarget>());
                PauseFramesForWhitelist();
                return;
            }
            _desktopPid = 0;
            _desktopName = "";

            // 前台白名单程序可能在 1 秒扫描窗口内刚启动：直接补进目标集合
            if (fgPid > 0 && fgAllowed)
            {
                bool present = false;
                for (int i = 0; i < _wlTargets.Count; i++)
                    if (_wlTargets[i].Pid == fgPid) { present = true; break; }
                if (!present)
                    _wlTargets.Add(new RunningApp { Pid = fgPid, ProcessName = fgName, Title = "" });
            }

            // 主显示目标：前台在名单内用前台；否则沿用还在运行的上一个主目标；再否则取第一个
            int primaryPid;
            string primaryName;
            if (fgPid > 0 && fgAllowed)
            {
                primaryPid = fgPid;
                primaryName = fgName;
            }
            else if (_primaryPid > 0 && ContainsPid(_wlTargets, _primaryPid))
            {
                primaryPid = _primaryPid;
                primaryName = _primaryName;
            }
            else
            {
                primaryPid = _wlTargets[0].Pid;
                primaryName = _wlTargets[0].ProcessName;
            }
            _primaryPid = primaryPid;
            _primaryName = primaryName;

            // 组装多目标列表：主目标排第一，其余全部同时采集
            var targets = new List<CaptureTarget>();
            targets.Add(new CaptureTarget { Pid = primaryPid, Name = primaryName });
            for (int i = 0; i < _wlTargets.Count; i++)
            {
                var app = _wlTargets[i];
                if (app.Pid <= 0 || app.Pid == primaryPid) continue;
                targets.Add(new CaptureTarget { Pid = app.Pid, Name = app.ProcessName });
            }
            SetCaptureTargets(targets);

            ResumeFramesIfPausedByWhitelist();
        }

        private static bool ContainsPid(List<RunningApp> list, int pid)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].Pid == pid) return true;
            return false;
        }

        /// <summary>白名单没有任何运行中的程序：停掉帧数采集（PresentMon），并标出状态；幂等。</summary>
        private void PauseFramesForWhitelist()
        {
            _framesPausedByWhitelist = true;
            _recoveryRequested = false;
            if (Frames.IsRunning)
            {
                try { Frames.Stop(); }
                catch (Exception) { }
            }
            _framesStarted = false;
            _pendingAt = double.NaN;
            _hadFramesThisRun = false;
            SetHealth("whitelist", UiText.T("L.StWhitelistPaused"));
        }

        /// <summary>白名单重新放行：如果之前是被白名单停掉的，重启 PresentMon 并重置健康状态。</summary>
        private void ResumeFramesIfPausedByWhitelist()
        {
            if (!_framesPausedByWhitelist) return;
            _framesPausedByWhitelist = false;
            if (!Frames.PresentMonFound || !PrivilegeHelper.CanCaptureFrames)
            {
                // 没权限 / 没 PresentMon：让 TickFramesHealth 的 missing / nopriv 分支去报状态
                return;
            }
            _recoveryRequested = false;     // 白名单暂停期间的「手动恢复」请求不用再补一次重建
            try
            {
                ClearResidualSessions("白名单恢复前");
                Frames.CaptureLatency = false;
                _framesStarted = Frames.Start();
                if (!_framesStarted && Frames.LastError.Length > 0) _framesWhy = Frames.LastError;
            }
            catch (Exception) { }
            _linesSeen = 0;
            _linesChangedAt = NowSec();
            _pendingAt = double.NaN;
            _hadFramesThisRun = false;
            _recoverFails = 0;
            _lastRecoverAt = -999;
            SetHealth("starting", "");
        }

        private void TickFramesHealth(MetricsSnapshot snap)
        {
            if (!Frames.PresentMonFound)
            {
                _recoveryRequested = false;
                SetHealth("missing", UiText.T("L.HealthMissing"));
                return;
            }
            if (!PrivilegeHelper.CanCaptureFrames)
            {
                _recoveryRequested = false;
                SetHealth("nopriv", UiText.T("L.HealthNeedAdmin"));
                return;
            }

            double now = NowSec();

            // 手动恢复：优先级最高，且不受退避限制 —— 用户点了就该立刻动
            if (_recoveryRequested)
            {
                _recoveryRequested = false;
                _recoverFails = 0;
                RecoverFrames("手动恢复");
                return;
            }

            long lines = Frames.LinesSeen;

            // 上一次重建的成效：12 秒内有新行 = 成功（失败计数清零），没有 = 记一次失败
            if (!double.IsNaN(_pendingAt) && now - _pendingAt >= RecoverVerdictSeconds)
            {
                if (lines > _pendingLines) _recoverFails = 0;
                else _recoverFails++;
                _pendingAt = double.NaN;
            }

            if (lines != _linesSeen)
            {
                _linesSeen = lines;
                _linesChangedAt = now;
            }
            if (snap.FrameCount > 0) _hadFramesThisRun = true;

            // 进程本身没了：直接重建（这条不需要任何健康判定）
            if (!Frames.IsRunning)
            {
                if (now - _lastRecoverAt < RecoverBackoffSeconds(_recoverFails))
                {
                    SetHealth("recovering", UiText.T("L.HealthPmExited"));
                    return;
                }
                RecoverFrames("PresentMon 进程不存在");
                return;
            }

            double uptime = Frames.UptimeSeconds;
            double idle = now - _linesChangedAt;
            string state = DecideFramesHealth(lines, uptime, idle, _hadFramesThisRun, _recoverFails);

            if (state == "ok")
            {
                SetHealth("ok", "");
                return;
            }

            string note = state == "starting" ? "采集启动中…"
                : state == "stalled" ? "采集停摆（长时间没有新帧行）"
                : state == "exhausted" ? string.Format("自动恢复 {0} 次仍未成功", _recoverFails)
                : "采集没有任何输出";

            // 健康状态先摆出来，让面板在退避期间也能说明「为什么还没好」
            SetHealth(state, note);

            double wait = RecoverBackoffSeconds(_recoverFails);
            if (now - _lastRecoverAt < wait) return;

            RecoverFrames(state == "stalled" ? "采集停摆（长时间无新行）" : "采集没有任何输出");
        }

        /// <summary>
        /// 健康判定的纯函数（规则只写这一处，自检直接跑真值表）。
        ///
        /// hadFrames 的语义是「本次启动以来确实出过帧」。它守的是「桌面静止」这条误判：
        /// 没有它，用户看静态网页 30 秒就会被判成停摆，然后白白拆建一次 ETW 会话。
        /// </summary>
        internal static string DecideFramesHealth(long lines, double uptimeSeconds,
                                                  double idleSeconds, bool hadFrames, int fails)
        {
            if (lines <= 0)
            {
                if (uptimeSeconds < NoOutputGraceSeconds) return "starting";
                return fails >= 3 ? "exhausted" : "starved";
            }
            if (hadFrames && idleSeconds >= StallSeconds) return fails >= 3 ? "exhausted" : "stalled";
            return "ok";
        }

        /// <summary>
        /// 连续失败后的重试间隔：0 / 8 / 16 / 32 / 60 秒（按失败次数翻倍，上限 60）。
        /// 第一次永远立刻做（用户刚出问题时不该再等）。
        /// </summary>
        internal static double RecoverBackoffSeconds(int fails)
        {
            if (fails <= 0) return 0;
            int steps = Math.Min(fails, 4);
            double s = 8 * Math.Pow(2, steps - 1);
            return s > 60 ? 60 : s;
        }

        private void SetHealth(string state, string note)
        {
            string old = _health;
            if (old == state && _healthNote == note) return;
            _health = state;
            _healthNote = note;
            if (old != state)
            {
                var t = Trace;
                if (t != null)
                {
                    try { t("采集状态：" + state + (note.Length > 0 ? "（" + note + "）" : "")); }
                    catch (Exception) { }
                }
            }
        }

        /// <summary>
        /// 重建帧采集。顺序是有讲究的，顺序错了就会「恢复了几秒又没了」：
        ///
        ///   1) Frames.Stop()        —— 杀进程，并**等它那条 ETW 会话真的从系统里消失**
        ///                              （PresentMonEngine.Stop 内部轮询 logman 确认）；
        ///   2) ClearResidualSessions —— 顺手收掉别的残留（探针留下的、上次崩溃没回收的）；
        ///   3) 停 200ms 再 Start    —— 给内核留出彻底回收的窗口。
        ///
        /// 早先是 Kill 完立刻 Start：新会话能建起来、也能出几秒数据，旧会话一收尾，
        /// 事件路由就断在那里 —— 现场看到的就是「好了几秒又没了」。
        /// </summary>
        private void RecoverFrames(string reason)
        {
            double now = NowSec();

            // 先把上一次重建的账结掉：这一次重建本身就说明「上次没救活」（或者救活过又掉了）。
            // 必须在 Stop 之前算 —— Stop 会把 LinesSeen 和进程寿命一起清零。
            //
            // 不结账会有一个隐蔽的死循环：每次重建都重置「启动宽限期」，8 秒后的下一轮
            // 永远落在宽限期里，失败计数永远停在 0，退避也就永远不生效 —— 结果是每 8 秒
            // 拆建一次会话，一次不成功就永远循环下去，永远到不了「交给手动恢复」。
            if (!double.IsNaN(_pendingAt))
            {
                if (Frames.LinesSeen > _pendingLines) _recoverFails = 0;
                else _recoverFails++;
                _pendingAt = double.NaN;
            }

            _lastRecoverAt = now;
            _recoverCount++;
            SetHealth("recovering", reason.Length > 0
                ? UiText.F("L.HealthRecovering", reason)
                : UiText.T("L.StRecovering"));

            try
            {
                Frames.Stop();
                ClearResidualSessions("恢复前");
                try { Thread.Sleep(200); } catch (Exception) { }
                Frames.Start();
            }
            catch (Exception) { }

            _hadFramesThisRun = false;
            _linesSeen = -1;            // 强制下一轮重新取行数
            _linesChangedAt = now;
            _pendingAt = now;
            _pendingLines = Frames.LinesSeen;

            var t = Trace;
            if (t != null)
            {
                try
                {
                    t(string.Format("恢复采集（{0}）：累计第 {1} 次，此前连续失败 {2} 次",
                        reason, _recoverCount, _recoverFails));
                }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// 清掉本程序遗留的 ETW 实时会话（`HUDNote_*` / `HUDNoteCols_*`）。
        ///
        /// 为什么每次启动采集前都要扫一遍：残留会话不会随进程消失而立刻释放，
        /// 它会继续占着 DXGI 的事件通道。新会话照样能建起来、PresentMon 进程也活着
        /// （`pmRun=True`），但**一行事件都收不到** —— 现场日志里就是 `lines=0`、
        /// 队列全空，UI 上却报「采集被拦截」，看起来像反作弊，实际是自己留下的坑。
        /// 清一次的成本只是一次 logman 查询，只在启动/重建采集时发生。
        /// </summary>
        private void ClearResidualSessions(string when)
        {
            try
            {
                if (!PrivilegeHelper.CanCaptureFrames) return;
                var stopped = new List<string>();
                EtwCleaner.StopResidualSessions(stopped);
                if (stopped.Count == 0) return;
                string msg = when + "清掉残留 ETW 会话 " + stopped.Count + " 个 ["
                             + string.Join(",", stopped.ToArray()) + "]";
                var t = Trace;
                if (t != null) { try { t(msg); } catch (Exception) { } }
            }
            catch (Exception) { }
        }

        private void WriteFrameDiag(MetricsSnapshot snap)
        {
            if (!Diagnostic) return;
            try
            {
                // 帧时单独取：UI 开关关着的时候 snap.FrameTime* 是空的，
                // 但排障需要知道「采集出来的帧间隔到底是多少」，所以直接问引擎。
                var fs = Frames.Snapshot();
                string ft = string.Format("ft={0:0.0} p95={1:0.0} n={2} fg=[{3}]",
                    fs.FrameTimeMs, fs.FrameTimeP95Ms, fs.FrameTimeSamples, Frames.FrameGenDiag);

                string line = string.Format(
                    "{0:HH:mm:ss} tgt={1}({2}) pmRun={3} avail={4} fps={5:0.0} low={6:0.0} " +
                    "n={7} lines={8} sess={9} msg=[{10}] err=[{11}] se=[{12}] q={13} {14} " +
                    "health={15} rec={16}/{17}",
                    DateTime.Now, Frames.TargetPid, snap.TargetProcess, Frames.IsRunning,
                    snap.FpsOk, snap.Fps, snap.LowFps, snap.FrameCount,
                    Frames.LinesSeen, Frames.SessionName,
                    snap.FpsMessage, Frames.LastError, Frames.StderrText, Frames.QueueStat, ft,
                    _health, _recoverCount, _recoverFails);

                LogFile.Append(_frameDiagPath, line + Environment.NewLine);
            }
            catch (Exception) { }
        }

        public void Stop()
        {
            _stop = true;
            try { if (_thread != null) _thread.Join(1500); } catch (Exception) { }
            Frames.Stop();
            // v3.0.0：退出前把进行中的会话收尾入账（正常退出，不是崩溃恢复）
            try { _usage.CloseAll(DateTime.Now, UsageStore.ClosedExit); } catch (Exception) { }
        }

        public void Dispose()
        {
            Stop();
            Frames.Dispose();
            Gpu.Dispose();
            if (_pdhUsage != null) { _pdhUsage.Dispose(); _pdhUsage = null; }
            if (_wddmTemp != null) { _wddmTemp.Dispose(); _wddmTemp = null; }
            if (_nvml != null) { _nvml.Dispose(); _nvml = null; }
            if (_temp != null) { _temp.Dispose(); _temp = null; }
            if (_pawnTemp != null) { _pawnTemp.Dispose(); _pawnTemp = null; }
            if (_cpuPower != null) { _cpuPower.Dispose(); _cpuPower = null; }
        }

        /// <summary>
        /// PresentMon 的位置：程序目录有 tools\PresentMon.exe 就用它（便于自行换版本），
        /// 否则用程序集里内嵌的那一份释放出来的副本（单 exe 发布形态）。
        /// </summary>
        public static string PresentMonPath()
        {
            return PresentMonProvider.Resolve();
        }
    }
}
