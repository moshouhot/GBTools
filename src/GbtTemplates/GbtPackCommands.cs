using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace GbtTemplates
{
    /// <summary>V15-S1c: GBTPACK sub-actions (keyword letters S/L/B/C/P).</summary>
    internal enum GbtPackAction { Status, List, Builtin, Cache, Path }

    /// <summary>
    /// V15-S1c: CAD-free logic behind GBTPACK / GBTPACKSYNC. Every method works on an injected
    /// <see cref="GbtPackRuntime"/> (tests use a temp cache) and returns the text the command prints, so
    /// GbtCommands only does prompting and output. Nothing here touches the Editor or a CAD database.
    /// A failure, timeout or invalid source is never reported as success.
    /// </summary>
    internal static class GbtPackCommands
    {
        /// <summary>GBTPACK 源目录(P) bind + first sync, and GBTPACKSYNC: bounded wait.</summary>
        public static readonly TimeSpan InteractiveSyncTimeout = TimeSpan.FromSeconds(15);
        /// <summary>Background sync started at command boundaries (never waited on).</summary>
        public static readonly TimeSpan BackgroundSyncTimeout = TimeSpan.FromSeconds(5);

        public const string KeywordPrompt = "\n标准包操作 [状态(S)/列表(L)/内置(B)/缓存(C)/源目录(P)] <状态>: ";

        /// <summary>Maps a GBTPACK keyword (letter or Chinese name, case-insensitive); null/empty means the default (状态).</summary>
        public static bool TryParseAction(string keyword, out GbtPackAction action)
        {
            action = GbtPackAction.Status;
            string k = (keyword ?? "").Trim();
            if (k.Length == 0) return true;
            switch (k.ToUpperInvariant())
            {
                case "S": case "状态": action = GbtPackAction.Status; return true;
                case "L": case "列表": action = GbtPackAction.List; return true;
                case "B": case "内置": action = GbtPackAction.Builtin; return true;
                case "C": case "缓存": action = GbtPackAction.Cache; return true;
                case "P": case "源目录": action = GbtPackAction.Path; return true;
                default: return false;
            }
        }

        // ------------------------------------------------------------------ formatting helpers

        public static string SourceKindLabel(string kind)
        {
            if (kind == GbtPackSyncResult.SourceCache) return "本地缓存";
            if (kind == GbtPackSyncResult.SourceSynced) return "已同步";
            return "内置";
        }

        public static string FormatVersion(Version v)
        {
            if (v == null) return "?";
            return v.Build >= 0 ? v.ToString(3) : v.ToString();
        }

        /// <summary>"国标内置标准包 [builtin-gb] 1.5.0".</summary>
        public static string DescribePack(GbtStandardPack pack)
        {
            if (pack == null) return "（无）";
            GbtPackManifest m = pack.Manifest;
            return m.Name + " [" + m.Id + "] " + FormatVersion(m.Version);
        }

        private static int DisciplineCount(GbtStandardPack pack)
        {
            return pack == null || pack.Manifest.Disciplines == null ? 0 : pack.Manifest.Disciplines.Count;
        }

        // ------------------------------------------------------------------ 状态(S)

        public static string FormatStatus(GbtPackRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            runtime.EnsureInitialized();
            GbtStandardPack pack = runtime.Current;
            string source = runtime.ConfiguredSourceRoot ?? "";
            var sb = new StringBuilder();
            sb.Append("当前规则包：").Append(DescribePack(pack));
            sb.Append(" / 来源：").Append(SourceKindLabel(runtime.ActiveSourceKind));
            sb.Append(" / 专业：").Append(DisciplineCount(pack).ToString(CultureInfo.InvariantCulture)).Append(" 个");
            if (pack != null && !pack.IsBuiltin && (pack.Frames.Count + pack.Symbols.Count + pack.MappingRules.Count) > 0)
                sb.Append(" / 资源：图框 ").Append(pack.Frames.Count.ToString(CultureInfo.InvariantCulture))
                  .Append(" 个、符号 ").Append(pack.Symbols.Count.ToString(CultureInfo.InvariantCulture))
                  .Append(" 个、映射规则 ").Append(pack.MappingRules.Count.ToString(CultureInfo.InvariantCulture)).Append(" 条");
            sb.Append(" / 缓存：").Append(runtime.Cache.CacheRoot);
            sb.Append(" / 源目录：").Append(source.Length > 0 ? source : "未配置");
            sb.Append(" / 最近同步：").Append(DescribeLastSync(runtime.LastSyncResult, source));
            if (runtime.IsSyncRunning) sb.Append("（后台同步进行中）");
            string err = runtime.LastError;
            if (!string.IsNullOrEmpty(err)) sb.Append(" / 提示：").Append(err);
            return sb.ToString();
        }

        private static string DescribeLastSync(GbtPackSyncResult last, string source)
        {
            if (last == null) return source.Length > 0 ? "本次会话尚未同步" : "未配置外部源";
            return DescribeOutcome(last);
        }

        /// <summary>One-line outcome; only Updated/Unchanged ever read as success.</summary>
        private static string DescribeOutcome(GbtPackSyncResult r)
        {
            string reason = string.IsNullOrEmpty(r.Error) ? "" : "：" + r.Error;
            switch (r.Status)
            {
                case GbtPackSyncStatus.Updated:
                    return "已更新到 " + FormatVersion(r.NewVersion) +
                           (r.PreviousVersion != null ? "（原 " + FormatVersion(r.PreviousVersion) + "）" : "") +
                           "，复制 " + r.CopiedFiles.ToString(CultureInfo.InvariantCulture) +
                           " 个文件，复用 " + r.ReusedFiles.ToString(CultureInfo.InvariantCulture) + " 个";
                case GbtPackSyncStatus.Unchanged:
                    return "已是当前版本（" + FormatVersion(r.NewVersion ?? r.Pack.Manifest.Version) + "）";
                case GbtPackSyncStatus.TimedOut:
                    return "同步超时，未更新" + reason;
                case GbtPackSyncStatus.InvalidSource:
                    return "源目录无效，未更新" + reason;
                case GbtPackSyncStatus.Busy:
                    return "已有同步任务在进行中，未开始新的同步";
                case GbtPackSyncStatus.UsingCached:
                    return "未同步，继续使用本地缓存" + reason;
                case GbtPackSyncStatus.UsingBuiltin:
                    return "未同步，继续使用内置包" + reason;
                default:
                    return "同步失败，未更新" + reason;
            }
        }

        // ------------------------------------------------------------------ 列表(L)

        public static string FormatCachedList(GbtPackRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            runtime.EnsureInitialized();
            string active = runtime.ActivePackId;
            GbtStandardPack builtin = GbtStandardPack.CreateBuiltin();
            var sb = new StringBuilder();
            sb.Append("可用标准包（缓存目录：").Append(runtime.Cache.CacheRoot).Append("）：");
            sb.Append("\n  ").Append(active == GbtStandardPack.BuiltinId ? "* " : "  ").Append(DescribePack(builtin)).Append("（内置）");
            IReadOnlyList<GbtPackCacheEntry> entries = runtime.Cache.ListCacheEntries();
            if (entries.Count == 0) sb.Append("\n    （本地缓存中没有外部标准包）");
            foreach (GbtPackCacheEntry e in entries)
            {
                sb.Append("\n  ").Append(e.PackId == active ? "* " : "  ");
                if (!e.IsUsable)
                {
                    sb.Append("[").Append(e.PackId).Append("] 不可用：").Append(e.Error ?? "缓存已损坏");
                    continue;
                }
                sb.Append(e.Manifest.Name).Append(" [").Append(e.Manifest.Id).Append("] ").Append(FormatVersion(e.Manifest.Version));
                if (e.PackId == runtime.BoundPackId && !string.IsNullOrEmpty(runtime.ConfiguredSourceRoot))
                    sb.Append("（源目录：").Append(runtime.ConfiguredSourceRoot).Append("）");
                if (!string.IsNullOrEmpty(e.Error)) sb.Append("（警告：").Append(e.Error).Append("）");
            }
            sb.Append("\n  （* 为当前使用的标准包）");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ 内置(B) / 缓存(C)

        public static string ActivateBuiltin(GbtPackRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            string err;
            if (!runtime.TryActivateBuiltin(out err))
                return "切换到内置标准包失败：" + TrimPeriod(err) + "。当前仍使用：" + DescribePack(runtime.Current) + "。";
            return "已切换到内置标准包：" + DescribePack(runtime.Current) + "。";
        }

        public static string ActivateCached(GbtPackRuntime runtime, string packId)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            string id = (packId ?? "").Trim();
            if (id.Length == 0) return "未输入标准包 id，未做任何更改。";
            string err;
            if (!runtime.TryActivateCached(id, out err))
                return "切换到缓存标准包“" + id + "”失败：" + TrimPeriod(err) + "。当前仍使用：" + DescribePack(runtime.Current) + "。";
            string text = "已切换到" + (id == GbtStandardPack.BuiltinId ? "内置" : "缓存") + "标准包：" + DescribePack(runtime.Current) + "。";
            if (!string.IsNullOrEmpty(err)) text += "（警告：" + TrimPeriod(err) + "）";
            return text;
        }

        /// <summary>Drops one trailing "。" so a runtime error can be embedded mid-sentence without "。。".</summary>
        private static string TrimPeriod(string text)
        {
            if (string.IsNullOrEmpty(text)) return "未知错误";
            return text.EndsWith("。", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text;
        }

        // ------------------------------------------------------------------ 源目录(P) / GBTPACKSYNC

        /// <summary>Binds and synchronously syncs <paramref name="sourceRoot"/> (bounded); failures change nothing.</summary>
        public static string BindSource(GbtPackRuntime runtime, string sourceRoot, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            string src = (sourceRoot ?? "").Trim();
            if (src.Length >= 2 && src[0] == '"' && src[src.Length - 1] == '"') src = src.Substring(1, src.Length - 2).Trim();
            if (src.Length == 0) return "未输入源目录，未做任何更改。";
            GbtPackSyncResult r = runtime.BindAndSyncSource(src, timeout, cancellationToken);
            return FormatSyncReport(r, src);
        }

        /// <summary>GBTPACKSYNC: bounded sync of the configured source, applied on the calling thread.</summary>
        public static string SyncConfigured(GbtPackRuntime runtime, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            runtime.EnsureInitialized();
            string configured = runtime.ConfiguredSourceRoot ?? "";
            GbtPackSyncResult r = runtime.SyncConfiguredAndApply(timeout, cancellationToken);
            return FormatSyncReport(r, configured);
        }

        /// <summary>
        /// Multi-line sync report: outcome (with reason), source and the pack that is effectively in use.
        /// Only Updated/Unchanged read as success; Unchanged reads "已是当前版本".
        /// </summary>
        public static string FormatSyncReport(GbtPackSyncResult result, string configuredSource)
        {
            if (result == null) throw new ArgumentNullException("result");
            string src = (configuredSource ?? "").Trim();
            var sb = new StringBuilder();
            bool unconfigured = src.Length == 0 &&
                (result.Status == GbtPackSyncStatus.UsingBuiltin || result.Status == GbtPackSyncStatus.UsingCached);
            if (unconfigured)
                sb.Append("未配置外部标准包源目录，未同步。可用 GBTPACK → 源目录(P) 绑定。");
            else if (result.Succeeded)
            {
                AppendSentence(sb.Append("同步完成："), DescribeOutcome(result));
                if (result.Status == GbtPackSyncStatus.Updated && result.NewVersion != null &&
                    result.Pack.Manifest.Version != result.NewVersion)
                    sb.Append("（期间有其他操作，新版本已写入缓存但本次未生效）");
            }
            else
                AppendSentence(sb.Append("同步未成功："), DescribeOutcome(result));
            if (src.Length > 0) sb.Append("\n源目录：").Append(src);
            sb.Append("\n当前生效：").Append(DescribePack(result.Pack)).Append("（来源：").Append(SourceKindLabel(result.EffectiveSource)).Append("）");
            return sb.ToString();
        }

        /// <summary>Appends <paramref name="text"/> and a closing "。" unless the reason already ends with one.</summary>
        private static void AppendSentence(StringBuilder sb, string text)
        {
            sb.Append(text);
            if (!text.EndsWith("。", StringComparison.Ordinal)) sb.Append("。");
        }

        /// <summary>Info line printed when a parked background update was applied at a command boundary.</summary>
        public static string FormatPendingApplied(GbtPackSyncResult applied)
        {
            if (applied == null) return null;
            return "已应用后台同步的标准包更新：" + DescribePack(applied.Pack) +
                   (applied.PreviousVersion != null ? "（原 " + FormatVersion(applied.PreviousVersion) + "）" : "") + "。";
        }
    }
}
