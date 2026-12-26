using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace HUDNote.Services
{
    /// <summary>游戏日历的次数口径。</summary>
    public enum RunCountMode
    {
        /// <summary>按会话起始日计 1 次（跨零点整场只算开始日；跨月只算开始月）。</summary>
        ByStart = 0,
        /// <summary>按会话拆分到的每个自然日各计 1 次（跨零点/跨月在每个月都能被计入次数）。</summary>
        ByActiveDay = 1
    }

    /// <summary>按游戏统计（GameStats）的时间范围。</summary>
    public enum StatsRange
    {
        /// <summary>所选自然月。</summary>
        Month = 0,
        /// <summary>所选月及前两个月（共 3 个自然月）。</summary>
        Last3Months = 1,
        /// <summary>所选月所在年份的整年（1 月 1 日 ~ 次年 1 月 1 日，不受 month 截断）。</summary>
        Year = 2,
        /// <summary>全部时间。</summary>
        All = 3
    }

    /// <summary>日历里的一天（当月 1 日到月末每天都有格子）。</summary>
    public sealed class CalendarDay
    {
        /// <summary>当天 00:00（本地日期）。</summary>
        public DateTime Date;
        /// <summary>当天时长（秒，跨零点会话已按 UsageTime.SplitByLocalDay 拆分）。</summary>
        public double DurationSec;
        /// <summary>当天次数（随 RunCountMode 口径）。</summary>
        public int Runs;
        /// <summary>0=无记录；1..4 按当月最大日时长线性分档（见 UsageCalendar 注释）。</summary>
        public int HeatLevel;
        /// <summary>当天出现过的游戏展示名：去重、按时长降序、", " 连接；无则空串。</summary>
        public string Games = "";
    }

    /// <summary>
    /// 某游戏在当月（Build）或所选时间范围（GameStats）内的汇总。
    /// 身份：ExePath 非空为主键，否则退化为规范化名称。
    /// </summary>
    public sealed class GameMonthStat
    {
        public string Name = "";
        public string ExePath = "";
        /// <summary>窗口内累计时长（秒，跨窗口会话只取窗口内部分）。</summary>
        public double DurationSec;
        /// <summary>窗口内次数（随 RunCountMode 口径）。</summary>
        public int Runs;
        /// <summary>在窗口内有拆分时长的会话条数。</summary>
        public int Sessions;
        /// <summary>按窗口内拆分时长加权的均值；无有效值保持 null，四舍五入 3 位。</summary>
        public double? AvgFps;
        public double? Low1Pct;
        public double? AvgFrameTimeMs;
        public double? AvgCpuPct;
        public double? AvgGpuPct;
        public double? AvgCpuPowerW;
        public double? AvgGpuPowerW;
        /// <summary>窗口内预估耗能（Wh）：按每场会话窗口内时长 ×(CPU功耗+GPU功耗) 估算后累加；无可用功耗保持 null，四舍五入 3 位。</summary>
        public double? EnergyWh;
    }

    /// <summary>某一款游戏在指定自然月的逐日概览（热力月历用）。</summary>
    public sealed class GameMonthDetail
    {
        public int Year, Month;
        /// <summary>该游戏当月拆分秒数合计（= Days 各天 DurationSec 之和）。</summary>
        public double TotalDurationSec;
        /// <summary>该游戏当月次数合计（= Days 各天 Runs 之和，随 RunCountMode 口径）。</summary>
        public int Runs;
        /// <summary>该游戏当月拆分秒数 &gt; 0 的天数。</summary>
        public int ActiveDays;
        /// <summary>
        /// 当月 1 日到月末每天：DurationSec = 该游戏当天拆分秒数；Runs = 该游戏当天按口径次数；
        /// HeatLevel = 相对该游戏当月最大日时长的 1..4 档（规则同 Build）；Games 固定空串。
        /// </summary>
        public List<CalendarDay> Days = new List<CalendarDay>();
    }

    /// <summary>某游戏某月的汇总点（逐月走势用）。</summary>
    public sealed class GameMonthPoint
    {
        public int Year, Month;
        /// <summary>该游戏该月内的拆分秒数之和（跨月会话只计该月部分）。</summary>
        public double DurationSec;
        /// <summary>该游戏该月按 RunCountMode 口径的次数。</summary>
        public int Runs;
    }

    /// <summary>某年某月的日历统计结果。</summary>
    public sealed class MonthSummary
    {
        public int Year, Month;
        public RunCountMode CountMode;
        public double TotalDurationSec;
        public int TotalRuns;
        public int ActiveDays;
        /// <summary>当月全部会话的预估耗能合计（Wh，跨月/跨天只计当月拆分部分）；无任何可用功耗保持 null，四舍五入 3 位。</summary>
        public double? TotalEnergyWh;
        /// <summary>当月游戏汇总：时长降序（再按 Runs 降序、Name 升序）。</summary>
        public List<GameMonthStat> Games = new List<GameMonthStat>();
        /// <summary>当月 1 日到月末每一天（无记录也有格子，DurationSec=0/Runs=0/HeatLevel=0）。</summary>
        public List<CalendarDay> Days = new List<CalendarDay>();
    }

    /// <summary>
    /// 游戏日历统计（v3.1.0，v3.2.x 补充按游戏口径的区间统计）：纯函数，无 WPF 依赖、无 IO、不改输入。
    ///
    /// 口径：
    ///   · 每日时长：每条会话按 UsageTime.SplitByLocalDay 拆分到各自然日，再按年月归集；
    ///     跨月会话的时长分别落入各自月份。窗口以本地日期切，from &lt;= day &lt; to。
    ///   · 次数：ByStart = UsageTime.CountDate 那天计 1 次；ByActiveDay = 拆分到的每个自然日各计 1 次。
    ///   · 游戏归属窗口：该游戏在窗口内有任何拆分时长（&gt;0）即进入结果；
    ///     DurationSec 用拆分到窗口内的部分；Sessions 只数在窗口内有拆分的会话；Runs 按次数口径归到窗口：
    ///       ByStart：会话开始日落在窗口内计 1 次（哪怕时长只有一部分在窗口内；开始日不在窗口则 0 次）；
    ///       ByActiveDay：窗口内每个有拆分时长（&gt;0）的自然日各计 1 次。
    ///   · 均值：仅用「窗口内有拆分的会话」，权重为拆分到窗口内的时长；字段为 null 的跳过（不补零）；
    ///     无有效值保持 null；结果保留 3 位小数（与 UsageSession 一致）。
    ///   · 合并键：ExePath 非空 → "E|" + 小写 ExePath；否则 → "N|" + ProcessWhitelist.Normalize(Name)。
    ///     同名不同 ExePath 分开统计；展示名取拆分到窗口内时长最大的会话的 Name。
    ///   · ActiveDays：当月 DurationSec &gt; 0 的天数。
    ///   · HeatLevel（当月最大日时长 maxD）：
    ///       maxD &lt;= 0 或当天时长 &lt;= 0 → 0；
    ///       否则 ratio = dur / maxD：ratio &gt;= 0.999 → 4；&gt;= 0.66 → 3；&gt;= 0.33 → 2；其余 → 1。
    ///       最大那天 ratio = 1 → 必为 4；无记录日恒为 0。
    ///   · 年份/月份越界由调用方保证（Build / GameStats 内用 DateTime(year, month, 1) 校验）。
    /// </summary>
    public static class UsageCalendar
    {
        private const int MetricCount = 7;

        private sealed class GameAgg
        {
            public string Key = "";
            public string ExePath = "";
            public string DisplayName = "";
            public double BestShare = -1;
            public double Duration;
            public int Runs;
            public int Sessions;
            public readonly double[] Sums = new double[MetricCount];
            public readonly double[] Weights = new double[MetricCount];
            public double EnergySum;
            public bool HasEnergy;
        }

        private sealed class DayAgg
        {
            public DateTime Date;
            public double Duration;
            public int Runs;
            public readonly Dictionary<string, double> GameDur = new Dictionary<string, double>(StringComparer.Ordinal);
        }

        /// <summary>一次窗口聚合的产物：排序后的游戏统计 + 按合并键查展示名/统计。</summary>
        private sealed class GameAggResult
        {
            public readonly List<GameMonthStat> Sorted = new List<GameMonthStat>();
            public readonly Dictionary<string, GameMonthStat> ByKey = new Dictionary<string, GameMonthStat>(StringComparer.Ordinal);
            /// <summary>窗口内全部会话的预估耗能累加值（Wh，未四舍五入）与是否有可用功耗。</summary>
            public double EnergySum;
            public bool HasEnergy;
        }

        private sealed class MonthCore
        {
            public double TotalDurationSec;
            public int TotalRuns;
            public int ActiveDays;
            public double? TotalEnergyWh;
            public List<CalendarDay> Days = new List<CalendarDay>();
            public List<GameMonthStat> Games = new List<GameMonthStat>();
        }

        /// <summary>构建某年某月的日历统计（月份越界由调用方保证，非法时由 DateTime 构造抛出）。</summary>
        public static MonthSummary Build(IList<UsageSession> sessions, int year, int month, RunCountMode mode)
        {
            // 越界校验：new DateTime 对 year/month 非法值直接抛，符合「由调用方保证」
            DateTime first = new DateTime(year, month, 1);
            RunCountMode normalized = mode == RunCountMode.ByActiveDay ? RunCountMode.ByActiveDay : RunCountMode.ByStart;

            MonthCore cur = ComputeMonth(sessions, first, normalized);
            return new MonthSummary
            {
                Year = year,
                Month = month,
                CountMode = normalized,
                TotalDurationSec = cur.TotalDurationSec,
                TotalRuns = cur.TotalRuns,
                ActiveDays = cur.ActiveDays,
                TotalEnergyWh = cur.TotalEnergyWh,
                Days = cur.Days,
                Games = cur.Games
            };
        }

        /// <summary>按游戏聚合所选时间范围的统计（键与均值口径同月度 Games）。</summary>
        public static List<GameMonthStat> GameStats(IList<UsageSession> sessions, int year, int month, StatsRange range, RunCountMode mode)
        {
            // 越界校验同 Build：非法 year/month 直接抛
            DateTime first = new DateTime(year, month, 1);
            RunCountMode normalized = mode == RunCountMode.ByActiveDay ? RunCountMode.ByActiveDay : RunCountMode.ByStart;

            DateTime from, to;
            ResolveRange(range, first, out from, out to);
            return AggregateGames(sessions, from, to, normalized, null).Sorted;
        }

        /// <summary>
        /// 游戏身份合并键（汇总与单游戏接口共用，避免逻辑漂移）：
        /// exePath 去空白后非空 → "E|" + 小写 exePath；否则 → "N|" + ProcessWhitelist.Normalize(name)。
        /// internal：UsagePathMerge / UsageStore.MergePath 复用同一规则，不自写一份。
        /// </summary>
        internal static string GameKey(string exePath, string name)
        {
            string exe = (exePath ?? "").Trim();
            return exe.Length > 0 ? "E|" + exe.ToLowerInvariant() : "N|" + ProcessWhitelist.Normalize(name);
        }

        /// <summary>会话侧的身份键：非空 ExePath 走路径键，空路径走规范化名字键（与 GameKey 同一规则）。</summary>
        private static string SessionKey(UsageSession s)
        {
            return GameKey(s.ExePath, s.Name);
        }

        /// <summary>有效时长：有限正数（NaN / Infinity / &lt;=0 均为脏数据）。</summary>
        private static bool IsValidDuration(double dur)
        {
            return !double.IsNaN(dur) && !double.IsInfinity(dur) && dur > 0;
        }

        /// <summary>按天拆分并吞掉异常（脏数据返回 null，调用方安全跳过）。</summary>
        private static List<KeyValuePair<DateTime, double>> SplitSafe(UsageSession s)
        {
            try { return UsageTime.SplitByLocalDay(s); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// 某一款游戏在指定自然月的逐日概览（热力月历用）：Days 覆盖当月 1 日到月末，
        /// 每天只计该游戏的拆分秒数与按口径次数；HeatLevel 相对该游戏自己的当月最大日分档。
        /// 身份匹配同 GameStats（exePath 去空白后非空按路径键，否则按规范化名称键）；
        /// 非法 year/month 由 new DateTime 抛出；null/脏会话安全跳过。
        /// </summary>
        public static GameMonthDetail GameCalendar(IList<UsageSession> sessions, int year, int month, string exePath, string gameName, RunCountMode mode)
        {
            // 越界校验同 Build：非法 year/month 直接抛
            DateTime first = new DateTime(year, month, 1);
            DateTime to = MonthStart(first, 1);
            RunCountMode normalized = mode == RunCountMode.ByActiveDay ? RunCountMode.ByActiveDay : RunCountMode.ByStart;
            string targetKey = GameKey(exePath, gameName);

            int dayCount = DateTime.DaysInMonth(year, month);
            var dayDur = new double[dayCount];
            var dayRuns = new int[dayCount];

            if (sessions != null)
            {
                for (int si = 0; si < sessions.Count; si++)
                {
                    UsageSession s = sessions[si];
                    if (s == null) continue;
                    if (!IsValidDuration(s.DurationSec)) continue;
                    if (!string.Equals(SessionKey(s), targetKey, StringComparison.Ordinal)) continue;

                    List<KeyValuePair<DateTime, double>> parts = SplitSafe(s);
                    if (parts == null || parts.Count == 0) continue;

                    // 逐日拆分：只取落在当月的部分（跨月会话只计当月）
                    bool anyInMonth = false;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        KeyValuePair<DateTime, double> part = parts[i];
                        if (part.Value <= 0 || part.Key < first || part.Key >= to) continue;
                        anyInMonth = true;
                        int idx = part.Key.Day - 1;
                        dayDur[idx] += part.Value;
                        if (normalized == RunCountMode.ByActiveDay) dayRuns[idx]++;
                    }
                    if (!anyInMonth) continue;

                    // 次数：ByStart 只算开始日（跨零点整场只落在开始日；存在当月拆分才计）
                    if (normalized == RunCountMode.ByStart)
                    {
                        DateTime cd = UsageTime.CountDate(s);
                        if (cd >= first && cd < to) dayRuns[cd.Day - 1]++;
                    }
                }
            }

            var detail = new GameMonthDetail { Year = year, Month = month };
            double maxDay = 0;
            for (int i = 0; i < dayCount; i++)
            {
                detail.TotalDurationSec += dayDur[i];
                detail.Runs += dayRuns[i];
                if (dayDur[i] > 0)
                {
                    detail.ActiveDays++;
                    if (dayDur[i] > maxDay) maxDay = dayDur[i];
                }
            }
            for (int i = 0; i < dayCount; i++)
            {
                detail.Days.Add(new CalendarDay
                {
                    Date = new DateTime(year, month, i + 1),
                    DurationSec = dayDur[i],
                    Runs = dayRuns[i],
                    HeatLevel = HeatLevelOf(dayDur[i], maxDay),
                    Games = ""
                });
            }
            return detail;
        }

        /// <summary>
        /// 某游戏截至 (year, month) 的逐月汇总：往前取 months 个自然月（含终点月），新→旧返回（[0] = 终点月）。
        /// months &lt;= 0 返回空列表；非法 year/month 由 new DateTime 抛出；无记录月份返回 0 值占位，长度恒为 months。
        /// 跨月会话按拆分秒数分月计入；次数口径同 GameStats：ByStart 只看开始日所在月（且该月有拆分），
        /// ByActiveDay 为该月内每个活跃日各 1 次。往前超出公元 1 年时（0001-01 及更早）按 0001-01 的 0 值占位，防溢出。
        /// </summary>
        public static List<GameMonthPoint> GameMonthlyTrend(IList<UsageSession> sessions, int year, int month, int months, string exePath, string gameName, RunCountMode mode)
        {
            // 越界校验同 Build：非法 year/month 直接抛
            DateTime first = new DateTime(year, month, 1);
            var result = new List<GameMonthPoint>();
            if (months <= 0) return result;

            RunCountMode normalized = mode == RunCountMode.ByActiveDay ? RunCountMode.ByActiveDay : RunCountMode.ByStart;
            string targetKey = GameKey(exePath, gameName);

            long baseIdx = (long)(first.Year - 1) * 12 + (first.Month - 1);
            long minIdx = baseIdx - (months - 1);
            if (minIdx < 0) minIdx = 0;

            var durByMonth = new Dictionary<long, double>();
            var runsByMonth = new Dictionary<long, int>();

            if (sessions != null)
            {
                for (int si = 0; si < sessions.Count; si++)
                {
                    UsageSession s = sessions[si];
                    if (s == null) continue;
                    if (!IsValidDuration(s.DurationSec)) continue;
                    if (!string.Equals(SessionKey(s), targetKey, StringComparison.Ordinal)) continue;

                    List<KeyValuePair<DateTime, double>> parts = SplitSafe(s);
                    if (parts == null || parts.Count == 0) continue;

                    var monthSet = new HashSet<long>();
                    for (int i = 0; i < parts.Count; i++)
                    {
                        KeyValuePair<DateTime, double> part = parts[i];
                        if (part.Value <= 0) continue;
                        long idx = (long)(part.Key.Year - 1) * 12 + (part.Key.Month - 1);
                        monthSet.Add(idx);
                        if (idx < minIdx || idx > baseIdx) continue;

                        double prevDur;
                        durByMonth.TryGetValue(idx, out prevDur);
                        durByMonth[idx] = prevDur + part.Value;

                        if (normalized == RunCountMode.ByActiveDay)
                        {
                            int prevRuns;
                            runsByMonth.TryGetValue(idx, out prevRuns);
                            runsByMonth[idx] = prevRuns + 1;
                        }
                    }

                    if (normalized == RunCountMode.ByStart)
                    {
                        DateTime cd = UsageTime.CountDate(s);
                        if (cd != DateTime.MinValue)
                        {
                            long cdIdx = (long)(cd.Year - 1) * 12 + (cd.Month - 1);
                            // 与 GameStats 一致：该月确有拆分时长时开始日才计 1 次
                            if (monthSet.Contains(cdIdx) && cdIdx >= minIdx && cdIdx <= baseIdx)
                            {
                                int prevRuns;
                                runsByMonth.TryGetValue(cdIdx, out prevRuns);
                                runsByMonth[cdIdx] = prevRuns + 1;
                            }
                        }
                    }
                }
            }

            for (int i = 0; i < months; i++)
            {
                long idx = baseIdx - i;
                if (idx < 0)
                {
                    // 下溢到公元 1 年之前：用 0001-01 的 0 值占位，保持长度 = months 且不触发 DateTime 溢出
                    result.Add(new GameMonthPoint { Year = 1, Month = 1, DurationSec = 0, Runs = 0 });
                    continue;
                }
                int y = (int)(idx / 12) + 1;
                int m = (int)(idx % 12) + 1;
                double d;
                durByMonth.TryGetValue(idx, out d);
                int r;
                runsByMonth.TryGetValue(idx, out r);
                result.Add(new GameMonthPoint { Year = y, Month = m, DurationSec = d, Runs = r });
            }
            return result;
        }

        /// <summary>
        /// 该游戏的所有已收尾会话（匹配身份且有效 DurationSec &gt; 0），返回原对象引用、不修改、不拆分、不去重；
        /// 跨零点/跨月的会话整场只出现一次。按解析后的 StartLocal 开始时间降序（最新在前）；
        /// 开始时间解析失败的排在最后并保持原有相对顺序。sessions 为 null 返回空列表。
        /// </summary>
        public static List<UsageSession> GameSessionList(IList<UsageSession> sessions, string exePath, string gameName)
        {
            var result = new List<UsageSession>();
            if (sessions == null) return result;

            string targetKey = GameKey(exePath, gameName);
            var picked = new List<UsageSession>();
            var pickedOrder = new List<int>();   // 在原列表中的下标，用于稳定排序
            for (int i = 0; i < sessions.Count; i++)
            {
                UsageSession s = sessions[i];
                if (s == null) continue;
                if (!IsValidDuration(s.DurationSec)) continue;
                if (!string.Equals(SessionKey(s), targetKey, StringComparison.Ordinal)) continue;
                picked.Add(s);
                pickedOrder.Add(i);
            }

            int n = picked.Count;
            if (n == 0) return result;

            var parsed = new bool[n];
            var starts = new DateTime[n];
            var order = new int[n];
            for (int i = 0; i < n; i++)
            {
                order[i] = i;
                DateTime t;
                parsed[i] = UsageTime.TryParseLocal(picked[i].StartLocal, out t);
                starts[i] = t;
            }

            Array.Sort(order, (a, b) =>
            {
                if (parsed[a] && parsed[b])
                {
                    int c = starts[b].CompareTo(starts[a]);   // 开始时间降序（最新在前）
                    if (c != 0) return c;
                    return pickedOrder[a].CompareTo(pickedOrder[b]);
                }
                if (parsed[a]) return -1;
                if (parsed[b]) return 1;
                return pickedOrder[a].CompareTo(pickedOrder[b]);   // 解析失败保持原相对顺序
            });

            for (int i = 0; i < n; i++) result.Add(picked[order[i]]);
            return result;
        }

        /// <summary>
        /// 把 (year, month) 与 StatsRange 解析为本地日期窗口 [from, to)；未知枚举值按 Month 处理。
        /// 窗口两端均取自然日 00:00（All 为 DateTime.MinValue ~ DateTime.MaxValue）。
        /// </summary>
        private static void ResolveRange(StatsRange range, DateTime first, out DateTime from, out DateTime to)
        {
            StatsRange r = range;
            if (r != StatsRange.Month && r != StatsRange.Last3Months && r != StatsRange.Year && r != StatsRange.All)
                r = StatsRange.Month;

            switch (r)
            {
                case StatsRange.All:
                    from = DateTime.MinValue;
                    to = DateTime.MaxValue;
                    return;
                case StatsRange.Year:
                    from = new DateTime(first.Year, 1, 1);
                    to = first.Year >= 9999 ? DateTime.MaxValue : new DateTime(first.Year + 1, 1, 1);
                    return;
                case StatsRange.Last3Months:
                    // 所选月及前两个月：[所选月 1 日 -2 个月, 所选月 1 日 +1 个月)
                    from = MonthStart(first, -2);
                    to = MonthStart(first, 1);
                    return;
                default:
                    from = first;
                    to = MonthStart(first, 1);
                    return;
            }
        }

        /// <summary>
        /// 某月 1 日 00:00 偏移 delta 个月后的 1 日 00:00（本地日期）；
        /// 下溢取 DateTime.MinValue、上溢取 DateTime.MaxValue（仅 0001-01 / 9999-12 附近会触发）。
        /// </summary>
        private static DateTime MonthStart(DateTime first, int delta)
        {
            int monthsFromEpoch = (first.Year - 1) * 12 + (first.Month - 1) + delta;
            if (monthsFromEpoch <= 0) return DateTime.MinValue;
            if (monthsFromEpoch > 9999 * 12 - 1) return DateTime.MaxValue;
            return new DateTime(1, 1, 1).AddMonths(monthsFromEpoch);
        }

        private static MonthCore ComputeMonth(IList<UsageSession> sessions, DateTime first, RunCountMode mode)
        {
            int dayCount = DateTime.DaysInMonth(first.Year, first.Month);
            var dayAggs = new DayAgg[dayCount];
            for (int i = 0; i < dayCount; i++)
                dayAggs[i] = new DayAgg { Date = new DateTime(first.Year, first.Month, i + 1) };

            // 当月窗口 [当月 1 日, 下月 1 日)：与 GameStats(Month) 共用同一聚合例程，仅多收集逐日数据
            GameAggResult agg = AggregateGames(sessions, first, MonthStart(first, 1), mode, dayAggs);

            var core = new MonthCore { Games = agg.Sorted };
            core.TotalEnergyWh = agg.HasEnergy ? (double?)Math.Round(agg.EnergySum, 3) : null;
            double maxDay = 0;
            for (int i = 0; i < dayCount; i++)
            {
                DayAgg d = dayAggs[i];
                core.TotalDurationSec += d.Duration;
                core.TotalRuns += d.Runs;
                if (d.Duration > 0)
                {
                    core.ActiveDays++;
                    if (d.Duration > maxDay) maxDay = d.Duration;
                }
            }

            // 每天一个格子
            for (int i = 0; i < dayCount; i++)
            {
                DayAgg d = dayAggs[i];
                string gamesText = "";
                if (d.GameDur.Count > 0)
                {
                    var items = new List<KeyValuePair<string, double>>(d.GameDur);
                    items.Sort((a, b) =>
                    {
                        int c = b.Value.CompareTo(a.Value);
                        if (c != 0) return c;
                        string na = DisplayOf(agg.ByKey, a.Key);
                        string nb = DisplayOf(agg.ByKey, b.Key);
                        c = string.Compare(na, nb, StringComparison.OrdinalIgnoreCase);
                        if (c != 0) return c;
                        return string.Compare(a.Key, b.Key, StringComparison.Ordinal);
                    });
                    var names = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int k = 0; k < items.Count; k++)
                    {
                        string name = DisplayOf(agg.ByKey, items[k].Key);
                        if (name.Length == 0) continue;
                        if (seen.Add(name)) names.Add(name);
                    }
                    gamesText = string.Join(", ", names.ToArray());
                }
                core.Days.Add(new CalendarDay
                {
                    Date = d.Date,
                    DurationSec = d.Duration,
                    Runs = d.Runs,
                    HeatLevel = HeatLevelOf(d.Duration, maxDay),
                    Games = gamesText
                });
            }

            return core;
        }

        /// <summary>
        /// 游戏聚合的唯一例程：窗口 [from, to) 以本地日期切（from &lt;= day &lt; to）。
        /// 只统计窗口内有拆分时长（&gt;0）的游戏；跨窗口会话的 DurationSec / 均值权重 / 次数只取窗口内部分（ByStart 看开始日）。
        /// dayAggs 非 null 时（仅 Build 的整月窗口）顺带收集逐日时长/次数/当天游戏；null 时只做游戏聚合（GameStats）。
        /// </summary>
        private static GameAggResult AggregateGames(IList<UsageSession> sessions, DateTime from, DateTime to,
            RunCountMode mode, DayAgg[] dayAggs)
        {
            var gameMap = new Dictionary<string, GameAgg>(StringComparer.Ordinal);
            double totalEnergySum = 0;
            bool anyEnergy = false;

            if (sessions != null)
            {
                for (int si = 0; si < sessions.Count; si++)
                {
                    UsageSession s = sessions[si];
                    if (s == null) continue;
                    if (!IsValidDuration(s.DurationSec)) continue;

                    List<KeyValuePair<DateTime, double>> parts = SplitSafe(s);
                    if (parts == null || parts.Count == 0) continue;

                    // 拆分到窗口内的总时长；为 0 表示该会话与窗口无关
                    double share = 0;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        KeyValuePair<DateTime, double> part = parts[i];
                        if (part.Value > 0 && part.Key >= from && part.Key < to) share += part.Value;
                    }
                    if (share <= 0) continue;

                    // 身份：ExePath 非空为主键，否则用规范化名称
                    string exe = (s.ExePath ?? "").Trim();
                    string normName = ProcessWhitelist.Normalize(s.Name);
                    string key = GameKey(exe, s.Name);
                    string display = (s.Name ?? "").Trim();
                    if (display.Length == 0)
                    {
                        if (exe.Length > 0)
                        {
                            try { display = Path.GetFileNameWithoutExtension(exe) ?? ""; }
                            catch (Exception) { display = ""; }
                        }
                        if (display.Length == 0) display = normName;
                    }

                    GameAgg g;
                    if (!gameMap.TryGetValue(key, out g))
                    {
                        g = new GameAgg { Key = key, ExePath = exe, DisplayName = display };
                        gameMap[key] = g;
                    }
                    g.Duration += share;
                    g.Sessions++;
                    if (share > g.BestShare)
                    {
                        g.BestShare = share;
                        g.DisplayName = display;
                        if (exe.Length > 0) g.ExePath = exe;
                    }

                    // 加权均值：权重 = 拆分到窗口内的时长；字段为 null 跳过
                    AddMetric(g, 0, s.AvgFps, share);
                    AddMetric(g, 1, s.Low1Pct, share);
                    AddMetric(g, 2, s.AvgFrameTimeMs, share);
                    AddMetric(g, 3, s.AvgCpuPct, share);
                    AddMetric(g, 4, s.AvgGpuPct, share);
                    AddMetric(g, 5, s.AvgCpuPowerW, share);
                    AddMetric(g, 6, s.AvgGpuPowerW, share);

                    // 预估耗能：按该会话拆分到窗口内的秒数 ×(CPU功耗+GPU功耗) 估算；两种功耗都缺/无效则跳过
                    double? wh = EstimateEnergyWh(s.AvgCpuPowerW, s.AvgGpuPowerW, share);
                    if (wh.HasValue)
                    {
                        g.EnergySum += wh.Value;
                        g.HasEnergy = true;
                        totalEnergySum += wh.Value;
                        anyEnergy = true;
                    }

                    // 次数：ByStart 只算起始日（起始日落在窗口内即计 1 次）
                    if (mode == RunCountMode.ByStart)
                    {
                        DateTime cd = UsageTime.CountDate(s);
                        if (cd >= from && cd < to)
                        {
                            if (dayAggs != null) dayAggs[cd.Day - 1].Runs++;
                            g.Runs++;
                        }
                    }

                    // 逐日窗口内时长 + 当天游戏时长；ByActiveDay 每个窗口内拆分日各计 1 次
                    for (int i = 0; i < parts.Count; i++)
                    {
                        KeyValuePair<DateTime, double> part = parts[i];
                        if (part.Value <= 0 || part.Key < from || part.Key >= to) continue;
                        if (dayAggs != null)
                        {
                            DayAgg d = dayAggs[part.Key.Day - 1];
                            d.Duration += part.Value;
                            double prevDur;
                            if (d.GameDur.TryGetValue(key, out prevDur)) d.GameDur[key] = prevDur + part.Value;
                            else d.GameDur[key] = part.Value;
                            if (mode == RunCountMode.ByActiveDay) d.Runs++;
                        }
                        if (mode == RunCountMode.ByActiveDay) g.Runs++;
                    }
                }
            }

            var result = new GameAggResult { EnergySum = totalEnergySum, HasEnergy = anyEnergy };
            foreach (GameAgg g in gameMap.Values)
            {
                GameMonthStat stat = ToStat(g);
                result.ByKey[g.Key] = stat;
                result.Sorted.Add(stat);
            }
            result.Sorted.Sort((a, b) =>
            {
                int c = b.DurationSec.CompareTo(a.DurationSec);
                if (c != 0) return c;
                c = b.Runs.CompareTo(a.Runs);
                if (c != 0) return c;
                c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                c = string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                if (c != 0) return c;
                return string.Compare(a.ExePath, b.ExePath, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private static GameMonthStat ToStat(GameAgg g)
        {
            return new GameMonthStat
            {
                Name = g.DisplayName ?? "",
                ExePath = g.ExePath ?? "",
                DurationSec = g.Duration,
                Runs = g.Runs,
                Sessions = g.Sessions,
                AvgFps = Metric(g, 0),
                Low1Pct = Metric(g, 1),
                AvgFrameTimeMs = Metric(g, 2),
                AvgCpuPct = Metric(g, 3),
                AvgGpuPct = Metric(g, 4),
                AvgCpuPowerW = Metric(g, 5),
                AvgGpuPowerW = Metric(g, 6),
                EnergyWh = g.HasEnergy ? (double?)Math.Round(g.EnergySum, 3) : null
            };
        }

        /// <summary>按 (CPU功耗+GPU功耗)×时长 估算耗能（Wh）。durationSec 无效或两种功耗都缺/无效时返回 null；
        /// 只有一种可用就只算那一种；结果保留 3 位小数。</summary>
        public static double? EstimateEnergyWh(double? cpuPowerW, double? gpuPowerW, double durationSec)
        {
            if (double.IsNaN(durationSec) || double.IsInfinity(durationSec) || durationSec <= 0) return null;

            bool cpuOk = IsValidPower(cpuPowerW);
            bool gpuOk = IsValidPower(gpuPowerW);
            if (!cpuOk && !gpuOk) return null;

            double watts = (cpuOk ? cpuPowerW.Value : 0) + (gpuOk ? gpuPowerW.Value : 0);
            double wh = watts * durationSec / 3600.0;
            if (double.IsNaN(wh) || double.IsInfinity(wh)) return null;
            return Math.Round(wh, 3);
        }

        /// <summary>耗能显示：不足 999.5 Wh 按整数 "X Wh"（四舍五入）；≥999.5 Wh 用 kWh 两位小数 "X.XX kWh"。
        /// 无效（NaN/负数）按 0 处理返回 "0 Wh"。</summary>
        public static string FormatEnergyWh(double wh)
        {
            if (double.IsNaN(wh) || double.IsInfinity(wh) || wh < 0) return "0 Wh";
            if (wh >= 999.5) return (wh / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " kWh";
            return Math.Round(wh, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " Wh";
        }

        /// <summary>有效功耗：有限非负数（null / NaN / Infinity / 负数均视为缺失）。</summary>
        private static bool IsValidPower(double? powerW)
        {
            if (!powerW.HasValue) return false;
            double v = powerW.Value;
            return !double.IsNaN(v) && !double.IsInfinity(v) && v >= 0;
        }

        private static string DisplayOf(Dictionary<string, GameMonthStat> stats, string key)
        {
            GameMonthStat s;
            return stats.TryGetValue(key, out s) && s.Name != null ? s.Name : "";
        }

        private static void AddMetric(GameAgg g, int index, double? value, double weight)
        {
            if (!value.HasValue || weight <= 0) return;
            double v = value.Value;
            if (double.IsNaN(v) || double.IsInfinity(v)) return;
            g.Sums[index] += v * weight;
            g.Weights[index] += weight;
        }

        private static double? Metric(GameAgg g, int index)
        {
            if (g.Weights[index] <= 0) return null;
            double v = g.Sums[index] / g.Weights[index];
            if (double.IsNaN(v) || double.IsInfinity(v)) return null;
            return Math.Round(v, 3);
        }

        /// <summary>
        /// 热力分档：当月最大日时长 maxD；无记录 0；其余 ratio = dur/maxD：
        /// ratio≥0.999 → 4，≥0.66 → 3，≥0.33 → 2，否则 1（最大那天必为 4）。
        /// </summary>
        private static int HeatLevelOf(double dur, double maxDay)
        {
            if (maxDay <= 0 || dur <= 0) return 0;
            double ratio = dur / maxDay;
            if (ratio >= 0.999) return 4;
            if (ratio >= 0.66) return 3;
            if (ratio >= 0.33) return 2;
            return 1;
        }

        /// <summary>
        /// 时长展示串（固定中文，不查资源表）：
        ///   负数/NaN 归 0；秒四舍五入到整数；
        ///   &lt;60 秒 → "X 秒"；&lt;1 小时 → "X 分钟"（向下取整）；≥1 小时 → "X 小时 Y 分"（Y=0 省略 " Y 分"）。
        /// </summary>
        public static string FormatDuration(double sec)
        {
            if (double.IsNaN(sec) || sec <= 0) sec = 0;
            if (double.IsInfinity(sec) || sec > 3153600000.0) sec = 3153600000.0; // 上限 100 年，防 long 溢出
            long total = (long)Math.Round(sec, MidpointRounding.AwayFromZero);
            if (total < 60) return total.ToString(CultureInfo.InvariantCulture) + " 秒";
            if (total < 3600)
            {
                long minutes = total / 60;
                return minutes.ToString(CultureInfo.InvariantCulture) + " 分钟";
            }
            long hours = total / 3600;
            long mins = (total % 3600) / 60;
            if (mins == 0) return hours.ToString(CultureInfo.InvariantCulture) + " 小时";
            return hours.ToString(CultureInfo.InvariantCulture) + " 小时 " + mins.ToString(CultureInfo.InvariantCulture) + " 分";
        }
    }
}
