using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace HUDNote.Services
{
    /// <summary>
    /// 一次「被采集程序」的运行记录（v3.0.0 账本）。
    ///
    /// 只存原始事实：启动/结束本地时间、按单调时钟累计的时长、会话期间各指标的采样加权均值。
    /// 月度排行、热力图、按天拆分全部由这些原始记录现算，不落派生结论。
    /// 探针读不到（如 CPU 功耗未开 / 显卡不支持）时对应均值为 null，绝不补零。
    /// 时间格式统一 "yyyy-MM-dd HH:mm:ss"（本地时间）；DurationSec 是去除了休眠间隔的活跃秒数。
    /// </summary>
    [DataContract]
    public sealed class UsageSession
    {
        [DataMember(Order = 1)] public string ExePath = "";
        [DataMember(Order = 2)] public string Name = "";
        [DataMember(Order = 3)] public string StartLocal = "";
        [DataMember(Order = 4)] public string EndLocal = "";
        [DataMember(Order = 5)] public double DurationSec;
        [DataMember(Order = 6)] public double? AvgFps;
        [DataMember(Order = 7)] public double? Low1Pct;
        [DataMember(Order = 8)] public double? AvgFrameTimeMs;
        [DataMember(Order = 9)] public double? AvgCpuPct;
        [DataMember(Order = 10)] public double? AvgGpuPct;
        [DataMember(Order = 11)] public double? AvgCpuPowerW;
        [DataMember(Order = 12)] public double? AvgGpuPowerW;
        [DataMember(Order = 13)] public int SampleCount;
        /// <summary>收尾原因：exit（正常结束/离开采集目标）/ crash-recovery（按最后心跳补齐）；空 = 心跳中的未收尾记录。</summary>
        [DataMember(Order = 14)] public string ClosedReason = "";
    }

    [DataContract]
    public sealed class UsageData
    {
        [DataMember(Order = 1)] public int SchemaVersion = UsageStore.CurrentSchema;
        [DataMember(Order = 2)] public List<UsageSession> Sessions = new List<UsageSession>();
    }

    /// <summary>
    /// usage.json（已收尾会话）与 usage.open.json（进行中心跳）的读写。
    ///
    /// 两个文件分开的原因：心跳每分钟一次，只写几百字节；把整本账本每分钟重写一遍没必要。
    /// 正常结束时：追加进 usage.json 并从 open 文件移除；崩溃/断电后下次启动：
    /// 把 open 文件里的记录按最后心跳结账（crash-recovery）并入 usage.json。
    /// 写文件一律先写 .tmp 再替换，掉电不会留下半截 JSON。
    /// 放在 %APPDATA%\HUDNote\ 与 settings.json 同目录，但互不干扰。
    /// </summary>
    public static class UsageStore
    {
        public const int CurrentSchema = 1;
        public const string ClosedExit = "exit";
        public const string ClosedCrashRecovery = "crash-recovery";

        private static readonly object Gate = new object();
        private static DataContractJsonSerializer _ser;
        private static string _dirOverride;

        /// <summary>诊断探针只读：屏掉一切写入（自检会用临时目录覆盖，不受此限）。</summary>
        public static bool SaveSuppressed;

        /// <summary>排障出口（由 MonitorHost 转给 App 日志）。未接时静默。</summary>
        public static Action<string> Trace;

        private static DataContractJsonSerializer Ser
        {
            get
            {
                if (_ser == null) _ser = new DataContractJsonSerializer(typeof(UsageData));
                return _ser;
            }
        }

        /// <summary>自检用：把读写指到临时目录；传 null 恢复真实配置目录。</summary>
        internal static void UseDirectoryForTest(string dir)
        {
            lock (Gate) { _dirOverride = string.IsNullOrEmpty(dir) ? null : dir; }
        }

        public static string Dir
        {
            get { return _dirOverride ?? SettingsStore.Dir; }
        }

        public static string FilePath { get { return Path.Combine(Dir, "usage.json"); } }
        public static string OpenFilePath { get { return Path.Combine(Dir, "usage.open.json"); } }

        private static bool SuppressWrites
        {
            get { return SaveSuppressed && _dirOverride == null; }
        }

        private static void Log(string msg)
        {
            var t = Trace;
            if (t != null) { try { t(msg); } catch (Exception) { } }
        }

        private static UsageData ReadFile(string path)
        {
            var empty = new UsageData();
            try
            {
                if (!File.Exists(path)) return empty;
                using (var fs = File.OpenRead(path))
                {
                    var d = (UsageData)Ser.ReadObject(fs);
                    if (d == null) return empty;
                    if (d.Sessions == null) d.Sessions = new List<UsageSession>();
                    return d;
                }
            }
            catch (Exception ex)
            {
                // 损坏不阻塞启动：旧文件留作 .bak 供事后排查，账本从空重新记
                try
                {
                    string bak = path + ".bak";
                    if (File.Exists(bak)) File.Delete(bak);
                    if (File.Exists(path)) File.Move(path, bak);
                }
                catch (Exception) { }
                Log("使用记录损坏，已移到 .bak：" + ex.Message);
                return empty;
            }
        }

        private static bool WriteFile(string path, UsageData data)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                using (var fs = File.Create(tmp))
                {
                    Ser.WriteObject(fs, data);
                }
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch (Exception)
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
                return true;
            }
            catch (Exception ex)
            {
                Log("使用记录写入失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>读全部已收尾会话（返回副本，可放心排序/筛选）。</summary>
        public static List<UsageSession> ReadSessions()
        {
            lock (Gate) { return ReadFile(FilePath).Sessions; }
        }

        /// <summary>追加一条已收尾会话并落盘。</summary>
        public static void Append(UsageSession session)
        {
            if (session == null) return;
            lock (Gate)
            {
                if (SuppressWrites) return;
                var data = ReadFile(FilePath);
                data.Sessions.Add(session);
                WriteFile(FilePath, data);
            }
        }

        /// <summary>写进行中会话的心跳快照；列表为空时删掉 open 文件。</summary>
        public static void SaveOpen(IList<UsageSession> open)
        {
            lock (Gate)
            {
                if (SuppressWrites) return;
                if (open == null || open.Count == 0)
                {
                    try { if (File.Exists(OpenFilePath)) File.Delete(OpenFilePath); } catch (Exception) { }
                    return;
                }
                var data = new UsageData();
                for (int i = 0; i < open.Count; i++) if (open[i] != null) data.Sessions.Add(open[i]);
                WriteFile(OpenFilePath, data);
            }
        }

        /// <summary>读进行中心跳（诊断/恢复用）。</summary>
        public static List<UsageSession> ReadOpen()
        {
            lock (Gate) { return ReadFile(OpenFilePath).Sessions; }
        }

        /// <summary>
        /// 启动时把上次没收尾的心跳记录结账（crash-recovery）并入 usage.json，然后删掉 open 文件。
        /// 返回结账的条数。
        /// </summary>
        public static int RecoverOpen()
        {
            lock (Gate)
            {
                if (SuppressWrites) return 0;
                if (!File.Exists(OpenFilePath)) return 0;
                var open = ReadFile(OpenFilePath).Sessions;
                if (open.Count == 0)
                {
                    try { File.Delete(OpenFilePath); } catch (Exception) { }
                    return 0;
                }
                var data = ReadFile(FilePath);
                int recovered = 0;
                for (int i = 0; i < open.Count; i++)
                {
                    var s = open[i];
                    if (s == null) continue;
                    if (string.IsNullOrEmpty(s.StartLocal)) continue;
                    // 心跳可能刚落盘就被强杀：太短的不算一次运行，直接丢弃
                    if (s.DurationSec < UsageRecorder.MinSessionSeconds) continue;
                    s.ClosedReason = ClosedCrashRecovery;
                    if (string.IsNullOrEmpty(s.EndLocal)) s.EndLocal = s.StartLocal;
                    data.Sessions.Add(s);
                    recovered++;
                }
                if (recovered > 0) WriteFile(FilePath, data);
                try { File.Delete(OpenFilePath); } catch (Exception) { }
                return recovered;
            }
        }

        /// <summary>
        /// 保留最近 N 个月（含当月共 N 个自然月）：删除开始时间早于该窗口起点的已收尾会话。
        /// months&lt;=0 不裁剪；返回删除条数；无删除不写盘；损坏/无法解析开始时间的会话保留不动。
        /// 只按窗口过滤后整本写回 usage.json（不动 usage.open.json 与 .bak 逻辑）。
        /// </summary>
        public static int Prune(int months, DateTime nowLocal)
        {
            if (months <= 0) return 0;
            lock (Gate)
            {
                if (SuppressWrites) return 0;
                var data = ReadFile(FilePath);
                DateTime cutoff = new DateTime(nowLocal.Year, nowLocal.Month, 1).AddMonths(-(months - 1));
                var kept = new List<UsageSession>(data.Sessions.Count);
                int removed = 0;
                for (int i = 0; i < data.Sessions.Count; i++)
                {
                    var s = data.Sessions[i];
                    DateTime start;
                    // 空项 / 开始时间无法解析（脏数据）一律保留，不因为裁剪丢证据
                    if (s != null && UsageTime.TryParseLocal(s.StartLocal, out start) && start < cutoff)
                    {
                        removed++;
                        continue;
                    }
                    kept.Add(s);
                }
                if (removed == 0) return 0;
                data.Sessions = kept;
                return WriteFile(FilePath, data) ? removed : 0;
            }
        }

        /// <summary>
        /// 把旧路径的已收尾会话改写到新路径（游戏档案「合并到…」用，v3.5.0）。
        /// 只改命中会话的 ExePath，其余字段不动；源/目标必须都是非空路径且不同（见 UsagePathMerge.CanMerge）。
        /// 命中前先备份 usage.json 为 usage.json.bak-&lt;yyyyMMdd-HHmmss&gt;；备份失败不写；
        /// 若 usage.open.json 里有源路径的进行中会话则拒绝（否则该场收尾时又会按旧路径落一条）；
        /// 没有命中的会话时不写盘、不备份，返回 Success=true / Changed=0。
        /// </summary>
        public static PathMergeResult MergePath(string fromExe, string toExe)
        {
            var r = new PathMergeResult();
            string fromKey = UsagePathMerge.PathKey(fromExe);
            string toKey = UsagePathMerge.PathKey(toExe);
            string toTrim = (toExe ?? "").Trim();
            if (!UsagePathMerge.CanMerge(fromExe, toExe))
            {
                r.Error = fromKey.Length == 0 || toKey.Length == 0 ? "路径为空" : "源与目标路径相同";
                return r;
            }
            lock (Gate)
            {
                if (SuppressWrites) { r.Error = "写入已抑制"; return r; }
                var open = ReadFile(OpenFilePath).Sessions;
                for (int i = 0; i < open.Count; i++)
                {
                    var o = open[i];
                    if (o != null && string.Equals(UsageCalendar.GameKey(o.ExePath, o.Name), fromKey, StringComparison.Ordinal))
                    {
                        r.Busy = true;
                        r.Error = "源游戏有正在进行的记录";
                        return r;
                    }
                }
                var data = ReadFile(FilePath);
                int changed = 0;
                for (int i = 0; i < data.Sessions.Count; i++)
                {
                    var s = data.Sessions[i];
                    if (s == null) continue;
                    if (string.Equals(UsageCalendar.GameKey(s.ExePath, s.Name), fromKey, StringComparison.Ordinal))
                    {
                        s.ExePath = toTrim;
                        changed++;
                    }
                }
                if (changed == 0)
                {
                    r.Success = true;
                    r.Changed = 0;
                    Log("路径合并：没有命中的会话（" + fromKey + "）");
                    return r;
                }
                string path = FilePath;
                string backup = "";
                try
                {
                    if (File.Exists(path))
                    {
                        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                        backup = path + ".bak-" + stamp;
                        int n = 1;
                        while (File.Exists(backup)) backup = path + ".bak-" + stamp + "-" + (n++);
                        File.Copy(path, backup, false);
                    }
                }
                catch (Exception ex)
                {
                    r.Error = "备份失败：" + ex.Message;
                    Log("路径合并备份失败：" + ex.Message);
                    return r;
                }
                if (!WriteFile(path, data))
                {
                    r.Error = "写入失败";
                    return r;
                }
                r.Success = true;
                r.Changed = changed;
                r.BackupPath = backup;
                Log(string.Format("路径合并：{0} 条 → {1}（备份 {2}）", changed, toKey, backup));
                return r;
            }
        }

        /// <summary>清空账本（已收尾 + 未收尾心跳）。</summary>
        public static void ClearAll()
        {
            lock (Gate)
            {
                try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch (Exception) { }
                try { if (File.Exists(OpenFilePath)) File.Delete(OpenFilePath); } catch (Exception) { }
            }
        }
    }

    /// <summary>路径合并的结果（UsageStore.MergePath）。</summary>
    public sealed class PathMergeResult
    {
        /// <summary>是否成功（Changed=0 也算成功：没有命中的会话）。</summary>
        public bool Success;
        /// <summary>被改写 ExePath 的会话条数。</summary>
        public int Changed;
        /// <summary>合并前的账本备份路径（usage.json.bak-…）；无命中/未写盘时为空串。</summary>
        public string BackupPath = "";
        /// <summary>失败原因（中文短句，界面直接展示）；成功时为空串。</summary>
        public string Error = "";
        /// <summary>失败是否因为源路径正有进行中的会话（界面换成「请先退出该游戏」提示）。</summary>
        public bool Busy;
    }

    /// <summary>账本时间格式与按天拆分（纯函数，自检直接钉住）。</summary>
    public static class UsageTime
    {
        public const string LocalFormat = "yyyy-MM-dd HH:mm:ss";

        public static string FormatLocal(DateTime t)
        {
            return t.ToString(LocalFormat, CultureInfo.InvariantCulture);
        }

        public static bool TryParseLocal(string text, out DateTime t)
        {
            return DateTime.TryParseExact((text ?? "").Trim(), LocalFormat,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out t);
        }

        /// <summary>
        /// 把一条会话的时长按本地日期拆开（跨零点拆成两段/多段）。
        /// 分配按「墙钟在每一天里的占比 × 活跃时长」：休眠/暂停掉的时长不参与分配的膨胀，
        /// 各天之和严格等于 DurationSec（末段收尾差额，避免浮点误差）。
        /// 返回按日期升序的 (当天 0 点, 秒数)；时间解析失败或时长为 0 返回空列表。
        /// </summary>
        public static List<KeyValuePair<DateTime, double>> SplitByLocalDay(UsageSession s)
        {
            var result = new List<KeyValuePair<DateTime, double>>();
            if (s == null || s.DurationSec <= 0) return result;

            DateTime start, end;
            if (!TryParseLocal(s.StartLocal, out start)) return result;
            bool haveEnd = TryParseLocal(s.EndLocal, out end) && end > start;
            if (!haveEnd)
            {
                result.Add(new KeyValuePair<DateTime, double>(start.Date, s.DurationSec));
                return result;
            }

            double wall = (end - start).TotalSeconds;
            double remain = s.DurationSec;
            DateTime cur = start;
            while (cur < end)
            {
                DateTime next = cur.Date.AddDays(1);
                DateTime segEnd = next < end ? next : end;
                double overlap = (segEnd - cur).TotalSeconds;
                double share;
                if (segEnd >= end)
                {
                    share = remain;                 // 末段吃掉余数，保证总和精确
                }
                else
                {
                    share = wall > 0 ? s.DurationSec * (overlap / wall) : 0;
                    if (share > remain) share = remain;
                }
                if (share > 0)
                {
                    var key = cur.Date;
                    bool merged = false;
                    for (int i = 0; i < result.Count; i++)
                    {
                        if (result[i].Key == key)
                        {
                            result[i] = new KeyValuePair<DateTime, double>(key, result[i].Value + share);
                            merged = true;
                            break;
                        }
                    }
                    if (!merged) result.Add(new KeyValuePair<DateTime, double>(key, share));
                    remain -= share;
                }
                cur = segEnd;
                if (remain <= 1e-9) break;
            }
            return result;
        }

        /// <summary>次数归属日期：按会话起始日（跨零点的一次会话只算一次）。</summary>
        public static DateTime CountDate(UsageSession s)
        {
            DateTime start;
            if (s != null && TryParseLocal(s.StartLocal, out start)) return start.Date;
            return DateTime.MinValue;
        }
    }
}
