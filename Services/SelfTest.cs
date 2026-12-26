using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace HUDNote.Services
{
    /// <summary>
    /// 自检：不开窗，把每一项采集能力实测一遍并写报告。
    /// 交付前用它确认「哪一项真的拿到了数据」，而不是靠界面看起来有数字。
    /// </summary>
    public static class SelfTest
    {
        private static string OnOff(bool v) { return v ? "开" : "关"; }

        /// <summary>
        /// 用已知序列验证 1% Low 的取值与算法，而不是"看着差不多"。
        /// 口径：最差 1% 帧的「平均帧时间」取倒数。
        /// </summary>
        private static void RunLowFpsChecks(Action<string> w)
        {
            int pass = 0, fail = 0;

            Action<string, double, double> check = (name, actual, expect) =>
            {
                double diff = Math.Abs(actual - expect);
                bool ok = diff <= Math.Max(0.6, expect * 0.01);   // 允许 1% 或 0.6fps 误差
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}: 实际 {2:0.00} / 期望 {3:0.00}",
                    ok ? "通过" : "失败", name, actual, expect));
            };

            // 1) 稳定 60fps：1% Low 应当也是 60
            var a = new List<double>();
            for (int i = 0; i < 600; i++) a.Add(1000.0 / 60.0);
            check("稳定 60fps × 600 帧", FrameStats.LowFps(a, 0.01), 60.0);

            // 2) 599 帧 60fps + 1 帧 100ms（600 帧的 1% = 6 帧）
            //    最差 6 帧平均 = (100 + 5×16.667)/6 = 30.56ms → 32.7fps
            var b = new List<double>(a);
            b[0] = 100.0;
            check("1 次 100ms 尖刺", FrameStats.LowFps(b, 0.01), 1000.0 / ((100.0 + 5 * (1000.0 / 60.0)) / 6));

            // 3) 500 帧 60fps + 5 帧 50ms（505 帧的 1% → ceil=6 帧）
            //    最差 6 帧 = 5×50 + 1×16.667 = 266.67 → 平均 44.44ms → 22.5fps
            var c = new List<double>();
            for (int i = 0; i < 500; i++) c.Add(1000.0 / 60.0);
            for (int i = 0; i < 5; i++) c.Add(50.0);
            check("5 次 50ms 卡顿", FrameStats.LowFps(c, 0.01), 1000.0 / ((5 * 50.0 + 1000.0 / 60.0) / 6));

            // 4) 空数据 / 全零：必须回 0，不能算出 Infinity 或 NaN
            check("空数据", FrameStats.LowFps(new List<double>(), 0.01), 0.0);
            check("全零帧", FrameStats.LowFps(new List<double> { 0, 0, 0 }, 0.01), 0.0);

            // 5) 反例校验：如果误用「按 FPS 排序」会得到明显偏高的结果，
            //    这里确认我们用的是帧时间口径（60fps+50ms 的用例必须落在 22.5 附近而不是 50+）
            w(string.Format("  合计：通过 {0} 项，失败 {1} 项", pass, fail));
        }

        /// <summary>
        /// v2.3.0：DLSS 帧生成识别纯函数验证（PresentId 出屏翻转计数口径）。
        /// 真机实测（XC2 2X）：生成帧不占 Present 行，相邻真实帧的 PresentId 差分为 2；
        /// 未开帧生成差分为 1（偶发卡顿帧 2）。用合成 PresentId 序列钉住各倍率与反例。
        /// </summary>
        private static void RunFrameGenChecks(Action<string> w)
        {
            int pass = 0, fail = 0;
            // 倍率是差分均值（允许小数），断言按 0.01 容差比。
            Action<string, double, double> check = (name, actual, expect) =>
            {
                bool ok = Math.Abs(actual - expect) < 0.01;
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}: 实际 {2:0.00} / 期望 {3:0.00}",
                    ok ? "通过" : "失败", name, actual, expect));
            };

            // 生成 PresentId 序列：每帧差分按 pattern 循环，起值 379051（真机量级）
            Func<int[], int, ulong, List<ulong>> gen = (pattern, count, start) =>
            {
                var list = new List<ulong>(count);
                ulong id = start;
                list.Add(id);
                for (int i = 1; i < count; i++)
                {
                    id += (ulong)pattern[(i - 1) % pattern.Length];
                    list.Add(id);
                }
                return list;
            };

            // 1) 未开帧生成：每帧 +1；偶发卡顿（约 8% 帧 +2）也不能误判成 2×
            check("无帧生成：每帧 +1 → 0", FrameGen.EstimateMultiplier(gen(new[] { 1 }, 240, 379051)), 0);
            var stutter = new List<ulong>(240);
            { ulong id = 1000; stutter.Add(id); for (int i = 1; i < 240; i++) { id += (i % 12 == 0) ? 2UL : 1UL; stutter.Add(id); } }
            check("无帧生成 + 8% 卡顿帧 → 0", FrameGen.EstimateMultiplier(stutter), 0);

            // 2) 各倍率（真机 2× 实测差分≈2.02，混少量 1/3/4 噪声）
            check("2×：每帧 +2 → 2", FrameGen.EstimateMultiplier(gen(new[] { 2 }, 240, 379051)), 2);
            var noisy2 = new List<ulong>(240);
            { ulong id = 379051; noisy2.Add(id); int[] pat = { 2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 2 };
              for (int i = 1; i < 240; i++) { id += (ulong)pat[(i - 1) % pat.Length]; noisy2.Add(id); } }
            check("2× 带少量 1/3 噪声 → 2", FrameGen.EstimateMultiplier(noisy2), 2);
            check("3×：每帧 +3 → 3", FrameGen.EstimateMultiplier(gen(new[] { 3 }, 160, 5000)), 3);
            check("4×：每帧 +4 → 4", FrameGen.EstimateMultiplier(gen(new[] { 4 }, 120, 5000)), 4);
            check("5×：每帧 +5 → 5", FrameGen.EstimateMultiplier(gen(new[] { 5 }, 100, 5000)), 5);
            check("6×：每帧 +6 → 6", FrameGen.EstimateMultiplier(gen(new[] { 6 }, 90, 5000)), 6);

            // 3) 逆序（倒着喂）结论不变
            var rev = gen(new[] { 2 }, 120, 9000); rev.Reverse();
            check("时间逆序仍 → 2", FrameGen.EstimateMultiplier(rev), 2);

            // 4) 非整数倍率：差分均值直接作为倍率返回（动态 MFG / 插帧节奏抖动）
            check("差分 2/3 交替 → 2.5", FrameGen.EstimateMultiplier(gen(new[] { 2, 3 }, 240, 0)), 2.5);
            check("偶数档位掺奇数差分 1/2/3 均匀 → 2", FrameGen.EstimateMultiplier(gen(new[] { 1, 2, 3 }, 240, 0)), 2);
            var odd2 = new List<ulong>(240);
            { ulong id = 379051; odd2.Add(id); int[] pat = { 2, 2, 1, 2, 3, 2, 2, 1, 2, 3 };
              for (int i = 1; i < 240; i++) { id += (ulong)pat[(i - 1) % pat.Length]; odd2.Add(id); } }
            check("2× 档掺 20% 奇数差分 → 2", FrameGen.EstimateMultiplier(odd2), 2);
            var odd4 = new List<ulong>(240);
            { ulong id = 379051; odd4.Add(id); int[] pat = { 4, 4, 3, 4, 5, 4, 4, 3, 4, 5 };
              for (int i = 1; i < 240; i++) { id += (ulong)pat[(i - 1) % pat.Length]; odd4.Add(id); } }
            check("4× 档掺 3/5 → 4", FrameGen.EstimateMultiplier(odd4), 4);

            // 5) 反例：认不出必须返回 0
            check("差分均值 1.4（低于下限 1.5）→ 0", FrameGen.EstimateMultiplier(gen(new[] { 1, 2, 1, 2, 1 }, 240, 0)), 0);
            check("差分均值 1.0（未开）→ 0", FrameGen.EstimateMultiplier(gen(new[] { 1 }, 240, 0)), 0);
            check("差分均值 7（高于上限 6.5）→ 0", FrameGen.EstimateMultiplier(gen(new[] { 7 }, 240, 0)), 0);
            check("稳定判定：2.0 与 2.15 同档", FrameGen.SameRatio(2.0, 2.15) ? 1 : 0, 1);
            check("稳定判定：2.0 与 2.5 不同档", FrameGen.SameRatio(2.0, 2.5) ? 1 : 0, 0);

            var reset = gen(new[] { 2 }, 120, 50000);
            reset.Add(10UL);   // PresentId 回退/重置
            for (int i = 0; i < 10; i++) reset.Add((ulong)(10 + i * 2));
            check("中途 PresentId 重置：丢弃重置对，其余仍判 2", FrameGen.EstimateMultiplier(reset), 2);

            check("帧数不足（10 帧）→ 0", FrameGen.EstimateMultiplier(gen(new[] { 2 }, 10, 0)), 0);
            check("全 0（无 PresentId 列）→ 0", FrameGen.EstimateMultiplier(gen(new[] { 0 }, 240, 0)), 0);
            check("空数据 → 0", FrameGen.EstimateMultiplier(new List<ulong>()), 0);
            check("null → 0", FrameGen.EstimateMultiplier(null), 0);

            // ---- v2.5.1：四路信号自适应（生成帧占独立行后的新判据）----
            // 新环境：XC2 上生成帧占 CSV 行，PresentId 每行 +1（差分恒 1，旧算法返回 0）。
            // 用真实帧标记 / FrameType / 帧间隔双峰来数真实帧，倍率 = 总行 / 真实行。
            var noIds = gen(new[] { 1 }, 240, 379051);   // 差分恒 1 → 旧算法认不出
            check("新环境差分恒1：旧算法 → 0", FrameGen.EstimateMultiplier(noIds), 0);

            // PCL 标记：240 行里 120 行有标记（真实帧）→ 2×，mode=PclMarker
            Func<int, int, List<bool>> flags = (n, realCount) =>
            {
                var l = new List<bool>(n);
                for (int i = 0; i < n; i++) l.Add(i < realCount);
                return l;
            };
            var pclResult = FrameGen.Estimate(240, 0, 120, null, noIds);
            check("PCL 真实帧120/总240 → 2×", pclResult.Multiplier, 2);
            check("PCL 判据 mode=PclMarker", (int)pclResult.Mode, (int)FrameGen.Mode.PclMarker);
            check("PCL 判据 rowsAreTotal=true", pclResult.RowsAreTotal ? 1 : 0, 1);
            var pcl3 = FrameGen.Estimate(240, 0, 80, null, noIds);
            check("PCL 真实帧80/总240 → 3×", pcl3.Multiplier, 3);

            // FrameType 精确：240 行里 120 行标生成 → 2×（优先于 PCL）
            var typeResult = FrameGen.Estimate(240, 120, 120, null, noIds);
            check("FrameType 生成120/总240 → 2×", typeResult.Multiplier, 2);
            check("FrameType 判据 mode=FrameType（优先）", (int)typeResult.Mode, (int)FrameGen.Mode.FrameType);

            // XeSS / FSR 帧生成：驱动/SDK 在 FrameType 列明确标记，纯函数逐个识别
            check("FrameType Intel_XEFG(XeSS-FG) → 生成帧", FrameGen.IsGeneratedFrameType("Intel_XEFG") ? 1 : 0, 1);
            check("FrameType AMD_FSR_FG → 生成帧", FrameGen.IsGeneratedFrameType("AMD_FSR_FG") ? 1 : 0, 1);
            check("FrameType AMD_AFMF → 生成帧", FrameGen.IsGeneratedFrameType("AMD_AFMF") ? 1 : 0, 1);
            check("FrameType Generated → 生成帧", FrameGen.IsGeneratedFrameType("Generated") ? 1 : 0, 1);
            check("FrameType Application → 真实帧", FrameGen.IsGeneratedFrameType("Application") ? 1 : 0, 0);
            check("FrameType Unspecified → 真实帧", FrameGen.IsGeneratedFrameType("Unspecified") ? 1 : 0, 0);
            check("FrameType 空 → 真实帧", FrameGen.IsGeneratedFrameType("") ? 1 : 0, 0);
            // XeSS 3×：240 行里 80 行标 XeSS-FG 生成 → 3×
            var xess3 = FrameGen.Estimate(240, 160, 0, null, noIds);
            check("XeSS-FG 标生成160/总240 → 3×", xess3.Multiplier, 3);

            // 帧间隔双峰：240 帧里 120 个长间隔(16.7ms)、120 个短间隔(0.3ms) → 2×
            var gaps = new List<double>(239);
            for (int i = 0; i < 239; i++) gaps.Add((i % 2 == 0) ? 16.7 : 0.3);
            var gapResult = FrameGen.Estimate(240, 0, 0, gaps, noIds);
            check("帧间隔双峰 长120/短120 → 2×", gapResult.Multiplier, 2);
            check("帧间隔判据 mode=GapPattern", (int)gapResult.Mode, (int)FrameGen.Mode.GapPattern);

            // ---- v3.6.1：双峰判据收紧（A 卡 FSR 实测：250fps 出屏 ≈ 4ms，固定 4ms 阈值会切出假倍率）----
            // 均匀 ~4ms 抖动（单峰）→ 0
            var uniformGaps = new List<double>();
            for (int i = 0; i < 500; i++) uniformGaps.Add(3.7 + (i % 7) * 0.1);
            check("单峰 4ms 抖动（假双峰）→ 0", FrameGen.Estimate(501, 0, 0, uniformGaps, noIds).Multiplier, 0);

            // 均匀 4ms + 少量卡顿（8% 40ms）：长尾占比太小，对应倍率超上限 → 0
            var stutterGaps = new List<double>();
            for (int i = 0; i < 500; i++) stutterGaps.Add(i % 12 == 0 ? 40.0 : 4.0 + (i % 3) * 0.1);
            check("均匀 4ms + 8% 卡顿长尾 → 0", FrameGen.Estimate(501, 0, 0, stutterGaps, noIds).Multiplier, 0);

            // 伪双峰：1.5ms / 4.2ms 交替（两簇中心只差 2.8 倍 < 3）→ 0
            var pseudoGaps = new List<double>();
            for (int i = 0; i < 480; i++) pseudoGaps.Add(i % 2 == 0 ? 1.5 : 4.2);
            check("伪双峰 1.5/4.2ms → 0", FrameGen.Estimate(481, 0, 0, pseudoGaps, noIds).Multiplier, 0);

            // 3× 真双峰：短 199 / 长 100 → 总 300 行 / 100 长 = 3.0
            var gaps3 = new List<double>();
            for (int c = 0; c < 99; c++) { gaps3.Add(0.3); gaps3.Add(0.3); gaps3.Add(16.7); }
            gaps3.Add(0.3); gaps3.Add(16.7);
            var gap3Result = FrameGen.Estimate(300, 0, 0, gaps3, noIds);
            check("真双峰 3×（短簇占多数）→ 3×", gap3Result.Multiplier, 3);
            check("真双峰 3× mode=GapPattern", (int)gap3Result.Mode, (int)FrameGen.Mode.GapPattern);

            // 差分回退：老环境（无 PCL/FrameType/双峰），差分恒 2 → 2×，rowsAreTotal=false
            var oldIds = gen(new[] { 2 }, 240, 379051);
            var diffResult = FrameGen.Estimate(240, 0, 0, null, oldIds);
            check("差分回退 每帧+2 → 2×", diffResult.Multiplier, 2);
            check("差分回退 mode=DiffPresentId", (int)diffResult.Mode, (int)FrameGen.Mode.DiffPresentId);
            check("差分回退 rowsAreTotal=false", diffResult.RowsAreTotal ? 1 : 0, 0);

            // 反例：未开帧生成（全真实帧）不能误判
            var allReal = FrameGen.Estimate(240, 0, 240, null, noIds);
            check("全部真实帧（PCL=总数）→ 0", allReal.Multiplier, 0);
            var noSignal = FrameGen.Estimate(240, 0, 0, null, noIds);
            check("无任何信号 + 差分恒1 → 0", noSignal.Multiplier, 0);

            // 5) 设置项：只剩「生成帧」一项；默认关、排在末尾、改名可用、老配置保持关
            var fresh = new AppSettings();
            bool defaultOff = !fresh.ShowGenFps;
            var keys = fresh.OrderedKeys();
            bool tail = keys.Count == AppSettings.MetricKeys.Length
                        && keys[keys.Count - 3] == "gen"
                        && keys[keys.Count - 2] == "cpup" && keys[keys.Count - 1] == "gpup"
                        && keys[0] == "fps" && keys[1] == "low"
                        && !keys.Contains("app");
            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            AppSettings oldCfg;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("{\"ShowFps\":true,\"SchemaVersion\":5}")))
                oldCfg = (AppSettings)ser.ReadObject(ms);
            oldCfg = AppSettings.Normalize(oldCfg);
            bool oldOff = !oldCfg.ShowGenFps;
            fresh.SetDisplayName("gen", "出屏帧");
            bool nameOk = fresh.DisplayName("gen") == "出屏帧" && fresh.DisplayName("uptime") == "运行时长";
            bool okSet = defaultOff && tail && oldOff && nameOk;
            if (okSet) pass++; else fail++;
            w(string.Format("  [{0}] 新显示项：仅「生成帧」一项 / 默认关 / 老配置保持关 / 追加在末尾 / 可改名",
                okSet ? "通过" : "失败"));

            // 6) 采集开关（v3.5.1）：只开「真实帧」也要做帧生成识别。
            //    生成帧占 Present 行时行速率是总出屏，真实帧项要靠识别把倍率除回去；
            //    以前只在「FPS」项打开时才采，只开真实帧（默认）的人会把总出屏当真实帧并记进账本。
            var realOnly = new AppSettings { ShowFps = true, ShowGenFps = false };
            var genOnly = new AppSettings { ShowFps = false, ShowGenFps = true };
            var bothOff = new AppSettings { ShowFps = false, ShowGenFps = false };
            bool gateOk = MonitorHost.WantsFrameGen(realOnly)
                          && MonitorHost.WantsFrameGen(genOnly)
                          && !MonitorHost.WantsFrameGen(bothOff);
            if (gateOk) pass++; else fail++;
            w(string.Format("  [{0}] 帧生成识别采集开关：只开真实帧也采 / 只开FPS也采 / 两项都关不采",
                gateOk ? "通过" : "失败"));

            w(string.Format("  帧生成识别：通过 {0} 项，失败 {1} 项", pass, fail));
        }

        /// <summary>
        /// ETW 会话清理的真值表。
        ///
        /// 2026-11-13 的事故：清理器按 `HUDNote` 前缀扫会话，把**自己正在用的那个**
        /// 一起停掉 → PresentMon 进程还活着、会话没了、stdout 恒 0 行，浮窗永久 N/A。
        /// 这条规则用真值表钉住，不再依赖「看日志里有没有报错」。
        /// </summary>
        /// <summary>
        /// 0.9.8 把「显示延迟」换成「FT 帧时」：C# 字段改名，JSON 键靠 DataMember(Name=...)
        /// 继续用旧的 ShowDisplayLatency。DataContractJsonSerializer 只认 Name、不认字段名，
        /// 所以老配置里的开关能原样接过来 —— 但这条只有真跑一遍才算验证过。
        /// 反过来也要验证：写回去仍然是旧键名，不能让老版本读新文件时丢掉这个开关。
        /// </summary>
        private static void RunSettingsMigrationChecks(Action<string> w)
        {
            w("--- 配置迁移（显示延迟 → FT 帧时，JSON 键沿用旧名）---");
            int pass = 0, fail = 0;

            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));

            Action<string, bool> readCase = (json, expect) =>
            {
                bool got;
                try
                {
                    using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    {
                        var o = (AppSettings)ser.ReadObject(ms);
                        got = o.ShowFrameTime;
                    }
                }
                catch (Exception ex)
                {
                    w("  [失败] " + json + " → 解析异常 " + ex.Message);
                    fail++;
                    return;
                }

                bool ok = got == expect;
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1} → ShowFrameTime={2}（期望 {3}）",
                    ok ? "通过" : "失败", json, got, expect));
            };

            readCase("{\"ShowDisplayLatency\":true}", true);    // 老配置开着 → 帧时开着
            readCase("{\"ShowDisplayLatency\":false}", false);  // 老配置关着 → 帧时关着
            readCase("{}", false);                              // 首启无配置 → 默认关

            // 写回去必须还是旧键名：老版本程序读新配置时，这一格不能凭空消失
            try
            {
                var probe = new AppSettings { ShowFrameTime = true };
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, probe);
                    string text = Encoding.UTF8.GetString(ms.ToArray());
                    bool ok = text.IndexOf("\"ShowDisplayLatency\"", StringComparison.Ordinal) >= 0
                              && text.IndexOf("ShowFrameTime", StringComparison.Ordinal) < 0;
                    if (ok) pass++; else fail++;
                    w(string.Format("  [{0}] 写回仍用旧键名 ShowDisplayLatency（不含 ShowFrameTime）",
                        ok ? "通过" : "失败"));
                }
            }
            catch (Exception ex)
            {
                fail++;
                w("  [失败] 写回异常 " + ex.Message);
            }

            w(string.Format("  配置迁移：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// v1.2.0 新增三组设置的迁移与回环：
        /// ItemOrder（拖动顺序）、NameXxx（自定义显示名）。
        ///
        /// 这三项都是**新增字段**：老配置里根本没有这几个键，而
        /// DataContractJsonSerializer 走的是「不跑构造函数、不跑字段初始化器」这条路，
        /// 缺失的键读回来一律是 null / false —— 顺序是空串、名字是 null，
        /// 只要 OrderedKeys() / DisplayName() 里有一处没兜住，用户升级后浮窗就整块空掉。
        /// 所以这里既验「老配置读进来仍是默认顺序」，也验「改过之后能原样往返」。
        /// </summary>
        private static void RunV12SettingsChecks(Action<string> w)
        {
            w("--- 设置迁移（v1.2.0：顺序 / 显示名）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));

            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return (AppSettings)ser.ReadObject(ms);
            };
            Func<AppSettings, string> write = o =>
            {
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, o);
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            };

            // 1) 老配置（一个键都没有）：顺序必须回落到内置全部项（11 项）、名字必须回落到默认名
            int metricCount = AppSettings.MetricKeys.Length;
            var old = read("{\"ShowFps\":true}");
            var oldKeys = old.OrderedKeys();
            check("老配置 → 顺序仍有 " + metricCount + " 项", oldKeys.Count == metricCount, string.Join(",", oldKeys.ToArray()));
            check("老配置 → 运行时长紧跟时间之后",
                oldKeys.IndexOf("clock") >= 0 && oldKeys.IndexOf("uptime") == oldKeys.IndexOf("clock") + 1,
                string.Join(",", oldKeys.ToArray()));
            check("老配置 → 显示名回落默认",
                old.DisplayName("fps") == "真实帧" && old.DisplayName("low") == "1% Low"
                && old.DisplayName("uptime") == "运行时长" && old.DisplayName("clock") == "当前时间",
                old.DisplayName("fps") + " / " + old.DisplayName("low") + " / " + old.DisplayName("uptime")
                + " / " + old.DisplayName("clock"));

            // 2) 脏数据：白名单外的键要丢掉、重复的要去重、缺的项要补到末尾
            var dirty = read("{\"ItemOrder\":\" Foo,gt, ,gt,cpu\"}");
            var dirtyKeys = dirty.OrderedKeys();
            check("脏顺序 → 过滤+去重+补全", dirtyKeys.Count == metricCount
                && dirtyKeys[0] == "gt" && dirtyKeys[1] == "cpu"
                && dirtyKeys.IndexOf("foo") < 0,
                string.Join(",", dirtyKeys.ToArray()));

            // 3) 往返：改过的顺序与名字写盘再读回来必须一模一样
            var o2 = new AppSettings();
            o2.SetOrder(new[] { "clock", "gt", "fps" });
            o2.SetDisplayName("gt", "显存温度");
            string json = write(o2);
            var back = read(json);
            var backKeys = back.OrderedKeys();
            check("顺序往返一致", backKeys[0] == "clock" && backKeys[1] == "gt" && backKeys[2] == "fps"
                && backKeys.Count == metricCount, string.Join(",", backKeys.ToArray()));
            check("显示名往返一致", back.DisplayName("gt") == "显存温度", back.DisplayName("gt"));

            // 4) 清空自定义名要能回到默认（用户把输入框删空时的路径）
            back.SetDisplayName("gt", "");
            check("清空名字 → 回落默认", back.DisplayName("gt") == "GPU温度", back.DisplayName("gt"));

            w(string.Format("  v1.2.0 设置：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// 「运行时长」显示项（v1.4 起口径 = 按采集目标 PID 读取进程运行时长，任务管理器同口径）：
        /// 格式、按 PID 查询、无效 PID 回落、默认开启、老配置迁移、用户关掉后不被重新打开。
        /// </summary>
        private static void RunUptimeChecks(Action<string> w)
        {
            w("--- 运行时长（v1.4：按 PID 读取进程运行时长，任务管理器口径）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            // 1) 格式：两位时/分/秒；小时不按 24 取模，超 99 小时自然扩位
            check("0 秒 → 00:00:00",
                AppRuntime.FormatUptime(TimeSpan.Zero) == "00:00:00", AppRuntime.FormatUptime(TimeSpan.Zero));
            check("3:25:40 → 03:25:40",
                AppRuntime.FormatUptime(new TimeSpan(3, 25, 40)) == "03:25:40", AppRuntime.FormatUptime(new TimeSpan(3, 25, 40)));
            check("1 天 2 小时 → 26:05:09",
                AppRuntime.FormatUptime(new TimeSpan(26, 5, 9)) == "26:05:09", AppRuntime.FormatUptime(new TimeSpan(26, 5, 9)));
            check("100 小时 → 100:00:00",
                AppRuntime.FormatUptime(TimeSpan.FromHours(100)) == "100:00:00", AppRuntime.FormatUptime(TimeSpan.FromHours(100)));

            // 2) 进程运行时长（按 PID，任务管理器口径）：当前进程必须能读到正时长；
            //    无效 PID / 已退出进程返回 0；读取值与 Process.StartTime 基本一致。
            TimeSpan selfUp;
            bool selfOk = ProcessUptime.TryGetElapsed(System.Diagnostics.Process.GetCurrentProcess().Id, out selfUp);
            TimeSpan procUp = TimeSpan.Zero;
            try { procUp = DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime; } catch (Exception) { }
            check("当前进程运行时长可读且为正", selfOk && selfUp > TimeSpan.Zero, selfOk ? selfUp.ToString() : "读取失败");
            check("与 Process.StartTime 口径一致（误差 ≤ 3 秒）",
                selfOk && Math.Abs((selfUp - procUp).TotalSeconds) <= 3.0,
                selfOk ? (selfUp - procUp).TotalSeconds.ToString("0.0") + " s" : "n/a");
            check("格式化与 时:分:秒 一致",
                selfOk && ProcessUptime.FormatForPid(System.Diagnostics.Process.GetCurrentProcess().Id).Length >= 8,
                ProcessUptime.FormatForPid(System.Diagnostics.Process.GetCurrentProcess().Id));
            TimeSpan badUp;
            check("PID=0 → 读取失败并显示 00:00:00",
                !ProcessUptime.TryGetElapsed(0, out badUp) && ProcessUptime.FormatForPid(0) == "00:00:00",
                ProcessUptime.FormatForPid(0));
            check("不存在的 PID → 读取失败（显示 00:00:00）",
                !ProcessUptime.TryGetElapsed(2147483000, out badUp)
                && ProcessUptime.FormatForPid(2147483000) == "00:00:00",
                ProcessUptime.FormatForPid(2147483000));

            check("负 PID → 读取失败", !ProcessUptime.TryGetElapsed(-5, out badUp), "pid=-5");

            // 4) 默认开启 + 显式关闭后读回保持关闭
            var fresh = new AppSettings();
            check("新用户默认开启", fresh.ShowUptime, "ShowUptime=" + fresh.ShowUptime);

            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return (AppSettings)ser.ReadObject(ms);
            };
            var offAgain = AppSettings.Normalize(read("{\"ShowFps\":true,\"ShowUptime\":false}"));
            check("用户关掉后保存保持关闭", !offAgain.ShowUptime, "ShowUptime=" + offAgain.ShowUptime);

            // 4) 与其它显示项同权：可参与拖动排序白名单、可改显示名
            var s = new AppSettings();
            s.SetOrder(new[] { "uptime", "clock" });
            check("可拖动排序（uptime 排第一且全员在场）",
                s.OrderedKeys()[0] == "uptime" && s.OrderedKeys().Count == AppSettings.MetricKeys.Length
                && s.OrderedKeys().IndexOf("clock") == 1,
                string.Join(",", s.OrderedKeys().ToArray()));
            s.SetDisplayName("uptime", "已运行");
            check("可自定义显示名", s.DisplayName("uptime") == "已运行", s.DisplayName("uptime"));

            w(string.Format("  运行时长：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// v1.3 新增「跟随采集目标窗口」定位：
        /// 真值表（何时贴目标窗口内 / 何时回落到屏幕 / 何时隐藏）+ 默认开启 + 迁移 + 关掉后不被覆盖。
        /// </summary>
        private static void RunFollowTargetChecks(Action<string> w)
        {
            w("--- 跟随采集目标窗口（v1.3：固定在采集目标窗口内）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };
            Action<string, FollowMode, FollowMode> expect = (name, got, want) =>
                check(name, got == want, got + "（期望 " + want + "）");

            // 1) 真值表：Decide(enabled, captureReady, targetPid, fgPid, selfPid, windowFound, minimized,
            //              targetW, targetH, overlayW, overlayH)
            const int self = 100;   // 本程序 PID
            expect("功能关闭 → 回落屏幕定位",
                FollowTarget.Decide(false, true, 200, 200, self, true, false, 1920, 1080, 800, 30), FollowMode.Screen);
            expect("未开帧数/未提权/采集失败 → 回落屏幕定位",
                FollowTarget.Decide(true, false, 200, 200, self, true, false, 1920, 1080, 800, 30), FollowMode.Screen);
            expect("没有目标 PID → 回落屏幕定位",
                FollowTarget.Decide(true, true, 0, 200, self, true, false, 1920, 1080, 800, 30), FollowMode.Screen);
            expect("目标在前台且够大 → 目标窗口内",
                FollowTarget.Decide(true, true, 200, 200, self, true, false, 1920, 1080, 800, 30), FollowMode.Target);
            expect("本程序窗口在前台（设置面板）→ 仍按目标窗口",
                FollowTarget.Decide(true, true, 200, self, self, true, false, 1920, 1080, 800, 30), FollowMode.Target);
            expect("前台是别的程序（目标被遮挡/切走）→ 隐藏",
                FollowTarget.Decide(true, true, 200, 300, self, true, false, 1920, 1080, 800, 30), FollowMode.Hidden);
            expect("目标窗口找不到 → 隐藏",
                FollowTarget.Decide(true, true, 200, 200, self, false, false, 0, 0, 800, 30), FollowMode.Hidden);
            expect("目标最小化 → 隐藏",
                FollowTarget.Decide(true, true, 200, 200, self, true, true, 1920, 1080, 800, 30), FollowMode.Hidden);
            expect("目标窗口太窄装不下浮窗 → 隐藏",
                FollowTarget.Decide(true, true, 200, 200, self, true, false, 799, 1080, 800, 30), FollowMode.Hidden);
            expect("目标窗口太矮装不下浮窗 → 隐藏",
                FollowTarget.Decide(true, true, 200, 200, self, true, false, 1920, 29, 800, 30), FollowMode.Hidden);
            expect("目标窗口刚好放得下 → 目标窗口内",
                FollowTarget.Decide(true, true, 200, 200, self, true, false, 800, 30, 800, 30), FollowMode.Target);

            // 2) 默认开启 + 显式关闭后读回保持关闭
            var fresh = new AppSettings();
            check("新用户默认开启", fresh.FollowTargetWindow, "FollowTargetWindow=" + fresh.FollowTargetWindow);

            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return (AppSettings)ser.ReadObject(ms);
            };
            var offAgain = AppSettings.Normalize(read("{\"ShowFps\":true,\"FollowTargetWindow\":false}"));
            check("用户关掉后保存保持关闭", !offAgain.FollowTargetWindow, "FollowTargetWindow=" + offAgain.FollowTargetWindow);

            w(string.Format("  跟随采集目标：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// v1.3：浮窗「时间」项改为带前缀（默认「时」）、可改名，且显示格式统一为 时:分:秒。
        /// </summary>
        private static void RunClockChecks(Action<string> w)
        {
            w("--- 时间前缀与改名（v1.3：默认前缀 + 时:分:秒；v2.4.5 起默认「时间」）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            // 1) 默认前缀「时间」
            var s = new AppSettings();
            check("默认前缀为「当前时间」", s.DisplayName("clock") == "当前时间" && AppSettings.DefaultMetricName("clock") == "当前时间",
                s.DisplayName("clock"));

            // 2) 老配置（无 NameClock 字段）→ 默认「时」；已有自定义名 → 保留
            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return (AppSettings)ser.ReadObject(ms);
            };
            Func<AppSettings, string> write = o =>
            {
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, o);
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            };
            var old = read("{\"ShowClock\":true}");
            check("老配置回落默认前缀「当前时间」", old.DisplayName("clock") == "当前时间", old.DisplayName("clock"));
            var named = read("{\"NameClock\":\"TIME\"}");
            check("自定义时间前缀保留", named.DisplayName("clock") == "TIME", named.DisplayName("clock"));

            // 3) 改名 → 写盘读回一致 → 清空回落「时」
            var m = new AppSettings();
            m.SetDisplayName("clock", "现在");
            var back = read(write(m));
            check("时间改名为「现在」并往返一致", m.DisplayName("clock") == "现在" && back.DisplayName("clock") == "现在",
                back.DisplayName("clock"));
            m.SetDisplayName("clock", "");
            check("清空时间前缀回落默认「当前时间」", m.DisplayName("clock") == "当前时间", m.DisplayName("clock"));

            // 4) 显示格式统一 时:分:秒（含补零）
            DateTime t1 = new DateTime(2026, 12, 17, 21, 47, 5);
            check("时钟格式 21:47:05 → 21:47:05", MonitorHost.FormatClock(t1) == "21:47:05", MonitorHost.FormatClock(t1));
            DateTime t2 = new DateTime(2026, 1, 2, 1, 2, 3);
            check("时钟格式 01:02:03 补零", MonitorHost.FormatClock(t2) == "01:02:03", MonitorHost.FormatClock(t2));

            w(string.Format("  时间前缀与格式：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// v1.3 进程白名单：只有名单内程序才采集/显示（用户确认的规则：
        /// 默认开启；按进程名匹配（game 与 game.exe 等价、忽略大小写）；空白名单 = 全部不采集不显示）。
        /// </summary>
        private static void RunWhitelistChecks(Action<string> w)
        {
            w("--- 进程白名单（v1.3：仅名单内程序采集并显示）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            // 1) 匹配规则真值表：IsAllowed(enabled, list, processName)
            check("功能关闭 → 全部放行", ProcessWhitelist.IsAllowed(false, "", "anything"), "enabled=false");
            check("开启 + 空白名单 → 拒绝", !ProcessWhitelist.IsAllowed(true, "", "game"), "空名单");
            check("开启 + 只有分隔符 → 拒绝", !ProcessWhitelist.IsAllowed(true, " , ; ，；  ", "game"), "空名单");
            check("开启 + 名单命中（带 .exe）", ProcessWhitelist.IsAllowed(true, "game.exe, msedge.exe", "game"), "game.exe → game");
            check("开启 + 名单命中（大小写 / 后缀等价）", ProcessWhitelist.IsAllowed(true, "GAME", "game.exe"), "GAME → game.exe");
            check("开启 + 名单命中（不带后缀）", ProcessWhitelist.IsAllowed(true, "game", "Game.EXE"), "game → Game.EXE");
            check("开启 + 不在名单 → 拒绝", !ProcessWhitelist.IsAllowed(true, "game.exe, msedge.exe", "chrome"), "chrome");
            check("中文分隔符也能拆", ProcessWhitelist.Parse("game.exe；msedge.exe，foo、bar").Length == 4,
                ProcessWhitelist.Parse("game.exe；msedge.exe，foo、bar").Length.ToString());
            check("去重", ProcessWhitelist.Parse("game.exe, GAME, game").Length == 1,
                ProcessWhitelist.Parse("game.exe, GAME, game").Length.ToString());

            // 2) 白名单恒开（没有关闭入口）+ 桌面监控默认关闭
            var fresh = new AppSettings();
            check("新用户空白名单默认不放行任何程序", !fresh.AllowsProcess("game"),
                "AllowsProcess(game)=" + fresh.AllowsProcess("game"));

            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return (AppSettings)ser.ReadObject(ms);
            };
            check("白名单恒开（旧配置 WhitelistEnabled=false 不再放行）",
                !AppSettings.Normalize(read("{\"ShowFps\":true,\"WhitelistEnabled\":false}")).AllowsProcess("game"), "");
            check("桌面监控默认关闭", !fresh.DesktopMonitorEnabled, "DesktopMonitorEnabled=" + fresh.DesktopMonitorEnabled);
            var monitorOn = AppSettings.Normalize(read("{\"ShowFps\":true,\"DesktopMonitorEnabled\":true}"));
            check("桌面监控开启后读回保持开启", monitorOn.DesktopMonitorEnabled, "DesktopMonitorEnabled=" + monitorOn.DesktopMonitorEnabled);

            // 3) 名单写回/判定：加入名单后放行，其它程序仍拒
            var s = new AppSettings();
            s.WhitelistProcesses = "game.exe, msedge";
            check("加入名单后放行（game）", s.AllowsProcess("game"), "game");
            check("加入名单后放行（MSEDGE.EXE）", s.AllowsProcess("MSEDGE.EXE"), "MSEDGE.EXE");
            check("名单外程序仍拒绝", !s.AllowsProcess("notepad"), "notepad");

            // 4) 白名单管理：首字母正序、去重添加、单项删除
            string sorted = ProcessWhitelist.Join(ProcessWhitelist.Parse("zeta.exe, Alpha, mid; beta"));
            check("名单按首字母正序整理", sorted == "alpha, beta, mid, zeta", sorted);
            check("Sorted 同样正序", string.Join(",", ProcessWhitelist.Sorted("zeta, alpha, Mid")) == "alpha,mid,zeta",
                string.Join(",", ProcessWhitelist.Sorted("zeta, alpha, Mid")));
            string merged = ProcessWhitelist.Merge("zeta.exe, alpha", new[] { "msedge.exe", "ALPHA", "beta" });
            check("快捷添加：去重 + 归一并排序", merged == "alpha, beta, msedge, zeta", merged);
            string removed = ProcessWhitelist.Remove("zeta.exe, alpha, msedge", "MSEDGE.EXE");
            check("管理删除：按归一化名移除并保持正序", removed == "alpha, zeta", removed);
            check("删除不存在的项不变", ProcessWhitelist.Remove("alpha, zeta", "nope") == "alpha, zeta",
                ProcessWhitelist.Remove("alpha, zeta", "nope"));
            check("展示名带 .exe", ProcessWhitelist.DisplayName("MSEDGE.exe") == "msedge.exe",
                ProcessWhitelist.DisplayName("MSEDGE.exe"));

            // 4b) 白名单快捷键的切换语义：在名单内则移出，不在则加入
            bool togRemoved;
            string tog1 = ProcessWhitelist.Toggle("alpha, zeta", "zeta.exe", out togRemoved);
            check("快捷键切换：已在名单 → 移出", togRemoved && tog1 == "alpha", tog1);
            string tog2 = ProcessWhitelist.Toggle(tog1, "Beta", out togRemoved);
            check("快捷键切换：不在名单 → 加入并正序", !togRemoved && tog2 == "alpha, beta", tog2);

            // 5) 快捷添加的候选列表：运行程序枚举结果必须唯一且按首字母正序
            var running = RunningApps.Enumerate();
            bool runSorted = true;
            for (int i = 1; i < running.Count; i++)
                if (string.Compare(running[i - 1].Key, running[i].Key, StringComparison.OrdinalIgnoreCase) > 0)
                    runSorted = false;
            bool runUnique = true;
            for (int i = 1; i < running.Count; i++)
                if (string.Equals(running[i - 1].Key, running[i].Key, StringComparison.OrdinalIgnoreCase))
                    runUnique = false;
            check("候选程序列表：唯一且首字母正序", runSorted && runUnique,
                "共 " + running.Count + " 个");
            var procs = RunningApps.EnumerateProcesses();
            bool procsOk = true;
            for (int i = 0; i < procs.Count; i++)
                if (procs[i].Pid <= 0 || procs[i].Key.Length == 0) procsOk = false;
            for (int i = 1; i < procs.Count; i++)
                if (procs[i - 1].Pid == procs[i].Pid) procsOk = false;
            check("多目标进程列表：PID 有效、按 PID 去重", procsOk, "共 " + procs.Count + " 个进程");

            w(string.Format("  进程白名单：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// v2.1 固定三档位置与升级归档：
        /// 浮窗只保留 0 左上 / 1 中上 / 2 右上三档固定位置（纵向贴顶），拖动与自定义位置取消；
        /// 旧配置里的自定义位置保留待归档信息，首次定位时按最近档位归档（平手/默认右上）。
        /// </summary>
        private static void RunPositionAnchorChecks(Action<string> w)
        {
            w("--- 固定位置三档与旧自定义位置归档（v2.1）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return (AppSettings)ser.ReadObject(ms);
            };
            Func<AppSettings, string> write = o =>
            {
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, o);
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            };

            var fresh = new AppSettings();
            check("新配置默认右上档、无旧偏移",
                fresh.HAlign == 2 && fresh.CenterOffsetX == 0 && fresh.SchemaVersion == 1,
                "HAlign=" + fresh.HAlign + " SchemaVersion=" + fresh.SchemaVersion);
            check("锁定位置 / 鼠标穿透字段已从配置移除",
                typeof(AppSettings).GetField("LockPosition") == null
                && typeof(AppSettings).GetField("ClickThrough") == null,
                "反射检查字段存在性");

            var oldDefault = read("{\"ShowFps\":true}");
            check("老配置零偏移 → 右上档", oldDefault.HAlign == 2 && !oldDefault.CenterOffsetPending,
                "HAlign=" + oldDefault.HAlign + " pending=" + oldDefault.CenterOffsetPending);

            var oldCustom = read("{\"ShowFps\":true,\"OffsetX\":-611,\"OffsetY\":0}");
            check("旧配置非零偏移 → 待归档（带旧 OffsetX 换算标记）",
                oldCustom.HAlign == -1 && oldCustom.CenterOffsetPending,
                "HAlign=" + oldCustom.HAlign + " pending=" + oldCustom.CenterOffsetPending);

            var v202 = read("{\"ShowFps\":true,\"SchemaVersion\":4,\"HAlign\":-1,\"CenterOffsetX\":-123.5}");
            check("v2.0 自定义中心偏移读入保留待归档",
                v202.HAlign == -1 && Math.Abs(v202.CenterOffsetX + 123.5) < 0.001,
                "HAlign=" + v202.HAlign + " CX=" + v202.CenterOffsetX);

            var normFixed = AppSettings.Normalize(read("{\"ShowFps\":true,\"HAlign\":1,\"OffsetX\":-611,\"OffsetY\":20}"));
            check("归一化：三档配置清历史偏移、版本为 1",
                normFixed.SchemaVersion == 1 && normFixed.HAlign == 1 && normFixed.OffsetX == 0 && normFixed.OffsetY == 0,
                "Schema=" + normFixed.SchemaVersion + " HAlign=" + normFixed.HAlign + " OX=" + normFixed.OffsetX);

            var normCustom = AppSettings.Normalize(read("{\"ShowFps\":true,\"HAlign\":-1,\"CenterOffsetX\":-123.5}"));
            check("归一化：自定义位置保留待归档信息",
                normCustom.SchemaVersion == 1 && normCustom.HAlign == -1 && Math.Abs(normCustom.CenterOffsetX + 123.5) < 0.001,
                "Schema=" + normCustom.SchemaVersion + " HAlign=" + normCustom.HAlign + " CX=" + normCustom.CenterOffsetX);

            var c1 = read(write(new AppSettings { HAlign = 1 }));
            check("中上档写入读回保留", c1.HAlign == 1, "HAlign=" + c1.HAlign);

            var c0 = read(write(new AppSettings { HAlign = 0 }));
            check("左上档写入读回保留", c0.HAlign == 0, "HAlign=" + c0.HAlign);

            var badAlign = read("{\"HAlign\":9}");
            check("越界档位读入归为待归档", badAlign.HAlign == -1, "HAlign=" + badAlign.HAlign);

            // 归档算法真值表：锚点 0..1920 DIP、浮窗宽 400、边距 8
            // 三档中心偏移：左上 -752 / 中上 0 / 右上 +752
            check("固定档左边界（左上/中上/右上）",
                Math.Abs(PositionPolicy.LeftFor(0, 0, 1920, 400, 8) - 8) < 0.001
                && Math.Abs(PositionPolicy.LeftFor(1, 0, 1920, 400, 8) - 760) < 0.001
                && Math.Abs(PositionPolicy.LeftFor(2, 0, 1920, 400, 8) - 1512) < 0.001,
                "8 / 760 / 1512");
            check("旧位置靠左(-700) → 左上档", PositionPolicy.NearestFixedAlign(-700, 0, 1920, 400, 8) == 0, "");
            check("旧位置居中(-120) → 中上档", PositionPolicy.NearestFixedAlign(-120, 0, 1920, 400, 8) == 1, "");
            check("旧位置靠右(700) → 右上档", PositionPolicy.NearestFixedAlign(700, 0, 1920, 400, 8) == 2, "");
            check("旧位置超出右缘 → 右上档（默认）", PositionPolicy.NearestFixedAlign(9999, 0, 1920, 400, 8) == 2, "");
            check("旧位置超出左缘 → 左上档", PositionPolicy.NearestFixedAlign(-9999, 0, 1920, 400, 8) == 0, "");

            double legacy = PositionPolicy.LegacyCenterOffset(0, true, 0, 1000, 400, 0, 1920, 8);
            check("旧 OffsetX 换算中心偏移（1000 全宽 / 偏移 0）",
                Math.Abs(legacy - 452) < 0.01, legacy.ToString("0.0"));
            check("换算结果归档到右上档", PositionPolicy.NearestFixedAlign(legacy, 0, 1920, 400, 8) == 2, "");

            check("非法档位夹紧为默认右上档",
                PositionPolicy.ClampAlign(-1) == 2 && PositionPolicy.ClampAlign(9) == 2 && PositionPolicy.ClampAlign(1) == 1,
                "-1→2 / 9→2 / 1→1");
            int narrow = PositionPolicy.NearestFixedAlign(0, 0, 300, 400, 8);
            check("浮窗宽于锚点时仍返回合法档位", narrow >= 0 && narrow <= 2, narrow.ToString());

            w(string.Format("  固定位置三档与归档：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// v1.4 多目标采集：两个白名单进程同时出帧时，引擎同时保留它们的队列；
        /// 主显示目标切到谁，Snapshot 就返回谁的成绩（不需要重新喂数据）。
        /// </summary>
        private static void RunMultiTargetEngineChecks(Action<string> w)
        {
            w("--- 多目标采集（v1.4：多个白名单窗口同时采集）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            var engine = new PresentMonEngine("__none__");
            engine.FeedLine("Application,ProcessID,SwapChainAddress,Runtime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,msInPresentAPI,msBetweenPresents,msUntilRenderComplete,msUntilDisplayed,msBetweenDisplayChange,msUntilNextPresent,TimeInSeconds");
            // 进程 111：60fps；进程 222：30fps，各喂 10 秒
            for (int i = 0; i < 600; i++)
                engine.FeedLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "game.exe,111,0x0000000000001111,Other,0,0,0,Hardware: Legacy Flip,0.4,16.666667,1.0,8.0,16.666667,0.1,{0:0.000000}", i / 60.0));
            for (int i = 0; i < 300; i++)
                engine.FeedLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "other.exe,222,0x0000000000002222,Other,0,0,0,Hardware: Legacy Flip,0.4,33.333333,1.0,8.0,33.333333,0.1,{0:0.000000}", i / 30.0));

            engine.SetTargets(new[]
            {
                new CaptureTarget { Pid = 111, Name = "game" },
                new CaptureTarget { Pid = 222, Name = "other" }
            });
            check("设置两个采集目标", engine.TargetCount == 2 && engine.TargetPid == 111,
                "count=" + engine.TargetCount + " pid=" + engine.TargetPid);

            var a = engine.Snapshot();
            check("主目标 60fps 进程有数",
                mathNear(a.Fps, 60.0, 1.5) && a.TargetProcess == "game",
                "fps=" + a.Fps.ToString("0.00") + " target=" + a.TargetProcess);

            // 切主目标（等同前台换到另一个白名单窗口）：数据仍在同一批队列里
            engine.SetTargets(new[]
            {
                new CaptureTarget { Pid = 222, Name = "other" },
                new CaptureTarget { Pid = 111, Name = "game" }
            });
            var b = engine.Snapshot();
            check("切换主目标到 30fps 进程，同时采集不丢数据",
                mathNear(b.Fps, 30.0, 1.5) && b.TargetProcess == "other",
                "fps=" + b.Fps.ToString("0.00") + " target=" + b.TargetProcess);

            // 切回原主目标仍能出数（队列被多目标保护，没被清理）
            engine.SweepQueues();
            engine.SetTargets(new[]
            {
                new CaptureTarget { Pid = 111, Name = "game" },
                new CaptureTarget { Pid = 222, Name = "other" }
            });
            var c = engine.Snapshot();
            check("切回原目标仍可出数（队列未被清理）",
                mathNear(c.Fps, 60.0, 1.5) && c.TargetProcess == "game",
                "fps=" + c.Fps.ToString("0.00") + " target=" + c.TargetProcess);

            w(string.Format("  多目标采集：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        private static bool mathNear(double a, double b, double tol)
        {
            return Math.Abs(a - b) <= tol;
        }

        private static void RunEtwKeepChecks(Action<string> w)
        {
            int pass = 0, fail = 0;
            Action<string, string, string> check = (name, actual, expect) =>
            {
                bool ok = actual == expect;
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}", ok ? "通过" : "失败", name));
                if (!ok) w("        实际: [" + actual + "]  期望: [" + expect + "]");
            };

            string J(List<string> xs) { return string.Join(",", xs.ToArray()); }

            var list = new List<string>
            {
                "",
                "数据收集器集                   类型                          状态",
                "-------------------------------------------------------------------------------",
                "HUDNote_aaaa               跟踪                          正在运行",
                "HUDNote_bbbb               跟踪                          正在运行",
                "HUDNoteCols_cccc           跟踪                          正在运行",
                "NT Kernel Logger               跟踪                          正在运行",
                "EventLog-Application           跟踪                          正在运行",
                "",
            };

            check("保留正在用的 aaaa → 只停 bbbb / Cols_cccc",
                J(EtwCleaner.PickResiduals(list, "HUDNote_aaaa")),
                "HUDNote_bbbb,HUDNoteCols_cccc");
            check("没有登记当前会话 → 三条全停",
                J(EtwCleaner.PickResiduals(list, "")),
                "HUDNote_aaaa,HUDNote_bbbb,HUDNoteCols_cccc");
            check("保留名大小写不敏感",
                J(EtwCleaner.PickResiduals(list, "hudnote_BBBB")),
                "HUDNote_aaaa,HUDNoteCols_cccc");
            check("探针会话正在用时也不停",
                J(EtwCleaner.PickResiduals(list, "HUDNoteCols_cccc")),
                "HUDNote_aaaa,HUDNote_bbbb");
            check("非本程序会话一律不动（NT Kernel Logger / EventLog）",
                J(EtwCleaner.PickResiduals(new List<string> { "NT Kernel Logger 跟踪 正在运行", "EventLog-Application 跟踪 正在运行" }, "")),
                "");
            check("空输入不抛异常", J(EtwCleaner.PickResiduals(null, "")), "");

            w(string.Format("  ETW 会话清理：通过 {0} 项，失败 {1} 项", pass, fail));
        }

        /// <summary>
        /// 采集自恢复的真值表。
        ///
        /// 这套判定的两条边界靠人眼是看不出来的：
        ///   · 刚起来的采集不能算故障（否则每次启动都先被自己拆一遍）；
        ///   · 桌面静止时「没有新帧」也不能算故障（否则看静态网页会反复重建会话）。
        /// 所以规则抽成纯函数，这里按秒级时间点逐条钉住。
        /// </summary>
        private static void RunFramesHealthChecks(Action<string> w)
        {
            int pass = 0, fail = 0;
            Action<string, string, string> check = (name, actual, expect) =>
            {
                bool ok = actual == expect;
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}", ok ? "通过" : "失败", name));
                if (!ok) w("        实际: [" + actual + "]  期望: [" + expect + "]");
            };

            // 参数顺序：lines, uptime, idle, hadFrames, fails
            check("刚起来、还没有输出 → 启动中（不重建）",
                MonitorHost.DecideFramesHealth(0, 3, 3, false, 0), "starting");
            check("超过宽限期仍 0 行 → 会话没建起来",
                MonitorHost.DecideFramesHealth(0, 10, 10, false, 0), "starved");
            check("0 行且已连续失败 3 次 → 交给手动恢复",
                MonitorHost.DecideFramesHealth(0, 60, 60, false, 3), "exhausted");
            check("有输出且刚有新行 → 正常",
                MonitorHost.DecideFramesHealth(120, 60, 1, true, 0), "ok");
            check("出过帧、30 秒没新行 → 停摆（重建）",
                MonitorHost.DecideFramesHealth(120, 60, 31, true, 0), "stalled");
            check("没出过帧、30 秒没新行 → 桌面静止，不重建",
                MonitorHost.DecideFramesHealth(1, 60, 31, false, 0), "ok");
            check("停摆且已失败 3 次 → 交给手动恢复",
                MonitorHost.DecideFramesHealth(120, 60, 40, true, 3), "exhausted");

            check("失败 0 次：立刻重试", MonitorHost.RecoverBackoffSeconds(0).ToString(), "0");
            check("失败 1 次：等 8 秒", MonitorHost.RecoverBackoffSeconds(1).ToString(), "8");
            check("失败 2 次：等 16 秒", MonitorHost.RecoverBackoffSeconds(2).ToString(), "16");
            check("失败 3 次：等 32 秒", MonitorHost.RecoverBackoffSeconds(3).ToString(), "32");
            check("失败 4 次及以上：封顶 60 秒", MonitorHost.RecoverBackoffSeconds(9).ToString(), "60");

            w(string.Format("  采集自恢复：通过 {0} 项，失败 {1} 项", pass, fail));
        }

        /// <summary>
        /// v2.4.0：四分组（帧数 / CPU / GPU / 其他）固定归属、组名可改、逐项隐藏名称、
        /// CPU/GPU 功耗显示项（默认关、老配置保持关）。纯配置逻辑 + 探针可用性实测。
        /// </summary>
        private static void RunGroupPowerChecks(Action<string> w)
        {
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            var fresh = new AppSettings();
            check("新显示项「CPU 功耗 / GPU 功耗」默认关闭",
                !fresh.ShowCpuPower && !fresh.ShowGpuPower, "");
            check("MetricKeys 末尾追加 cpup / gpup",
                AppSettings.MetricKeys.Length == 14
                && AppSettings.MetricKeys[12] == "cpup" && AppSettings.MetricKeys[13] == "gpup", "");

            // 1) 分组归属：每个 key 恰属一组，四组默认成员固定
            int mapped = 0;
            bool groupOk = true;
            var seen = new System.Collections.Generic.HashSet<string>();
            foreach (string k in AppSettings.MetricKeys)
            {
                string g = AppSettings.GroupOf(k);
                if (Array.IndexOf(AppSettings.GroupKeys, g) < 0 || !seen.Add(k)) groupOk = false;
                else mapped++;
            }
            foreach (string g in AppSettings.GroupKeys)
            {
                foreach (string k in AppSettings.DefaultGroupMetricOrder(g))
                    if (AppSettings.GroupOf(k) != g || Array.IndexOf(AppSettings.MetricKeys, k) < 0) groupOk = false;
            }
            check("每个显示项恰属一个固定分组（4 组 / 14 项）",
                groupOk && mapped == AppSettings.MetricKeys.Length
                && AppSettings.DefaultGroupMetricOrder("fps").Length == 4
                && AppSettings.DefaultGroupMetricOrder("cpu").Length == 4
                && AppSettings.DefaultGroupMetricOrder("gpu").Length == 4
                && AppSettings.DefaultGroupMetricOrder("other").Length == 2, "");

            check("默认组名：帧数 / CPU / GPU / 其他",
                fresh.GroupDisplayName("fps") == "帧数" && fresh.GroupDisplayName("cpu") == "CPU"
                && fresh.GroupDisplayName("gpu") == "GPU" && fresh.GroupDisplayName("other") == "其他", "");

            fresh.SetGroupName("cpu", "处理器");
            bool grpRenamed = fresh.GroupDisplayName("cpu") == "处理器";
            fresh.SetGroupName("cpu", "");
            check("分组可改名，清空回落默认",
                grpRenamed && fresh.GroupDisplayName("cpu") == "CPU", "");

            // 2) 组内默认顺序 & 自定义顺序
            var og = fresh.OrderedKeysInGroup("gpu");
            bool gpuDef = og.Count == 4 && og[0] == "gpu" && og[1] == "vram" && og[2] == "gt" && og[3] == "gpup";
            var ocpu = fresh.OrderedKeysInGroup("cpu");
            var oother = fresh.OrderedKeysInGroup("other");
            bool memMoved = AppSettings.GroupOf("mem") == "cpu"
                            && ocpu.Count == 4 && ocpu[0] == "cpu" && ocpu[1] == "mem" && ocpu[2] == "ct" && ocpu[3] == "cpup"
                            && oother.Count == 2 && oother[0] == "clock" && oother[1] == "uptime";
            check("v2.4.5 内存移入 CPU 组（CPU/内存/CT/CPU功耗），其他组只剩 时间/运行时长",
                memMoved, string.Join(",", ocpu.ToArray()) + " | " + string.Join(",", oother.ToArray()));
            fresh.SetOrder(new[] { "low", "fps", "gt", "vram" });
            var ofps = fresh.OrderedKeysInGroup("fps");
            var ogpus = fresh.OrderedKeysInGroup("gpu");
            check("组内默认顺序（GPU：GPU/显存/GT/功耗）", gpuDef, string.Join(",", og.ToArray()));
            check("ItemOrder 决定组内相对顺序，缺项补末尾",
                ofps.Count == 4 && ofps[0] == "low" && ofps[1] == "fps" && ofps[2] == "ft" && ofps[3] == "gen"
                && ogpus[0] == "gt" && ogpus[1] == "vram" && ogpus[2] == "gpu" && ogpus[3] == "gpup", "");

            // 2.5) v2.4.5 默认名称全部统一
            bool namesOk = fresh.DisplayName("fps") == "真实帧" && fresh.DisplayName("gen") == "FPS"
                && fresh.DisplayName("low") == "1% Low" && fresh.DisplayName("ft") == "帧时"
                && fresh.DisplayName("cpu") == "CPU使用率" && fresh.DisplayName("mem") == "内存使用率"
                && fresh.DisplayName("ct") == "CPU温度" && fresh.DisplayName("cpup") == "CPU功耗"
                && fresh.DisplayName("gpu") == "GPU使用率" && fresh.DisplayName("vram") == "显存使用率"
                && fresh.DisplayName("gt") == "GPU温度" && fresh.DisplayName("gpup") == "GPU功耗"
                && fresh.DisplayName("clock") == "当前时间" && fresh.DisplayName("uptime") == "运行时长";
            check("v2.4.5 默认名称（真实帧/FPS/使用率/温度/功耗）", namesOk, fresh.DisplayName("fps") + " / " + fresh.DisplayName("gen"));

            // 3) 逐项隐藏名称
            var hl = new AppSettings();
            bool hideDef = !hl.IsLabelHidden("ct") && !hl.IsLabelHidden("fps");
            hl.SetLabelHidden("ct", true);
            hl.SetLabelHidden("cpu", true);
            hl.SetLabelHidden("ct", true);         // 重复不叠加
            hl.SetLabelHidden("bogus", true);      // 未知 key 丢弃
            bool hideSet = hl.IsLabelHidden("ct") && hl.IsLabelHidden("cpu") && !hl.IsLabelHidden("fps")
                           && hl.HideLabels == "ct,cpu";
            hl.SetLabelHidden("ct", false);
            bool hideClear = !hl.IsLabelHidden("ct") && hl.IsLabelHidden("cpu") && hl.HideLabels == "cpu";
            check("逐项隐藏名称：默认全显示 / 开关独立 / 去重与白名单", hideDef && hideSet && hideClear,
                "[" + hl.HideLabels + "]");

            // 3.5) 分组名逐组隐藏（v2.4.5）
            var gh = new AppSettings();
            bool ghDef = !gh.IsGroupLabelHidden("cpu") && !gh.IsGroupLabelHidden("gpu");
            gh.SetGroupLabelHidden("cpu", true);
            gh.SetGroupLabelHidden("gpu", true);
            gh.SetGroupLabelHidden("cpu", true);       // 重复不叠加
            gh.SetGroupLabelHidden("bogus", true);     // 未知组丢弃
            bool ghSet = gh.IsGroupLabelHidden("cpu") && gh.IsGroupLabelHidden("gpu") && !gh.IsGroupLabelHidden("fps")
                         && gh.HideGroupLabels == "cpu,gpu";
            gh.SetGroupLabelHidden("cpu", false);
            bool ghClear = !gh.IsGroupLabelHidden("cpu") && gh.IsGroupLabelHidden("gpu") && gh.HideGroupLabels == "gpu";
            check("分组名隐藏：默认全显示 / 逐组独立 / 去重与白名单", ghDef && ghSet && ghClear,
                "[" + gh.HideGroupLabels + "]");

            // 4) JSON 往返 & 缺省字段读入
            var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(AppSettings));
            Func<string, AppSettings> read = text =>
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(text)))
                    return AppSettings.Normalize((AppSettings)ser.ReadObject(ms));
            };
            Func<AppSettings, string> write = o =>
            {
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, o);
                    return Encoding.UTF8.GetString(ms.ToArray());
                }
            };
            var o2 = new AppSettings { ShowCpuPower = true, ShowGpuPower = true };
            o2.SetGroupName("gpu", "显卡");
            o2.SetLabelHidden("gt", true);
            o2.SetGroupLabelHidden("other", true);
            var back = read(write(o2));
            check("功耗开关 / 组名 / 隐藏名称 / 隐藏组名 JSON 往返一致",
                back.ShowCpuPower && back.ShowGpuPower
                && back.GroupDisplayName("gpu") == "显卡" && back.IsLabelHidden("gt") && !back.IsLabelHidden("fps")
                && back.IsGroupLabelHidden("other") && !back.IsGroupLabelHidden("cpu")
                && back.SchemaVersion == 1, "");

            var old5 = read("{\"ShowFps\":true}");
            check("缺省字段读入：功耗默认关、组名默认、标签/组名全显示、SchemaVersion=1",
                !old5.ShowCpuPower && !old5.ShowGpuPower
                && old5.GroupDisplayName("fps") == "帧数" && old5.GroupDisplayName("cpu") == "CPU"
                && old5.GroupDisplayName("gpu") == "GPU" && old5.GroupDisplayName("other") == "其他"
                && !old5.IsLabelHidden("ct") && !old5.IsLabelHidden("cpu")
                && !old5.IsGroupLabelHidden("cpu") && !old5.IsGroupLabelHidden("gpu")
                && old5.SchemaVersion == 1, "v=" + old5.SchemaVersion);
            var oldOff = read("{\"ShowFps\":true,\"ShowCpuPower\":false,\"ShowGpuPower\":false}");
            check("用户关掉功耗后保存保持关闭",
                !oldOff.ShowCpuPower && !oldOff.ShowGpuPower, "");

            // 5) 探针可用性（读不到不算失败，记录原因；读到则校验量程）
            var nv = new NvmlProbe();
            bool nvInit = nv.EnsureInit();
            double gpW = 0;
            string gpWhy = "";
            bool gpOk = nvInit && nv.TryReadPower(out gpW, out gpWhy);
            w(string.Format("  GPU 功耗探针: NVML={0}  PowerAvailable={1}  读取={2}",
                nvInit ? "就绪" : "不可用", nv.PowerAvailable,
                gpOk ? string.Format("{0:0.0} W", gpW) : ("未读到（" + (gpWhy.Length > 0 ? gpWhy : nv.Status) + "）")));
            check("GPU 功耗（N 卡）：读到则量程合理", !gpOk || (gpW >= 0 && gpW <= 1200), "");
            nv.Dispose();

            var cp = new CpuPowerProbe();
            bool cpProbe = cp.Probe();
            double cpW = 0;
            string cpWhy = "";
            bool cpOk = false;
            if (cpProbe)
            {
                Thread.Sleep(350);
                cpOk = cp.TryRead(out cpW, out cpWhy);
            }
            string cpState = cp.State;
            w(string.Format("  CPU 功耗探针: 状态={0}  就绪={1}  读取={2}{3}",
                cpState.Length > 0 ? cpState : "(未探测)", cpProbe,
                cpOk ? string.Format("{0:0.0} W", cpW) : "未读到",
                cpWhy.Length > 0 ? "（" + cpWhy + "）" : ""));
            bool knownState = cpState == "ready" || cpState == "unsupported" || cpState == "not_installed"
                              || cpState == "no_access" || cpState == "module_missing"
                              || cpState == "module_failed" || cpState == "read_failed";
            check("CPU 功耗（RAPL）：状态可解释、读到则量程合理",
                knownState && (!cpOk || (cpW > 0 && cpW <= 1000)), cpState);
            cp.Dispose();

            w(string.Format("  分组/功耗：通过 {0} 项，失败 {1} 项", pass, fail));
        }

        /// <summary>
        /// v3.0.0 会话账本：按天拆分 / 采样加权均值 / 短会话过滤 / 休眠间隔 / 心跳与崩溃恢复 / JSON 往返。
        /// 全部读写指向 %TEMP% 临时目录，绝不碰用户真实 usage.json。
        /// </summary>
        private static void RunUsageChecks(Action<string> w)
        {
            w("--- 使用记录账本（v3.0.0）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            // 1) 按本地日期拆分：同一天 / 跨零点 / 跨多天
            var same = new UsageSession
            {
                StartLocal = "2026-12-23 20:00:00", EndLocal = "2026-12-23 21:00:00", DurationSec = 3600
            };
            var ps = UsageTime.SplitByLocalDay(same);
            check("同一天 → 1 段 3600s",
                ps.Count == 1 && ps[0].Key == new DateTime(2026, 12, 23) && Math.Abs(ps[0].Value - 3600) < 0.01,
                ps.Count == 1 ? ps[0].Value.ToString("0.0") : ps.Count + " 段");

            var cross = new UsageSession
            {
                StartLocal = "2026-12-23 23:30:00", EndLocal = "2026-12-24 00:30:00", DurationSec = 3600
            };
            ps = UsageTime.SplitByLocalDay(cross);
            check("跨零点 → 23 日 1800s + 24 日 1800s",
                ps.Count == 2 && ps[0].Key == new DateTime(2026, 12, 23) && Math.Abs(ps[0].Value - 1800) < 0.01
                && ps[1].Key == new DateTime(2026, 12, 24) && Math.Abs(ps[1].Value - 1800) < 0.01,
                ps.Count == 2 ? (ps[0].Value.ToString("0.0") + "+" + ps[1].Value.ToString("0.0")) : ps.Count + " 段");

            var multi = new UsageSession
            {
                StartLocal = "2026-12-23 23:00:00", EndLocal = "2026-12-25 01:00:00", DurationSec = 26 * 3600
            };
            ps = UsageTime.SplitByLocalDay(multi);
            check("跨两天 → 3 段 3600 / 86400 / 3600",
                ps.Count == 3 && Math.Abs(ps[0].Value - 3600) < 0.01
                && Math.Abs(ps[1].Value - 86400) < 0.01 && Math.Abs(ps[2].Value - 3600) < 0.01,
                ps.Count == 3 ? string.Format("{0:0.0}/{1:0.0}/{2:0.0}", ps[0].Value, ps[1].Value, ps[2].Value) : ps.Count + " 段");

            // 休眠时段的时长（活跃 2h，墙钟跨 26h）：按墙钟占比分配，总和严格守恒
            var slept = new UsageSession
            {
                StartLocal = "2026-12-23 23:00:00", EndLocal = "2026-12-25 01:00:00", DurationSec = 7200
            };
            ps = UsageTime.SplitByLocalDay(slept);
            double sumSleep = 0;
            for (int i = 0; i < ps.Count; i++) sumSleep += ps[i].Value;
            check("休眠跨天 → 仍 3 段且总和=活跃时长",
                ps.Count == 3 && Math.Abs(sumSleep - 7200) < 0.01 && ps[0].Value < 300 && ps[1].Value > 6000,
                string.Format("共 {0:0.0}s 三段 {1:0.0}/{2:0.0}/{3:0.0}", sumSleep,
                    ps.Count > 0 ? ps[0].Value : 0, ps.Count > 1 ? ps[1].Value : 0, ps.Count > 2 ? ps[2].Value : 0));

            check("次数归属取起始日", UsageTime.CountDate(cross) == new DateTime(2026, 12, 23),
                UsageTime.CountDate(cross).ToString("yyyy-MM-dd"));

            // 2) 记录器：采样间隔加权均值 / 同名不同路径 / 短会话 / 休眠间隔 / 心跳与崩溃恢复
            string tmp = Path.Combine(Path.GetTempPath(), "hudnote-usage-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                UsageStore.UseDirectoryForTest(tmp);
                Func<int, string> resolver = pid =>
                    pid == 100 ? @"D:/Games/A/game.exe" : pid == 200 ? @"D:/Games/B/game.exe" : "";
                var t0 = new DateTime(2026, 12, 23, 20, 0, 0);
                var s60 = new MetricsSnapshot
                {
                    FpsOk = true, Fps = 60, LowFps = 50,
                    CpuOk = true, CpuPercent = 30,
                    RawFrameTimeOk = true, RawFrameTimeMs = 16.7,
                    CpuPowerOk = true, CpuPowerW = 90
                };
                var s80 = new MetricsSnapshot
                {
                    FpsOk = true, Fps = 80, LowFps = 70,
                    CpuOk = true, CpuPercent = 50,
                    RawFrameTimeOk = true, RawFrameTimeMs = 12.5,
                    CpuPowerOk = true, CpuPowerW = 110
                };
                var targetsA = new List<CaptureTarget> { new CaptureTarget { Pid = 100, Name = "Game" } };
                var none = new List<CaptureTarget>();
                var rec = new UsageRecorder(resolver);

                rec.Tick(targetsA, s60, 0, t0);                                // 开会话
                rec.Tick(targetsA, s60, 5, t0.AddSeconds(5));                  // dt=5, 60fps
                rec.Tick(targetsA, s60, 10, t0.AddSeconds(10));                // dt=5, 60fps → 10s
                for (int i = 1; i <= 6; i++)                                   // 6×10s 80fps → 共 70s
                    rec.Tick(targetsA, s80, 10 + 10 * i, t0.AddSeconds(10 + 10 * i));
                rec.Tick(none, s80, 70, t0.AddSeconds(70));                    // 目标消失 → 收尾

                var list = UsageStore.ReadSessions();
                var a = list.Count == 1 ? list[0] : null;
                check("会话入账 1 条（结束原因 exit）",
                    a != null && a.ClosedReason == UsageStore.ClosedExit && a.ExePath == @"D:/Games/A/game.exe"
                    && a.Name == "game" && Math.Abs(a.DurationSec - 70) < 0.11,
                    a == null ? "条数=" + list.Count
                        : string.Format("dur={0} reason={1} exe={2}", a.DurationSec, a.ClosedReason, a.ExePath));
                check("加权均值：FPS 77.143 / Low 67.143 / 帧时 13.1 / CPU 47.143 / 功耗 107.143",
                    a != null && a.AvgFps.HasValue && Math.Abs(a.AvgFps.Value - 77.143) < 0.002
                    && a.Low1Pct.HasValue && Math.Abs(a.Low1Pct.Value - 67.143) < 0.002
                    && a.AvgFrameTimeMs.HasValue && Math.Abs(a.AvgFrameTimeMs.Value - 13.1) < 0.002
                    && a.AvgCpuPct.HasValue && Math.Abs(a.AvgCpuPct.Value - 47.143) < 0.002
                    && a.AvgCpuPowerW.HasValue && Math.Abs(a.AvgCpuPowerW.Value - 107.143) < 0.002,
                    a == null ? "-" : string.Format("{0}/{1}/{2}/{3}/{4}",
                        a.AvgFps, a.Low1Pct, a.AvgFrameTimeMs, a.AvgCpuPct, a.AvgCpuPowerW));
                check("读不到的指标保持 null（GPU / GPU 功耗不补零）",
                    a != null && !a.AvgGpuPct.HasValue && !a.AvgGpuPowerW.HasValue,
                    a == null ? "-" : (a.AvgGpuPct.HasValue ? a.AvgGpuPct.Value.ToString() : "null")
                            + "/" + (a.AvgGpuPowerW.HasValue ? a.AvgGpuPowerW.Value.ToString() : "null"));
                check("起止本地时间格式与内容", a != null
                    && a.StartLocal == "2026-12-23 20:00:00" && a.EndLocal == "2026-12-23 20:01:10",
                    a == null ? "-" : a.StartLocal + " → " + a.EndLocal);

                // 同名不同路径：分开记成两条
                var rec2 = new UsageRecorder(resolver);
                var targetsB = new List<CaptureTarget> { new CaptureTarget { Pid = 200, Name = "game" } };
                rec2.Tick(targetsB, s60, 0, t0);
                for (int i = 1; i <= 13; i++) rec2.Tick(targetsB, s60, 5 * i, t0.AddSeconds(5 * i));
                rec2.Tick(none, s60, 65, t0.AddSeconds(65));
                list = UsageStore.ReadSessions();
                check("同名不同路径（A/B 两个 game.exe）各成一条",
                    list.Count == 2 && list[1].ExePath == @"D:/Games/B/game.exe" && list[1].Name == list[0].Name,
                    list.Count == 2 ? list[0].ExePath + " | " + list[1].ExePath : "条数=" + list.Count);

                // 短会话（<60s）：丢弃、不计次数
                var rec3 = new UsageRecorder(resolver);
                var targetsC = new List<CaptureTarget> { new CaptureTarget { Pid = 300, Name = "short" } };
                rec3.Tick(targetsC, s60, 0, t0);
                rec3.Tick(targetsC, s60, 20, t0.AddSeconds(20));
                rec3.Tick(none, s60, 20, t0.AddSeconds(20));
                check("短会话（20s）丢弃、不入账",
                    UsageStore.ReadSessions().Count == 2 && rec3.DroppedShort == 1,
                    "条数=" + UsageStore.ReadSessions().Count + " 丢弃=" + rec3.DroppedShort);

                // 休眠间隔（>15s）不计入时长
                var rec4 = new UsageRecorder(resolver);
                rec4.Tick(targetsA, s60, 0, t0);
                rec4.Tick(targetsA, s60, 10, t0.AddSeconds(10));          // +10
                rec4.Tick(targetsA, s60, 100, t0.AddSeconds(100));        // 间隔 90s → 休眠跳过
                for (int i = 1; i <= 12; i++)                              // 12×5s = +60
                    rec4.Tick(targetsA, s60, 100 + 5 * i, t0.AddSeconds(100 + 5 * i));
                rec4.Tick(none, s60, 160, t0.AddSeconds(160));
                list = UsageStore.ReadSessions();
                check("休眠间隔不计时（活跃 70s，间隔 1 次）",
                    list.Count == 3 && Math.Abs(list[2].DurationSec - 70) < 0.11 && rec4.SuspendGaps == 1,
                    list.Count == 3 ? string.Format("dur={0} gaps={1}", list[2].DurationSec, rec4.SuspendGaps) : "条数=" + list.Count);

                // 心跳 + 崩溃恢复：不收尾直接重启程序 → 按最后心跳结账成 crash-recovery
                var rec5 = new UsageRecorder(pid => "");
                var t1 = new DateTime(2026, 12, 24, 22, 0, 0);
                var targetsD = new List<CaptureTarget> { new CaptureTarget { Pid = 400, Name = "Game" } };
                rec5.Tick(targetsD, s60, 0, t1);
                for (int i = 1; i <= 13; i++)                                 // 每 10s 一步；心跳每 60s 一次 → 60s、120s 两次
                    rec5.Tick(targetsD, s60, 10 * i, t1.AddSeconds(10 * i));
                var open = UsageStore.ReadOpen();
                check("心跳文件含 1 条未收尾记录（最后心跳 120s）",
                    open.Count == 1 && Math.Abs(open[0].DurationSec - 120) < 0.11 && string.IsNullOrEmpty(open[0].ClosedReason),
                    open.Count == 1 ? ("dur=" + open[0].DurationSec) : "条数=" + open.Count);

                int recovered = UsageStore.RecoverOpen();
                list = UsageStore.ReadSessions();
                var crash = list.Count > 0 ? list[list.Count - 1] : null;
                check("重启后按最后心跳结账为 crash-recovery",
                    recovered == 1 && crash != null && crash.ClosedReason == UsageStore.ClosedCrashRecovery
                    && Math.Abs(crash.DurationSec - 120) < 0.11 && crash.EndLocal == "2026-12-24 22:02:00"
                    && crash.Name == "game" && !File.Exists(UsageStore.OpenFilePath),
                    recovered != 1 || crash == null ? ("recovered=" + recovered)
                        : string.Format("dur={0} end={1} reason={2}", crash.DurationSec, crash.EndLocal, crash.ClosedReason));

                // 落盘文本可读（JSON 键在，无 NaN）
                string raw = File.Exists(UsageStore.FilePath) ? File.ReadAllText(UsageStore.FilePath, Encoding.UTF8) : "";
                check("usage.json 可读且无 NaN",
                    raw.IndexOf("\"Sessions\"", StringComparison.Ordinal) >= 0
                    && raw.IndexOf("\"ClosedReason\"", StringComparison.Ordinal) >= 0
                    && raw.IndexOf("NaN", StringComparison.Ordinal) < 0,
                    raw.Length + " B");

                UsageStore.ClearAll();
                check("清空记录后账本为空",
                    UsageStore.ReadSessions().Count == 0 && !File.Exists(UsageStore.FilePath),
                    "剩余=" + UsageStore.ReadSessions().Count);

                // 3) 保留月数裁剪（v3.2.0）：按窗口起点删过期会话，边界/脏数据保留，无删除不写盘
                var now = new DateTime(2026, 12, 23, 15, 0, 0);
                UsageStore.Append(new UsageSession
                {
                    ExePath = @"D:/Games/A/game.exe", Name = "old1",
                    StartLocal = "2026-06-30 23:59:59", EndLocal = "2026-07-01 00:10:00", DurationSec = 600,
                    ClosedReason = UsageStore.ClosedExit
                });
                UsageStore.Append(new UsageSession
                {
                    ExePath = @"D:/Games/A/game.exe", Name = "old2",
                    StartLocal = "2025-03-15 10:00:00", EndLocal = "2025-03-15 11:00:00", DurationSec = 3600,
                    ClosedReason = UsageStore.ClosedExit
                });
                UsageStore.Append(new UsageSession
                {
                    ExePath = @"D:/Games/A/game.exe", Name = "edge",
                    StartLocal = "2026-07-01 00:00:00", EndLocal = "2026-07-01 01:00:00", DurationSec = 3600,
                    ClosedReason = UsageStore.ClosedExit
                });
                UsageStore.Append(new UsageSession
                {
                    ExePath = @"D:/Games/A/game.exe", Name = "recent",
                    StartLocal = "2026-12-23 20:00:00", EndLocal = "2026-12-23 21:00:00", DurationSec = 3600,
                    ClosedReason = UsageStore.ClosedExit
                });
                UsageStore.Append(new UsageSession
                {
                    ExePath = @"D:/Games/A/game.exe", Name = "badtime",
                    StartLocal = "not-a-date", EndLocal = "", DurationSec = 120,
                    ClosedReason = UsageStore.ClosedExit
                });
                UsageStore.Append(new UsageSession
                {
                    ExePath = @"D:/Games/A/game.exe", Name = "emptytime",
                    StartLocal = "", EndLocal = "", DurationSec = 120,
                    ClosedReason = UsageStore.ClosedExit
                });

                int keep0 = UsageStore.Prune(0, now);
                check("使用记录保留裁剪：months=0 不裁剪",
                    keep0 == 0 && UsageStore.ReadSessions().Count == 6,
                    "返回=" + keep0 + " 剩余=" + UsageStore.ReadSessions().Count);

                int pruned6 = UsageStore.Prune(6, now);
                var after6 = UsageStore.ReadSessions();
                bool keptRight = after6.Count == 4
                    && after6[0].Name == "edge" && after6[1].Name == "recent"
                    && after6[2].Name == "badtime" && after6[3].Name == "emptytime";
                check("使用记录保留裁剪：6 个月删 2 条，7/1 边界与脏时间保留",
                    pruned6 == 2 && keptRight,
                    "返回=" + pruned6 + " 剩余=" + after6.Count
                        + (after6.Count > 0 ? " [" + after6[0].Name + "," + after6[1].Name + ","
                            + after6[2].Name + "," + after6[3].Name + "]" : ""));

                // 再次裁剪：返回 0，不写盘（文件字节与修改时间均不变）
                string before = File.Exists(UsageStore.FilePath)
                    ? Convert.ToBase64String(File.ReadAllBytes(UsageStore.FilePath)) : "";
                DateTime mtimeBefore = File.Exists(UsageStore.FilePath)
                    ? File.GetLastWriteTimeUtc(UsageStore.FilePath) : DateTime.MinValue;
                System.Threading.Thread.Sleep(30);
                int again = UsageStore.Prune(6, now);
                string afterRaw = File.Exists(UsageStore.FilePath)
                    ? Convert.ToBase64String(File.ReadAllBytes(UsageStore.FilePath)) : "";
                DateTime mtimeAfter = File.Exists(UsageStore.FilePath)
                    ? File.GetLastWriteTimeUtc(UsageStore.FilePath) : DateTime.MinValue;
                check("使用记录保留裁剪：再次裁剪返回 0 且不写盘",
                    again == 0 && before.Length > 0 && before == afterRaw && mtimeBefore == mtimeAfter,
                    "返回=" + again + " 文件同=" + (before == afterRaw) + " 时间同=" + (mtimeBefore == mtimeAfter));

                // 配置归一化：保留月数只认 0 / 6 / 12 / 24
                int[] badVals = { 3, -1, 100 };
                bool badOk = true;
                for (int i = 0; i < badVals.Length; i++)
                {
                    var bs = AppSettings.Normalize(new AppSettings { UsageRetentionMonths = badVals[i] });
                    if (bs.UsageRetentionMonths != 0) badOk = false;
                }
                int[] goodVals = { 0, 6, 12, 24 };
                bool goodOk = true;
                for (int i = 0; i < goodVals.Length; i++)
                {
                    var gs = AppSettings.Normalize(new AppSettings { UsageRetentionMonths = goodVals[i] });
                    if (gs.UsageRetentionMonths != goodVals[i]) goodOk = false;
                }
                check("使用记录保留月数：归一化非法值归 0，0/6/12/24 保留",
                    badOk && goodOk && new AppSettings().UsageRetentionMonths == 0,
                    "非法→0=" + badOk + " 合法保留=" + goodOk);

                // v3.2.0 性能验收：月度汇总与采样 tick 的开销（宽松上限，只防退化）
                var perfSessions = new List<UsageSession>();
                var pnow = new DateTime(2026, 12, 23, 22, 0, 0);
                for (int d = 0; d < 720; d++)
                {
                    var day = pnow.Date.AddDays(-d);
                    for (int k = 0; k < 6; k++)
                    {
                        var st = day.AddHours(9 + k * 2);
                        perfSessions.Add(new UsageSession
                        {
                            ExePath = @"C:\Games\g" + (k % 3) + @"\g.exe",
                            Name = "game" + (k % 3),
                            StartLocal = UsageTime.FormatLocal(st),
                            EndLocal = UsageTime.FormatLocal(st.AddMinutes(45)),
                            DurationSec = 2700,
                            AvgFps = 60 + k, Low1Pct = 40, AvgFrameTimeMs = 16.6,
                            AvgCpuPct = 35, AvgGpuPct = 80, AvgCpuPowerW = 60, AvgGpuPowerW = 150,
                            SampleCount = 2700
                        });
                    }
                }
                var swP = System.Diagnostics.Stopwatch.StartNew();
                MonthSummary perfSum = UsageCalendar.Build(perfSessions, 2026, 12, RunCountMode.ByActiveDay);
                swP.Stop();
                check("性能：4320 条会话月度汇总 < 150ms",
                    swP.ElapsedMilliseconds < 150 && perfSum.Games.Count == 3,
                    swP.ElapsedMilliseconds + " ms / 游戏 " + perfSum.Games.Count);

                // 记录器 Tick：2 目标 × 5 万次（模拟时钟 1ms 一步 = 50 秒，最多一次心跳写盘）
                var tickRec = new UsageRecorder(pid => "");
                var tickTargets = new List<CaptureTarget>
                {
                    new CaptureTarget { Pid = 9001, Name = "gameA" },
                    new CaptureTarget { Pid = 9002, Name = "gameB" }
                };
                var tickSnap = new MetricsSnapshot
                {
                    Fps = 60, FpsOk = true, LowFps = 50,
                    CpuOk = true, CpuPercent = 30, GpuOk = true, GpuPercent = 70,
                    CpuPowerOk = true, CpuPowerW = 65, GpuPowerOk = true, GpuPowerW = 140,
                    RawFrameTimeOk = true, RawFrameTimeMs = 16.6
                };
                tickRec.Tick(tickTargets, tickSnap, 0, pnow);
                swP.Restart();
                for (int i = 1; i <= 50000; i++) tickRec.Tick(tickTargets, tickSnap, 0.001 * i, pnow.AddMilliseconds(i));
                swP.Stop();
                check("性能：记录器 2 目标 × 5 万轮 Tick < 300ms", swP.ElapsedMilliseconds < 300,
                    swP.ElapsedMilliseconds + " ms（每轮 " + (swP.Elapsed.TotalMilliseconds * 1000.0 / 50000).ToString("0.00") + " µs）");
            }
            catch (Exception ex)
            {
                fail++;
                w("  [失败] 账本自检异常: " + ex.Message);
            }
            finally
            {
                UsageStore.UseDirectoryForTest(null);
                try { Directory.Delete(tmp, true); } catch (Exception) { }
            }

            w(string.Format("  使用记录账本：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        private static UsageSession CalSession(string exe, string name, string start, string end, double dur)
        {
            return new UsageSession
            {
                ExePath = exe, Name = name, StartLocal = start, EndLocal = end, DurationSec = dur
            };
        }

        private static bool CalNear(double? actual, double expect)
        {
            return actual.HasValue && Math.Abs(actual.Value - expect) < 0.0006;
        }

        private static bool CalSameStat(GameMonthStat a, GameMonthStat b)
        {
            if (a == null || b == null) return a == b;
            return a.Name == b.Name && a.ExePath == b.ExePath
                && a.DurationSec == b.DurationSec && a.Runs == b.Runs && a.Sessions == b.Sessions
                && a.AvgFps == b.AvgFps && a.Low1Pct == b.Low1Pct && a.AvgFrameTimeMs == b.AvgFrameTimeMs
                && a.AvgCpuPct == b.AvgCpuPct && a.AvgGpuPct == b.AvgGpuPct
                && a.AvgCpuPowerW == b.AvgCpuPowerW && a.AvgGpuPowerW == b.AvgGpuPowerW;
        }

        private static bool CalSameStats(List<GameMonthStat> a, List<GameMonthStat> b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!CalSameStat(a[i], b[i])) return false;
            return true;
        }

        private static GameMonthStat CalFind(List<GameMonthStat> list, string name)
        {
            if (list == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].Name == name) return list[i];
            return null;
        }

        private static string CalNames(List<GameMonthStat> list)
        {
            if (list == null) return "(null)";
            var sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append(list[i].Name);
            }
            return "[" + sb.ToString() + "]";
        }

        /// <summary>
        /// v3.1.0 游戏日历统计：按月/按天归集、两种次数口径、跨月拆分、加权均值、身份合并、
        /// 按游戏口径的区间统计（Month/Last3Months/Year/All）、空输入与 FormatDuration。纯内存构造，不读写任何文件。
        /// </summary>
        private static void RunUsageCalendarChecks(Action<string> w)
        {
            w("--- 游戏日历统计（v3.1.0）---");
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            try
            {
                // 1) 同月两天两游戏：时长/次数/排序/每日 Games/ActiveDays/HeatLevel
                var listA = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Alpha.exe", Name = "Alpha",
                        StartLocal = "2026-12-01 10:00:00", EndLocal = "2026-12-01 11:00:00", DurationSec = 3600,
                        AvgFps = 60, Low1Pct = 50, AvgFrameTimeMs = 16.7, AvgCpuPct = 30, AvgGpuPct = 40,
                        AvgCpuPowerW = 90, AvgGpuPowerW = 120 },
                    new UsageSession { ExePath = "D:/Games/Alpha.exe", Name = "Alpha",
                        StartLocal = "2026-12-01 12:00:00", EndLocal = "2026-12-01 13:00:00", DurationSec = 3600,
                        AvgFps = 80 },
                    new UsageSession { ExePath = "D:/Games/Beta.exe", Name = "Beta",
                        StartLocal = "2026-12-02 20:00:00", EndLocal = "2026-12-02 20:30:00", DurationSec = 1800,
                        AvgFps = 120 },
                    new UsageSession { ExePath = "D:/Games/Alpha.exe", Name = "Alpha",
                        StartLocal = "2026-12-02 21:00:00", EndLocal = "2026-12-02 21:15:00", DurationSec = 900 }
                };
                var mA = UsageCalendar.Build(listA, 2026, 12, RunCountMode.ByStart);
                bool daysShape = mA.Days.Count == 31
                    && mA.Days[0].Date == new DateTime(2026, 12, 1)
                    && mA.Days[30].Date == new DateTime(2026, 12, 31);
                check("同月：Days=31 且首尾日期正确", daysShape,
                    "Days=" + mA.Days.Count + " 首=" + mA.Days[0].Date.ToString("yyyy-MM-dd") + " 尾=" + mA.Days[30].Date.ToString("yyyy-MM-dd"));

                check("同月：12/1 时长 7200 / 次数 2 / Heat 4 / Games=Alpha",
                    Math.Abs(mA.Days[0].DurationSec - 7200) < 0.01 && mA.Days[0].Runs == 2
                    && mA.Days[0].HeatLevel == 4 && mA.Days[0].Games == "Alpha",
                    string.Format("dur={0:0.#} runs={1} heat={2} games={3}", mA.Days[0].DurationSec, mA.Days[0].Runs, mA.Days[0].HeatLevel, mA.Days[0].Games));
                check("同月：12/2 时长 2700 / 次数 2 / Heat 2 / Games=Beta, Alpha",
                    Math.Abs(mA.Days[1].DurationSec - 2700) < 0.01 && mA.Days[1].Runs == 2
                    && mA.Days[1].HeatLevel == 2 && mA.Days[1].Games == "Beta, Alpha",
                    string.Format("dur={0:0.#} runs={1} heat={2} games={3}", mA.Days[1].DurationSec, mA.Days[1].Runs, mA.Days[1].HeatLevel, mA.Days[1].Games));
                check("同月：无记录日（12/3）全 0",
                    mA.Days[2].DurationSec == 0 && mA.Days[2].Runs == 0 && mA.Days[2].HeatLevel == 0 && mA.Days[2].Games == "",
                    string.Format("dur={0} runs={1} heat={2} games='{3}'", mA.Days[2].DurationSec, mA.Days[2].Runs, mA.Days[2].HeatLevel, mA.Days[2].Games));
                check("同月：总时长 9900 / 总次数 4 / ActiveDays 2 / CountMode=ByStart",
                    Math.Abs(mA.TotalDurationSec - 9900) < 0.01 && mA.TotalRuns == 4 && mA.ActiveDays == 2
                    && mA.CountMode == RunCountMode.ByStart && mA.Year == 2026 && mA.Month == 12,
                    string.Format("total={0:0.#} runs={1} active={2}", mA.TotalDurationSec, mA.TotalRuns, mA.ActiveDays));
                check("同月：Games 排序 Alpha(8100,3次,3场) 在前 Beta(1800,1次,1场) 在后",
                    mA.Games.Count == 2
                    && mA.Games[0].Name == "Alpha" && Math.Abs(mA.Games[0].DurationSec - 8100) < 0.01
                    && mA.Games[0].Runs == 3 && mA.Games[0].Sessions == 3
                    && mA.Games[1].Name == "Beta" && Math.Abs(mA.Games[1].DurationSec - 1800) < 0.01
                    && mA.Games[1].Runs == 1 && mA.Games[1].Sessions == 1,
                    mA.Games.Count == 2
                        ? string.Format("{0}:{1:0.#}/{2}/{3} | {4}:{5:0.#}/{6}/{7}",
                            mA.Games[0].Name, mA.Games[0].DurationSec, mA.Games[0].Runs, mA.Games[0].Sessions,
                            mA.Games[1].Name, mA.Games[1].DurationSec, mA.Games[1].Runs, mA.Games[1].Sessions)
                        : "Games=" + mA.Games.Count);
                check("同月：不改输入列表",
                    listA.Count == 4 && listA[0].StartLocal == "2026-12-01 10:00:00" && listA[3].Name == "Alpha",
                    "Count=" + listA.Count);

                // 2) 跨零点同月：23:30 → 次日 00:30（各 1800s）
                var crossSame = new List<UsageSession>
                {
                    CalSession("D:/Games/Alpha.exe", "Alpha", "2026-12-10 23:30:00", "2026-12-11 00:30:00", 3600)
                };
                var csStart = UsageCalendar.Build(crossSame, 2026, 12, RunCountMode.ByStart);
                var csActive = UsageCalendar.Build(crossSame, 2026, 12, RunCountMode.ByActiveDay);
                check("跨零点同月：每日时长各 1800（12/10、12/11）",
                    Math.Abs(csStart.Days[9].DurationSec - 1800) < 0.01 && Math.Abs(csStart.Days[10].DurationSec - 1800) < 0.01
                    && csStart.ActiveDays == 2 && Math.Abs(csStart.TotalDurationSec - 3600) < 0.01,
                    string.Format("10日={0:0.#} 11日={1:0.#} active={2}", csStart.Days[9].DurationSec, csStart.Days[10].DurationSec, csStart.ActiveDays));
                check("跨零点同月 ByStart：次数只算开始日（12/10=1，12/11=0，共 1）",
                    csStart.Days[9].Runs == 1 && csStart.Days[10].Runs == 0 && csStart.TotalRuns == 1
                    && csStart.Games.Count == 1 && csStart.Games[0].Runs == 1 && csStart.Games[0].Sessions == 1,
                    string.Format("10日={0} 11日={1} 总={2}", csStart.Days[9].Runs, csStart.Days[10].Runs, csStart.TotalRuns));
                check("跨零点同月 ByActiveDay：两日各 1 次（共 2）",
                    csActive.Days[9].Runs == 1 && csActive.Days[10].Runs == 1 && csActive.TotalRuns == 2
                    && csActive.Games.Count == 1 && csActive.Games[0].Runs == 2 && csActive.Games[0].Sessions == 1,
                    string.Format("10日={0} 11日={1} 总={2}", csActive.Days[9].Runs, csActive.Days[10].Runs, csActive.TotalRuns));

                // 3) 跨零点跨月：2027-01-31 23:40 → 2027-02-01 00:30，活跃 3000s（20 分 + 30 分）
                var crossMonth = new List<UsageSession>
                {
                    CalSession("D:/Games/Gamma.exe", "Gamma", "2027-01-31 23:40:00", "2027-02-01 00:30:00", 3000)
                };
                var janS = UsageCalendar.Build(crossMonth, 2027, 1, RunCountMode.ByStart);
                var janA = UsageCalendar.Build(crossMonth, 2027, 1, RunCountMode.ByActiveDay);
                var febS = UsageCalendar.Build(crossMonth, 2027, 2, RunCountMode.ByStart);
                var febA = UsageCalendar.Build(crossMonth, 2027, 2, RunCountMode.ByActiveDay);
                check("跨月：1 月时长 1200（1/31）",
                    janS.Days.Count == 31 && Math.Abs(janS.Days[30].DurationSec - 1200) < 0.01
                    && Math.Abs(janS.TotalDurationSec - 1200) < 0.01 && janS.ActiveDays == 1,
                    string.Format("1/31={0:0.#} 总={1:0.#}", janS.Days[30].DurationSec, janS.TotalDurationSec));
                check("跨月：2 月时长 1800（2/1）",
                    febS.Days.Count == 28 && Math.Abs(febS.Days[0].DurationSec - 1800) < 0.01
                    && Math.Abs(febS.TotalDurationSec - 1800) < 0.01 && febS.ActiveDays == 1
                    && febA.Days[0].Runs == 1 && febA.TotalRuns == 1,
                    string.Format("2/1={0:0.#} 总={1:0.#} 次数={2}", febS.Days[0].DurationSec, febS.TotalDurationSec, febA.TotalRuns));
                check("跨月 ByStart：1 月 1 次、2 月 0 次（2 月仍有该游戏时长/场次）",
                    janS.Days[30].Runs == 1 && janS.TotalRuns == 1 && janS.Games.Count == 1 && janS.Games[0].Runs == 1
                    && febS.Days[0].Runs == 0 && febS.TotalRuns == 0 && febS.Games.Count == 1
                    && febS.Games[0].Runs == 0 && febS.Games[0].Sessions == 1
                    && Math.Abs(febS.Games[0].DurationSec - 1800) < 0.01,
                    string.Format("1月runs={0} 2月runs={1} 2月游戏={2}", janS.TotalRuns, febS.TotalRuns,
                        febS.Games.Count > 0 ? febS.Games[0].Runs + "/" + febS.Games[0].Sessions : "-"));
                check("跨月 ByActiveDay：两个月各 1 次",
                    janA.TotalRuns == 1 && janA.Days[30].Runs == 1 && janA.Games[0].Runs == 1
                    && febA.TotalRuns == 1 && febA.Days[0].Runs == 1 && febA.Games[0].Runs == 1,
                    string.Format("1月={0} 2月={1}", janA.TotalRuns, febA.TotalRuns));

                // 4) 加权均值：null 跳过不补零，权重为拆分到当月的时长
                var avgList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Delta.exe", Name = "Delta",
                        StartLocal = "2027-03-31 23:00:00", EndLocal = "2027-04-01 01:00:00", DurationSec = 3600,
                        AvgFps = 60, AvgGpuPowerW = 150 },
                    new UsageSession { ExePath = "D:/Games/Delta.exe", Name = "Delta",
                        StartLocal = "2027-04-02 10:00:00", EndLocal = "2027-04-02 11:00:00", DurationSec = 3600,
                        AvgFps = 80, AvgCpuPct = 20 }
                };
                var mAvg = UsageCalendar.Build(avgList, 2027, 4, RunCountMode.ByStart);
                var dStat = mAvg.Games.Count == 1 ? mAvg.Games[0] : null;
                check("加权均值：FPS=(60×1800+80×3600)/5400=73.333",
                    dStat != null && Math.Abs(dStat.DurationSec - 5400) < 0.01 && dStat.Sessions == 2 && dStat.Runs == 1
                    && CalNear(dStat.AvgFps, 73.333),
                    dStat == null ? "Games=0" : string.Format("dur={0:0.#} fps={1} runs={2}", dStat.DurationSec, dStat.AvgFps, dStat.Runs));
                check("加权均值：GPU 功耗只取非 null 会话=150，CPU%=20",
                    dStat != null && CalNear(dStat.AvgGpuPowerW, 150) && CalNear(dStat.AvgCpuPct, 20),
                    dStat == null ? "-" : string.Format("gpuW={0} cpu%={1}", dStat.AvgGpuPowerW, dStat.AvgCpuPct));
                check("加权均值：全 null 字段保持 null（不补零）",
                    dStat != null && !dStat.Low1Pct.HasValue && !dStat.AvgFrameTimeMs.HasValue
                    && !dStat.AvgGpuPct.HasValue && !dStat.AvgCpuPowerW.HasValue,
                    dStat == null ? "-" : string.Format("low={0} ft={1} gpu%={2} cpuW={3}",
                        dStat.Low1Pct, dStat.AvgFrameTimeMs, dStat.AvgGpuPct, dStat.AvgCpuPowerW));

                // 5) 身份合并：同名不同 ExePath 分开；ExePath 空按规范化名称合并
                var idList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/A/game.exe", Name = "GameX",
                        StartLocal = "2027-05-01 10:00:00", EndLocal = "2027-05-01 11:00:00", DurationSec = 3600, AvgFps = 60 },
                    new UsageSession { ExePath = "D:/B/game.exe", Name = "GameX",
                        StartLocal = "2027-05-01 12:00:00", EndLocal = "2027-05-01 12:30:00", DurationSec = 1800, AvgFps = 100 },
                    new UsageSession { ExePath = "", Name = "GameY",
                        StartLocal = "2027-05-02 10:00:00", EndLocal = "2027-05-02 10:30:00", DurationSec = 1800, AvgFps = 50 },
                    new UsageSession { ExePath = "", Name = "gamey.exe",
                        StartLocal = "2027-05-02 11:00:00", EndLocal = "2027-05-02 11:20:00", DurationSec = 1200, AvgFps = 70 }
                };
                var mId = UsageCalendar.Build(idList, 2027, 5, RunCountMode.ByStart);
                bool idSplit = mId.Games.Count == 3
                    && mId.Games[0].Name == "GameX" && mId.Games[0].ExePath == "D:/A/game.exe"
                    && Math.Abs(mId.Games[0].DurationSec - 3600) < 0.01 && CalNear(mId.Games[0].AvgFps, 60)
                    && mId.Games[1].Name == "GameY" && mId.Games[1].ExePath == ""
                    && Math.Abs(mId.Games[1].DurationSec - 3000) < 0.01 && mId.Games[1].Sessions == 2
                    && mId.Games[1].Runs == 2 && CalNear(mId.Games[1].AvgFps, 58)
                    && mId.Games[2].Name == "GameX" && mId.Games[2].ExePath == "D:/B/game.exe"
                    && mId.Games[2].Runs == 1 && CalNear(mId.Games[2].AvgFps, 100);
                check("身份：同名不同 ExePath 分开，ExePath 空按规范化名合并（GameY+gamey.exe）",
                    idSplit,
                    mId.Games.Count == 3
                        ? string.Format("{0}@{1}({2:0.#}) | {3}@{4}({5:0.#},场{6},次{7},fps{8}) | {9}@{10}({11:0.#})",
                            mId.Games[0].Name, mId.Games[0].ExePath, mId.Games[0].DurationSec,
                            mId.Games[1].Name, mId.Games[1].ExePath, mId.Games[1].DurationSec, mId.Games[1].Sessions,
                            mId.Games[1].Runs, mId.Games[1].AvgFps,
                            mId.Games[2].Name, mId.Games[2].ExePath, mId.Games[2].DurationSec)
                        : "Games=" + mId.Games.Count);
                check("身份：当天 Games 按展示名去重（同日两个 GameX 只显示一次）",
                    mId.Days[0].Games == "GameX" && mId.Days[1].Games == "GameY",
                    "5/1='" + mId.Days[0].Games + "' 5/2='" + mId.Days[1].Games + "'");

                // 6) Build 只汇总当月：上月（7 月）的 Delta/Zeta 不混入 8 月（跨月对比已移除）
                var chList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Delta.exe", Name = "Delta",
                        StartLocal = "2027-07-10 10:00:00", EndLocal = "2027-07-10 11:00:00", DurationSec = 3600,
                        AvgFps = 50, AvgGpuPowerW = 100 },
                    new UsageSession { ExePath = "D:/Games/Zeta.exe", Name = "Zeta",
                        StartLocal = "2027-07-11 10:00:00", EndLocal = "2027-07-11 10:30:00", DurationSec = 1800, AvgFps = 45 },
                    new UsageSession { ExePath = "D:/Games/Delta.exe", Name = "Delta",
                        StartLocal = "2027-08-10 11:00:00", EndLocal = "2027-08-10 13:00:00", DurationSec = 7200,
                        AvgFps = 70, AvgGpuPowerW = 130 },
                    new UsageSession { ExePath = "D:/Games/Delta.exe", Name = "Delta",
                        StartLocal = "2027-08-12 11:00:00", EndLocal = "2027-08-12 11:30:00", DurationSec = 1800,
                        AvgGpuPowerW = 160 },
                    new UsageSession { ExePath = "D:/Games/Epsilon.exe", Name = "Epsilon",
                        StartLocal = "2027-08-11 10:00:00", EndLocal = "2027-08-11 10:30:00", DurationSec = 1800, AvgFps = 90 }
                };
                var mCh = UsageCalendar.Build(chList, 2027, 8, RunCountMode.ByStart);
                check("Build 只汇总当月：8 月 Games=Delta(9000,2次)+Epsilon(1800,1次)，7 月 Zeta 不混入",
                    mCh.Games.Count == 2
                    && mCh.Games[0].Name == "Delta" && mCh.Games[0].ExePath == "D:/Games/Delta.exe"
                    && Math.Abs(mCh.Games[0].DurationSec - 9000) < 0.01 && mCh.Games[0].Runs == 2 && mCh.Games[0].Sessions == 2
                    && CalNear(mCh.Games[0].AvgFps, 70) && CalNear(mCh.Games[0].AvgGpuPowerW, 136)
                    && mCh.Games[1].Name == "Epsilon" && Math.Abs(mCh.Games[1].DurationSec - 1800) < 0.01
                    && mCh.Games[1].Runs == 1
                    && mCh.TotalRuns == 3 && Math.Abs(mCh.TotalDurationSec - 10800) < 0.01,
                    "Games=" + CalNames(mCh.Games) + " total=" + mCh.TotalDurationSec + " runs=" + mCh.TotalRuns);

                // 7) 空输入 / null 输入
                var mEmpty = UsageCalendar.Build(new List<UsageSession>(), 2026, 2, RunCountMode.ByStart);
                bool emptyDays = mEmpty.Days.Count == 28;
                for (int i = 0; emptyDays && i < mEmpty.Days.Count; i++)
                {
                    var d = mEmpty.Days[i];
                    if (d.Date != new DateTime(2026, 2, i + 1) || d.DurationSec != 0 || d.Runs != 0
                        || d.HeatLevel != 0 || d.Games != "") emptyDays = false;
                }
                check("空输入：Days=当月天数(2026-02=28)，格子全 0，Games 空，Total=0",
                    emptyDays && mEmpty.Games.Count == 0
                    && mEmpty.TotalDurationSec == 0 && mEmpty.TotalRuns == 0 && mEmpty.ActiveDays == 0
                    && mEmpty.Year == 2026 && mEmpty.Month == 2 && mEmpty.CountMode == RunCountMode.ByStart,
                    string.Format("Days={0} Games={1} total={2} runs={3} active={4}",
                        mEmpty.Days.Count, mEmpty.Games.Count,
                        mEmpty.TotalDurationSec, mEmpty.TotalRuns, mEmpty.ActiveDays));
                var mNull = UsageCalendar.Build(null, 2028, 2, RunCountMode.ByActiveDay);
                check("null 输入：不抛异常，2028-02 闰月 29 天",
                    mNull.Days.Count == 29 && mNull.Games.Count == 0 && mNull.TotalRuns == 0 && mNull.ActiveDays == 0,
                    "Days=" + mNull.Days.Count);

                // 8) 按游戏口径的区间统计（GameStats）：Month 与 Build 一致，Last3Months / Year / All 窗口边界
                var mA_active = UsageCalendar.Build(listA, 2026, 12, RunCountMode.ByActiveDay);
                var gsMonthS = UsageCalendar.GameStats(listA, 2026, 12, StatsRange.Month, RunCountMode.ByStart);
                var gsMonthA = UsageCalendar.GameStats(listA, 2026, 12, StatsRange.Month, RunCountMode.ByActiveDay);
                var gsMonthDef = UsageCalendar.GameStats(listA, 2026, 12, (StatsRange)99, RunCountMode.ByStart);
                check("GameStats Month：与 Build.Games 逐项一致（ByStart：Alpha 8100/3次/3场，Beta 1800/1次/1场）",
                    CalSameStats(gsMonthS, mA.Games) && gsMonthS.Count == 2
                    && gsMonthS[0].Name == "Alpha" && gsMonthS[0].Runs == 3 && gsMonthS[0].Sessions == 3
                    && CalNear(gsMonthS[0].AvgFps, 70) && CalNear(gsMonthS[0].Low1Pct, 50)
                    && CalNear(gsMonthS[0].AvgGpuPowerW, 120) && !gsMonthS[1].Low1Pct.HasValue,
                    "stats=" + CalNames(gsMonthS));
                check("GameStats Month：与 Build.Games 逐项一致（ByActiveDay）",
                    CalSameStats(gsMonthA, mA_active.Games), "stats=" + CalNames(gsMonthA));
                check("GameStats：未知 StatsRange 值按 Month 处理",
                    CalSameStats(gsMonthDef, mA.Games), "stats=" + CalNames(gsMonthDef));

                // g) 同月跨天：ByStart 只算开始日 1 次、ByActiveDay 两日各计 1 次（共 2）
                var gsCrossS = UsageCalendar.GameStats(crossSame, 2026, 12, StatsRange.Month, RunCountMode.ByStart);
                var gsCrossA = UsageCalendar.GameStats(crossSame, 2026, 12, StatsRange.Month, RunCountMode.ByActiveDay);
                check("GameStats 同月跨天：Month 与 Build 逐项一致；ByStart Runs=1，ByActiveDay Runs=2，时长均 3600",
                    CalSameStats(gsCrossS, csStart.Games) && CalSameStats(gsCrossA, csActive.Games)
                    && gsCrossS.Count == 1 && gsCrossS[0].Runs == 1 && Math.Abs(gsCrossS[0].DurationSec - 3600) < 0.01
                    && gsCrossA.Count == 1 && gsCrossA[0].Runs == 2 && Math.Abs(gsCrossA[0].DurationSec - 3600) < 0.01,
                    "ByStart=" + (gsCrossS.Count > 0 ? gsCrossS[0].Runs.ToString() : "-")
                        + " ByActiveDay=" + (gsCrossA.Count > 0 ? gsCrossA[0].Runs.ToString() : "-"));

                // b) Last3Months：所选月及前两个月（本地日期 from <= day < to）
                var rangeList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/M10.exe", Name = "M202510",
                        StartLocal = "2025-10-31 10:00:00", EndLocal = "2025-10-31 11:00:00", DurationSec = 3600, AvgFps = 10 },
                    new UsageSession { ExePath = "D:/Games/M11.exe", Name = "M202511",
                        StartLocal = "2025-11-01 00:00:00", EndLocal = "2025-11-01 01:00:00", DurationSec = 3600, AvgFps = 11 },
                    new UsageSession { ExePath = "D:/Games/M12.exe", Name = "M202512",
                        StartLocal = "2025-12-15 10:00:00", EndLocal = "2025-12-15 10:30:00", DurationSec = 1800, AvgFps = 12 },
                    new UsageSession { ExePath = "D:/Games/M1.exe", Name = "M202601",
                        StartLocal = "2026-01-10 10:00:00", EndLocal = "2026-01-10 10:30:00", DurationSec = 1800, AvgFps = 13 },
                    new UsageSession { ExePath = "D:/Games/M2.exe", Name = "M202602",
                        StartLocal = "2026-02-01 00:00:00", EndLocal = "2026-02-01 00:30:00", DurationSec = 1800, AvgFps = 14 },
                    new UsageSession { ExePath = "D:/Games/M3.exe", Name = "M202603",
                        StartLocal = "2026-03-20 10:00:00", EndLocal = "2026-03-20 10:20:00", DurationSec = 1200, AvgFps = 15 },
                    new UsageSession { ExePath = "D:/Games/M4.exe", Name = "M202604",
                        StartLocal = "2026-04-01 00:00:00", EndLocal = "2026-04-01 01:00:00", DurationSec = 3600, AvgFps = 16 }
                };
                var gs3Mar = UsageCalendar.GameStats(rangeList, 2026, 3, StatsRange.Last3Months, RunCountMode.ByStart);
                check("GameStats Last3Months：2026-03 → 2026-01-01~2026-04-01（含 1/2/3 月，不含 2025-12 与 2026-04-01 00:00 起始）",
                    gs3Mar.Count == 3 && CalNames(gs3Mar) == "[M202601,M202602,M202603]"
                    && CalFind(gs3Mar, "M202512") == null && CalFind(gs3Mar, "M202510") == null && CalFind(gs3Mar, "M202604") == null,
                    "names=" + CalNames(gs3Mar));
                var gs3Jan = UsageCalendar.GameStats(rangeList, 2026, 1, StatsRange.Last3Months, RunCountMode.ByStart);
                check("GameStats Last3Months：2026-01 跨年 → 2025-11-01~2026-02-01（含 11/12/1 月，不含 10 月与 2026-02-01 00:00 起始）",
                    gs3Jan.Count == 3 && CalNames(gs3Jan) == "[M202511,M202512,M202601]"
                    && CalFind(gs3Jan, "M202510") == null && CalFind(gs3Jan, "M202602") == null,
                    "names=" + CalNames(gs3Jan));
                var gs3Nov = UsageCalendar.GameStats(rangeList, 2025, 11, StatsRange.Last3Months, RunCountMode.ByStart);
                check("GameStats Last3Months：2025-11 → 2025-09-01~2025-12-01（含 10 月与 11-01 00:00，不含 2025-12-15 的 M202512）",
                    gs3Nov.Count == 2 && CalNames(gs3Nov) == "[M202510,M202511]"
                    && CalFind(gs3Nov, "M202512") == null && CalFind(gs3Nov, "M202601") == null,
                    "names=" + CalNames(gs3Nov));

                // c) Year：整年（不受 month 截断），含 1/1 00:00 与 12/31 23:50 的 2026 内部分，不含次年 1/1 起始会话
                var yearList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Yprev.exe", Name = "Y2025",
                        StartLocal = "2025-12-31 23:50:00", EndLocal = "2026-01-01 00:10:00", DurationSec = 1200, AvgFps = 30 },
                    new UsageSession { ExePath = "D:/Games/Yfirst.exe", Name = "YFirst",
                        StartLocal = "2026-01-01 00:00:00", EndLocal = "2026-01-01 00:30:00", DurationSec = 1800, AvgFps = 50 },
                    new UsageSession { ExePath = "D:/Games/Ylast.exe", Name = "YLast",
                        StartLocal = "2026-12-31 23:50:00", EndLocal = "2027-01-01 00:10:00", DurationSec = 1200, AvgFps = 60 },
                    new UsageSession { ExePath = "D:/Games/Ynext.exe", Name = "Y2027",
                        StartLocal = "2027-01-01 00:00:00", EndLocal = "2027-01-01 01:00:00", DurationSec = 3600, AvgFps = 70 }
                };
                var gsYearS = UsageCalendar.GameStats(yearList, 2026, 7, StatsRange.Year, RunCountMode.ByStart);
                var gsYearA = UsageCalendar.GameStats(yearList, 2026, 7, StatsRange.Year, RunCountMode.ByActiveDay);
                var yFirst = CalFind(gsYearS, "YFirst");
                var yLastY = CalFind(gsYearS, "YLast");
                var yPrev = CalFind(gsYearS, "Y2025");
                check("GameStats Year：month=7 仍取整年（含 1/1 00:00 起始的 YFirst，不含 2027-01-01 起始的 Y2027）",
                    gsYearS.Count == 3 && CalNames(gsYearS) == "[YFirst,YLast,Y2025]" && CalFind(gsYearS, "Y2027") == null
                    && yFirst != null && Math.Abs(yFirst.DurationSec - 1800) < 0.01 && yFirst.Runs == 1 && CalNear(yFirst.AvgFps, 50),
                    "names=" + CalNames(gsYearS));
                check("GameStats Year：跨年会话只取 2026 年内 600s（Y2025 起始日不在窗口 ByStart=0；YLast 12/31 起始计 1 次）",
                    yLastY != null && Math.Abs(yLastY.DurationSec - 600) < 0.01 && yLastY.Runs == 1 && CalNear(yLastY.AvgFps, 60)
                    && yPrev != null && Math.Abs(yPrev.DurationSec - 600) < 0.01 && yPrev.Runs == 0 && CalNear(yPrev.AvgFps, 30),
                    yPrev == null || yLastY == null ? "-" : string.Format("Y2025 {0:0.#}/{1} YLast {2:0.#}/{3}",
                        yPrev.DurationSec, yPrev.Runs, yLastY.DurationSec, yLastY.Runs));
                check("GameStats Year：ByActiveDay 两个跨年会话各在 2026-01-01 / 2026-12-31 计 1 次",
                    gsYearA.Count == 3 && CalNames(gsYearA) == "[YFirst,Y2025,YLast]"
                    && CalFind(gsYearA, "Y2025") != null && CalFind(gsYearA, "Y2025").Runs == 1
                    && CalFind(gsYearA, "YLast") != null && CalFind(gsYearA, "YLast").Runs == 1,
                    "names=" + CalNames(gsYearA));

                // d) All：不限时间，全部会话整场计入
                var gsAllYear = UsageCalendar.GameStats(yearList, 2030, 5, StatsRange.All, RunCountMode.ByStart);
                double allSum = 0;
                for (int i = 0; i < gsAllYear.Count; i++) allSum += gsAllYear[i].DurationSec;
                check("GameStats All：不限年月覆盖全部（yearList 4 个游戏整场 1200/1800/1200/3600，合计 7800）",
                    gsAllYear.Count == 4 && CalNames(gsAllYear) == "[Y2027,YFirst,Y2025,YLast]"
                    && Math.Abs(allSum - 7800) < 0.01 && CalFind(gsAllYear, "Y2027") != null
                    && Math.Abs(CalFind(gsAllYear, "Y2027").DurationSec - 3600) < 0.01
                    && CalFind(gsAllYear, "Y2025") != null && Math.Abs(CalFind(gsAllYear, "Y2025").DurationSec - 1200) < 0.01
                    && CalFind(gsAllYear, "Y2025").Runs == 1,
                    "names=" + CalNames(gsAllYear) + " total=" + allSum.ToString("0.#"));
                var gsAllRange = UsageCalendar.GameStats(rangeList, 2030, 5, StatsRange.All, RunCountMode.ByStart);
                double allRangeSum = 0;
                for (int i = 0; i < gsAllRange.Count; i++) allRangeSum += gsAllRange[i].DurationSec;
                check("GameStats All：rangeList 7 个游戏全含、总时长 17400",
                    gsAllRange.Count == 7 && Math.Abs(allRangeSum - 17400) < 0.01,
                    "count=" + gsAllRange.Count + " total=" + allRangeSum.ToString("0.#"));

                // e) 跨窗口会话：2025-12-31 23:40 → 2026-01-01 00:20（40 分钟），查询 2026-01
                var winList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Win.exe", Name = "WinGame",
                        StartLocal = "2025-12-31 23:40:00", EndLocal = "2026-01-01 00:20:00", DurationSec = 2400,
                        AvgFps = 60, Low1Pct = 40, AvgGpuPowerW = 120 },
                    new UsageSession { ExePath = "D:/Games/Win.exe", Name = "WinGame",
                        StartLocal = "2026-01-10 10:00:00", EndLocal = "2026-01-10 10:40:00", DurationSec = 2400,
                        AvgFps = 90, Low1Pct = 80, AvgGpuPowerW = 180 }
                };
                var gsWinJanS = UsageCalendar.GameStats(winList, 2026, 1, StatsRange.Month, RunCountMode.ByStart);
                var gsWinJanA = UsageCalendar.GameStats(winList, 2026, 1, StatsRange.Month, RunCountMode.ByActiveDay);
                var gsWinDecS = UsageCalendar.GameStats(winList, 2025, 12, StatsRange.Month, RunCountMode.ByStart);
                var gsWinJanB = UsageCalendar.Build(winList, 2026, 1, RunCountMode.ByStart);
                var wJan = gsWinJanS.Count == 1 ? gsWinJanS[0] : null;
                var wJanA = gsWinJanA.Count == 1 ? gsWinJanA[0] : null;
                var wDec = gsWinDecS.Count == 1 ? gsWinDecS[0] : null;
                check("GameStats 跨窗口：1 月时长=20 分钟(1200s)+整场 2400=3600，Sessions=2，ByStart 只算 1 月起始的 1 次（与 Build 一致）",
                    wJan != null && Math.Abs(wJan.DurationSec - 3600) < 0.01 && wJan.Sessions == 2 && wJan.Runs == 1
                    && CalSameStats(gsWinJanS, gsWinJanB.Games),
                    wJan == null ? "count=0" : string.Format("dur={0:0.#} sessions={1} runs={2}", wJan.DurationSec, wJan.Sessions, wJan.Runs));
                check("GameStats 跨窗口：ByActiveDay 计 2 次（跨年会话 1/1 为活跃日 + 1/10 会话）",
                    wJanA != null && wJanA.Runs == 2 && wJanA.Sessions == 2 && Math.Abs(wJanA.DurationSec - 3600) < 0.01,
                    wJanA == null ? "count=0" : string.Format("runs={0} sessions={1}", wJanA.Runs, wJanA.Sessions));
                check("GameStats 跨窗口：均值按 1 月内 20 分钟权重加权（FPS=(60×1200+90×2400)/3600=80，Low=66.667，GPU 功耗=160）",
                    wJan != null && CalNear(wJan.AvgFps, 80) && CalNear(wJan.Low1Pct, 66.667) && CalNear(wJan.AvgGpuPowerW, 160),
                    wJan == null ? "-" : string.Format("fps={0} low={1} gpuW={2}", wJan.AvgFps, wJan.Low1Pct, wJan.AvgGpuPowerW));
                check("GameStats 跨窗口：2025-12 只算 12/31 的 1200s（起始日在 12 月 ByStart 计 1 次，均值 60）",
                    wDec != null && Math.Abs(wDec.DurationSec - 1200) < 0.01 && wDec.Runs == 1 && wDec.Sessions == 1 && CalNear(wDec.AvgFps, 60),
                    wDec == null ? "count=0" : string.Format("dur={0:0.#} runs={1} sessions={2} fps={3}", wDec.DurationSec, wDec.Runs, wDec.Sessions, wDec.AvgFps));

                // f) 身份合并；空/null/脏数据安全跳过；非法年月与 Build 一致抛
                var gsId = UsageCalendar.GameStats(idList, 2027, 5, StatsRange.Month, RunCountMode.ByStart);
                check("GameStats 身份：与 Build.Games 逐项一致；同名不同 ExePath 分开，空 ExePath 按名合并（GameY+gamey.exe）",
                    CalSameStats(gsId, mId.Games) && gsId.Count == 3
                    && gsId[0].Name == "GameX" && gsId[0].ExePath == "D:/A/game.exe"
                    && gsId[1].Name == "GameY" && gsId[1].ExePath == "" && gsId[1].Sessions == 2 && gsId[1].Runs == 2
                    && CalNear(gsId[1].AvgFps, 58)
                    && gsId[2].Name == "GameX" && gsId[2].ExePath == "D:/B/game.exe",
                    "stats=" + CalNames(gsId));
                var gsEmptyM = UsageCalendar.GameStats(new List<UsageSession>(), 2026, 2, StatsRange.Month, RunCountMode.ByStart);
                var gsNullM = UsageCalendar.GameStats(null, 2026, 2, StatsRange.Month, RunCountMode.ByActiveDay);
                var gsNull3 = UsageCalendar.GameStats(null, 2026, 2, StatsRange.Last3Months, RunCountMode.ByStart);
                var gsNullY = UsageCalendar.GameStats(null, 2026, 2, StatsRange.Year, RunCountMode.ByStart);
                var gsNullAll = UsageCalendar.GameStats(null, 2026, 2, StatsRange.All, RunCountMode.ByStart);
                check("GameStats：空列表/null 输入各范围均返回空列表（不抛异常）",
                    gsEmptyM != null && gsEmptyM.Count == 0 && gsNullM != null && gsNullM.Count == 0
                    && gsNull3 != null && gsNull3.Count == 0 && gsNullY != null && gsNullY.Count == 0
                    && gsNullAll != null && gsNullAll.Count == 0,
                    string.Format("{0}/{1}/{2}/{3}/{4}", gsEmptyM == null ? -1 : gsEmptyM.Count, gsNullM == null ? -1 : gsNullM.Count,
                        gsNull3 == null ? -1 : gsNull3.Count, gsNullY == null ? -1 : gsNullY.Count, gsNullAll == null ? -1 : gsNullAll.Count));
                var dirtyList = new List<UsageSession>
                {
                    null,
                    new UsageSession { ExePath = "D:/Games/Bad.exe", Name = "NoTime", StartLocal = "not-a-date", EndLocal = "", DurationSec = 600 },
                    new UsageSession { ExePath = "D:/Games/Bad.exe", Name = "BlankTime", StartLocal = "", EndLocal = "", DurationSec = 600 },
                    new UsageSession { ExePath = "D:/Games/Bad.exe", Name = "NaN", StartLocal = "2026-12-05 10:00:00", EndLocal = "2026-12-05 11:00:00", DurationSec = double.NaN },
                    new UsageSession { ExePath = "D:/Games/Bad.exe", Name = "Inf", StartLocal = "2026-12-05 10:00:00", EndLocal = "2026-12-05 11:00:00", DurationSec = double.PositiveInfinity },
                    new UsageSession { ExePath = "D:/Games/Bad.exe", Name = "Zero", StartLocal = "2026-12-05 10:00:00", EndLocal = "2026-12-05 11:00:00", DurationSec = 0 },
                    new UsageSession { ExePath = "D:/Games/Bad.exe", Name = "Neg", StartLocal = "2026-12-05 10:00:00", EndLocal = "2026-12-05 11:00:00", DurationSec = -100 }
                };
                var gsDirtyM = UsageCalendar.GameStats(dirtyList, 2026, 12, StatsRange.Month, RunCountMode.ByStart);
                var gsDirtyA = UsageCalendar.GameStats(dirtyList, 2026, 12, StatsRange.All, RunCountMode.ByActiveDay);
                check("GameStats：null 项/非法时间/NaN/Infinity/0/负时长全部安全跳过",
                    gsDirtyM != null && gsDirtyM.Count == 0 && gsDirtyA != null && gsDirtyA.Count == 0,
                    string.Format("Month={0} All={1}", gsDirtyM == null ? -1 : gsDirtyM.Count, gsDirtyA == null ? -1 : gsDirtyA.Count));
                bool threwMonth = false, threwYear = false;
                try { UsageCalendar.GameStats(null, 2026, 13, StatsRange.Month, RunCountMode.ByStart); }
                catch (ArgumentOutOfRangeException) { threwMonth = true; }
                try { UsageCalendar.GameStats(null, 0, 1, StatsRange.All, RunCountMode.ByStart); }
                catch (ArgumentOutOfRangeException) { threwYear = true; }
                var gsMax = UsageCalendar.GameStats(null, 9999, 12, StatsRange.Month, RunCountMode.ByStart);
                var gsMin = UsageCalendar.GameStats(null, 1, 1, StatsRange.Last3Months, RunCountMode.ByStart);
                check("GameStats：非法月份 13 / 年份 0 抛 ArgumentOutOfRangeException（同 Build）；0001-01 与 9999-12 边界不溢出",
                    threwMonth && threwYear && gsMax != null && gsMax.Count == 0 && gsMin != null && gsMin.Count == 0,
                    "月份13抛=" + threwMonth + " 年份0抛=" + threwYear);

                // 9) FormatDuration 固定文案
                string f0 = UsageCalendar.FormatDuration(0);
                string fNeg = UsageCalendar.FormatDuration(-5);
                string f38 = UsageCalendar.FormatDuration(38);
                string f60 = UsageCalendar.FormatDuration(60);
                string f125 = UsageCalendar.FormatDuration(125);
                string f3600 = UsageCalendar.FormatDuration(3600);
                string f3720 = UsageCalendar.FormatDuration(3720);
                string f86400 = UsageCalendar.FormatDuration(86400);
                check("FormatDuration：0/-5/38/60/125 → 0 秒/0 秒/38 秒/1 分钟/2 分钟",
                    f0 == "0 秒" && fNeg == "0 秒" && f38 == "38 秒" && f60 == "1 分钟" && f125 == "2 分钟",
                    f0 + " | " + fNeg + " | " + f38 + " | " + f60 + " | " + f125);
                check("FormatDuration：3600/3720/86400 → 1 小时/1 小时 2 分/24 小时",
                    f3600 == "1 小时" && f3720 == "1 小时 2 分" && f86400 == "24 小时",
                    f3600 + " | " + f3720 + " | " + f86400);

                // ===== v3.2.0：单游戏档案（GameCalendar / GameMonthlyTrend / GameSessionList）=====

                // 10) GameCalendar：形状 / 逐日拆分 / 总时长 / HeatLevel 相对该游戏自己的最大日（不是全局最大）
                var gcA = UsageCalendar.GameCalendar(listA, 2026, 12, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByStart);
                bool gcShape = gcA.Days.Count == 31
                    && gcA.Days[0].Date == new DateTime(2026, 12, 1) && gcA.Days[30].Date == new DateTime(2026, 12, 31)
                    && gcA.Year == 2026 && gcA.Month == 12;
                bool gcAllGamesEmpty = true;
                for (int i = 0; i < gcA.Days.Count; i++) if (gcA.Days[i].Games != "") gcAllGamesEmpty = false;
                check("GameCalendar：Days=31 首尾正确，12/1=7200/2次/Heat4、12/2=900/1次/Heat1、12/3 全 0；总 8100 / ActiveDays=2 / Runs=3；Games 全空（Heat 按该游戏自身最大日 7200，非全局 12/2 的 2700）",
                    gcShape && gcAllGamesEmpty
                    && Math.Abs(gcA.Days[0].DurationSec - 7200) < 0.01 && gcA.Days[0].Runs == 2 && gcA.Days[0].HeatLevel == 4
                    && Math.Abs(gcA.Days[1].DurationSec - 900) < 0.01 && gcA.Days[1].Runs == 1 && gcA.Days[1].HeatLevel == 1
                    && gcA.Days[2].DurationSec == 0 && gcA.Days[2].Runs == 0 && gcA.Days[2].HeatLevel == 0
                    && Math.Abs(gcA.TotalDurationSec - 8100) < 0.01 && gcA.ActiveDays == 2 && gcA.Runs == 3,
                    string.Format("d1={0:0.#}/{1}/h{2} d2={3:0.#}/{4}/h{5} total={6:0.#} active={7} runs={8}",
                        gcA.Days[0].DurationSec, gcA.Days[0].Runs, gcA.Days[0].HeatLevel,
                        gcA.Days[1].DurationSec, gcA.Days[1].Runs, gcA.Days[1].HeatLevel,
                        gcA.TotalDurationSec, gcA.ActiveDays, gcA.Runs));

                // 11) GameCalendar 跨零点：两天各 1800；ByStart 只算开始日，ByActiveDay 两日各 1 次
                var gcCrossS = UsageCalendar.GameCalendar(crossSame, 2026, 12, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByStart);
                var gcCrossA = UsageCalendar.GameCalendar(crossSame, 2026, 12, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByActiveDay);
                check("GameCalendar 跨零点：12/10、12/11 各 1800（总 3600 / ActiveDays=2）；ByStart 次数 1/0 共 1；ByActiveDay 两日各 1 共 2；两日均 Heat4",
                    Math.Abs(gcCrossS.Days[9].DurationSec - 1800) < 0.01 && Math.Abs(gcCrossS.Days[10].DurationSec - 1800) < 0.01
                    && Math.Abs(gcCrossS.TotalDurationSec - 3600) < 0.01 && gcCrossS.ActiveDays == 2
                    && gcCrossS.Days[9].Runs == 1 && gcCrossS.Days[10].Runs == 0 && gcCrossS.Runs == 1
                    && gcCrossA.Days[9].Runs == 1 && gcCrossA.Days[10].Runs == 1 && gcCrossA.Runs == 2
                    && Math.Abs(gcCrossA.TotalDurationSec - 3600) < 0.01
                    && gcCrossS.Days[9].HeatLevel == 4 && gcCrossS.Days[10].HeatLevel == 4,
                    string.Format("ByStart {0}/{1} 共{2}；ByActiveDay {3}/{4} 共{5}",
                        gcCrossS.Days[9].Runs, gcCrossS.Days[10].Runs, gcCrossS.Runs,
                        gcCrossA.Days[9].Runs, gcCrossA.Days[10].Runs, gcCrossA.Runs));

                // 12) GameCalendar 不存在的游戏全 0；null 会话安全（平年 2 月 28 天 / 闰年 29 天）
                var gcNone = UsageCalendar.GameCalendar(listA, 2026, 12, "D:/Games/Nope.exe", "Nope", RunCountMode.ByStart);
                bool gcNoneZero = gcNone != null && gcNone.Days.Count == 31
                    && gcNone.TotalDurationSec == 0 && gcNone.Runs == 0 && gcNone.ActiveDays == 0;
                for (int i = 0; gcNoneZero && i < gcNone.Days.Count; i++)
                {
                    var d = gcNone.Days[i];
                    if (d.Date != new DateTime(2026, 12, i + 1) || d.DurationSec != 0 || d.Runs != 0
                        || d.HeatLevel != 0 || d.Games != "") gcNoneZero = false;
                }
                var gcNullFeb = UsageCalendar.GameCalendar(null, 2026, 2, "", "X", RunCountMode.ByActiveDay);
                var gcNullLeap = UsageCalendar.GameCalendar(null, 2028, 2, "", "X", RunCountMode.ByActiveDay);
                check("GameCalendar：不存在的游戏 → 整月全 0（Days 仍 31）；null 会话安全，2026-02=28 格 / 2028-02=29 格",
                    gcNoneZero && gcNullFeb != null && gcNullFeb.Days.Count == 28 && gcNullFeb.TotalDurationSec == 0
                    && gcNullFeb.Runs == 0 && gcNullFeb.ActiveDays == 0
                    && gcNullLeap != null && gcNullLeap.Days.Count == 29 && gcNullLeap.TotalDurationSec == 0
                    && gcNullLeap.Days[28].Date == new DateTime(2028, 2, 29),
                    string.Format("none={0} 2026-02={1} 2028-02={2}", gcNone == null ? -1 : gcNone.Days.Count,
                        gcNullFeb == null ? -1 : gcNullFeb.Days.Count, gcNullLeap == null ? -1 : gcNullLeap.Days.Count));

                // 13) GameCalendar 身份匹配：带路径只按路径（忽略名字与大小写/空白）；空路径按规范化名合并
                var gcPath = UsageCalendar.GameCalendar(idList, 2027, 5, "  d:/A/GAME.EXE  ", "随便写的名字", RunCountMode.ByStart);
                var gcByName = UsageCalendar.GameCalendar(idList, 2027, 5, "   ", "GameY", RunCountMode.ByStart);
                var gcByNameAlt = UsageCalendar.GameCalendar(idList, 2027, 5, "", "gamey.exe", RunCountMode.ByStart);
                var gcNameNoPath = UsageCalendar.GameCalendar(idList, 2027, 5, "", "GameX", RunCountMode.ByStart);
                check("GameCalendar 身份：传 (ExePath, Name) 仅按路径命中（大小写/空白无关，只中 A 的 3600 不混 B）；空路径按名合并 GameY+gamey.exe=3000/2次；空路径查带路径同名 GameX → 0",
                    gcPath.Days.Count == 31 && Math.Abs(gcPath.TotalDurationSec - 3600) < 0.01 && gcPath.Runs == 1
                    && Math.Abs(gcPath.Days[0].DurationSec - 3600) < 0.01 && gcPath.Days[0].Runs == 1 && gcPath.Days[0].HeatLevel == 4
                    && gcPath.Days[1].DurationSec == 0
                    && Math.Abs(gcByName.TotalDurationSec - 3000) < 0.01 && gcByName.Runs == 2 && gcByName.ActiveDays == 1
                    && Math.Abs(gcByName.Days[1].DurationSec - 3000) < 0.01 && gcByName.Days[1].Runs == 2 && gcByName.Days[1].HeatLevel == 4
                    && Math.Abs(gcByNameAlt.TotalDurationSec - 3000) < 0.01 && gcByNameAlt.Runs == 2
                    && gcNameNoPath.TotalDurationSec == 0 && gcNameNoPath.Runs == 0,
                    string.Format("path={0:0.#}/{1} byName={2:0.#}/{3} byNameAlt={4:0.#}/{5} nameNoPath={6:0.#}",
                        gcPath.TotalDurationSec, gcPath.Runs, gcByName.TotalDurationSec, gcByName.Runs,
                        gcByNameAlt.TotalDurationSec, gcByNameAlt.Runs, gcNameNoPath.TotalDurationSec));

                // 14) GameCalendar 非法年月抛（同 Build）；9999-12 不溢出
                bool threwGcMonth = false, threwGcYear = false, threwGcZero = false;
                try { UsageCalendar.GameCalendar(null, 2026, 13, "a", "b", RunCountMode.ByStart); }
                catch (ArgumentOutOfRangeException) { threwGcMonth = true; }
                try { UsageCalendar.GameCalendar(null, 0, 1, "a", "b", RunCountMode.ByStart); }
                catch (ArgumentOutOfRangeException) { threwGcYear = true; }
                try { UsageCalendar.GameCalendar(null, 2026, 0, "a", "b", RunCountMode.ByActiveDay); }
                catch (ArgumentOutOfRangeException) { threwGcZero = true; }
                var gcMaxY = UsageCalendar.GameCalendar(listA, 9999, 12, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByStart);
                check("GameCalendar：非法 2026-13 / 0000-01 / 2026-00 抛 ArgumentOutOfRangeException；9999-12 正常返回 31 格不溢出",
                    threwGcMonth && threwGcYear && threwGcZero
                    && gcMaxY != null && gcMaxY.Days.Count == 31 && gcMaxY.TotalDurationSec == 0 && gcMaxY.Runs == 0
                    && gcMaxY.Days[30].Date == new DateTime(9999, 12, 31),
                    "13抛=" + threwGcMonth + " 年0抛=" + threwGcYear + " 月0抛=" + threwGcZero);

                // 15) GameMonthlyTrend：长度 / 新→旧顺序 / 无记录月零填充
                var trA = UsageCalendar.GameMonthlyTrend(listA, 2026, 12, 3, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByStart);
                check("GameMonthlyTrend：长度=3，新→旧 [2026-12=8100/3次, 2026-11=0, 2026-10=0]，无记录月零填充",
                    trA != null && trA.Count == 3
                    && trA[0].Year == 2026 && trA[0].Month == 12 && Math.Abs(trA[0].DurationSec - 8100) < 0.01 && trA[0].Runs == 3
                    && trA[1].Year == 2026 && trA[1].Month == 11 && trA[1].DurationSec == 0 && trA[1].Runs == 0
                    && trA[2].Year == 2026 && trA[2].Month == 10 && trA[2].DurationSec == 0 && trA[2].Runs == 0,
                    trA == null || trA.Count != 3 ? "count=" + (trA == null ? -1 : trA.Count)
                        : string.Format("[{0:0000}-{1:00} {2:0.#}/{3}, {4:0000}-{5:00} {6:0.#}/{7}, {8:0000}-{9:00} {10:0.#}/{11}]",
                            trA[0].Year, trA[0].Month, trA[0].DurationSec, trA[0].Runs,
                            trA[1].Year, trA[1].Month, trA[1].DurationSec, trA[1].Runs,
                            trA[2].Year, trA[2].Month, trA[2].DurationSec, trA[2].Runs));

                // 16) GameMonthlyTrend：跨月会话分月计入 + 终点跨年（month=1）+ 两种 mode 的 Runs
                var trWinS = UsageCalendar.GameMonthlyTrend(winList, 2026, 1, 3, "D:/Games/Win.exe", "WinGame", RunCountMode.ByStart);
                var trWinA = UsageCalendar.GameMonthlyTrend(winList, 2026, 1, 3, "D:/Games/Win.exe", "WinGame", RunCountMode.ByActiveDay);
                bool trWinSOk = trWinS != null && trWinS.Count == 3
                    && trWinS[0].Year == 2026 && trWinS[0].Month == 1 && Math.Abs(trWinS[0].DurationSec - 3600) < 0.01 && trWinS[0].Runs == 1
                    && trWinS[1].Year == 2025 && trWinS[1].Month == 12 && Math.Abs(trWinS[1].DurationSec - 1200) < 0.01 && trWinS[1].Runs == 1
                    && trWinS[2].Year == 2025 && trWinS[2].Month == 11 && trWinS[2].DurationSec == 0 && trWinS[2].Runs == 0;
                bool trWinAOk = trWinA != null && trWinA.Count == 3
                    && trWinA[0].Year == 2026 && trWinA[0].Month == 1 && Math.Abs(trWinA[0].DurationSec - 3600) < 0.01 && trWinA[0].Runs == 2
                    && trWinA[1].Year == 2025 && trWinA[1].Month == 12 && Math.Abs(trWinA[1].DurationSec - 1200) < 0.01 && trWinA[1].Runs == 1
                    && trWinA[2].Year == 2025 && trWinA[2].Month == 11 && trWinA[2].DurationSec == 0 && trWinA[2].Runs == 0;
                check("GameMonthlyTrend 跨年：终点 2026-01 往前 3 月 → [2026-01 3600, 2025-12 1200, 2025-11 0]；跨月会话分月计入；ByStart 1/1，ByActiveDay 2/1",
                    trWinSOk && trWinAOk,
                    "ByStart=" + (trWinS == null || trWinS.Count != 3 ? "?" : string.Format("{0:0.#}/{1},{2:0.#}/{3}", trWinS[0].DurationSec, trWinS[0].Runs, trWinS[1].DurationSec, trWinS[1].Runs))
                    + " ByActiveDay=" + (trWinA == null || trWinA.Count != 3 ? "?" : string.Format("{0:0.#}/{1},{2:0.#}/{3}", trWinA[0].DurationSec, trWinA[0].Runs, trWinA[1].DurationSec, trWinA[1].Runs)));

                // 17) GameMonthlyTrend：months<=0 空 / 非法年月抛 / null 会话零填充
                var trZeroM = UsageCalendar.GameMonthlyTrend(listA, 2026, 12, 0, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByStart);
                var trNegM = UsageCalendar.GameMonthlyTrend(listA, 2026, 12, -5, "D:/Games/Alpha.exe", "Alpha", RunCountMode.ByActiveDay);
                var trNull = UsageCalendar.GameMonthlyTrend(null, 2026, 1, 2, "a.exe", "a", RunCountMode.ByActiveDay);
                bool threwTrMonth = false, threwTrYear = false;
                try { UsageCalendar.GameMonthlyTrend(null, 2026, 13, 3, "a", "b", RunCountMode.ByStart); }
                catch (ArgumentOutOfRangeException) { threwTrMonth = true; }
                try { UsageCalendar.GameMonthlyTrend(null, 0, 1, 3, "a", "b", RunCountMode.ByStart); }
                catch (ArgumentOutOfRangeException) { threwTrYear = true; }
                check("GameMonthlyTrend：months=0 / -5 返回空列表；非法 2026-13 / 0000-01 抛；null 会话 → 长度 2 的零值 [2026-01, 2025-12]",
                    trZeroM != null && trZeroM.Count == 0 && trNegM != null && trNegM.Count == 0
                    && threwTrMonth && threwTrYear
                    && trNull != null && trNull.Count == 2
                    && trNull[0].Year == 2026 && trNull[0].Month == 1 && trNull[0].DurationSec == 0 && trNull[0].Runs == 0
                    && trNull[1].Year == 2025 && trNull[1].Month == 12 && trNull[1].DurationSec == 0 && trNull[1].Runs == 0,
                    string.Format("zero={0} neg={1} nullCount={2} 抛={3}/{4}",
                        trZeroM == null ? -1 : trZeroM.Count, trNegM == null ? -1 : trNegM.Count,
                        trNull == null ? -1 : trNull.Count, threwTrMonth, threwTrYear));

                // 18) 与 GameStats 月度汇总对齐：对每个游戏 detail/trend[0] 的 Duration/Runs 都等于 GameStats（两种 mode）
                bool calAlign = true;
                string calAlignWhy = "";
                Action<IList<UsageSession>, int, int> alignMonth = (src, ay, am) =>
                {
                    for (int mi = 0; mi < 2; mi++)
                    {
                        RunCountMode md = mi == 0 ? RunCountMode.ByStart : RunCountMode.ByActiveDay;
                        var stats = UsageCalendar.GameStats(src, ay, am, StatsRange.Month, md);
                        for (int gi = 0; gi < stats.Count; gi++)
                        {
                            var g = stats[gi];
                            var det = UsageCalendar.GameCalendar(src, ay, am, g.ExePath, g.Name, md);
                            var tr = UsageCalendar.GameMonthlyTrend(src, ay, am, 1, g.ExePath, g.Name, md);
                            double daySum = 0;
                            for (int di = 0; di < det.Days.Count; di++) daySum += det.Days[di].DurationSec;
                            bool ok = Math.Abs(det.TotalDurationSec - g.DurationSec) < 0.01
                                && Math.Abs(daySum - g.DurationSec) < 0.01
                                && det.Runs == g.Runs
                                && tr != null && tr.Count == 1 && tr[0].Year == ay && tr[0].Month == am
                                && Math.Abs(tr[0].DurationSec - g.DurationSec) < 0.01 && tr[0].Runs == g.Runs
                                && Math.Abs(det.TotalDurationSec - tr[0].DurationSec) < 0.01 && det.Runs == tr[0].Runs;
                            if (!ok)
                            {
                                calAlign = false;
                                if (calAlignWhy.Length == 0)
                                    calAlignWhy = string.Format("{0:0000}-{1:00} {2} {3} stats={4:0.#}/{5} detail={6:0.#}/{7} trend={8:0.#}/{9}",
                                        ay, am, g.Name, md, g.DurationSec, g.Runs, det.TotalDurationSec, det.Runs,
                                        tr != null && tr.Count > 0 ? tr[0].DurationSec : -1, tr != null && tr.Count > 0 ? tr[0].Runs : -1);
                            }
                        }
                    }
                };
                alignMonth(listA, 2026, 12);
                alignMonth(chList, 2027, 8);
                alignMonth(winList, 2026, 1);
                alignMonth(idList, 2027, 5);
                check("对齐 GameStats：listA/chList/winList/idList 两种 mode 下，每个游戏的 GameCalendar 逐日之和/合计时长/Runs 与 GameMonthlyTrend[0] 均等于 GameStats 月度汇总",
                    calAlign, calAlignWhy.Length == 0 ? "全部一致" : calAlignWhy);

                // 19) 年份边界防溢出：0001-01 往前下溢按 0001-01 零值占位；9999-12 往前 120 个月精确
                var trMin = UsageCalendar.GameMonthlyTrend(null, 1, 1, 3, "X.exe", "X", RunCountMode.ByStart);
                bool trMinOk = trMin != null && trMin.Count == 3;
                for (int i = 0; trMinOk && i < trMin.Count; i++)
                {
                    if (trMin[i].Year != 1 || trMin[i].Month != 1 || trMin[i].DurationSec != 0 || trMin[i].Runs != 0)
                        trMinOk = false;
                }
                var trMax = UsageCalendar.GameMonthlyTrend(null, 9999, 12, 120, "X.exe", "X", RunCountMode.ByActiveDay);
                bool trMaxOk = trMax != null && trMax.Count == 120
                    && trMax[0].Year == 9999 && trMax[0].Month == 12
                    && trMax[1].Year == 9999 && trMax[1].Month == 11
                    && trMax[119].Year == 9990 && trMax[119].Month == 1
                    && trMax[0].DurationSec == 0 && trMax[119].Runs == 0;
                check("GameMonthlyTrend 边界：0001-01 往前 3 个月不抛、长度 3 且全为 0001-01 零值；9999-12 往前 120 个月长度 120，[0]=9999-12、[1]=9999-11、[119]=9990-01",
                    trMinOk && trMaxOk,
                    string.Format("minCount={0} minOk={1} maxCount={2} maxFirst={3} maxLast={4}",
                        trMin == null ? -1 : trMin.Count, trMinOk, trMax == null ? -1 : trMax.Count,
                        trMax == null || trMax.Count == 0 ? "-" : trMax[0].Year + "-" + trMax[0].Month,
                        trMax == null || trMax.Count < 120 ? "-" : trMax[trMax.Count - 1].Year + "-" + trMax[trMax.Count - 1].Month));

                // 20) GameSessionList：只返回该游戏 + 按开始时间倒序（最新在前）+ 返回原对象引用
                var slA = UsageCalendar.GameSessionList(listA, "D:/Games/Alpha.exe", "Alpha");
                bool slOrderOk = slA != null && slA.Count == 3
                    && ReferenceEquals(slA[0], listA[3]) && ReferenceEquals(slA[1], listA[1]) && ReferenceEquals(slA[2], listA[0]);
                check("GameSessionList：只返回 Alpha 的 3 场（不含 Beta），按开始时间降序 12/2 21:00 → 12/1 12:00 → 12/1 10:00，且为原对象引用",
                    slOrderOk,
                    slA == null ? "null" : string.Format("count={0} 首={1} 尾={2}", slA.Count,
                        slA.Count > 0 ? slA[0].StartLocal : "-", slA.Count > 0 ? slA[slA.Count - 1].StartLocal : "-"));

                // 21) GameSessionList：解析失败排最后且保持相对顺序；脏时长（0/NaN/Infinity）/null 项/别的游戏跳过；不改原列表
                var sessOrder = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "not-a-date", EndLocal = "", DurationSec = 100 },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "2026-12-03 10:00:00", EndLocal = "2026-12-03 10:10:00", DurationSec = 100 },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "", EndLocal = "", DurationSec = 100 },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "2026-12-05 10:00:00", EndLocal = "2026-12-05 10:10:00", DurationSec = 100 },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "2026-12-01 10:00:00", EndLocal = "2026-12-01 10:10:00", DurationSec = 100 },
                    new UsageSession { ExePath = "D:/Games/Other.exe", Name = "Other", StartLocal = "2026-12-09 10:00:00", EndLocal = "2026-12-09 10:10:00", DurationSec = 100 },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "2026-12-02 10:00:00", EndLocal = "2026-12-02 10:10:00", DurationSec = 0 },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "2026-12-02 10:00:00", EndLocal = "2026-12-02 10:10:00", DurationSec = double.NaN },
                    new UsageSession { ExePath = "D:/Games/Order.exe", Name = "Order", StartLocal = "2026-12-02 10:00:00", EndLocal = "2026-12-02 10:10:00", DurationSec = double.PositiveInfinity },
                    null
                };
                var slOrd = UsageCalendar.GameSessionList(sessOrder, "D:/Games/Order.exe", "Order");
                bool slOrdOk = slOrd != null && slOrd.Count == 5
                    && ReferenceEquals(slOrd[0], sessOrder[3]) && slOrd[0].StartLocal == "2026-12-05 10:00:00"
                    && ReferenceEquals(slOrd[1], sessOrder[1]) && slOrd[1].StartLocal == "2026-12-03 10:00:00"
                    && ReferenceEquals(slOrd[2], sessOrder[4]) && slOrd[2].StartLocal == "2026-12-01 10:00:00"
                    && ReferenceEquals(slOrd[3], sessOrder[0]) && slOrd[3].StartLocal == "not-a-date"
                    && ReferenceEquals(slOrd[4], sessOrder[2]) && slOrd[4].StartLocal == "";
                bool sessOrderSrcOk = sessOrder.Count == 10
                    && sessOrder[0].StartLocal == "not-a-date" && sessOrder[1].StartLocal == "2026-12-03 10:00:00"
                    && sessOrder[4].StartLocal == "2026-12-01 10:00:00" && sessOrder[3].StartLocal == "2026-12-05 10:00:00"
                    && sessOrder[6].DurationSec == 0;
                check("GameSessionList：降序 12/05→12/03→12/01，解析失败（not-a-date、空串）排最后且保持原相对顺序；0/NaN/Infinity/null/别的游戏跳过；原列表顺序与内容不变",
                    slOrdOk && sessOrderSrcOk,
                    slOrd == null ? "null" : string.Format("count={0} 顺序={1} 原列表未变={2}", slOrd.Count,
                        slOrd.Count == 5 ? slOrd[0].StartLocal + " > " + slOrd[1].StartLocal + " > " + slOrd[2].StartLocal + " > " + slOrd[3].StartLocal + " > (" + slOrd[4].StartLocal + ")" : "?",
                        sessOrderSrcOk));

                // 22) GameSessionList：跨零点/跨月会话整场只出现一次（不拆分、不去重丢场），原对象字段不被改写
                var slCross = UsageCalendar.GameSessionList(crossSame, "D:/Games/Alpha.exe", "Alpha");
                var slSpan = UsageCalendar.GameSessionList(crossMonth, "D:/Games/Gamma.exe", "Gamma");
                check("GameSessionList：跨零点会话整场只 1 条（3600s，起止时间不变）；跨月会话整场只 1 条（3000s，起止时间不变）",
                    slCross != null && slCross.Count == 1 && ReferenceEquals(slCross[0], crossSame[0])
                    && crossSame[0].DurationSec == 3600 && crossSame[0].StartLocal == "2026-12-10 23:30:00" && crossSame[0].EndLocal == "2026-12-11 00:30:00"
                    && slSpan != null && slSpan.Count == 1 && ReferenceEquals(slSpan[0], crossMonth[0])
                    && crossMonth[0].DurationSec == 3000 && crossMonth[0].StartLocal == "2027-01-31 23:40:00" && crossMonth[0].EndLocal == "2027-02-01 00:30:00",
                    string.Format("crossSame={0} crossMonth={1}", slCross == null ? -1 : slCross.Count, slSpan == null ? -1 : slSpan.Count));

                // 23) GameSessionList：null 输入 / 无匹配 / 全 null 项均安全返回空列表
                var slNull = UsageCalendar.GameSessionList(null, "a.exe", "a");
                var slNoHit = UsageCalendar.GameSessionList(listA, "D:/Games/Nope.exe", "Nope");
                var slNullItems = UsageCalendar.GameSessionList(new List<UsageSession> { null, null }, "", "");
                check("GameSessionList：sessions=null 返回空列表（非 null）、无匹配返回空、列表全 null 项安全",
                    slNull != null && slNull.Count == 0 && slNoHit != null && slNoHit.Count == 0
                    && slNullItems != null && slNullItems.Count == 0,
                    string.Format("{0}/{1}/{2}", slNull == null ? -1 : slNull.Count, slNoHit == null ? -1 : slNoHit.Count,
                        slNullItems == null ? -1 : slNullItems.Count));

                // ===== v3.4.0：预估耗能（EstimateEnergyWh / FormatEnergyWh / EnergyWh / TotalEnergyWh）=====

                // 24) EstimateEnergyWh：双功耗 / 单功耗 / 都缺 / 都为 0
                double? eBoth = UsageCalendar.EstimateEnergyWh(60, 150, 3600);
                double? eCpuOnly = UsageCalendar.EstimateEnergyWh(60, null, 1800);
                double? eGpuOnly = UsageCalendar.EstimateEnergyWh(null, 150, 3600);
                double? eNone = UsageCalendar.EstimateEnergyWh(null, null, 3600);
                double? eZero = UsageCalendar.EstimateEnergyWh(0, 0, 3600);
                check("EstimateEnergyWh：60+150W×3600s=210；仅 cpu 60W×1800s=30；仅 gpu 150W×3600s=150；都缺=null；都为 0=0",
                    CalNear(eBoth, 210) && CalNear(eCpuOnly, 30) && CalNear(eGpuOnly, 150)
                    && !eNone.HasValue && eZero.HasValue && eZero.Value == 0,
                    string.Format("{0}/{1}/{2}/{3}/{4}", eBoth, eCpuOnly, eGpuOnly, eNone, eZero));

                // 25) EstimateEnergyWh：无效时长与脏功耗
                double? eDur0 = UsageCalendar.EstimateEnergyWh(60, 150, 0);
                double? eDurNeg = UsageCalendar.EstimateEnergyWh(60, 150, -5);
                double? eDurNaN = UsageCalendar.EstimateEnergyWh(60, 150, double.NaN);
                double? eDurInf = UsageCalendar.EstimateEnergyWh(60, 150, double.PositiveInfinity);
                double? eBadAll = UsageCalendar.EstimateEnergyWh(double.NaN, -5, 3600);
                double? eBadOne = UsageCalendar.EstimateEnergyWh(60, double.NaN, 3600);
                check("EstimateEnergyWh：时长 0/-5/NaN/Infinity → null；功耗 NaN/负数视为缺失（全脏→null，cpu 60 + gpu NaN → 60）",
                    !eDur0.HasValue && !eDurNeg.HasValue && !eDurNaN.HasValue && !eDurInf.HasValue
                    && !eBadAll.HasValue && CalNear(eBadOne, 60),
                    string.Format("dur={0}/{1}/{2}/{3} allBad={4} oneBad={5}", eDur0, eDurNeg, eDurNaN, eDurInf, eBadAll, eBadOne));

                // 26) FormatEnergyWh：Wh 整数档
                string fe0 = UsageCalendar.FormatEnergyWh(0);
                string fe53 = UsageCalendar.FormatEnergyWh(53);
                string fe9994 = UsageCalendar.FormatEnergyWh(999.4);
                string feNeg = UsageCalendar.FormatEnergyWh(-3);
                string feNaN = UsageCalendar.FormatEnergyWh(double.NaN);
                check("FormatEnergyWh：0→0 Wh，53→53 Wh，999.4→999 Wh，负/NaN→0 Wh",
                    fe0 == "0 Wh" && fe53 == "53 Wh" && fe9994 == "999 Wh" && feNeg == "0 Wh" && feNaN == "0 Wh",
                    fe0 + " | " + fe53 + " | " + fe9994 + " | " + feNeg + " | " + feNaN);

                // 27) FormatEnergyWh：kWh 档
                string fe9996 = UsageCalendar.FormatEnergyWh(999.6);
                string fe1000 = UsageCalendar.FormatEnergyWh(1000);
                string fe2430 = UsageCalendar.FormatEnergyWh(2430);
                check("FormatEnergyWh：999.6→1.00 kWh，1000→1.00 kWh，2430→2.43 kWh",
                    fe9996 == "1.00 kWh" && fe1000 == "1.00 kWh" && fe2430 == "2.43 kWh",
                    fe9996 + " | " + fe1000 + " | " + fe2430);

                // 28) GameStats.EnergyWh：跨窗口会话按窗口内秒数比例（180W×1200s=60Wh；1 月 2400s=120Wh）
                var winEnergy = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/Wen.exe", Name = "Wen",
                        StartLocal = "2027-01-31 23:20:00", EndLocal = "2027-02-01 00:20:00", DurationSec = 3600,
                        AvgCpuPowerW = 60, AvgGpuPowerW = 120 }
                };
                var gsWenFeb = UsageCalendar.GameStats(winEnergy, 2027, 2, StatsRange.Month, RunCountMode.ByStart);
                var gsWenJan = UsageCalendar.GameStats(winEnergy, 2027, 1, StatsRange.Month, RunCountMode.ByStart);
                var weFeb = gsWenFeb.Count == 1 ? gsWenFeb[0] : null;
                var weJan = gsWenJan.Count == 1 ? gsWenJan[0] : null;
                check("GameStats.EnergyWh 跨窗口：180W 会话 1/31 23:20→2/1 00:20，2 月 20 分钟=60 Wh，1 月 40 分钟=120 Wh",
                    weFeb != null && CalNear(weFeb.EnergyWh, 60) && Math.Abs(weFeb.DurationSec - 1200) < 0.01
                    && weJan != null && CalNear(weJan.EnergyWh, 120) && Math.Abs(weJan.DurationSec - 2400) < 0.01,
                    string.Format("2月={0}Wh/{1:0.#}s 1月={2}Wh/{3:0.#}s",
                        weFeb == null ? "-" : weFeb.EnergyWh.ToString(), weFeb == null ? 0 : weFeb.DurationSec,
                        weJan == null ? "-" : weJan.EnergyWh.ToString(), weJan == null ? 0 : weJan.DurationSec));

                // 29) EnergyWh 累加规则：仅 GPU 也累加、同游戏多场相加、跨零点/跨月按窗口内秒数、无功耗 null
                var energyList = new List<UsageSession>
                {
                    // EnA 第 1 场：跨零点整场 3600s，60+120=180W → 180 Wh
                    new UsageSession { ExePath = "D:/Games/EnA.exe", Name = "EnA",
                        StartLocal = "2026-12-10 23:30:00", EndLocal = "2026-12-11 00:30:00", DurationSec = 3600,
                        AvgCpuPowerW = 60, AvgGpuPowerW = 120 },
                    // EnA 第 2 场：仅 GPU 180W，1800s → 90 Wh
                    new UsageSession { ExePath = "D:/Games/EnA.exe", Name = "EnA",
                        StartLocal = "2026-12-12 10:00:00", EndLocal = "2026-12-12 10:30:00", DurationSec = 1800,
                        AvgGpuPowerW = 180 },
                    // EnB：仅 CPU 100W，3600s → 100 Wh
                    new UsageSession { ExePath = "D:/Games/EnB.exe", Name = "EnB",
                        StartLocal = "2026-12-15 10:00:00", EndLocal = "2026-12-15 11:00:00", DurationSec = 3600,
                        AvgCpuPowerW = 100 },
                    // EnC：无功耗 → null
                    new UsageSession { ExePath = "D:/Games/EnC.exe", Name = "EnC",
                        StartLocal = "2026-12-16 10:00:00", EndLocal = "2026-12-16 11:00:00", DurationSec = 3600, AvgFps = 60 },
                    // EnD：跨月 12/31 23:40→2027-01-01 00:20（2400s），60+90=150W → 12 月 1200s=50 Wh、1 月 1200s=50 Wh
                    new UsageSession { ExePath = "D:/Games/EnD.exe", Name = "EnD",
                        StartLocal = "2026-12-31 23:40:00", EndLocal = "2027-01-01 00:20:00", DurationSec = 2400,
                        AvgCpuPowerW = 60, AvgGpuPowerW = 90 }
                };
                var mEnergy = UsageCalendar.Build(energyList, 2026, 12, RunCountMode.ByStart);
                var stEnA = CalFind(mEnergy.Games, "EnA");
                var stEnB = CalFind(mEnergy.Games, "EnB");
                var stEnC = CalFind(mEnergy.Games, "EnC");
                var stEnD = CalFind(mEnergy.Games, "EnD");
                check("EnergyWh：仅 GPU 180W×1800s 也累加；同游戏多场相加 EnA=180+90=270；EnB=100；无功耗 EnC=null；跨月 EnD 12 月只计 50",
                    stEnA != null && CalNear(stEnA.EnergyWh, 270)
                    && stEnB != null && CalNear(stEnB.EnergyWh, 100)
                    && stEnC != null && !stEnC.EnergyWh.HasValue
                    && stEnD != null && CalNear(stEnD.EnergyWh, 50),
                    string.Format("EnA={0} EnB={1} EnC={2} EnD={3}",
                        stEnA == null ? "-" : stEnA.EnergyWh.ToString(), stEnB == null ? "-" : stEnB.EnergyWh.ToString(),
                        stEnC == null ? "-" : (stEnC.EnergyWh.HasValue ? stEnC.EnergyWh.ToString() : "null"),
                        stEnD == null ? "-" : stEnD.EnergyWh.ToString()));

                // 30) Build.TotalEnergyWh：当月多游戏多会话求和，与各游戏 EnergyWh 之和一致；跨月只计当月部分
                double enSum = 0;
                for (int i = 0; i < mEnergy.Games.Count; i++)
                    if (mEnergy.Games[i].EnergyWh.HasValue) enSum += mEnergy.Games[i].EnergyWh.Value;
                var mEnergyJan = UsageCalendar.Build(energyList, 2027, 1, RunCountMode.ByStart);
                check("Build.TotalEnergyWh：12 月多游戏求和=270+100+50=420，与各游戏 EnergyWh 之和一致；1 月跨月只计当月部分=50",
                    CalNear(mEnergy.TotalEnergyWh, 420) && Math.Abs(enSum - 420) < 0.001
                    && CalNear(mEnergyJan.TotalEnergyWh, 50) && mEnergyJan.Games.Count == 1
                    && CalNear(mEnergyJan.Games[0].EnergyWh, 50),
                    string.Format("12月={0} 各游戏和={1:0.###} 1月={2}",
                        mEnergy.TotalEnergyWh, enSum, mEnergyJan.TotalEnergyWh));

                // 31) TotalEnergyWh 空/无功耗 → null；原有口径数据（listA）Alpha=210、Beta=null、合计=210
                var noPowerList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/NoP.exe", Name = "NoP",
                        StartLocal = "2026-12-01 10:00:00", EndLocal = "2026-12-01 11:00:00", DurationSec = 3600, AvgFps = 60 }
                };
                var mNoPower = UsageCalendar.Build(noPowerList, 2026, 12, RunCountMode.ByStart);
                var stAlphaA = CalFind(mA.Games, "Alpha");
                var stBetaA = CalFind(mA.Games, "Beta");
                double listASum = 0;
                for (int i = 0; i < mA.Games.Count; i++)
                    if (mA.Games[i].EnergyWh.HasValue) listASum += mA.Games[i].EnergyWh.Value;
                check("TotalEnergyWh：空输入=null、全无功耗=null；listA Alpha=(90+120)W×3600s=210 Wh、Beta=null、当月合计=210",
                    !mEmpty.TotalEnergyWh.HasValue && !mNoPower.TotalEnergyWh.HasValue
                    && stAlphaA != null && CalNear(stAlphaA.EnergyWh, 210)
                    && stBetaA != null && !stBetaA.EnergyWh.HasValue
                    && CalNear(mA.TotalEnergyWh, 210) && Math.Abs(listASum - 210) < 0.001,
                    string.Format("empty={0} noPower={1} Alpha={2} Beta={3} total={4}",
                        mEmpty.TotalEnergyWh, mNoPower.TotalEnergyWh,
                        stAlphaA == null ? "-" : stAlphaA.EnergyWh.ToString(),
                        stBetaA == null ? "-" : (stBetaA.EnergyWh.HasValue ? stBetaA.EnergyWh.ToString() : "null"),
                        mA.TotalEnergyWh));
            }
            catch (Exception ex)
            {
                fail++;
                w("  [失败] 使用记录日历自检异常: " + ex.Message);
            }

            w(string.Format("  使用记录日历：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>v3.5.0 路径合并：纯函数（只改 ExePath、不改入参、合并键同口径）+ 账本写回（备份/幂等/进行中拒绝）。</summary>
        private static void RunUsagePathMergeChecks(Action<string> w)
        {
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };
            Func<byte[], byte[], bool> sameBytes = (a, b) =>
            {
                if (a == null || b == null || a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
                return true;
            };

            try
            {
                // 1) CanMerge / PathKey
                check("CanMerge：路径键大小写/空白无关；空路径与同路径不可合并",
                    UsagePathMerge.CanMerge("D:/Games/A/game.exe", " D:/Games/B/GAME.exe ")
                    && !UsagePathMerge.CanMerge("", "D:/Games/B/game.exe")
                    && !UsagePathMerge.CanMerge("D:/Games/A/game.exe", "")
                    && !UsagePathMerge.CanMerge("D:/Games/A/game.exe", " d:/games/a/GAME.EXE ")
                    && UsagePathMerge.PathKey(" d:/Games/A/game.exe ") == "E|d:/games/a/game.exe"
                    && UsagePathMerge.PathKey("   ") == "",
                    "key=" + UsagePathMerge.PathKey(" d:/Games/A/game.exe "));

                // 2) Merge 纯函数：只改命中会话的 ExePath，不改入参，其余字段原样
                var srcList = new List<UsageSession>
                {
                    new UsageSession { ExePath = "D:/Games/A/game.exe", Name = "GameX",
                        StartLocal = "2027-05-01 10:00:00", EndLocal = "2027-05-01 11:00:00",
                        DurationSec = 3600, AvgFps = 60, AvgCpuPowerW = 80, ClosedReason = "exit" },
                    new UsageSession { ExePath = "D:/Games/B/game.exe", Name = "GameX",
                        StartLocal = "2027-05-01 12:00:00", EndLocal = "2027-05-01 12:30:00",
                        DurationSec = 1800, AvgFps = 100 },
                    new UsageSession { ExePath = "", Name = "GameY",
                        StartLocal = "2027-05-02 10:00:00", EndLocal = "2027-05-02 10:30:00",
                        DurationSec = 1800, AvgFps = 50 },
                    new UsageSession { ExePath = "D:/Games/C/other.exe", Name = "Other",
                        StartLocal = "2027-05-03 10:00:00", EndLocal = "2027-05-03 11:00:00",
                        DurationSec = 3600, AvgFps = 30 }
                };
                var merged = UsagePathMerge.Merge(srcList, " d:/games/A/GAME.exe ", " D:/Games/B/game.exe ");
                bool keepRest = merged.Count == 4
                    && ReferenceEquals(merged[1], srcList[1])
                    && ReferenceEquals(merged[2], srcList[2])
                    && ReferenceEquals(merged[3], srcList[3]);
                bool hitCopy = merged.Count > 0 && !ReferenceEquals(merged[0], srcList[0])
                    && merged[0].ExePath == "D:/Games/B/game.exe"
                    && merged[0].Name == "GameX" && Math.Abs(merged[0].DurationSec - 3600) < 0.01
                    && merged[0].AvgFps == 60 && merged[0].AvgCpuPowerW == 80
                    && merged[0].StartLocal == "2027-05-01 10:00:00" && merged[0].ClosedReason == "exit";
                check("Merge：命中项复制并改 ExePath（去空白/大小写无关），时长/均值/其他字段原样；未命中沿用原引用",
                    hitCopy && keepRest,
                    merged.Count > 0 ? merged[0].ExePath + " / " + merged[0].Name + " / " + merged[0].DurationSec : "条数=" + merged.Count);
                check("Merge：不改入参（原列表 A 仍为旧路径）",
                    srcList[0].ExePath == "D:/Games/A/game.exe", srcList[0].ExePath);

                var mMerge = UsageCalendar.Build(merged, 2027, 5, RunCountMode.ByStart);
                GameMonthStat gxB = null;
                bool hasA = false;
                for (int i = 0; i < mMerge.Games.Count; i++)
                {
                    if (mMerge.Games[i].ExePath == "D:/Games/B/game.exe") gxB = mMerge.Games[i];
                    if (mMerge.Games[i].ExePath == "D:/Games/A/game.exe") hasA = true;
                }
                check("合并后日历聚合：同名不同路径只剩 1 条（5400s / 2 场 / 均值 73.333），路径键与名称键互不串",
                    mMerge.Games.Count == 3 && !hasA && gxB != null
                    && Math.Abs(gxB.DurationSec - 5400) < 0.01 && gxB.Sessions == 2 && gxB.Runs == 2
                    && CalNear(gxB.AvgFps, 73.333),
                    string.Format("games={0} B={1:0.#}/{2}场/{3}次/fps{4}",
                        mMerge.Games.Count, gxB == null ? -1 : gxB.DurationSec,
                        gxB == null ? -1 : gxB.Sessions, gxB == null ? -1 : gxB.Runs,
                        gxB == null ? "-" : gxB.AvgFps.ToString()));

                // 3) Preview
                var pv = UsagePathMerge.Preview(srcList, "D:/Games/A/game.exe", "D:/Games/B/game.exe");
                check("Preview：源 1 场 3600s / 目标 1 场 1800s",
                    pv.SourceSessions == 1 && pv.TargetSessions == 1
                    && Math.Abs(pv.SourceDurationSec - 3600) < 0.01 && Math.Abs(pv.TargetDurationSec - 1800) < 0.01,
                    string.Format("{0}场/{1:0.#}s → {2}场/{3:0.#}s",
                        pv.SourceSessions, pv.SourceDurationSec, pv.TargetSessions, pv.TargetDurationSec));

                // 4) 无效输入：源=目标 / 空路径 → 原样返回，不迁走
                var same = UsagePathMerge.Merge(srcList, "D:/Games/A/game.exe", " d:/games/a/GAME.exe ");
                var emptyFrom = UsagePathMerge.Merge(srcList, "", "D:/Games/B/game.exe");
                check("Merge：源=目标 / 空路径时原样返回（不迁走任何会话）",
                    same.Count == 4 && same[0].ExePath == "D:/Games/A/game.exe"
                    && emptyFrom.Count == 4 && emptyFrom[0].ExePath == "D:/Games/A/game.exe",
                    same[0].ExePath + " | " + emptyFrom[0].ExePath);

                // 5) UsageStore.MergePath：写入、备份、幂等、进行中拒绝
                string tmp = Path.Combine(Path.GetTempPath(), "hudnote-merge-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmp);
                try
                {
                    UsageStore.UseDirectoryForTest(tmp);
                    UsageStore.Append(srcList[0]);
                    UsageStore.Append(srcList[1]);
                    UsageStore.Append(srcList[3]);
                    byte[] beforeBytes = File.ReadAllBytes(UsageStore.FilePath);

                    var r1 = UsageStore.MergePath("D:/Games/A/game.exe", "D:/Games/B/game.exe");
                    bool backupOk = !string.IsNullOrEmpty(r1.BackupPath) && File.Exists(r1.BackupPath)
                        && r1.BackupPath.StartsWith(UsageStore.FilePath + ".bak-", StringComparison.Ordinal);
                    bool backupSame = backupOk && sameBytes(File.ReadAllBytes(r1.BackupPath), beforeBytes);
                    var after = UsageStore.ReadSessions();
                    int cntA = 0, cntB = 0;
                    double durB = 0, durAll = 0;
                    for (int i = 0; i < after.Count; i++)
                    {
                        UsageSession s = after[i];
                        durAll += s.DurationSec;
                        if (s.ExePath == "D:/Games/A/game.exe") cntA++;
                        if (s.ExePath == "D:/Games/B/game.exe") { cntB++; durB += s.DurationSec; }
                    }
                    check("MergePath：改写 1 条、原账本备份逐字节一致、合并后 A=0 条 B=2 条且总时长守恒",
                        r1.Success && r1.Changed == 1 && backupOk && backupSame && after.Count == 3
                        && cntA == 0 && cntB == 2 && Math.Abs(durB - 5400) < 0.01 && Math.Abs(durAll - 9000) < 0.01,
                        string.Format("success={0} changed={1} backup={2} A={3} B={4} durB={5:0.#} all={6:0.#}",
                            r1.Success, r1.Changed, backupOk, cntA, cntB, durB, durAll));

                    int bakCount1 = Directory.GetFiles(tmp, "usage.json.bak-*").Length;
                    var r2 = UsageStore.MergePath("D:/Games/A/game.exe", "D:/Games/B/game.exe");
                    int bakCount2 = Directory.GetFiles(tmp, "usage.json.bak-*").Length;
                    check("MergePath：再次合并无命中 → Success / Changed=0，不新增备份",
                        r2.Success && r2.Changed == 0 && bakCount2 == bakCount1,
                        string.Format("success={0} changed={1} bak={2}→{3}", r2.Success, r2.Changed, bakCount1, bakCount2));

                    // 进行中心跳里有源路径 → 拒绝，账本不动、不新增备份
                    UsageStore.SaveOpen(new List<UsageSession>
                    {
                        new UsageSession { ExePath = "D:/Games/A/game.exe", Name = "GameX",
                            StartLocal = "2027-05-01 12:00:00", DurationSec = 600 }
                    });
                    byte[] beforeBusy = File.ReadAllBytes(UsageStore.FilePath);
                    var rBusy = UsageStore.MergePath("D:/Games/A/game.exe", "D:/Games/B/game.exe");
                    bool busyUntouched = sameBytes(File.ReadAllBytes(UsageStore.FilePath), beforeBusy)
                        && Directory.GetFiles(tmp, "usage.json.bak-*").Length == bakCount2;
                    check("MergePath：源路径有进行中会话时拒绝（Busy=true），账本与备份均不动",
                        !rBusy.Success && rBusy.Busy && busyUntouched,
                        string.Format("success={0} busy={1} err={2} untouched={3}",
                            rBusy.Success, rBusy.Busy, rBusy.Error, busyUntouched));
                    UsageStore.SaveOpen(null);

                    // 空路径 / 源=目标 → 失败且不改账本
                    var rBad = UsageStore.MergePath("", "D:/Games/B/game.exe");
                    var rSame = UsageStore.MergePath("D:/Games/B/game.exe", " d:/games/b/GAME.exe ");
                    check("MergePath：空路径 / 源=目标 → 失败且不动账本",
                        !rBad.Success && !rSame.Success
                        && sameBytes(File.ReadAllBytes(UsageStore.FilePath), beforeBusy),
                        rBad.Error + " | " + rSame.Error);
                }
                finally
                {
                    UsageStore.UseDirectoryForTest(null);
                    try { Directory.Delete(tmp, true); } catch (Exception) { }
                }
            }
            catch (Exception ex)
            {
                fail++;
                w("  [失败] 路径合并自检异常: " + ex.Message);
            }

            w(string.Format("  路径合并：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        /// <summary>
        /// 抓取日志 / 反馈包（v3.6.0）：收集过滤、zip 内容、同名避重、无配置不致命、默认目录。
        /// 全程只在临时目录读写，不碰程序目录，也不动用户真实配置与日志。
        /// </summary>
        private static void RunFeedbackPackChecks(Action<string> w)
        {
            int pass = 0, fail = 0;
            Action<string, bool, string> check = (name, ok, detail) =>
            {
                if (ok) pass++; else fail++;
                w(string.Format("  [{0}] {1}{2}", ok ? "通过" : "失败", name,
                    string.IsNullOrEmpty(detail) ? "" : "：" + detail));
            };

            string root = Path.Combine(Path.GetTempPath(),
                "hudnote-fb-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string temp = Path.Combine(root, "temp");
            string cfgDir = Path.Combine(root, "cfg");
            string outDir = Path.Combine(root, "out");
            string outDir2 = Path.Combine(root, "out2");
            try
            {
                Directory.CreateDirectory(temp);
                Directory.CreateDirectory(cfgDir);
                Directory.CreateDirectory(outDir);
                Directory.CreateDirectory(outDir2);

                // 假日志 / 诊断 / 干扰文件
                File.WriteAllText(Path.Combine(temp, "hudnote-error.log"), "ERR sample line\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "hudnote-error-2026-12-25.log"), "ERR old\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "hudnote-frames.log"), "FRAMES sample\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "hudnote-handles.log"), "HANDLES sample\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "hudnote-usage-diag.txt"), "USAGE DIAG\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "hudnote-fgprobe.csv"), "a,b\r\n1,2\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "other-app.log"), "NOT OURS\r\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(temp, "hudnote-ignore.json"), "{}", Encoding.UTF8);
                string bigPath = Path.Combine(temp, "hudnote-huge.txt");
                using (var fs = new FileStream(bigPath, FileMode.Create))
                {
                    fs.SetLength(FeedbackPack.MaxDiagFileBytes + 1);
                }
                string cfgPath = Path.Combine(cfgDir, "settings.json");
                File.WriteAllText(cfgPath, "{\"ShowFps\":true}", Encoding.UTF8);

                // 1) 收集过滤
                var warns = new List<string>();
                var files = FeedbackPack.CollectTempFiles(temp, warns);
                var names = new List<string>();
                for (int i = 0; i < files.Count; i++) names.Add(Path.GetFileName(files[i]));
                bool hasLogs = names.Contains("hudnote-error.log")
                               && names.Contains("hudnote-error-2026-12-25.log")
                               && names.Contains("hudnote-frames.log")
                               && names.Contains("hudnote-handles.log");
                bool hasDiag = names.Contains("hudnote-usage-diag.txt") && names.Contains("hudnote-fgprobe.csv");
                bool excluded = !names.Contains("other-app.log") && !names.Contains("hudnote-ignore.json")
                                && !names.Contains("hudnote-huge.txt");
                check("只收 hudnote-* 的 .log/.txt/.csv，超大诊断与其他文件不收",
                    hasLogs && hasDiag && excluded && names.Count == 6,
                    string.Join(",", names.ToArray()));

                // 2) 打包成功与文件名
                DateTime now = new DateTime(2026, 12, 26, 22, 30, 5);
                var r = FeedbackPack.Build(outDir, now, "9.9.9", "测试状态行 123", temp, cfgPath);
                string expectName = "HUDNote-反馈包-v9.9.9-20261226-223005.zip";
                check("打包成功，文件名含版本与时间戳",
                    r.Success && File.Exists(r.ZipPath) && Path.GetFileName(r.ZipPath) == expectName,
                    r.Success ? Path.GetFileName(r.ZipPath) : r.Error);

                // 3) zip 内容与清单（说明、环境信息、配置、日志/诊断分区，且不含账本与干扰文件）
                var entries = new List<string>();
                string envText = "", cfgText = "", readmeText = "";
                if (r.Success)
                {
                    using (var zip = ZipFile.OpenRead(r.ZipPath))
                    {
                        for (int i = 0; i < zip.Entries.Count; i++)
                        {
                            var e = zip.Entries[i];
                            entries.Add(e.FullName);
                            if (e.FullName.EndsWith("/环境信息.txt", StringComparison.Ordinal))
                            {
                                using (var sr = new StreamReader(e.Open(), Encoding.UTF8)) envText = sr.ReadToEnd();
                            }
                            else if (e.FullName.EndsWith("/配置/settings.json", StringComparison.Ordinal))
                            {
                                using (var sr = new StreamReader(e.Open(), Encoding.UTF8)) cfgText = sr.ReadToEnd();
                            }
                            else if (e.FullName.EndsWith("/说明.txt", StringComparison.Ordinal))
                            {
                                using (var sr = new StreamReader(e.Open(), Encoding.UTF8)) readmeText = sr.ReadToEnd();
                            }
                        }
                    }
                }
                string stamp = "HUDNote-反馈包-v9.9.9-20261226-223005/";
                bool entriesOk = entries.Contains(stamp + "说明.txt")
                    && entries.Contains(stamp + "环境信息.txt")
                    && entries.Contains(stamp + "配置/settings.json")
                    && entries.Contains(stamp + "日志/hudnote-error.log")
                    && entries.Contains(stamp + "日志/hudnote-error-2026-12-25.log")
                    && entries.Contains(stamp + "日志/hudnote-frames.log")
                    && entries.Contains(stamp + "日志/hudnote-handles.log")
                    && entries.Contains(stamp + "诊断/hudnote-usage-diag.txt")
                    && entries.Contains(stamp + "诊断/hudnote-fgprobe.csv")
                    && entries.Count == 9;
                bool noLeak = true;
                for (int i = 0; i < entries.Count; i++)
                {
                    string n = entries[i];
                    if (n.IndexOf("other-app.log", StringComparison.Ordinal) >= 0
                        || n.IndexOf("hudnote-huge.txt", StringComparison.Ordinal) >= 0
                        || n.EndsWith("usage.json", StringComparison.Ordinal)
                        || n.EndsWith("usage.open.json", StringComparison.Ordinal))
                        noLeak = false;
                }
                check("zip 含说明 / 环境信息 / 配置 / 日志与诊断分区，不含账本与其他文件",
                    entriesOk && noLeak, string.Join(" | ", entries.ToArray()));

                bool contentOk = envText.IndexOf("9.9.9", StringComparison.Ordinal) >= 0
                                 && envText.IndexOf("测试状态行 123", StringComparison.Ordinal) >= 0
                                 && envText.IndexOf("hudnote-error.log", StringComparison.Ordinal) >= 0
                                 && envText.IndexOf("过大", StringComparison.Ordinal) >= 0
                                 && cfgText.IndexOf("\"ShowFps\":true", StringComparison.Ordinal) >= 0
                                 && readmeText.IndexOf("usage.json", StringComparison.Ordinal) >= 0;
                check("环境信息写明版本 / 运行状态 / 清单与跳过原因，配置原样，说明提到不含账本", contentOk, "");

                // 4) 同秒重复生成：文件名追加 -2，不覆盖旧包
                var r2 = FeedbackPack.Build(outDir, now, "9.9.9", "第二次", temp, cfgPath);
                check("同秒重复生成追加 -2 后缀，不覆盖",
                    r2.Success && r2.ZipPath != r.ZipPath
                    && Path.GetFileName(r2.ZipPath) == "HUDNote-反馈包-v9.9.9-20261226-223005-2.zip"
                    && File.Exists(r.ZipPath),
                    r2.Success ? Path.GetFileName(r2.ZipPath) : r2.Error);

                // 5) 配置文件不存在：照常出包、不含配置分区，环境信息注明未包含
                var r3 = FeedbackPack.Build(outDir2, now, "9.9.9", "无配置", temp,
                    Path.Combine(cfgDir, "not-exists.json"));
                bool r3HasCfg = false, r3EnvNote = false;
                if (r3.Success)
                {
                    using (var zip = ZipFile.OpenRead(r3.ZipPath))
                    {
                        for (int i = 0; i < zip.Entries.Count; i++)
                        {
                            var e = zip.Entries[i];
                            if (e.FullName.EndsWith("/配置/settings.json", StringComparison.Ordinal)) r3HasCfg = true;
                            if (e.FullName.EndsWith("/环境信息.txt", StringComparison.Ordinal))
                            {
                                using (var sr = new StreamReader(e.Open(), Encoding.UTF8))
                                {
                                    string t = sr.ReadToEnd();
                                    r3EnvNote = t.IndexOf("配置/settings.json: 未包含", StringComparison.Ordinal) >= 0;
                                }
                            }
                        }
                    }
                }
                check("没有配置文件时照常出包，不含配置条目并注明未包含",
                    r3.Success && !r3HasCfg && r3EnvNote, r3.Success ? "" : r3.Error);

                // 6) 默认输出目录是程序所在目录；OutputDirs 首选自定义目录、去重
                string exeDir = "";
                try { exeDir = Path.GetDirectoryName(AppInfo.CurrentExePath); } catch (Exception) { }
                var dirs = FeedbackPack.OutputDirs(@"D:\pref");
                bool dirOk = !string.IsNullOrEmpty(exeDir)
                             && string.Equals(FeedbackPack.DefaultOutputDir(), exeDir, StringComparison.OrdinalIgnoreCase)
                             && dirs.Count >= 1 && dirs[0] == @"D:\pref";
                check("默认输出目录为 exe 所在目录；指定目录优先", dirOk, FeedbackPack.DefaultOutputDir());
            }
            catch (Exception ex)
            {
                fail++;
                w("  [失败] 反馈包自检异常: " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (Exception) { }
            }

            w(string.Format("  反馈包：通过 {0} 项，失败 {1} 项", pass, fail));
            w("");
        }

        public static void Run()
        {            var sb = new StringBuilder();
            Action<string> w = line => sb.AppendLine(line);

            w("=== HUDNote 自检 ===");
            w("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            w("OS:   " + Environment.OSVersion.VersionString + "  (" + (Environment.Is64BitOperatingSystem ? "x64" : "x86") + " 系统)");
            w("进程: " + (Environment.Is64BitProcess ? "x64" : "x86") + "  CLR: " + Environment.Version);
            w("目录: " + AppDomain.CurrentDomain.BaseDirectory);
            w("");

            w("--- 权限 ---");
            w("管理员:               " + PrivilegeHelper.IsElevated);
            w("PerformanceLogUsers:  " + PrivilegeHelper.IsInPerformanceLogUsers);
            w("可采集帧数:           " + PrivilegeHelper.CanCaptureFrames);
            w("");

            w("--- PresentMon ---");
            string pm = MonitorHost.PresentMonPath();
            w("路径: " + pm);
            w("存在: " + File.Exists(pm));
            w("");

            // 3.0.0 起 SchemaVersion 从 1 起、不做跨版本迁移；这里把配置快照打出来，首启默认值一目了然。
            w("--- 配置（首启默认值）---");
            var cfg = SettingsStore.Load();
            w(string.Format("SchemaVersion={0}  ShowCpuTemp={1}  ShowGpuTemp={2}",
                cfg.SchemaVersion, cfg.ShowCpuTemp, cfg.ShowGpuTemp));
            w(string.Format("显示项: CPU={0} 内存={1} FPS={2} 1%Low={3} FT帧时={4} 显存={5} GPU={6} CT={7} GT={8} 时间={9} 运行时长={10} 生成帧={11} CPU功耗={12} GPU功耗={13} 跟随采集目标={14} 桌面监控={15}",
                OnOff(cfg.ShowCpu), OnOff(cfg.ShowMemory), OnOff(cfg.ShowFps), OnOff(cfg.ShowLowFps),
                OnOff(cfg.ShowFrameTime), OnOff(cfg.ShowVram), OnOff(cfg.ShowGpu),
                OnOff(cfg.ShowCpuTemp), OnOff(cfg.ShowGpuTemp), OnOff(cfg.ShowClock), OnOff(cfg.ShowUptime),
                OnOff(cfg.ShowGenFps), OnOff(cfg.ShowCpuPower), OnOff(cfg.ShowGpuPower),
                OnOff(cfg.FollowTargetWindow), OnOff(cfg.DesktopMonitorEnabled)));
            w("配置来源: " + (File.Exists(SettingsStore.FilePath) ? SettingsStore.FilePath : "无配置文件（首启默认值）"));
            RunSettingsMigrationChecks(w);
            RunV12SettingsChecks(w);
            RunUptimeChecks(w);
            RunFollowTargetChecks(w);
            RunClockChecks(w);
            RunWhitelistChecks(w);
            RunMultiTargetEngineChecks(w);
            RunPositionAnchorChecks(w);
            w(string.Format("界面主题: 设置={0}  实际生效={1}  系统偏好深色={2}",
                string.IsNullOrEmpty(cfg.Theme) ? "(未设置)" : cfg.Theme,
                ThemeManager.Effective,
                ThemeManager.SystemPrefersDark() ? "是" : "否"));
            w("主题字典键对齐: " + (ThemeManager.KeyDiff().Length == 0
                ? "OK（Light " + ThemeManager.KeyCount(ThemeManager.Light)
                  + " 项 = Dark " + ThemeManager.KeyCount(ThemeManager.Dark) + " 项）"
                : "FAIL：" + ThemeManager.KeyDiff()));

            w("配置版本: " + (cfg.SchemaVersion == 1
                ? "OK：SchemaVersion=1（3.0 起不做版本迁移）"
                : "FAIL：SchemaVersion=" + cfg.SchemaVersion));
            w("");

            w("--- CPU ---");
            var sys = new SystemMetricsProvider();
            for (int i = 0; i < 3; i++)
            {
                Thread.Sleep(300);
                sys.Sample();
                w(string.Format("  采样 {0}: {1:0.0}%", i + 1, sys.CpuPercent));
            }
            w("可用: " + sys.CpuAvailable);
            w("");

            w("--- 内存 ---");
            w(string.Format("  占用 {0:0.0}%  {1:0.00} GB / {2:0.00} GB",
                sys.MemoryPercent,
                sys.MemoryUsedBytes / 1073741824.0,
                sys.MemoryTotalBytes / 1073741824.0));
            w("");

            w("--- 显存 (DXGI + GPU 计数器) ---");
            var gpu = new GpuMemoryProbe();
            bool init = gpu.Initialize();
            w("初始化: " + init + "  适配器: " + (gpu.AdapterName.Length > 0 ? gpu.AdapterName : "(未取到)"));
            for (int i = 0; i < gpu.Trace.Count; i++) w("  追踪 | " + gpu.Trace[i]);
            ulong used, total;
            bool okSample = gpu.TrySample(out used, out total);
            w("采样: " + okSample);
            if (okSample)
            {
                w(string.Format("  已用 = {0:0.00} GB", used / 1073741824.0));
                w(string.Format("  总量 = {0:0.00} GB", total / 1073741824.0));
                w(string.Format("  利用率 = {0:0.0}%", total > 0 ? used * 100.0 / total : 0));
            }
            w("计数器错误: " + (gpu.CounterError.Length > 0 ? gpu.CounterError : "(无)"));
            gpu.Dispose();
            w("");

            // 取主显卡 LUID，下面两条普适路径都靠它定位
            long mainLuid = 0;
            string mainCard = "";
            var mem2 = new GpuMemoryProbe();
            if (mem2.Initialize()) { mainLuid = mem2.AdapterLuid; mainCard = mem2.AdapterName; }
            mem2.Dispose();
            w("主显卡: " + (mainCard.Length > 0 ? mainCard : "(未识别)")
                + "  LUID=0x" + mainLuid.ToString("X16"));
            w("");

            w("--- GPU 利用率 (PDH GPU Engine，与任务管理器同源) ---");
            var pdh = new PdhGpuUsage();
            pdh.SetAdapter(mainLuid);
            w("打开: " + pdh.EnsureOpen() + "   状态: " + pdh.Status);
            if (pdh.Available)
            {
                for (int i = 0; i < 2; i++)
                {
                    double pct;
                    bool sOk = pdh.TrySample(out pct);
                    w(string.Format("  采样{0}: {1}", i + 1,
                        sOk ? string.Format("{0:0.0}%   {1}", pct, pdh.Detail) : "失败 " + pdh.Status));
                    System.Threading.Thread.Sleep(600);
                }
            }
            pdh.Dispose();
            w("");

            w("--- GPU 温度 (WDDM KMTQAITYPE_ADAPTERPERFDATA，免驱动免权限) ---");
            var wd = new WddmGpuTemp();
            w("可用: " + wd.Attach(mainLuid));
            if (wd.Available)
            {
                double wt;
                w("  读数: " + (wd.TryRead(out wt) ? string.Format("{0:0.0} °C", wt) : "失败 " + wd.Status));
            }
            else
            {
                w("  原因: " + wd.Status);
            }
            w("");

            // 顺序与 MonitorHost.FillCpuTemp 保持一致：0.9.6 起驱动优先、ACPI 兜底。
            // 报告里写反了的话，下次看报告的人会被误导去查错的那条线。
            w("--- CPU 温度 · 第一级：PawnIO + 架构模块（需安装，优先） ---");
            w("处理器: " + PawnIoCpuTemp.CpuSummary
              + "  厂商: " + (PawnIoCpuTemp.Vendor.Length > 0 ? PawnIoCpuTemp.Vendor : "未知")
              + "  路径: " + PawnIoCpuTemp.PathSummary);
            w("白名单命中: " + PawnIoCpuTemp.IsSupportedCpu);
            w("服务已注册: " + PawnIoBridge.IsServiceRegistered());
            var pt = new PawnIoCpuTemp();
            bool ptOk = pt.Probe();
            w("可用: " + ptOk + "   驱动状态: " + pt.DriverState);
            w("说明: " + pt.Status);
            if (ptOk)
            {
                double tc;
                string why;
                w("读取: CT = " + (pt.TryRead(out tc, out why)
                    ? string.Format("{0:0.0} °C", tc) : "不可读 " + why));
                w("原始值: " + pt.ReadOnceDetailed());
            }
            pt.Dispose();
            w("");

            w("--- CPU 温度 · 第二级：ACPI 热区（零依赖，兜底） ---");
            w("（纯用户态：免管理员、免驱动、免安装；固件不实现 _TZ 时会读不到。"
              + "注意固件可能给出恒定占位值，所以只作兜底）");
            var at = new AcpiTempProbe();
            w("探测: " + at.Probe() + "   热区数: " + at.ZoneCount);
            w("状态: " + at.Status);
            if (at.Available)
            {
                double tc;
                string why;
                w("读取: CT = " + (at.TryRead(out tc, out why)
                    ? string.Format("{0:0.0} °C", tc) : "不可读 " + why));
                w("热区: " + (at.SensorName.Length > 0 ? at.SensorName : "(未命名)"));
                foreach (string z in at.ZoneReadings) w("  " + z);
            }
            at.Dispose();
            w("");

            // 这一节是 0.9.6 新增规则的自证说明：用户报「温度恒定」时，先按这条规则判断
            // 是固件占位值还是驱动坏成死值，再决定去查哪一边。
            w("--- CPU 温度取数规则 ---");
            w("默认：驱动优先（SMN/MSR），驱动不可用才用 ACPI 热区");
            w(string.Format("恒值判定：同一路连续 {0} 秒读数一字不差，且另一路确实会变 → 自动改用会变的那一路",
                MonitorHost.FreezeWindowSeconds));
            w("切换后保持 " + (MonitorHost.HoldSeconds) + " 秒再重新评估；两路都不变时留在驱动");

            // 决策是纯函数，直接把真值表跑一遍：不用等 4 分钟，也不依赖本机装没装驱动。
            var cases = new[]
            {
                // pawnOk,  pawnSuspect, acpiOk, acpiSuspect, 期望, 说明
                new object[] { true,  false, true,  true,  "pawn", "ACPI 恒定为固件占位值、驱动会变 → 用驱动（用户报的 28℃ 那种）" },
                new object[] { true,  true,  true,  false, "acpi", "驱动坏成固定值、ACPI 会变 → 回退 ACPI" },
                new object[] { true,  false, true,  false, "pawn", "两路都正常 → 驱动" },
                new object[] { true,  true,  true,  true,  "pawn", "两路都不变 → 仍用驱动（无从判断谁在撒谎）" },
                new object[] { true,  false, false, false, "pawn", "只有驱动能读" },
                new object[] { false, false, true,  false, "acpi", "只有 ACPI 能读" },
                new object[] { false, false, false, false, "",     "两路都没有" },
            };
            int bad = 0;
            foreach (var c in cases)
            {
                string got = MonitorHost.DecideTempSource((bool)c[0], (bool)c[1], (bool)c[2], (bool)c[3]);
                bool ok = got == (string)c[4];
                if (!ok) bad++;
                w(string.Format("  {0} pawn(ok={1},死值={2}) acpi(ok={3},死值={4}) → {5}  {6}",
                    ok ? "OK  " : "FAIL", c[0], c[1], c[2], c[3],
                    got.Length == 0 ? "(无)" : got, c[5]));
            }
            w("切源真值表: " + (bad == 0 ? "7/7 通过" : bad + " 项不符"));
            w("");

            w("--- 对照：NVML（仅 NVIDIA，已是兜底路径） ---");
            var nv = new NvmlProbe();
            bool nvOk = nv.EnsureInit();
            w("初始化: " + nvOk + "   状态: " + nv.Status);
            if (nvOk)
            {
                double nvT, nvU;
                bool tOk, uOk;
                bool any = nv.TryRead(out nvT, out nvU, out tOk, out uOk);
                w("读取: " + any
                    + "  温度 = " + (tOk ? string.Format("{0:0.0} °C", nvT) : "不可读")
                    + "  利用率 = " + (uOk ? string.Format("{0:0.0}%", nvU) : "不可读"));
            }
            nv.Dispose();
            w("");

            w("--- 帧统计算法自证（1% Low） ---");
            RunLowFpsChecks(w);
            w("");

            w("--- 帧生成识别（DLSS，估算：真实帧 / 生成帧）---");
            RunFrameGenChecks(w);
            w("");

            w("--- 分组显示 / 逐项名称 / 功耗（v2.4.0）---");
            RunGroupPowerChecks(w);
            w("");

            w("--- 使用记录账本（v3.0.0）---");
            RunUsageChecks(w);
            w("");

            w("--- 游戏日历统计（v3.1.0）---");
            RunUsageCalendarChecks(w);
            w("");

            w("--- 路径合并（v3.5.0）---");
            RunUsagePathMergeChecks(w);
            w("");

            w("--- 反馈包（v3.6.0）---");
            RunFeedbackPackChecks(w);
            w("");

            w("--- ETW 会话清理（不得误杀当前采集会话）---");
            RunEtwKeepChecks(w);
            w("");

            w("--- 采集自恢复（判定与退避）---");
            RunFramesHealthChecks(w);
            w("");

            w("--- 前台窗口 ---");
            int fg = ForegroundWatcher.CurrentPid;
            w("PID: " + fg + "  进程: " + ForegroundWatcher.ProcessNameOf(fg));
            w("");

            w("--- PresentMon 试运行 (2s) ---");
            if (!File.Exists(pm))
            {
                w("跳过：文件不存在");
            }
            else
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = pm,
                        // 会话名必须和引擎一致并带 --stop_existing_session：
                        // 否则自检自己留下的会话会占住 DXGI provider，
                        // 之后连正片采集都会「进程活着但一帧收不到」。
                        Arguments = "--output_stdout --no_console_stats --v1_metrics "
                                  + "--session_name HUDNoteTrace --stop_existing_session "
                                  + "--exclude HUDNote.exe --timed 2",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        WorkingDirectory = Path.GetDirectoryName(pm)
                    };
                    var p = new Process { StartInfo = psi };
                    var outSb = new StringBuilder();
                    var errSb = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null && outSb.Length < 1500) outSb.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null && errSb.Length < 1500) errSb.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(6000)) { try { p.Kill(); } catch (Exception) { } }
                    Thread.Sleep(300);

                    w("stdout 前 5 行:");
                    var lines = outSb.ToString().Split('\n');
                    for (int i = 0; i < Math.Min(5, lines.Length); i++)
                        w("  | " + lines[i].TrimEnd());
                    w("stderr:");
                    var elines = errSb.ToString().Split('\n');
                    for (int i = 0; i < Math.Min(4, elines.Length); i++)
                        w("  | " + elines[i].TrimEnd());
                }
                catch (Exception ex)
                {
                    w("异常: " + ex.Message);
                }
            }
            w("");
            w("=== 自检结束 ===");

            string path = Path.Combine(Path.GetTempPath(), "hudnote-selftest.txt");
            try { File.WriteAllText(path, sb.ToString(), Encoding.UTF8); } catch (Exception) { }
        }
    }
}
