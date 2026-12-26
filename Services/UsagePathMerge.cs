using System;
using System.Collections.Generic;

namespace HUDNote.Services
{
    /// <summary>
    /// 游戏档案「路径合并」（v3.5.0）：把旧 exe 路径下已收尾的会话改写到新路径。
    ///
    /// 口径：
    ///   · 只改 ExePath（换成目标路径），Name / 起止时间 / DurationSec / 各指标均值 / ClosedReason 原样不动；
    ///   · 身份匹配复用 UsageCalendar.GameKey（路径键 "E|" + 小写去空白路径），与日历/档案同规则；
    ///   · 只支持「路径键 → 路径键」：源或目标没有 exe 路径（空路径的按名记录）时不允许合并，
    ///     避免把仅有名称、没有路径的历史记录误并到某一条路径下；
    ///   · 纯函数：不修改入参对象，返回新列表（命中的会话复制一份并改 ExePath，其余沿用原引用）。
    /// </summary>
    public static class UsagePathMerge
    {
        /// <summary>合并前预览：源/目标各自在账本里的条数与时长。</summary>
        public sealed class MergePreview
        {
            public int SourceSessions;
            public int TargetSessions;
            public double SourceDurationSec;
            public double TargetDurationSec;
        }

        /// <summary>exe 路径键（与 UsageCalendar.GameKey 的路径分支同规则）；空路径返回空串。</summary>
        public static string PathKey(string exePath)
        {
            string exe = (exePath ?? "").Trim();
            return exe.Length > 0 ? "E|" + exe.ToLowerInvariant() : "";
        }

        /// <summary>是否可以合并：源与目标都必须带非空路径，且二者不是同一条路径（大小写/空白无关）。</summary>
        public static bool CanMerge(string fromExe, string toExe)
        {
            string a = PathKey(fromExe), b = PathKey(toExe);
            return a.Length > 0 && b.Length > 0 && !string.Equals(a, b, StringComparison.Ordinal);
        }

        /// <summary>
        /// 返回合并后的新列表（不修改入参）：ExePath 键等于 fromExe 的会话复制一份、ExePath 换成 toExe 去空白后的值，
        /// 其余字段原样保留；未命中的会话沿用原引用。源/目标无效或相同时原样返回浅复制列表。
        /// </summary>
        public static List<UsageSession> Merge(IList<UsageSession> sessions, string fromExe, string toExe)
        {
            var result = new List<UsageSession>();
            if (sessions == null) return result;
            string fromKey = PathKey(fromExe);
            string toKey = PathKey(toExe);
            string toTrim = (toExe ?? "").Trim();
            bool ok = CanMerge(fromExe, toExe);
            for (int i = 0; i < sessions.Count; i++)
            {
                UsageSession s = sessions[i];
                if (ok && s != null && string.Equals(UsageCalendar.GameKey(s.ExePath, s.Name), fromKey, StringComparison.Ordinal))
                {
                    result.Add(CloneWithExe(s, toTrim));
                }
                else
                {
                    result.Add(s);
                }
            }
            return result;
        }

        /// <summary>合并前预览：统计源路径与目标路径各自的会话条数与时长合计；空路径或非法输入按 0 计。</summary>
        public static MergePreview Preview(IList<UsageSession> sessions, string fromExe, string toExe)
        {
            var p = new MergePreview();
            if (sessions == null) return p;
            string fromKey = PathKey(fromExe);
            string toKey = PathKey(toExe);
            for (int i = 0; i < sessions.Count; i++)
            {
                UsageSession s = sessions[i];
                if (s == null) continue;
                string key = UsageCalendar.GameKey(s.ExePath, s.Name);
                bool isFrom = fromKey.Length > 0 && string.Equals(key, fromKey, StringComparison.Ordinal);
                bool isTo = toKey.Length > 0 && string.Equals(key, toKey, StringComparison.Ordinal);
                if (!isFrom && !isTo) continue;
                double dur = s.DurationSec;
                if (double.IsNaN(dur) || double.IsInfinity(dur) || dur < 0) dur = 0;
                if (isFrom)
                {
                    p.SourceSessions++;
                    p.SourceDurationSec += dur;
                }
                if (isTo)
                {
                    p.TargetSessions++;
                    p.TargetDurationSec += dur;
                }
            }
            return p;
        }

        /// <summary>复制一条会话并把 ExePath 换成新路径，其余字段原样保留。</summary>
        public static UsageSession CloneWithExe(UsageSession s, string newExePath)
        {
            if (s == null) return null;
            return new UsageSession
            {
                ExePath = newExePath ?? "",
                Name = s.Name,
                StartLocal = s.StartLocal,
                EndLocal = s.EndLocal,
                DurationSec = s.DurationSec,
                AvgFps = s.AvgFps,
                Low1Pct = s.Low1Pct,
                AvgFrameTimeMs = s.AvgFrameTimeMs,
                AvgCpuPct = s.AvgCpuPct,
                AvgGpuPct = s.AvgGpuPct,
                AvgCpuPowerW = s.AvgCpuPowerW,
                AvgGpuPowerW = s.AvgGpuPowerW,
                SampleCount = s.SampleCount,
                ClosedReason = s.ClosedReason
            };
        }
    }
}
