using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace HUDNote.Services
{
    /// <summary>一次「抓取日志」的结果（界面与命令行直接拿来提示）。</summary>
    public sealed class FeedbackPackResult
    {
        public bool Success;
        /// <summary>生成的 zip 完整路径；失败时为空。</summary>
        public string ZipPath = "";
        /// <summary>实际写入的目录（同目录写不进去时是回退后的目录）。</summary>
        public string Dir = "";
        /// <summary>失败原因（中文短句）；成功时为空串。</summary>
        public string Error = "";
        /// <summary>打进包里的文件数（含说明与环境信息）。</summary>
        public int FileCount;
        /// <summary>zip 文件字节数。</summary>
        public long TotalBytes;
        /// <summary>是否没能写进程序目录、改存到了别的目录。</summary>
        public bool Fallback;
        /// <summary>收集时跳过或失败的文件说明（仍会写进包里的环境信息）。</summary>
        public List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// 抓取日志 / 反馈包（v3.6.0）：把排查问题要用的现场收进一个 zip，直接放到程序所在目录。
    ///
    /// 收什么：%TEMP%\hudnote-*.log（error / frames / handles 及其轮转档，原样复制）、
    /// %TEMP%\hudnote-*.txt / *.csv（已有的诊断报告，单文件上限 8 MB、最多 40 个，按修改时间优先）、
    /// %APPDATA%\HUDNote\settings.json 的原样副本，以及与程序、系统、硬件相关的环境信息。
    ///
    /// 不收什么：usage.json / usage.open.json（游玩账本，含游戏记录与时长，属于隐私，不自动打包）。
    ///
    /// 写盘方式：先写 &lt;zip&gt;.tmp，全部写完再改名成正式 zip；目录不可写（例如装在
    /// Program Files 下且没提权）就依次回退到桌面、%LOCALAPPDATA%\HUDNote\feedback，
    /// 结果对象里标明是否回退以及实际路径。同名已存在时在文件名后追加 -2、-3。
    /// </summary>
    public static class FeedbackPack
    {
        /// <summary>反馈包文件名前缀，后面接版本号与时间戳。</summary>
        public const string StemPrefix = "HUDNote-反馈包-v";

        /// <summary>诊断报告（txt / csv）单个文件的大小上限，超过就不收。</summary>
        internal const long MaxDiagFileBytes = 8L * 1024 * 1024;

        /// <summary>诊断报告最多收几个（按修改时间倒序取最新的）。</summary>
        internal const int MaxDiagFiles = 40;

        /// <summary>临时目录里一起收进来的文件（日志 + 诊断）总数上限。</summary>
        internal const int MaxTempFiles = 80;

        private static readonly string[] DiagExts = { ".txt", ".csv" };

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

        /// <summary>程序所在目录（用户要求反馈包默认就放这里）。取不到时退回进程基目录。</summary>
        public static string DefaultOutputDir()
        {
            try
            {
                string exe = AppInfo.CurrentExePath;
                if (!string.IsNullOrEmpty(exe))
                {
                    string dir = Path.GetDirectoryName(exe);
                    if (!string.IsNullOrEmpty(dir)) return dir;
                }
            }
            catch (Exception) { }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        /// <summary>候选输出目录：程序目录 → 桌面 → 本地数据目录。按顺序去重。</summary>
        internal static List<string> OutputDirs(string preferredDir)
        {
            var dirs = new List<string>();
            Action<string> add = d =>
            {
                if (string.IsNullOrEmpty(d)) return;
                for (int i = 0; i < dirs.Count; i++)
                    if (string.Equals(dirs[i], d, StringComparison.OrdinalIgnoreCase)) return;
                dirs.Add(d);
            };
            add(preferredDir);
            add(DefaultOutputDir());
            try { add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)); } catch (Exception) { }
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local)) add(Path.Combine(Path.Combine(local, "HUDNote"), "feedback"));
            }
            catch (Exception) { }
            return dirs;
        }

        /// <summary>按版本与时间拼文件名；同名已存在时追加 -2、-3……（不覆盖旧包）。</summary>
        internal static string NextZipPath(string dir, string version, DateTime now)
        {
            string stem = StemPrefix + version + "-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string p = Path.Combine(dir, stem + ".zip");
            for (int i = 2; File.Exists(p) && i < 100; i++)
                p = Path.Combine(dir, stem + "-" + i + ".zip");
            return p;
        }

        /// <summary>
        /// 收集临时目录里的日志与诊断文件（只读文件名与大小，不读内容）。
        /// 只认 hudnote-* 开头的 .log / .txt / .csv；别的程序的临时文件不碰。
        /// </summary>
        internal static List<string> CollectTempFiles(string tempDir, List<string> warnings)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(tempDir)) return result;
            FileInfo[] all;
            try
            {
                var di = new DirectoryInfo(tempDir);
                if (!di.Exists) return result;
                all = di.GetFiles("hudnote-*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                if (warnings != null) warnings.Add("扫描临时目录失败：" + ex.Message);
                return result;
            }

            var logs = new List<FileInfo>();
            var diag = new List<FileInfo>();
            for (int i = 0; i < all.Length; i++)
            {
                var f = all[i];
                string ext = (f.Extension ?? "").ToLowerInvariant();
                if (ext == ".log") logs.Add(f);
                else if (Array.IndexOf(DiagExts, ext) >= 0) diag.Add(f);
            }

            logs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            diag.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));

            int budget = MaxTempFiles - logs.Count;
            if (budget < 0) budget = 0;
            int takenDiag = 0;
            var picked = new List<FileInfo>();
            for (int i = 0; i < logs.Count && picked.Count < MaxTempFiles; i++) picked.Add(logs[i]);
            for (int i = 0; i < diag.Count; i++)
            {
                var f = diag[i];
                if (takenDiag >= MaxDiagFiles || takenDiag >= budget)
                {
                    if (warnings != null)
                        warnings.Add("诊断文件超过上限，未收：" + f.Name);
                    break;
                }
                long len = 0;
                try { len = f.Length; } catch (Exception) { }
                if (len > MaxDiagFileBytes)
                {
                    if (warnings != null)
                        warnings.Add("诊断文件过大（" + (len / 1024) + " KB），未收：" + f.Name);
                    continue;
                }
                picked.Add(f);
                takenDiag++;
            }

            for (int i = 0; i < picked.Count; i++) result.Add(picked[i].FullName);
            result.Sort((a, b) => string.Compare(
                Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// 生成反馈包。优先放 <paramref name="preferredDir"/>，否则程序所在目录；
        /// 写不进去依次回退到桌面与本地数据目录。
        /// </summary>
        public static FeedbackPackResult Create(string runtimeStatus = null, string preferredDir = null)
        {
            DateTime now = DateTime.Now;
            string version = AppInfo.CurrentVersion;
            string tempDir = Path.GetTempPath();
            string configPath = SettingsStore.FilePath;

            var dirs = OutputDirs(preferredDir);
            FeedbackPackResult last = null;
            for (int i = 0; i < dirs.Count; i++)
            {
                var r = Build(dirs[i], now, version, runtimeStatus, tempDir, configPath);
                r.Fallback = i > 0;
                if (r.Success) return r;
                last = r;
            }
            if (last == null) last = new FeedbackPackResult { Error = "没有可写入的目录" };
            last.Fallback = false;
            return last;
        }

        /// <summary>
        /// 核心实现（参数全显式，自检直接调用它，不碰真实程序目录，也不依赖当前时间）。
        /// 失败不抛异常：把原因放在 Error 里返回。
        /// </summary>
        internal static FeedbackPackResult Build(string outDir, DateTime now, string version,
            string runtimeStatus, string tempDir, string configFilePath)
        {
            var r = new FeedbackPackResult { Dir = outDir ?? "" };
            string tmp = null;
            try
            {
                if (string.IsNullOrEmpty(outDir)) { r.Error = "输出目录为空"; return r; }
                Directory.CreateDirectory(outDir);

                string zipPath = NextZipPath(outDir, version, now);
                string baseName = Path.GetFileNameWithoutExtension(zipPath);
                tmp = Path.Combine(outDir, baseName + ".zip.tmp");

                var warnings = new List<string>();
                var files = CollectTempFiles(tempDir, warnings);
                int count = 0;

                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    // 说明.txt / 环境信息.txt 用 UTF-8 带 BOM 写，老记事本也能正确认中文
                    AddText(zip, baseName + "/说明.txt", BuildReadme(version, now));
                    string env = BuildEnvironmentText(version, now, runtimeStatus, configFilePath, files, warnings);
                    AddText(zip, baseName + "/环境信息.txt", env);
                    count += 2;

                    if (!string.IsNullOrEmpty(configFilePath) && File.Exists(configFilePath))
                    {
                        if (AddFile(zip, baseName + "/配置/settings.json", configFilePath, warnings)) count++;
                    }

                    for (int i = 0; i < files.Count; i++)
                    {
                        string src = files[i];
                        string name = Path.GetFileName(src);
                        string ext = (Path.GetExtension(name) ?? "").ToLowerInvariant();
                        string sub = ext == ".log" ? "日志/" : "诊断/";
                        if (AddFile(zip, baseName + "/" + sub + name, src, warnings)) count++;
                    }
                }

                File.Move(tmp, zipPath);
                tmp = null;
                r.Success = true;
                r.ZipPath = zipPath;
                r.FileCount = count;
                r.TotalBytes = new FileInfo(zipPath).Length;
                r.Warnings = warnings;
                return r;
            }
            catch (Exception ex)
            {
                r.Success = false;
                r.Error = ex.Message;
                r.Warnings = new List<string>();
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                return r;
            }
        }

        private static void AddText(ZipArchive zip, string entryName, string text)
        {
            var e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (var s = e.Open())
            {
                byte[] bytes = new UTF8Encoding(true).GetBytes(text ?? "");
                s.Write(bytes, 0, bytes.Length);
            }
        }

        private static bool AddFile(ZipArchive zip, string entryName, string src, List<string> warnings)
        {
            try
            {
                // 共享方式打开：日志可能正在被追加写入，不能因为被占用就漏掉现场
                using (var input = new FileStream(src, FileMode.Open, FileAccess.Read,
                                                  FileShare.ReadWrite | FileShare.Delete))
                {
                    var e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    using (var output = e.Open()) input.CopyTo(output);
                }
                return true;
            }
            catch (Exception ex)
            {
                if (warnings != null) warnings.Add("跳过 " + Path.GetFileName(src) + "：" + ex.Message);
                return false;
            }
        }

        private static string BuildReadme(string version, DateTime now)
        {
            var sb = new StringBuilder();
            sb.AppendLine("HUDNote 反馈包");
            sb.AppendLine("==============");
            sb.AppendLine("版本: " + version);
            sb.AppendLine("生成时间: " + now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("怎么用");
            sb.AppendLine("  把这个 zip 发给作者，或在 GitHub Issues 里附上即可。");
            sb.AppendLine("  仓库: https://github.com/Minerva2024/HUDNote");
            sb.AppendLine();
            sb.AppendLine("包里有什么");
            sb.AppendLine("  · 环境信息.txt       程序版本、系统、CPU / 内存 / 显卡 / 显示器、采集状态与日志清单");
            sb.AppendLine("  · 日志/              %TEMP% 里 hudnote-*.log 的副本（error / frames / handles 及其轮转档）");
            sb.AppendLine("  · 诊断/              %TEMP% 里已有的 hudnote-*.txt / *.csv 诊断报告（若有）");
            sb.AppendLine("  · 配置/settings.json 当前配置文件副本（若已生成）");
            sb.AppendLine();
            sb.AppendLine("没有包含什么");
            sb.AppendLine("  · 游戏游玩账本 usage.json / usage.open.json（含玩过的游戏与时长，未自动打包）");
            sb.AppendLine();
            sb.AppendLine("隐私提示");
            sb.AppendLine("  日志与配置里可能包含程序路径、游戏 / 进程名和系统信息。发送前可以自己打开看一眼，");
            sb.AppendLine("  不想公开的内容删掉或打码即可。");
            return sb.ToString();
        }

        /// <summary>环境信息：版本、系统、硬件、采集状态与本次包内清单。</summary>
        internal static string BuildEnvironmentText(string version, DateTime now, string runtimeStatus,
            string configFilePath, List<string> files, List<string> warnings)
        {
            var sb = new StringBuilder();
            sb.AppendLine("HUDNote 反馈包 · 环境信息");
            sb.AppendLine("=========================");
            sb.AppendLine("生成时间: " + now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("程序版本: " + version);
            sb.AppendLine("程序位置: " + SafeString(AppInfo.CurrentExePath));
            sb.AppendLine("数据目录: " + SafeString(SettingsStore.Dir));
            sb.AppendLine("运行时长: " + AppRuntime.FormatUptime());
            sb.AppendLine("管理员权限: " + (PrivilegeHelper.IsElevated ? "是" : "否"));
            sb.AppendLine("可采集帧数: " + (PrivilegeHelper.CanCaptureFrames ? "是" : "否")
                + "（Performance Log Users 组成员: " + (PrivilegeHelper.IsInPerformanceLogUsers ? "是" : "否") + "）");
            sb.AppendLine("启动参数: " + CommandLineText());
            sb.AppendLine();

            sb.AppendLine("系统: " + OsDisplay() + "（" + (Environment.Is64BitOperatingSystem ? "64 位" : "32 位") + "）");
            sb.AppendLine("进程: " + (Environment.Is64BitProcess ? "x64" : "x86") + "  CLR " + Environment.Version);
            sb.AppendLine("CPU: " + CpuDisplay() + "（" + Environment.ProcessorCount + " 逻辑核心）");
            sb.AppendLine("内存: " + MemoryDisplay());
            sb.AppendLine();

            sb.AppendLine("显卡:");
            var gpus = GpuList();
            if (gpus.Count == 0) sb.AppendLine("  (未取到)");
            for (int i = 0; i < gpus.Count; i++) sb.AppendLine("  - " + gpus[i]);
            sb.AppendLine();

            sb.AppendLine("显示器:");
            var screens = ScreenList();
            if (screens.Count == 0) sb.AppendLine("  (未取到)");
            for (int i = 0; i < screens.Count; i++) sb.AppendLine("  - " + screens[i]);
            sb.AppendLine();

            sb.AppendLine("PresentMon:");
            try
            {
                string pm = MonitorHost.PresentMonPath();
                sb.AppendLine("  路径: " + pm);
                var fi = new FileInfo(pm);
                if (fi.Exists)
                {
                    string fv = "";
                    try { fv = FileVersionInfo.GetVersionInfo(pm).FileVersion ?? ""; } catch (Exception) { }
                    sb.AppendLine("  存在: 是（" + fi.Length + " B" + (fv.Length > 0 ? "，版本 " + fv : "") + "）");
                }
                else sb.AppendLine("  存在: 否");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  读取失败: " + ex.Message);
            }
            sb.AppendLine();

            sb.AppendLine("当前运行状态:");
            if (string.IsNullOrEmpty(runtimeStatus)) sb.AppendLine("  (未提供运行中的采集状态)");
            else
            {
                string text = runtimeStatus.Replace("\r\n", "\n").TrimEnd('\n');
                string[] lines = text.Split('\n');
                for (int i = 0; i < lines.Length; i++) sb.AppendLine("  " + lines[i]);
            }
            sb.AppendLine();

            sb.AppendLine("反馈包内容:");
            sb.AppendLine("  - 说明.txt");
            sb.AppendLine("  - 环境信息.txt");
            bool hasCfg = !string.IsNullOrEmpty(configFilePath) && File.Exists(configFilePath);
            sb.AppendLine("  - 配置/settings.json: " + (hasCfg ? "包含（原样副本）" : "未包含（配置文件尚未生成）"));
            sb.AppendLine("  - 日志与诊断文件: " + (files == null ? 0 : files.Count) + " 个");
            if (files != null)
            {
                for (int i = 0; i < files.Count; i++)
                {
                    string n = Path.GetFileName(files[i]);
                    string ext = (Path.GetExtension(n) ?? "").ToLowerInvariant();
                    long len = 0;
                    try { len = new FileInfo(files[i]).Length; } catch (Exception) { }
                    sb.AppendLine("      " + (ext == ".log" ? "日志/" : "诊断/") + n + "  (" + len + " B)");
                }
            }
            sb.AppendLine("  - 未包含: usage.json / usage.open.json（参考「说明.txt」）");
            if (warnings != null && warnings.Count > 0)
            {
                sb.AppendLine("收集时的提示:");
                for (int i = 0; i < warnings.Count; i++) sb.AppendLine("  - " + warnings[i]);
            }
            return sb.ToString();
        }

        private static string SafeString(string s) { return string.IsNullOrEmpty(s) ? "(空)" : s; }

        private static string CommandLineText()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                if (args == null || args.Length <= 1) return "(无)";
                var sb = new StringBuilder();
                for (int i = 1; i < args.Length; i++)
                {
                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(args[i]);
                }
                string text = sb.ToString();
                return text.Length > 400 ? text.Substring(0, 400) + "…" : text;
            }
            catch (Exception) { return "(未知)"; }
        }

        private static string OsDisplay()
        {
            string product = "", displayVersion = "", build = "", ubr = "";
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        product = (k.GetValue("ProductName") as string ?? "").Trim();
                        displayVersion = Convert.ToString(k.GetValue("DisplayVersion"), CultureInfo.InvariantCulture)
                                         ?? Convert.ToString(k.GetValue("ReleaseId"), CultureInfo.InvariantCulture) ?? "";
                        displayVersion = displayVersion.Trim();
                        build = (k.GetValue("CurrentBuildNumber") as string ?? "").Trim();
                        ubr = Convert.ToString(k.GetValue("UBR"), CultureInfo.InvariantCulture) ?? "";
                    }
                }
            }
            catch (Exception) { }

            // Windows 11 的注册表 ProductName 仍写着 Windows 10，按 build 号校正
            int buildNum;
            if (int.TryParse(build, NumberStyles.Integer, CultureInfo.InvariantCulture, out buildNum)
                && buildNum >= 22000 && product.IndexOf("Windows 10", StringComparison.OrdinalIgnoreCase) >= 0)
                product = product.Replace("Windows 10", "Windows 11");

            string ver = Environment.OSVersion.Version.Major + "." + Environment.OSVersion.Version.Minor + "."
                       + Environment.OSVersion.Version.Build;
            var sb = new StringBuilder();
            if (product.Length > 0) sb.Append(product);
            else sb.Append(Environment.OSVersion.VersionString);
            sb.Append(" (");
            bool first = true;
            if (ver.Length > 0) { sb.Append(ver); first = false; }
            if (displayVersion.Length > 0) { if (!first) sb.Append(", "); sb.Append(displayVersion); first = false; }
            if (build.Length > 0)
            {
                if (!first) sb.Append(", ");
                sb.Append("Build ").Append(build);
                if (ubr.Length > 0) sb.Append('.').Append(ubr);
                first = false;
            }
            sb.Append(")");
            return sb.ToString();
        }

        private static string CpuDisplay()
        {
            string name = "";
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k != null) name = (k.GetValue("ProcessorNameString") as string ?? "").Trim();
                }
            }
            catch (Exception) { }
            if (name.Length == 0)
            {
                try { name = PawnIoCpuTemp.CpuName ?? ""; } catch (Exception) { }
            }
            return name.Length > 0 ? name : "(未取到)";
        }

        private static string MemoryDisplay()
        {
            try
            {
                var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)) };
                if (GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0)
                    return (m.TotalPhys / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            }
            catch (Exception) { }
            return "(未取到)";
        }

        private static List<string> GpuList()
        {
            var list = new List<string>();
            try
            {
                using (var root = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (root == null) return list;
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        int num;
                        if (sub.Length != 4 || !int.TryParse(sub, NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out num)) continue;
                        using (var c = root.OpenSubKey(sub))
                        {
                            if (c == null) continue;
                            string desc = (c.GetValue("DriverDesc") as string ?? "").Trim();
                            string ver = (c.GetValue("DriverVersion") as string ?? "").Trim();
                            if (desc.Length == 0) continue;
                            list.Add(desc + (ver.Length > 0 ? "（驱动 " + ver + "）" : ""));
                        }
                    }
                }
            }
            catch (Exception) { }
            return list;
        }

        private static List<string> ScreenList()
        {
            var list = new List<string>();
            try
            {
                var screens = System.Windows.Forms.Screen.AllScreens;
                if (screens != null)
                {
                    for (int i = 0; i < screens.Length; i++)
                    {
                        var s = screens[i];
                        list.Add(s.DeviceName + "  " + s.Bounds.Width + "x" + s.Bounds.Height
                                 + (s.Primary ? "（主屏）" : "")
                                 + (s.Bounds.X != 0 || s.Bounds.Y != 0 ? " @" + s.Bounds.X + "," + s.Bounds.Y : ""));
                    }
                }
            }
            catch (Exception) { }
            return list;
        }
    }
}
