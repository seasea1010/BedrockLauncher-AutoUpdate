using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BedrockLauncher.Handlers
{
    /// <summary>
    /// Heuristic crash-log analyzer. Takes any text (Bedrock crash report,
    /// ContentLog, plain .log, strings extracted from a .dmp, even a Java
    /// edition crash report) and returns likely causes with a confidence
    /// score, the log lines that support each one, and what to try next.
    ///
    /// It never throws: unknown input still yields key-line extraction and
    /// a generic next-steps list instead of "unknown".
    /// </summary>
    public static class CrashAnalyzer
    {
        private static bool Ja =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";
        private static string T(string ja, string en) => Ja ? ja : en;

        public enum CauseAction
        {
            None,
            DisableMods,
            OpenFolder,
            CopyAnalysis
        }

        public sealed class Cause
        {
            public string Key { get; set; }
            public string Title { get; set; }
            /// <summary>0-100. Higher = more likely.</summary>
            public int Confidence { get; set; }
            public List<string> Evidence { get; } = new List<string>();
            public List<string> Advice { get; } = new List<string>();
            public CauseAction Action { get; set; } = CauseAction.None;

            public string ConfidenceLabel =>
                Confidence >= 75 ? T("可能性が高い", "likely") :
                Confidence >= 50 ? T("可能性あり", "possible") :
                Confidence >= 30 ? T("少し可能性あり", "maybe") :
                                    T("参考程度", "weak signal");
        }

        public sealed class Analysis
        {
            public List<Cause> Causes { get; } = new List<Cause>();
            public List<string> KeyLines { get; } = new List<string>();
            public List<string> NextSteps { get; } = new List<string>();
            /// <summary>"startup", "playing" or "unknown".</summary>
            public string Phase { get; set; } = "unknown";
            public string PhaseText { get; set; }
            public string Summary { get; set; }
            public string SourceName { get; set; }

            public string ToText()
            {
                var sb = new StringBuilder();
                sb.AppendLine(T("-- 推定原因（自動解析） --",
                                "-- Estimated causes (automatic analysis) --"));
                if (!string.IsNullOrEmpty(Summary)) sb.AppendLine(Summary);
                if (!string.IsNullOrEmpty(PhaseText)) sb.AppendLine(PhaseText);
                sb.AppendLine();
                int rank = 1;
                foreach (var cause in Causes)
                {
                    sb.AppendLine($"{rank}. {cause.Title} " +
                        $"({cause.ConfidenceLabel}, {cause.Confidence}%)");
                    foreach (string line in cause.Evidence.Take(3))
                        sb.AppendLine("   > " + line);
                    foreach (string advice in cause.Advice)
                        sb.AppendLine("   - " + advice);
                    rank++;
                }
                if (KeyLines.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(T("ログの重要行:", "Key log lines:"));
                    foreach (string line in KeyLines.Take(10))
                        sb.AppendLine("  " + line);
                }
                if (NextSteps.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(T("次に試すこと:", "What to try next:"));
                    int n = 1;
                    foreach (string step in NextSteps)
                        sb.AppendLine($"  {n++}. {step}");
                }
                return sb.ToString();
            }
        }

        public sealed class Context
        {
            public int? ExitCode { get; set; }
            public double? RuntimeSeconds { get; set; }
            public string GameVersion { get; set; }
            public bool ModLoader { get; set; }
            public bool ForceCloseOreUi { get; set; }
            public string SourceName { get; set; }
        }

        // ------------------------------------------------------------ core

        public static Analysis Analyze(string text, Context context = null)
        {
            var result = new Analysis { SourceName = context?.SourceName };
            try
            {
                AnalyzeCore(text ?? "", context ?? new Context(), result);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashAnalyzer failed: " + ex);
                if (result.Causes.Count == 0)
                    result.Causes.Add(FallbackCause(text, result));
            }
            try
            {
                result.Causes.Sort((a, b) =>
                    b.Confidence.CompareTo(a.Confidence));
                if (result.Causes.Count > 8)
                    result.Causes.RemoveRange(8, result.Causes.Count - 8);
                foreach (var cause in result.Causes)
                    cause.Confidence = Math.Clamp(cause.Confidence, 1, 97);
                if (string.IsNullOrEmpty(result.Summary))
                    result.Summary = BuildSummary(result);
                BuildNextSteps(result, context);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashAnalyzer finalize failed: " + ex);
            }
            return result;
        }

        private sealed class Bag
        {
            public string Text;
            public string Lower;
            public string[] Lines;
            public Context Ctx;
            public Analysis Result;
            private readonly Dictionary<string, Cause> _byKey =
                new Dictionary<string, Cause>();

            public Cause Add(string key, string title, int confidence,
                CauseAction action = CauseAction.None)
            {
                if (!_byKey.TryGetValue(key, out var cause))
                {
                    cause = new Cause
                    {
                        Key = key,
                        Title = title,
                        Confidence = confidence,
                        Action = action
                    };
                    _byKey[key] = cause;
                    Result.Causes.Add(cause);
                }
                else
                {
                    // Repeated independent hits raise confidence a bit.
                    cause.Confidence = Math.Min(97,
                        cause.Confidence + Math.Max(3, confidence / 6));
                    if (action != CauseAction.None &&
                        cause.Action == CauseAction.None)
                        cause.Action = action;
                }
                return cause;
            }

            public void Evidence(Cause cause, string line)
            {
                if (cause == null || string.IsNullOrWhiteSpace(line)) return;
                string trimmed = TrimLine(line);
                if (!cause.Evidence.Contains(trimmed) &&
                    cause.Evidence.Count < 5)
                    cause.Evidence.Add(trimmed);
            }

            public void Advice(Cause cause, params string[] advice)
            {
                if (cause == null) return;
                foreach (string a in advice)
                    if (!string.IsNullOrEmpty(a) &&
                        !cause.Advice.Contains(a))
                        cause.Advice.Add(a);
            }

            /// <summary>First lines matching a regex, as evidence.</summary>
            public List<string> Find(Regex regex, int max = 3)
            {
                var hits = new List<string>();
                foreach (string line in Lines)
                {
                    if (regex.IsMatch(line))
                    {
                        hits.Add(line);
                        if (hits.Count >= max) break;
                    }
                }
                return hits;
            }

            public bool Has(string needle) =>
                Lower.Contains(needle.ToLowerInvariant());
        }

        private static string TrimLine(string line)
        {
            string s = (line ?? "").Trim();
            if (s.Length > 220) s = s.Substring(0, 220) + "…";
            return s;
        }

        private static void AnalyzeCore(string text, Context ctx,
            Analysis result)
        {
            // Cap work: keep head + tail of very long text.
            const int cap = 2 * 1024 * 1024;
            if (text.Length > cap)
                text = text.Substring(0, cap / 4) + "\n…\n" +
                       text.Substring(text.Length - cap * 3 / 4);

            var bag = new Bag
            {
                Text = text,
                Lower = text.ToLowerInvariant(),
                Lines = text.Split('\n')
                    .Select(l => l.TrimEnd('\r')).ToArray(),
                Ctx = ctx,
                Result = result
            };

            ExtractKeyLines(bag);
            DetectPhase(bag);
            AnalyzeExitCode(bag);
            AnalyzeExceptionCodes(bag);
            AnalyzeFaultingModules(bag);
            AnalyzeLogPatterns(bag);
            AnalyzeJavaPatterns(bag);
            AnalyzeVersionMismatch(bag);
            AnalyzeContextHints(bag);

            if (result.Causes.Count == 0)
                result.Causes.Add(FallbackCause(text, result));
        }

        private static void ExtractKeyLines(Bag bag)
        {
            var interesting = new Regex(
                @"(?i)\b(FATAL|ERROR|Exception|assert|crash|failed|failure|" +
                @"unable to|could not|not found|access denied|out of memory|" +
                @"corrupt|invalid|timeout|timed out)\b",
                RegexOptions.Compiled);
            foreach (string line in bag.Lines)
            {
                string trimmed = TrimLine(line);
                if (trimmed.Length < 4) continue;
                if (interesting.IsMatch(trimmed) &&
                    !bag.Result.KeyLines.Contains(trimmed))
                {
                    bag.Result.KeyLines.Add(trimmed);
                    if (bag.Result.KeyLines.Count >= 12) break;
                }
            }
            // Always keep a couple of tail lines: crashes speak last.
            foreach (string line in bag.Lines.Reverse())
            {
                string trimmed = TrimLine(line);
                if (trimmed.Length < 4) continue;
                if (!bag.Result.KeyLines.Contains(trimmed))
                    bag.Result.KeyLines.Add(trimmed);
                if (bag.Result.KeyLines.Count >= 14) break;
            }
        }

        private static void DetectPhase(Bag bag)
        {
            var result = bag.Result;
            double? runtime = bag.Ctx.RuntimeSeconds;
            bool reachedWorld = bag.Has("player connected") ||
                bag.Has("server started") || bag.Has("joined the game") ||
                bag.Has("ワールドに入") || bag.Has("loading world") ||
                bag.Has("level loaded") || bag.Has("game started");
            bool stillLoading = bag.Has("loading") || bag.Has("起動中") ||
                bag.Has("initializing") || bag.Has("splash");

            if (runtime.HasValue && runtime.Value < 60 && !reachedWorld)
            {
                result.Phase = "startup";
                result.PhaseText = T(
                    $"起動直後（約{runtime.Value:0}秒）のクラッシュのようです。mod・パック・バージョン不整合が疑わしい段階です。",
                    $"This looks like a startup crash (~{runtime.Value:0}s in). Mods, packs and version mismatch are prime suspects here.");
            }
            else if (reachedWorld || (runtime.HasValue && runtime.Value >= 300))
            {
                result.Phase = "playing";
                result.PhaseText = T(
                    "プレイ中のクラッシュのようです。ワールド・パックのスクリプト・グラフィックまわりが疑わしい段階です。",
                    "This looks like an in-game crash. The world, pack scripts and graphics are prime suspects here.");
            }
            else if (stillLoading)
            {
                result.Phase = "startup";
                result.PhaseText = T(
                    "読み込み中のクラッシュの可能性があります。",
                    "This may have crashed while loading.");
            }
            else
            {
                result.Phase = "unknown";
                result.PhaseText = T(
                    "クラッシュした段階はログからは特定できませんでした。",
                    "The stage at which it crashed could not be determined from the log.");
            }
        }

        // ------------------------------------------------------ exit codes

        private static void AnalyzeExitCode(Bag bag)
        {
            // Exit code may come from context or from the log text itself.
            uint? code = null;
            if (bag.Ctx.ExitCode.HasValue && bag.Ctx.ExitCode.Value != 0)
                code = (uint)bag.Ctx.ExitCode.Value;
            else
            {
                var m = Regex.Match(bag.Text,
                    @"(?i)(?:exit(?:ed)?(?:\s+with)?\s+code|終了コード)" +
                    @"[:\s]*(-?\d{1,10})");
                if (m.Success && long.TryParse(m.Groups[1].Value,
                        out long parsed) && parsed != 0)
                    code = (uint)(int)parsed;
            }
            if (!code.HasValue) return;

            string hex = "0x" + code.Value.ToString("X8",
                CultureInfo.InvariantCulture);
            var known = KnownExceptionCode(code.Value);
            if (known != null)
            {
                var cause = bag.Add(known.Value.Key,
                    T($"{known.Value.Ja}（終了コード {hex}）",
                      $"{known.Value.En} (exit code {hex})"),
                    known.Value.Confidence);
                bag.Advice(cause, known.Value.AdviceJa, known.Value.AdviceEn);
                // Advice() dedupes; keep only the current language.
                cause.Advice.Clear();
                cause.Advice.Add(Ja ? known.Value.AdviceJa
                                    : known.Value.AdviceEn);
                bag.Evidence(cause,
                    T($"終了コード: {(int)code.Value} ({hex})",
                      $"Exit code: {(int)code.Value} ({hex})"));
                return;
            }

            if (code.Value == 0xFFFFFFFF) // -1
            {
                var cause = bag.Add("exit-minus-one",
                    T("ゲームがエラーで終了（終了コード -1）",
                      "The game exited with an error (exit code -1)"), 45);
                bag.Advice(cause, T(
                    "Java版でもよくある汎用エラーです。mod・パックを外して再現するか確認してみてね。",
                    "A generic error code (common on Java edition too). Try without mods/packs to see if it still happens."));
            }
            else if (code.Value == 1 || code.Value == 255)
            {
                var cause = bag.Add("exit-generic",
                    T($"ゲームがエラーで終了（終了コード {(int)code.Value}）",
                      $"The game exited with an error (exit code {(int)code.Value})"),
                    40);
                bag.Advice(cause, T(
                    "汎用エラーです。下の候補とログ末尾を見てみてね。",
                    "A generic error. Check the candidates below and the log tail."));
            }
        }

        private struct ExceptionInfo
        {
            public string Key, Ja, En, AdviceJa, AdviceEn;
            public int Confidence;
        }

        private static ExceptionInfo? KnownExceptionCode(uint code)
        {
            switch (code)
            {
                case 0xC0000005:
                    return new ExceptionInfo
                    {
                        Key = "access-violation", Confidence = 80,
                        Ja = "アクセス違反（不正なメモリアクセス）",
                        En = "Access violation (invalid memory access)",
                        AdviceJa = "DLL mod・グラフィックドライバ・ゲーム本体のバグのどれかが多いです。modを切って再現するか、ドライバ更新を試してみてね。",
                        AdviceEn = "Usually a DLL mod, the graphics driver, or a game bug. Try without mods and update the graphics driver."
                    };
                case 0xC00000FD:
                    return new ExceptionInfo
                    {
                        Key = "stack-overflow", Confidence = 80,
                        Ja = "スタックオーバーフロー（再帰の暴走）",
                        En = "Stack overflow (runaway recursion)",
                        AdviceJa = "modやパックのスクリプトが無限再帰している可能性があります。最近入れたものを外してみてね。",
                        AdviceEn = "A mod or pack script may be recursing forever. Try removing recently added ones."
                    };
                case 0xC0000374:
                    return new ExceptionInfo
                    {
                        Key = "heap-corruption", Confidence = 78,
                        Ja = "ヒープ破損（メモリの壊れ）",
                        En = "Heap corruption (damaged memory)",
                        AdviceJa = "DLL modかドライバがメモリを壊している可能性が高いです。modを切って確認してみてね。",
                        AdviceEn = "A DLL mod or driver is likely corrupting memory. Try without mods."
                    };
                case 0xE06D7363:
                    return new ExceptionInfo
                    {
                        Key = "cpp-exception", Confidence = 72,
                        Ja = "C++例外が処理されずに終了",
                        En = "Unhandled C++ exception",
                        AdviceJa = "ゲーム内部かmodの例外です。ログ内の例外メッセージ行が手がかりになります。",
                        AdviceEn = "An exception inside the game or a mod. Look for the exception message line in the log."
                    };
                case 0xC0000017:
                case 0x8007000E:
                    return new ExceptionInfo
                    {
                        Key = "out-of-memory", Confidence = 82,
                        Ja = "メモリ不足",
                        En = "Out of memory",
                        AdviceJa = "RAM不足か、描画距離・解像度・パックの負荷が高い可能性があります。他のアプリを閉じる／描画距離を下げてみてね。",
                        AdviceEn = "RAM may be exhausted, or render distance/resolution/packs are too heavy. Close other apps or lower render distance."
                    };
                case 0x80000003:
                    return new ExceptionInfo
                    {
                        Key = "breakpoint", Confidence = 65,
                        Ja = "ブレークポイント（内部チェックで停止）",
                        En = "Breakpoint (internal check stopped the game)",
                        AdviceJa = "ゲームやmodの内部assertに当たった可能性があります。バージョン不整合も疑ってみてね。",
                        AdviceEn = "An internal assert in the game or a mod may have fired. Version mismatch is also possible."
                    };
                case 0xC0000409:
                    return new ExceptionInfo
                    {
                        Key = "fail-fast", Confidence = 75,
                        Ja = "セキュリティチェック失敗（fail-fast）",
                        En = "Security check failure (fail-fast)",
                        AdviceJa = "スタック破損等を検出して強制終了しています。DLL modが疑わしいです。",
                        AdviceEn = "The process aborted after detecting corruption. A DLL mod is a prime suspect."
                    };
                case 0xC000001D:
                    return new ExceptionInfo
                    {
                        Key = "illegal-instruction", Confidence = 72,
                        Ja = "不正な命令（CPU命令の実行失敗）",
                        En = "Illegal instruction",
                        AdviceJa = "modやゲームがCPU非対応の命令を使っているか、ファイル破損の可能性があります。修復を試してみてね。",
                        AdviceEn = "The game/mod may use unsupported CPU instructions, or files are damaged. Try repairing the version."
                    };
                case 0xC0000094:
                    return new ExceptionInfo
                    {
                        Key = "divide-by-zero", Confidence = 70,
                        Ja = "ゼロ除算",
                        En = "Integer divide by zero",
                        AdviceJa = "ゲームかmodの計算バグです。特定のワールド/パックでのみ起きるか確認してみてね。",
                        AdviceEn = "A calculation bug in the game or a mod. Check if it only happens with a specific world/pack."
                    };
                case 0xC0000008:
                    return new ExceptionInfo
                    {
                        Key = "invalid-handle", Confidence = 62,
                        Ja = "無効なハンドル",
                        En = "Invalid handle",
                        AdviceJa = "ファイルやデバイスのハンドルまわりの問題です。セキュリティソフトの干渉も疑ってみてね。",
                        AdviceEn = "A file/device handle problem. Security software interference is also possible."
                    };
                case 0xC0000135:
                    return new ExceptionInfo
                    {
                        Key = "dll-not-found", Confidence = 85,
                        Ja = "必要なDLLが見つからない",
                        En = "A required DLL was not found",
                        AdviceJa = "Visual C++ランタイムの不足か、modの依存DLL欠けが多いです。VC++再頒布可能パッケージの導入/修復を試してみてね。",
                        AdviceEn = "Often a missing Visual C++ runtime or a mod dependency. Try installing/repairing the VC++ redistributable."
                    };
                case 0xC0000142:
                    return new ExceptionInfo
                    {
                        Key = "dll-init-failed", Confidence = 78,
                        Ja = "DLLの初期化に失敗",
                        En = "DLL initialization failed",
                        AdviceJa = "mod DLLやドライバDLLの初期化失敗です。modを切って確認してみてね。",
                        AdviceEn = "A mod or driver DLL failed to initialize. Try without mods."
                    };
                case 0xC000007B:
                    return new ExceptionInfo
                    {
                        Key = "invalid-image", Confidence = 80,
                        Ja = "DLL/実行ファイルの形式が不正",
                        En = "Invalid DLL/executable image format",
                        AdviceJa = "32bit/64bitの取り違えやファイル破損が多いです。mod DLLのアーキテクチャと、バージョン修復を確認してみてね。",
                        AdviceEn = "Often a 32/64-bit mix-up or damaged files. Check mod DLL architecture and repair the version."
                    };
                case 0x80070005:
                    return new ExceptionInfo
                    {
                        Key = "access-denied", Confidence = 70,
                        Ja = "アクセス拒否（権限エラー）",
                        En = "Access denied (permission error)",
                        AdviceJa = "フォルダーの権限やセキュリティソフトに止められている可能性があります。",
                        AdviceEn = "Folder permissions or security software may be blocking the game."
                    };
                case 0x80004005:
                    return new ExceptionInfo
                    {
                        Key = "e-fail", Confidence = 45,
                        Ja = "汎用エラー（E_FAIL）",
                        En = "Generic failure (E_FAIL)",
                        AdviceJa = "詳細はログ本文のエラー行が手がかりになります。",
                        AdviceEn = "The error lines in the log body are the clue here."
                    };
                default:
                    return null;
            }
        }

        private static void AnalyzeExceptionCodes(Bag bag)
        {
            // Exception codes mentioned in the log body (WER reports, dmp
            // strings, "Exception code: 0xc0000005", ...).
            var seen = new HashSet<uint>();
            foreach (Match m in Regex.Matches(bag.Text,
                         @"(?i)0x([0-9a-f]{8})\b"))
            {
                if (!uint.TryParse(m.Groups[1].Value,
                        NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out uint code))
                    continue;
                if (!seen.Add(code)) continue;
                var known = KnownExceptionCode(code);
                if (known == null) continue;
                string hex = "0x" + code.ToString("X8",
                    CultureInfo.InvariantCulture);
                var cause = bag.Add(known.Value.Key,
                    T($"{known.Value.Ja}（例外コード {hex}）",
                      $"{known.Value.En} (exception code {hex})"),
                    known.Value.Confidence);
                cause.Advice.Clear();
                cause.Advice.Add(Ja ? known.Value.AdviceJa
                                    : known.Value.AdviceEn);
                var lines = bag.Find(new Regex(
                    Regex.Escape(m.Value), RegexOptions.IgnoreCase), 2);
                foreach (string line in lines) bag.Evidence(cause, line);
            }

            // Java-style / generic exception names in text form.
            var named = new (string Needle, string Key, string Ja, string En,
                int Conf, string AdviceJa, string AdviceEn)[]
            {
                ("access violation", "access-violation",
                 "アクセス違反（不正なメモリアクセス）",
                 "Access violation (invalid memory access)", 72,
                 "DLL mod・ドライバ・本体バグのどれかが多いです。",
                 "Usually a DLL mod, driver, or game bug."),
                ("stack overflow", "stack-overflow",
                 "スタックオーバーフロー", "Stack overflow", 72,
                 "modやスクリプトの無限再帰を疑ってみてね。",
                 "Suspect infinite recursion in a mod or script."),
                ("out of memory", "out-of-memory",
                 "メモリ不足", "Out of memory", 75,
                 "描画距離を下げる／他のアプリを閉じてみてね。",
                 "Lower render distance / close other apps."),
                ("bad_alloc", "out-of-memory",
                 "メモリ確保失敗（bad_alloc）",
                 "Memory allocation failed (bad_alloc)", 75,
                 "メモリ不足の可能性が高いです。",
                 "Very likely out of memory."),
            };
            foreach (var n in named)
            {
                if (!bag.Has(n.Needle)) continue;
                var cause = bag.Add(n.Key, T(n.Ja, n.En), n.Conf);
                bag.Advice(cause, T(n.AdviceJa, n.AdviceEn));
                foreach (string line in bag.Find(new Regex(
                             Regex.Escape(n.Needle),
                             RegexOptions.IgnoreCase), 2))
                    bag.Evidence(cause, line);
            }
        }

        // --------------------------------------------------------- modules

        private sealed class ModuleRule
        {
            public string[] Names;
            public string Key, Ja, En, AdviceJa, AdviceEn;
            public int Confidence;
            public CauseAction Action = CauseAction.None;
        }

        private static readonly ModuleRule[] ModuleRules =
        {
            new ModuleRule
            {
                Names = new[] { "forcecloseoreui" },
                Key = "mod-forcecloseoreui", Confidence = 85,
                Action = CauseAction.DisableMods,
                Ja = "ForceCloseOreUI（DLL mod）が原因の可能性",
                En = "ForceCloseOreUI (DLL mod) may be the cause",
                AdviceJa = "ゲームのバージョンに対応していないと起動直後に落ちます。modを切って再試行するか、ツールボックスから更新してみてね。",
                AdviceEn = "If it does not support this game version it crashes at startup. Retry without mods or update it from the toolbox."
            },
            new ModuleRule
            {
                Names = new[] { "winhttp.dll" },
                Key = "mod-modloader", Confidence = 78,
                Action = CauseAction.DisableMods,
                Ja = "ModLoader（winhttp.dll）が原因の可能性",
                En = "ModLoader (winhttp.dll) may be the cause",
                AdviceJa = "modsフォルダーのDLL読み込みで落ちている可能性があります。modを切って切り分けてみてね。",
                AdviceEn = "Loading DLLs from the mods folder may be crashing. Disable mods to isolate it."
            },
            new ModuleRule
            {
                Names = new[]
                {
                    "nvldumd", "nvwgf2um", "nvapi", "amdxx", "aticfx",
                    "amdxc", "igc64", "igdumdim", "igvk64", "intelccl"
                },
                Key = "gpu-driver", Confidence = 80,
                Ja = "グラフィックドライバが原因の可能性",
                En = "The graphics driver may be the cause",
                AdviceJa = "ドライバの更新（または安定版への戻し）と、描画距離・解像度を下げての確認が有効です。",
                AdviceEn = "Update the driver (or roll back to a stable one) and try lower render distance/resolution."
            },
            new ModuleRule
            {
                Names = new[]
                {
                    "d3d11", "d3d12", "dxgi", "d3dcompiler", "opengl32",
                    "vulkan-1", "vk_swiftshader"
                },
                Key = "graphics-stack", Confidence = 68,
                Ja = "グラフィック描画まわり（DirectX等）の問題",
                En = "Graphics stack problem (DirectX etc.)",
                AdviceJa = "ドライバ更新、描画設定を下げる、オーバーレイ系アプリを止める、を試してみてね。",
                AdviceEn = "Try updating the driver, lowering graphics settings, and stopping overlay apps."
            },
            new ModuleRule
            {
                Names = new[]
                {
                    "vcruntime", "msvcp", "msvcr", "ucrtbase", "api-ms-win-crt"
                },
                Key = "vc-runtime", Confidence = 70,
                Ja = "Visual C++ランタイムまわりの問題",
                En = "Visual C++ runtime problem",
                AdviceJa = "VC++再頒布可能パッケージ（x64）の修復/再インストールを試してみてね。mod DLLの不整合でも出ます。",
                AdviceEn = "Try repairing/reinstalling the VC++ redistributable (x64). Mismatched mod DLLs can also cause this."
            },
            new ModuleRule
            {
                Names = new[]
                {
                    "discordhook", "gameoverlayrenderer", "rtsshooks",
                    "obs-studio", "graphics-hook", "nahimic", "a-volute",
                    "medal", "overwolf"
                },
                Key = "overlay", Confidence = 66,
                Ja = "オーバーレイ系アプリの干渉の可能性",
                En = "An overlay app may be interfering",
                AdviceJa = "Discord/録画/モニタリング系のオーバーレイを止めて再現するか確認してみてね。",
                AdviceEn = "Disable Discord/recording/monitoring overlays and see if it still happens."
            },
            new ModuleRule
            {
                Names = new[] { "xaudio2", "mmdevapi", "audioses" },
                Key = "audio", Confidence = 60,
                Ja = "サウンドまわりの問題",
                En = "Audio subsystem problem",
                AdviceJa = "サウンドドライバや出力デバイスの切り替えを試してみてね。",
                AdviceEn = "Try updating the audio driver or switching the output device."
            },
            new ModuleRule
            {
                Names = new[] { "windows.ui.xaml", "microsoft.ui.xaml" },
                Key = "xaml-ui", Confidence = 58,
                Ja = "UIフレームワーク（XAML/OreUI）まわりの問題",
                En = "UI framework (XAML/OreUI) problem",
                AdviceJa = "OreUIまわりの不具合やForceCloseOreUIとの相性が考えられます。",
                AdviceEn = "Could be an OreUI issue or an interaction with ForceCloseOreUI."
            },
            new ModuleRule
            {
                Names = new[] { "ntdll", "kernelbase", "kernel32" },
                Key = "system-dll", Confidence = 40,
                Ja = "システムDLLで落ちています（根本原因は別にあることが多い）",
                En = "Crashed inside a system DLL (root cause is usually elsewhere)",
                AdviceJa = "障害モジュールがシステムDLLの場合、実際に壊したのはmodやドライバのことが多いです。他の候補も見てみてね。",
                AdviceEn = "When the faulting module is a system DLL, a mod or driver usually caused the damage. Check the other candidates."
            },
            new ModuleRule
            {
                Names = new[] { "minecraft.windows.exe", "minecraft.windows" },
                Key = "game-itself", Confidence = 50,
                Ja = "ゲーム本体の中で落ちています",
                En = "Crashed inside the game itself",
                AdviceJa = "ワールド/パックのデータや本体バグの可能性があります。別のワールド・別バージョンでも起きるか切り分けてみてね。",
                AdviceEn = "Could be world/pack data or a game bug. Check whether another world/version also crashes."
            },
        };

        private static void AnalyzeFaultingModules(Bag bag)
        {
            // Explicit "Faulting module name: X" lines (WER style) are the
            // strongest signal; bare mentions are weaker.
            var faulting = new List<string>();
            foreach (Match m in Regex.Matches(bag.Text,
                         @"(?i)(?:faulting module(?: name)?|障害モジュール名?|" +
                         @"fault module|module)\s*[:=]\s*([^\s,;]+)"))
            {
                string name = m.Groups[1].Value.Trim().Trim('"');
                if (name.Length > 2 && !faulting.Contains(name.ToLowerInvariant()))
                    faulting.Add(name.ToLowerInvariant());
            }

            foreach (var rule in ModuleRules)
            {
                string hitName = null;
                bool explicitHit = false;
                foreach (string name in rule.Names)
                {
                    if (faulting.Any(f => f.Contains(name)))
                    {
                        hitName = name;
                        explicitHit = true;
                        break;
                    }
                    if (bag.Has(name)) hitName = name;
                }
                if (hitName == null) continue;

                int confidence = explicitHit
                    ? rule.Confidence
                    : Math.Max(25, rule.Confidence - 30);
                var cause = bag.Add(rule.Key, T(rule.Ja, rule.En),
                    confidence, rule.Action);
                bag.Advice(cause, T(rule.AdviceJa, rule.AdviceEn));
                foreach (string line in bag.Find(new Regex(
                             Regex.Escape(hitName),
                             RegexOptions.IgnoreCase), 2))
                    bag.Evidence(cause, line);
            }

            // Unknown DLLs from a mods folder.
            var modDll = Regex.Match(bag.Text,
                @"(?i)mods[\\/]+([A-Za-z0-9_.\-]+\.dll)");
            if (modDll.Success &&
                !modDll.Groups[1].Value.ToLowerInvariant()
                    .Contains("forcecloseoreui"))
            {
                var cause = bag.Add("mod-unknown-dll",
                    T($"DLL mod「{modDll.Groups[1].Value}」が関係している可能性",
                      $"DLL mod \"{modDll.Groups[1].Value}\" may be involved"),
                    70, CauseAction.DisableMods);
                bag.Advice(cause, T(
                    "そのmodを外すか、ゲームのバージョンに対応した版に更新してみてね。",
                    "Remove that mod or update it to a build for this game version."));
                foreach (string line in bag.Find(new Regex(
                             Regex.Escape(modDll.Groups[1].Value),
                             RegexOptions.IgnoreCase), 2))
                    bag.Evidence(cause, line);
            }
        }

        // ---------------------------------------------------- log patterns

        private sealed class PatternRule
        {
            public string RegexText;
            public string Key, Ja, En, AdviceJa, AdviceEn;
            public int Confidence;
            public CauseAction Action = CauseAction.None;
        }

        private static readonly PatternRule[] PatternRules =
        {
            new PatternRule
            {
                RegexText = @"(?i)(manifest\.json|pack manifest).{0,80}(error|invalid|fail|missing)|" +
                            @"(?i)(error|invalid|fail).{0,80}(manifest\.json|pack manifest)",
                Key = "pack-manifest", Confidence = 72,
                Ja = "パックのmanifestエラー",
                En = "Pack manifest error",
                AdviceJa = "壊れた/形式の違うパックが入っています。最近入れたパックを外すか、パック管理で依存関係チェックをしてみてね。",
                AdviceEn = "A broken or malformed pack is installed. Remove recently added packs or run the dependency check in pack management."
            },
            new PatternRule
            {
                RegexText = @"(?i)min_engine_version|requires.{0,40}(engine|game).{0,20}version|" +
                            @"(?i)pack.{0,40}(not compatible|incompatible|unsupported version)",
                Key = "pack-version", Confidence = 70,
                Ja = "パックとゲームのバージョン不整合",
                En = "Pack/game version mismatch",
                AdviceJa = "パックがこのゲームバージョンに対応していない可能性があります。対応版に更新するか外してみてね。",
                AdviceEn = "The pack may not support this game version. Update it or remove it."
            },
            new PatternRule
            {
                RegexText = @"(?i)\[scripting\]|script api|@minecraft/server|" +
                            @"(?i)(typeerror|referenceerror|syntaxerror).{0,60}(script|\.js)",
                Key = "script-error", Confidence = 68,
                Ja = "パックのスクリプトエラー",
                En = "Pack script error",
                AdviceJa = "ビヘイビアパックのスクリプトが落ちています。該当パックを外すか更新してみてね。",
                AdviceEn = "A behavior pack script is crashing. Remove or update that pack."
            },
            new PatternRule
            {
                RegexText = @"(?i)leveldb|corrupt(ed|ion)?\s+(world|chunk|db|database)|" +
                            @"(?i)failed to (load|open|read).{0,30}(world|level\.dat)|" +
                            @"(?i)(world|chunk).{0,30}(corrupt|invalid|failed)",
                Key = "world-corrupt", Confidence = 70,
                Ja = "ワールドデータの破損の可能性",
                En = "Possible world data corruption",
                AdviceJa = "ツールボックスのワールド破損チェックと、バックアップからの復元を検討してみてね。別のワールドで起きないかも切り分けポイントです。",
                AdviceEn = "Run the world corruption check in the toolbox and consider restoring a backup. Check if other worlds are fine."
            },
            new PatternRule
            {
                RegexText = @"(?i)dxgi_error_device_(removed|hung|reset)|device (removed|lost|hung)|" +
                            @"(?i)shader.{0,30}(compile|error|fail)|gpu.{0,20}(hang|timeout|reset)",
                Key = "gpu-device", Confidence = 76,
                Ja = "グラフィックデバイスのリセット/ハング",
                En = "Graphics device reset/hang",
                AdviceJa = "ドライバ更新、描画距離・解像度を下げる、GPUのオーバークロックを戻す、を試してみてね。",
                AdviceEn = "Update the driver, lower render distance/resolution, and undo any GPU overclock."
            },
            new PatternRule
            {
                RegexText = @"(?i)assertion failed|assert\(|fatal assert|check failed",
                Key = "assert", Confidence = 62,
                Ja = "内部チェック（assert）に当たって終了",
                En = "Stopped by an internal assert",
                AdviceJa = "ゲームやmodの想定外の状態です。assertの行の内容が手がかりになります。",
                AdviceEn = "The game or a mod hit an unexpected state. The assert line is the clue."
            },
            new PatternRule
            {
                RegexText = @"(?i)(xbox|microsoft account|sign.?in|authentication|auth token).{0,60}(fail|error|expired|invalid)|" +
                            @"(?i)\b401\b|\b403\b.{0,40}(auth|token|xbox)",
                Key = "auth", Confidence = 62,
                Ja = "アカウント認証まわりのエラー",
                En = "Account authentication error",
                AdviceJa = "サインインし直す、時刻設定を確認する、VPN/フィルタを止める、を試してみてね。",
                AdviceEn = "Try signing in again, checking the system clock, and stopping VPN/filtering."
            },
            new PatternRule
            {
                RegexText = @"(?i)connection (timed out|timeout|failed|refused)|raknet.{0,40}(fail|error)|" +
                            @"(?i)dns.{0,30}(fail|error)|could not resolve|network.{0,30}(unreachable|error)",
                Key = "network", Confidence = 55,
                Ja = "ネットワーク接続まわりのエラー",
                En = "Network connection error",
                AdviceJa = "サーバー/Realms接続時のクラッシュなら回線やサーバー側の問題も考えられます。シングルでも起きるか確認してみてね。",
                AdviceEn = "If this was on a server/Realms, the connection or server may be at fault. Check single-player too."
            },
            new PatternRule
            {
                RegexText = @"(?i)access (is )?denied|permission denied|unauthorizedaccess|" +
                            @"(?i)file.{0,30}(in use|locked|being used by another)",
                Key = "file-access", Confidence = 64,
                Action = CauseAction.OpenFolder,
                Ja = "ファイルへのアクセス拒否/ロック",
                En = "File access denied / locked",
                AdviceJa = "セキュリティソフト、フォルダー権限、別プロセスの掴みが考えられます。インストール先が書き込み可能か確認してみてね。",
                AdviceEn = "Security software, folder permissions, or another process holding the file. Check the install folder is writable."
            },
            new PatternRule
            {
                RegexText = @"(?i)(dll|library|module).{0,40}(not found|missing|could not be loaded|failed to load)|" +
                            @"(?i)loadlibrary.{0,40}(fail|error)",
                Key = "dll-load", Confidence = 72,
                Ja = "DLLの読み込み失敗",
                En = "DLL load failure",
                AdviceJa = "VC++ランタイム不足かmodの依存DLL欠けが多いです。",
                AdviceEn = "Often a missing VC++ runtime or mod dependency."
            },
            new PatternRule
            {
                RegexText = @"(?i)oreui.{0,60}(error|fail|crash|exception)|" +
                            @"(?i)(error|fail).{0,60}oreui",
                Key = "oreui", Confidence = 64,
                Action = CauseAction.DisableMods,
                Ja = "OreUIまわりのエラー",
                En = "OreUI-related error",
                AdviceJa = "ForceCloseOreUIの対応バージョン違いや、OreUI自体の不具合が考えられます。",
                AdviceEn = "Could be a ForceCloseOreUI version mismatch or an OreUI bug."
            },
            new PatternRule
            {
                RegexText = @"(?i)protocol version|outdated (client|server)|" +
                            @"(?i)(client|server).{0,30}version.{0,30}(mismatch|incompatible)",
                Key = "protocol-version", Confidence = 66,
                Ja = "クライアント/サーバーのバージョン不整合",
                En = "Client/server version mismatch",
                AdviceJa = "サーバー側とゲームのバージョンを合わせてみてね。",
                AdviceEn = "Match the game version to the server's version."
            },
            new PatternRule
            {
                RegexText = @"(?i)failed to (create|initialize).{0,30}(device|window|renderer|swapchain)|" +
                            @"(?i)directx.{0,40}(error|fail|not supported)",
                Key = "graphics-init", Confidence = 70,
                Ja = "グラフィック初期化の失敗",
                En = "Graphics initialization failure",
                AdviceJa = "ドライバ更新と、対応していない描画設定（レイトレーシング等）を切ることを試してみてね。",
                AdviceEn = "Update the driver and disable unsupported graphics options (e.g. ray tracing)."
            },
            new PatternRule
            {
                RegexText = @"(?i)disk (full|space)|no space left|not enough (disk )?space|0x80070070",
                Key = "disk-full", Confidence = 80,
                Ja = "ディスク容量不足",
                En = "Disk full",
                AdviceJa = "空き容量を増やしてみてね。ツールボックスのお掃除候補も使えます。",
                AdviceEn = "Free up disk space. The toolbox cleanup candidates can help."
            },
            new PatternRule
            {
                RegexText = @"(?i)antivirus|windows defender|controlled folder|blocked by.{0,30}(security|defender)",
                Key = "antivirus", Confidence = 60,
                Ja = "セキュリティソフトに止められた可能性",
                En = "Possibly blocked by security software",
                AdviceJa = "ランチャーとゲームのフォルダーを除外設定に入れてみてね（自己責任で）。",
                AdviceEn = "Consider excluding the launcher/game folders in your security software (at your own risk)."
            },
        };

        private static void AnalyzeLogPatterns(Bag bag)
        {
            foreach (var rule in PatternRules)
            {
                var regex = new Regex(rule.RegexText,
                    RegexOptions.Compiled | RegexOptions.IgnoreCase);
                var hits = bag.Find(regex, 3);
                if (hits.Count == 0) continue;
                int confidence = rule.Confidence +
                    Math.Min(8, (hits.Count - 1) * 4);
                var cause = bag.Add(rule.Key, T(rule.Ja, rule.En),
                    confidence, rule.Action);
                bag.Advice(cause, T(rule.AdviceJa, rule.AdviceEn));
                foreach (string line in hits) bag.Evidence(cause, line);
            }
        }

        private static void AnalyzeJavaPatterns(Bag bag)
        {
            // Any crash log: Java edition reports included.
            if (bag.Has("---- minecraft crash report ----") ||
                bag.Has("java.lang.") || bag.Has("org.lwjgl"))
            {
                var rules = new PatternRule[]
                {
                    new PatternRule
                    {
                        RegexText = @"java\.lang\.OutOfMemoryError|GC overhead limit",
                        Key = "java-oom", Confidence = 85,
                        Ja = "Java版: メモリ不足（OutOfMemoryError）",
                        En = "Java edition: out of memory (OutOfMemoryError)",
                        AdviceJa = "割り当てメモリを増やすか、描画距離・modを減らしてみてね。",
                        AdviceEn = "Allocate more memory or reduce render distance/mods."
                    },
                    new PatternRule
                    {
                        RegexText = @"java\.lang\.NullPointerException",
                        Key = "java-npe", Confidence = 65,
                        Ja = "Java版: NullPointerException（mod/本体のバグ）",
                        En = "Java edition: NullPointerException (mod/game bug)",
                        AdviceJa = "スタックトレース先頭のmod名が犯人のことが多いです。",
                        AdviceEn = "The mod named at the top of the stack trace is usually the culprit."
                    },
                    new PatternRule
                    {
                        RegexText = @"(?i)mod loading has failed|failed to load (mod|mods)|" +
                                    @"(?i)(forge|fabric|neoforge).{0,60}(error|failed|incompatible)",
                        Key = "java-modload", Confidence = 72,
                        Ja = "Java版: modの読み込み失敗/不整合",
                        En = "Java edition: mod loading failure/mismatch",
                        AdviceJa = "modとローダー・ゲームのバージョン対応を確認してみてね。",
                        AdviceEn = "Check mod/loader/game version compatibility."
                    },
                    new PatternRule
                    {
                        RegexText = @"EXCEPTION_ACCESS_VIOLATION|SIGSEGV|hs_err_pid",
                        Key = "java-native", Confidence = 78,
                        Ja = "Java版: ネイティブコードのクラッシュ（ドライバ等）",
                        En = "Java edition: native crash (driver etc.)",
                        AdviceJa = "グラフィックドライバ更新が定番の対処です。",
                        AdviceEn = "Updating the graphics driver is the usual fix."
                    },
                };
                foreach (var rule in rules)
                {
                    var hits = bag.Find(new Regex(rule.RegexText,
                        RegexOptions.IgnoreCase), 3);
                    if (hits.Count == 0) continue;
                    var cause = bag.Add(rule.Key, T(rule.Ja, rule.En),
                        rule.Confidence);
                    bag.Advice(cause, T(rule.AdviceJa, rule.AdviceEn));
                    foreach (string line in hits) bag.Evidence(cause, line);
                }
            }
        }

        private static void AnalyzeVersionMismatch(Bag bag)
        {
            // "requires 1.21.50" / "for Minecraft 1.21.44" style mentions
            // vs the running game version, when both are readable.
            string game = bag.Ctx.GameVersion;
            if (string.IsNullOrEmpty(game))
            {
                var gm = Regex.Match(bag.Text,
                    @"(?i)minecraft (?:version\s*)?(\d+\.\d+(?:\.\d+)?)");
                if (gm.Success) game = gm.Groups[1].Value;
            }
            if (string.IsNullOrEmpty(game)) return;

            foreach (Match m in Regex.Matches(bag.Text,
                         @"(?i)(?:requires?|for|supports?|対応|必要)" +
                         @"[^\n]{0,40}?(\d+\.\d+(?:\.\d+)?)"))
            {
                string wanted = m.Groups[1].Value;
                if (SameMajorMinor(game, wanted)) continue;
                var cause = bag.Add("version-mismatch",
                    T($"バージョン不整合の可能性（ゲーム {game} / 要求 {wanted}）",
                      $"Possible version mismatch (game {game} / required {wanted})"),
                    58);
                bag.Advice(cause, T(
                    "modやパックがこのゲームバージョン用でない可能性があります。対応版に更新するか外してみてね。",
                    "A mod or pack may not be built for this game version. Update or remove it."));
                bag.Evidence(cause, TrimLine(m.Value));
                break;
            }
        }

        private static bool SameMajorMinor(string a, string b)
        {
            try
            {
                var pa = a.Split('.');
                var pb = b.Split('.');
                return pa.Length >= 2 && pb.Length >= 2 &&
                       pa[0] == pb[0] && pa[1] == pb[1];
            }
            catch { return false; }
        }

        private static void AnalyzeContextHints(Bag bag)
        {
            // Mods were on and it died at startup: strong circumstantial
            // evidence even without a module name in the log.
            if ((bag.Ctx.ModLoader || bag.Ctx.ForceCloseOreUi) &&
                bag.Result.Phase == "startup")
            {
                var mods = new List<string>();
                if (bag.Ctx.ModLoader) mods.Add("ModLoader");
                if (bag.Ctx.ForceCloseOreUi) mods.Add("ForceCloseOreUI");
                var cause = bag.Add("mod-startup",
                    T($"DLL mod（{string.Join("、", mods)}）有効での起動直後クラッシュ",
                      $"Startup crash with DLL mods enabled ({string.Join(", ", mods)})"),
                    66, CauseAction.DisableMods);
                bag.Advice(cause, T(
                    "バージョン対応していないmodは起動直後に落ちることが多いです。modを切って再試行で切り分けてみてね。",
                    "Mods that do not support this version often crash at startup. Retry without mods to isolate it."));
            }
        }

        private static Cause FallbackCause(string text, Analysis result)
        {
            var cause = new Cause
            {
                Key = "unknown",
                Title = T("原因は特定できませんでした（ログ末尾が手がかり）",
                          "The cause could not be identified (the log tail is the clue)"),
                Confidence = 20
            };
            cause.Advice.Add(T(
                "下の重要行とログ末尾を見てみてね。切り分けの順番は「次に試すこと」にまとめてあります。",
                "Check the key lines and log tail below. The isolation order is in \"What to try next\"."));
            foreach (string line in result.KeyLines.Take(3))
                cause.Evidence.Add(line);
            return cause;
        }

        private static string BuildSummary(Analysis result)
        {
            if (result.Causes.Count == 0) return "";
            var top = result.Causes[0];
            return T($"一番疑わしいのは「{top.Title}」（{top.ConfidenceLabel}）です。断定はできないので、下の根拠と合わせて見てね。",
                     $"The top suspect is \"{top.Title}\" ({top.ConfidenceLabel}). This is not a certainty; check the evidence below.");
        }

        private static void BuildNextSteps(Analysis result, Context ctx)
        {
            var steps = result.NextSteps;
            bool hasModCause = result.Causes.Any(c =>
                c.Action == CauseAction.DisableMods);
            if (hasModCause || (ctx != null &&
                (ctx.ModLoader || ctx.ForceCloseOreUi)))
                steps.Add(T("modを切って再試行して、mod起因か切り分ける",
                            "Retry without mods to isolate whether a mod caused it"));
            steps.Add(T("最近入れたパックを外して再現するか確認する",
                        "Remove recently added packs and see if it still happens"));
            steps.Add(T("別のワールド／新規ワールドでも起きるか確認する",
                        "Check whether another/new world also crashes"));
            steps.Add(T("バージョンを修復する（バージョン画面の修復）",
                        "Repair the version (Versions screen)"));
            steps.Add(T("グラフィックドライバを更新し、描画距離を下げてみる",
                        "Update the graphics driver and lower render distance"));
            steps.Add(T("別バージョン（安定版/プレビュー）でも起きるか確認する",
                        "Check whether another version (release/preview) also crashes"));
        }

        // ------------------------------------------------------------ files

        /// <summary>
        /// Analyze any file: text logs are scanned for key lines + tail
        /// (huge files included), binaries (.dmp etc.) go through string
        /// extraction first. Never throws.
        /// </summary>
        public static Analysis AnalyzeFile(string path, Context context = null)
        {
            context = context ?? new Context();
            if (string.IsNullOrEmpty(context.SourceName))
                context.SourceName = Path.GetFileName(path ?? "");
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    var missing = Analyze("", context);
                    missing.Summary = T(
                        "ファイルが見つかりませんでした: " + path,
                        "File not found: " + path);
                    return missing;
                }
                string text = IsProbablyBinary(path)
                    ? ExtractStrings(path)
                    : ScanTextFile(path);
                return Analyze(text, context);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashAnalyzer.AnalyzeFile failed: " + ex);
                var fallback = Analyze("", context);
                fallback.Summary = T(
                    "ファイルを読めませんでした: " + ex.Message,
                    "Could not read the file: " + ex.Message);
                return fallback;
            }
        }

        private static bool IsProbablyBinary(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".dmp" || ext == ".mdmp" || ext == ".dump" ||
                ext == ".exe" || ext == ".dll" || ext == ".bin")
                return true;
            try
            {
                using var stream = new FileStream(path, FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[Math.Min(8192, stream.Length)];
                int read = stream.Read(buffer, 0, buffer.Length);
                int nul = 0;
                for (int i = 0; i < read; i++)
                    if (buffer[i] == 0) nul++;
                // UTF-16 text has many NULs too; treat BOM as text.
                bool bom = read >= 2 &&
                    ((buffer[0] == 0xFF && buffer[1] == 0xFE) ||
                     (buffer[0] == 0xFE && buffer[1] == 0xFF) ||
                     (read >= 3 && buffer[0] == 0xEF &&
                      buffer[1] == 0xBB && buffer[2] == 0xBF));
                return !bom && read > 0 && nul > read / 20;
            }
            catch { return false; }
        }

        /// <summary>
        /// Stream a (possibly huge) text file, keeping keyword lines and
        /// the tail, so analysis stays fast and bounded.
        /// </summary>
        private static string ScanTextFile(string path)
        {
            const long maxScanBytes = 128L * 1024 * 1024;
            var keyLines = new List<string>();
            var tail = new Queue<string>();
            var interesting = new Regex(
                @"(?i)FATAL|ERROR|Exception|assert|crash|failed|corrupt|" +
                @"0x[0-9a-f]{8}|faulting module|out of memory|manifest|" +
                @"script|oreui|dxgi|leveldb|access denied",
                RegexOptions.Compiled);
            long scanned = 0;
            using var stream = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream,
                Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                scanned += line.Length + 1;
                if (line.Length > 4000) line = line.Substring(0, 4000);
                if (keyLines.Count < 600 && interesting.IsMatch(line))
                    keyLines.Add(line);
                tail.Enqueue(line);
                if (tail.Count > 400) tail.Dequeue();
                if (scanned > maxScanBytes) break;
            }
            var sb = new StringBuilder();
            foreach (string l in keyLines) sb.AppendLine(l);
            sb.AppendLine("---- tail ----");
            foreach (string l in tail) sb.AppendLine(l);
            return sb.ToString();
        }

        /// <summary>
        /// Extract printable ASCII and UTF-16LE strings from a binary
        /// (minidump etc.), preferring strings that look crash-relevant.
        /// </summary>
        private static string ExtractStrings(string path)
        {
            const long maxScanBytes = 256L * 1024 * 1024;
            const int maxKeptChars = 2 * 1024 * 1024;
            var kept = new StringBuilder();
            var interesting = new Regex(
                @"(?i)\.dll|\.exe|exception|crash|error|fail|assert|" +
                @"0x[0-9a-f]{8}|minecraft|oreui|mod|dxgi|d3d|vcruntime|" +
                @"ucrtbase|ntdll|kernel|manifest|script|leveldb",
                RegexOptions.Compiled);

            void Consider(string s)
            {
                if (s == null || s.Length < 4) return;
                if (kept.Length >= maxKeptChars) return;
                if (interesting.IsMatch(s) || kept.Length < 64 * 1024)
                    kept.AppendLine(s.Length > 500
                        ? s.Substring(0, 500) : s);
            }

            using var stream = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[1024 * 1024];
            var ascii = new StringBuilder();
            var utf16 = new StringBuilder();
            int pendingLow = -1;
            long scanned = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                scanned += read;
                for (int i = 0; i < read; i++)
                {
                    byte b = buffer[i];
                    // ASCII strings
                    if (b >= 0x20 && b < 0x7F)
                    {
                        if (ascii.Length < 1024) ascii.Append((char)b);
                    }
                    else
                    {
                        if (ascii.Length >= 4) Consider(ascii.ToString());
                        ascii.Clear();
                    }
                    // UTF-16LE strings
                    if (pendingLow < 0)
                    {
                        pendingLow = b;
                    }
                    else
                    {
                        if (b == 0 && pendingLow >= 0x20 && pendingLow < 0x7F)
                        {
                            if (utf16.Length < 1024)
                                utf16.Append((char)pendingLow);
                        }
                        else
                        {
                            if (utf16.Length >= 4)
                                Consider(utf16.ToString());
                            utf16.Clear();
                        }
                        pendingLow = -1;
                    }
                }
                if (scanned > maxScanBytes ||
                    kept.Length >= maxKeptChars) break;
            }
            if (ascii.Length >= 4) Consider(ascii.ToString());
            if (utf16.Length >= 4) Consider(utf16.ToString());
            return kept.ToString();
        }

        // --------------------------------------------------------------- UI

        // Lazy: touching WPF in the static initializer would couple the
        // pure analysis code to PresentationCore loading.
        private static FontFamily _uiFont;
        private static FontFamily UiFont => _uiFont ??= new FontFamily(
            "/BedrockLauncher;component/Resources/fonts/#Noto Sans");

        private static SolidColorBrush Brush(string hex) =>
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

        private static TextBlock Text(string text, double size = 13,
            bool bold = false, string color = "#FFFFFF")
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = size,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                Foreground = Brush(color),
                TextWrapping = TextWrapping.Wrap
            };
        }

        private static Button SmallButton(string text, bool green = false)
        {
            var button = new Button
            {
                Content = text,
                FontFamily = UiFont,
                FontSize = 12,
                Foreground = Brushes.White,
                Background = green ? Brush("#3C8527") : Brush("#333333"),
                BorderBrush = green ? Brush("#2A5F1B") : Brush("#4A4A4A"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = Cursors.Hand
            };
            button.MouseEnter += (s, e) =>
                button.Background = green ? Brush("#4CA63A") : Brush("#404040");
            button.MouseLeave += (s, e) =>
                button.Background = green ? Brush("#3C8527") : Brush("#333333");
            return button;
        }

        /// <summary>
        /// "Estimated causes" panel for the crash report window (and the
        /// analyzer window). Callbacks are optional; copy always works.
        /// </summary>
        public static UIElement BuildAnalysisPanel(Analysis analysis,
            Action onDisableMods = null, Action onOpenFolder = null)
        {
            var border = new Border
            {
                Background = Brush("#1B1B1B"),
                BorderBrush = Brush("#3A3A3A"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 8),
                Margin = new Thickness(0, 14, 0, 0)
            };
            var stack = new StackPanel();
            border.Child = stack;

            stack.Children.Add(Text(
                T("推定原因（自動解析）", "Estimated causes (automatic analysis)"),
                15, true, "#FFD479"));
            if (!string.IsNullOrEmpty(analysis.Summary))
            {
                var summary = Text(analysis.Summary, 13);
                summary.Margin = new Thickness(0, 6, 0, 0);
                stack.Children.Add(summary);
            }
            if (!string.IsNullOrEmpty(analysis.PhaseText))
            {
                var phase = Text(analysis.PhaseText, 12, false, "#BDBDBD");
                phase.Margin = new Thickness(0, 4, 0, 0);
                stack.Children.Add(phase);
            }

            int rank = 1;
            foreach (var cause in analysis.Causes)
            {
                var title = Text(
                    $"{rank}. {cause.Title}　" +
                    $"（{cause.ConfidenceLabel} {cause.Confidence}%）",
                    13, true);
                title.Margin = new Thickness(0, 12, 0, 0);
                stack.Children.Add(title);

                // Confidence bar.
                var barBack = new Border
                {
                    Background = Brush("#333333"),
                    Height = 6,
                    Margin = new Thickness(0, 4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                var barFill = new Border
                {
                    Background = Brush(cause.Confidence >= 75 ? "#E5534B" :
                        cause.Confidence >= 50 ? "#E8A13A" : "#8A8A8A"),
                    Height = 6,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                barBack.Child = barFill;
                barBack.SizeChanged += (s, e) =>
                    barFill.Width = Math.Max(0,
                        e.NewSize.Width * cause.Confidence / 100.0);
                stack.Children.Add(barBack);

                foreach (string evidence in cause.Evidence.Take(3))
                {
                    var ev = new TextBlock
                    {
                        Text = "> " + evidence,
                        FontFamily = new FontFamily("Consolas, monospace"),
                        FontSize = 11,
                        Foreground = Brush("#9E9E9E"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(12, 3, 0, 0)
                    };
                    stack.Children.Add(ev);
                }
                foreach (string advice in cause.Advice)
                {
                    var ad = Text("・" + advice, 12, false, "#E0E0E0");
                    ad.Margin = new Thickness(12, 3, 0, 0);
                    stack.Children.Add(ad);
                }
                rank++;
            }

            if (analysis.NextSteps.Count > 0)
            {
                var head = Text(T("次に試すこと", "What to try next"),
                    13, true);
                head.Margin = new Thickness(0, 14, 0, 0);
                stack.Children.Add(head);
                int n = 1;
                foreach (string step in analysis.NextSteps)
                {
                    var line = Text($"{n++}. {step}", 12, false, "#E0E0E0");
                    line.Margin = new Thickness(12, 3, 0, 0);
                    stack.Children.Add(line);
                }
            }

            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            bool wantsMods = analysis.Causes.Any(c =>
                c.Action == CauseAction.DisableMods);
            if (wantsMods && onDisableMods != null)
            {
                var button = SmallButton(
                    T("modを切って再試行", "Retry without mods"), true);
                button.Click += (s, e) =>
                {
                    try { onDisableMods(); }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message, "BedrockLauncher");
                    }
                };
                actions.Children.Add(button);
            }
            if (onOpenFolder != null)
            {
                var button = SmallButton(
                    T("フォルダーを開く", "Open folder"));
                button.Click += (s, e) =>
                {
                    try { onOpenFolder(); }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message, "BedrockLauncher");
                    }
                };
                actions.Children.Add(button);
            }
            var copy = SmallButton(T("解析結果をコピー", "Copy analysis"));
            copy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(analysis.ToText());
                    copy.Content = T("コピーしました", "Copied");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(T("コピーできませんでした:\n",
                        "Could not copy:\n") + ex.Message,
                        "BedrockLauncher");
                }
            };
            actions.Children.Add(copy);
            stack.Children.Add(actions);
            return border;
        }

        // --------------------------------------------------- analyzer window

        [ModuleInitializer]
        internal static void RegisterToolboxEntry()
        {
            try
            {
                BedrockLauncher.Pages.Toolbox.ToolboxRegistry.Register(
                    "便利", "Convenience",
                    "クラッシュログを解析",
                    "Analyze a crash log",
                    "どんなクラッシュログでも（ファイル選択／ドラッグ＆ドロップ／貼り付け、.dmpも可）大体の原因を推定する",
                    "Estimate the likely cause from any crash log (pick a file, drag & drop, or paste; .dmp works too)",
                    ShowAnalyzerWindow);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashAnalyzer toolbox registration failed: " +
                    ex.Message);
            }
        }

        public static void ShowAnalyzerWindow()
        {
            try
            {
                var window = new Window
                {
                    Title = T("クラッシュログを解析", "Analyze a crash log"),
                    Width = 720,
                    Height = 760,
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen,
                    Background = Brush("#262626"),
                    FontFamily = UiFont,
                    AllowDrop = true
                };
                var root = new DockPanel { Margin = new Thickness(18) };
                window.Content = root;

                var header = new StackPanel();
                DockPanel.SetDock(header, Dock.Top);
                header.Children.Add(Text(
                    T("クラッシュログを解析", "Analyze a crash log"),
                    20, true));
                var hint = Text(T(
                    "ファイルをこの画面に落とすか、選ぶか、ログ本文を貼り付けて「解析する」を押してね。.log / .txt / ContentLog / .dmp / Java版レポート、なんでもOK。",
                    "Drop a file here, pick one, or paste log text and press Analyze. .log / .txt / ContentLog / .dmp / Java reports all work."),
                    12, false, "#BDBDBD");
                hint.Margin = new Thickness(0, 6, 0, 10);
                header.Children.Add(hint);

                var pasteBox = new TextBox
                {
                    Height = 110,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap,
                    HorizontalScrollBarVisibility =
                        ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    FontFamily = new FontFamily("Consolas, monospace"),
                    FontSize = 11,
                    Background = Brush("#141414"),
                    Foreground = Brush("#E0E0E0"),
                    BorderBrush = Brush("#3A3A3A"),
                    Padding = new Thickness(8)
                };
                header.Children.Add(pasteBox);

                var buttons = new WrapPanel
                { Margin = new Thickness(0, 10, 0, 0) };
                var pickButton = SmallButton(
                    T("ファイルを選ぶ", "Pick a file"));
                var analyzeButton = SmallButton(
                    T("貼り付けたログを解析する", "Analyze pasted log"), true);
                var status = Text("", 12, false, "#BDBDBD");
                buttons.Children.Add(pickButton);
                buttons.Children.Add(analyzeButton);
                header.Children.Add(buttons);
                header.Children.Add(status);
                root.Children.Add(header);

                var scroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility =
                        ScrollBarVisibility.Auto,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                var resultHost = new StackPanel();
                scroll.Content = resultHost;
                root.Children.Add(scroll);

                async Task RunAnalysis(Func<Analysis> work, string label)
                {
                    status.Text = T("解析中… ", "Analyzing… ") + label;
                    pickButton.IsEnabled = false;
                    analyzeButton.IsEnabled = false;
                    try
                    {
                        var analysis = await Task.Run(work);
                        resultHost.Children.Clear();
                        resultHost.Children.Add(
                            BuildAnalysisPanel(analysis));
                        status.Text = T("解析しました: ", "Analyzed: ") +
                                      label;
                    }
                    catch (Exception ex)
                    {
                        status.Text = T("解析できませんでした: ",
                            "Could not analyze: ") + ex.Message;
                    }
                    finally
                    {
                        pickButton.IsEnabled = true;
                        analyzeButton.IsEnabled = true;
                    }
                }

                pickButton.Click += async (s, e) =>
                {
                    var dialog = new Microsoft.Win32.OpenFileDialog
                    {
                        Title = T("クラッシュログを選ぶ",
                                  "Pick a crash log"),
                        Filter = T(
                            "ログ/レポート (*.log;*.txt;*.json;*.dmp;*.mdmp)|*.log;*.txt;*.json;*.dmp;*.mdmp|すべてのファイル (*.*)|*.*",
                            "Logs/reports (*.log;*.txt;*.json;*.dmp;*.mdmp)|*.log;*.txt;*.json;*.dmp;*.mdmp|All files (*.*)|*.*"),
                        CheckFileExists = true
                    };
                    if (dialog.ShowDialog(window) == true)
                    {
                        string path = dialog.FileName;
                        await RunAnalysis(
                            () => AnalyzeFile(path),
                            Path.GetFileName(path));
                    }
                };

                analyzeButton.Click += async (s, e) =>
                {
                    string text = pasteBox.Text ?? "";
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        status.Text = T(
                            "ログ本文を貼り付けるか、ファイルを選んでね。",
                            "Paste log text or pick a file first.");
                        return;
                    }
                    await RunAnalysis(
                        () => Analyze(text, new Context
                        {
                            SourceName = T("貼り付け", "pasted text")
                        }),
                        T("貼り付けたログ", "pasted log"));
                };

                window.DragOver += (s, e) =>
                {
                    e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
                        ? DragDropEffects.Copy : DragDropEffects.None;
                    e.Handled = true;
                };
                window.Drop += async (s, e) =>
                {
                    try
                    {
                        if (e.Data.GetData(DataFormats.FileDrop)
                                is string[] files && files.Length > 0)
                        {
                            string path = files[0];
                            await RunAnalysis(
                                () => AnalyzeFile(path),
                                Path.GetFileName(path));
                        }
                    }
                    catch (Exception ex)
                    {
                        status.Text = T("解析できませんでした: ",
                            "Could not analyze: ") + ex.Message;
                    }
                };

                window.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Escape) window.Close();
                };
                window.Show();
                window.Activate();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("CrashAnalyzer window failed: " + ex);
                MessageBox.Show(T("解析画面を開けませんでした:\n",
                    "Could not open the analyzer:\n") + ex.Message,
                    "BedrockLauncher");
            }
        }
    }
}
