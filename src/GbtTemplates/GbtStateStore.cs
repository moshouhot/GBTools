using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace GbtTemplates
{
    public enum GbtAction
    {
        InsertFrame,
        ApplyDimStyle,
        InsertSymbol,
        ApplyAll,
        BuildAllDimStyles,
        /// <summary>V14-S4 GBTLAYERS: creates missing GBT-* layers only; never changes any persisted slot.</summary>
        InitializeLayers
    }

    /// <summary>
    /// settings.json (v3): the dialog draft (LastUiSettings) is kept apart from the settings that were
    /// actually committed to a drawing (LastAppliedFrame / LastAppliedDimStyle).
    /// </summary>
    public sealed class GbtPersistedState
    {
        public const int CurrentStateVersion = 3;

        public int StateVersion { get; set; } = CurrentStateVersion;
        public GbtSettings LastUiSettings { get; set; } = GbtSettings.CreateDefault();
        public GbtSettings LastAppliedFrame { get; set; }
        public GbtSettings LastAppliedDimStyle { get; set; }

        public GbtPersistedState Clone()
        {
            return new GbtPersistedState
            {
                StateVersion = StateVersion,
                LastUiSettings = LastUiSettings == null ? null : LastUiSettings.Clone(),
                LastAppliedFrame = LastAppliedFrame == null ? null : LastAppliedFrame.Clone(),
                LastAppliedDimStyle = LastAppliedDimStyle == null ? null : LastAppliedDimStyle.Clone(),
            };
        }

        /// <summary>Pure state transition for an action that completed successfully in the drawing.</summary>
        public static GbtPersistedState ApplyCommittedAction(GbtPersistedState current, GbtAction action, GbtSettings committedSettings)
        {
            GbtPersistedState next = current != null ? current.Clone() : new GbtPersistedState();
            next.StateVersion = CurrentStateVersion;
            if (next.LastUiSettings == null) next.LastUiSettings = GbtSettings.CreateDefault();
            if (committedSettings == null) return next;

            GbtSettings committed = committedSettings.Clone();
            committed.Normalize();
            switch (action)
            {
                case GbtAction.ApplyDimStyle:
                    next.LastUiSettings = committed;
                    next.LastAppliedDimStyle = committed.Clone();
                    break;
                case GbtAction.InsertFrame:
                    next.LastUiSettings = committed;
                    next.LastAppliedFrame = committed.Clone();
                    break;
                case GbtAction.ApplyAll:
                    next.LastUiSettings = committed;
                    next.LastAppliedFrame = committed.Clone();
                    if (committed.ApplyDimStyle) next.LastAppliedDimStyle = committed.Clone();
                    break;
                case GbtAction.InsertSymbol:
                    next.LastUiSettings.LastSymbol = committed.LastSymbol;
                    next.LastUiSettings.SymbolScale = committed.SymbolScale;
                    next.LastUiSettings.NormalizeForPersistence(); // R1-01: a foreign draft keeps its discipline
                    break;
                case GbtAction.InitializeLayers:
                    // V14-S4: layer initialization is independent of the dialog draft and the applied
                    // frame/dim style; LastUiSettings, LastAppliedFrame and LastAppliedDimStyle stay unchanged.
                    break;
                // BuildAllDimStyles does not depend on the dialog settings: nothing changes.
            }
            return next;
        }
    }

    public sealed class GbtStoreResult
    {
        public bool Success { get; internal set; }
        public string Error { get; internal set; }
        /// <summary>The existing file was corrupt (it was backed up when BackupPath is set).</summary>
        public bool IsCorrupt { get; internal set; }
        public string BackupPath { get; internal set; }
    }

    public sealed class GbtLoadResult<T>
    {
        public bool Success { get; internal set; }
        public T Value { get; internal set; }
        public string Error { get; internal set; }
        public bool FileExists { get; internal set; }
        public bool IsCorrupt { get; internal set; }
    }

    public sealed class GbtProfileMutationResult
    {
        public bool Success { get; internal set; }
        public Dictionary<string, GbtSettings> Profiles { get; internal set; }
        public string Error { get; internal set; }
        public bool IsCorrupt { get; internal set; }
    }

    /// <summary>
    /// Cross-process safe persistence: every operation runs under a named mutex derived from the data
    /// directory, writes go through temp file + File.Replace, and corrupt files are never overwritten
    /// (profiles are refused; settings are backed up byte-for-byte first).
    /// </summary>
    public sealed class GbtStateStore
    {
        public const string SettingsFileName = "settings.json";
        public const string ProfilesFileName = "profiles.json";
        public const string NoDimStyleMessage =
            "尚未应用过 GBTools 标注样式，请先运行 GBT 或 GBTDIM 应用目标标注样式后再执行。";

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly object DefaultSync = new object();
        private static GbtStateStore _default;

        private readonly string _dataDir;
        private readonly int _lockTimeoutMs;
        private readonly string _lockName;

        public GbtStateStore(string dataDir, int lockTimeoutMs = 5000)
        {
            if (string.IsNullOrEmpty(dataDir)) throw new ArgumentException("Data directory is required.", "dataDir");
            if (lockTimeoutMs < -1) throw new ArgumentOutOfRangeException("lockTimeoutMs");
            _dataDir = Path.GetFullPath(dataDir);
            _lockTimeoutMs = lockTimeoutMs;
            _lockName = BuildLockName(_dataDir);
        }

        /// <summary>Production store in %AppData%\GBTools.</summary>
        public static GbtStateStore Default
        {
            get { lock (DefaultSync) { return _default ?? (_default = new GbtStateStore(GbtLog.DataDir)); } }
        }

        public string DataDir { get { return _dataDir; } }
        public string SettingsPath { get { return Path.Combine(_dataDir, SettingsFileName); } }
        public string ProfilesPath { get { return Path.Combine(_dataDir, ProfilesFileName); } }
        public string LockName { get { return _lockName; } }

        // ---------------- settings.json ----------------

        public GbtLoadResult<GbtPersistedState> LoadState()
        {
            GbtLoadResult<GbtPersistedState> result = null;
            string lockError = Locked(delegate { result = ReadState(); });
            return result ?? new GbtLoadResult<GbtPersistedState> { Error = lockError, FileExists = File.Exists(SettingsPath) };
        }

        /// <summary>Reload under the lock, apply the committed action, write atomically.</summary>
        public GbtStoreResult CommitAction(GbtAction action, GbtSettings settings)
        {
            GbtStoreResult result = null;
            string lockError = Locked(delegate
            {
                GbtLoadResult<GbtPersistedState> loaded = ReadState();
                string backup = null;
                if (!loaded.Success)
                {
                    if (!loaded.IsCorrupt) { result = new GbtStoreResult { Error = loaded.Error }; return; }
                    try { backup = BackupCorrupt(SettingsPath); }
                    catch (Exception ex)
                    {
                        result = new GbtStoreResult
                        {
                            IsCorrupt = true,
                            Error = "设置文件已损坏且无法备份，已拒绝覆盖（" + SettingsPath + "）：" + ex.Message,
                        };
                        return;
                    }
                    GbtLog.Warn("Corrupt settings file backed up to " + backup + " (" + loaded.Error + ")");
                }
                GbtPersistedState next = GbtPersistedState.ApplyCommittedAction(loaded.Success ? loaded.Value : null, action, settings);
                string error = WriteAtomic(SettingsFileName, GbtJson.SerializeState(next));
                result = new GbtStoreResult { Success = error == null, Error = error, IsCorrupt = !loaded.Success, BackupPath = backup };
            });
            return result ?? new GbtStoreResult { Error = lockError };
        }

        public bool TryLoadLastAppliedDimStyle(out GbtSettings settings, out string error)
        {
            settings = null;
            GbtLoadResult<GbtPersistedState> loaded = LoadState();
            if (!loaded.Success) { error = "读取上次设置失败（原文件已保留）：" + loaded.Error; return false; }
            if (loaded.Value == null || loaded.Value.LastAppliedDimStyle == null) { error = NoDimStyleMessage; return false; }
            settings = loaded.Value.LastAppliedDimStyle.Clone();
            settings.Normalize();
            error = null;
            return true;
        }

        /// <summary>V15-S4f: as above without Normalize(), so restyle can reject an unsupported discipline.</summary>
        internal bool TryLoadLastAppliedDimStyleRaw(out GbtSettings settings, out string error)
        {
            settings = null;
            GbtLoadResult<GbtPersistedState> loaded = LoadState();
            if (!loaded.Success) { error = "读取上次设置失败（原文件已保留）：" + loaded.Error; return false; }
            if (loaded.Value == null || loaded.Value.LastAppliedDimStyle == null) { error = NoDimStyleMessage; return false; }
            settings = loaded.Value.LastAppliedDimStyle.Clone();
            error = null;
            return true;
        }

        private GbtLoadResult<GbtPersistedState> ReadState()
        {
            string path = SettingsPath;
            if (!File.Exists(path))
                return new GbtLoadResult<GbtPersistedState> { Success = true, Value = new GbtPersistedState() };
            string json, error;
            bool corrupt;
            if (!TryReadStrictUtf8(path, out json, out corrupt, out error))
            {
                return new GbtLoadResult<GbtPersistedState>
                {
                    FileExists = true,
                    IsCorrupt = corrupt,
                    Error = (corrupt ? "设置文件已损坏（" : "读取设置文件失败（") + path + "）：" + error,
                };
            }
            GbtPersistedState state;
            if (!GbtJson.TryDeserializeState(json, out state, out error))
            {
                return new GbtLoadResult<GbtPersistedState>
                {
                    FileExists = true,
                    IsCorrupt = true,
                    Error = "设置文件已损坏（" + path + "）：" + error,
                };
            }
            return new GbtLoadResult<GbtPersistedState> { Success = true, Value = state, FileExists = true };
        }

        private static string BackupCorrupt(string path)
        {
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
            string backup = path + ".corrupt." + stamp + ".bak";
            for (int i = 1; File.Exists(backup); i++) backup = path + ".corrupt." + stamp + "-" + i + ".bak";
            File.Copy(path, backup, false);
            return backup;
        }

        // ---------------- profiles.json ----------------

        public GbtLoadResult<Dictionary<string, GbtSettings>> LoadProfilesDetailed()
        {
            GbtLoadResult<Dictionary<string, GbtSettings>> result = null;
            string lockError = Locked(delegate { result = ReadProfiles(); });
            return result ?? new GbtLoadResult<Dictionary<string, GbtSettings>>
            {
                Error = lockError,
                FileExists = File.Exists(ProfilesPath),
                Value = NewProfiles(),
            };
        }

        public GbtProfileMutationResult UpsertProfile(string name, GbtSettings settings)
        {
            if (string.IsNullOrWhiteSpace(name) || settings == null)
                return new GbtProfileMutationResult { Error = "方案名称或设置无效。" };
            GbtSettings copy = settings.Clone();
            copy.NormalizeForPersistence();
            return MutateProfiles(delegate (Dictionary<string, GbtSettings> p) { p[name] = copy; return true; });
        }

        public GbtProfileMutationResult DeleteProfile(string name)
        {
            if (name == null) return new GbtProfileMutationResult { Error = "方案名称无效。" };
            return MutateProfiles(delegate (Dictionary<string, GbtSettings> p) { return p.Remove(name); });
        }

        /// <summary>Replaces the whole profile set (still refuses to overwrite a corrupt file).</summary>
        public GbtProfileMutationResult SaveProfiles(Dictionary<string, GbtSettings> profiles)
        {
            var copy = NewProfiles();
            if (profiles != null)
            {
                foreach (KeyValuePair<string, GbtSettings> kv in profiles)
                {
                    if (kv.Key == null || kv.Value == null) continue;
                    GbtSettings s = kv.Value.Clone();
                    s.NormalizeForPersistence();
                    copy[kv.Key] = s;
                }
            }
            return MutateProfiles(delegate (Dictionary<string, GbtSettings> p)
            {
                p.Clear();
                foreach (KeyValuePair<string, GbtSettings> kv in copy) p[kv.Key] = kv.Value;
                return true;
            });
        }

        private GbtProfileMutationResult MutateProfiles(Func<Dictionary<string, GbtSettings>, bool> mutate)
        {
            GbtProfileMutationResult result = null;
            string lockError = Locked(delegate
            {
                GbtLoadResult<Dictionary<string, GbtSettings>> loaded = ReadProfiles();
                if (!loaded.Success)
                {
                    result = new GbtProfileMutationResult
                    {
                        IsCorrupt = loaded.IsCorrupt,
                        Error = loaded.Error + " 原文件已保留，未做任何修改。",
                    };
                    return;
                }
                Dictionary<string, GbtSettings> profiles = loaded.Value;
                if (mutate(profiles))
                {
                    string error = WriteAtomic(ProfilesFileName, GbtJson.SerializeProfiles(profiles));
                    if (error != null) { result = new GbtProfileMutationResult { Error = error }; return; }
                }
                result = new GbtProfileMutationResult { Success = true, Profiles = profiles };
            });
            return result ?? new GbtProfileMutationResult { Error = lockError };
        }

        private GbtLoadResult<Dictionary<string, GbtSettings>> ReadProfiles()
        {
            string path = ProfilesPath;
            if (!File.Exists(path))
                return new GbtLoadResult<Dictionary<string, GbtSettings>> { Success = true, Value = NewProfiles() };
            string json, error;
            bool corrupt;
            if (!TryReadStrictUtf8(path, out json, out corrupt, out error))
            {
                return new GbtLoadResult<Dictionary<string, GbtSettings>>
                {
                    FileExists = true,
                    IsCorrupt = corrupt,
                    Value = NewProfiles(),
                    Error = (corrupt ? "方案文件已损坏（" : "读取方案文件失败（") + path + "）：" + error,
                };
            }
            Dictionary<string, GbtSettings> profiles;
            if (!GbtJson.TryParseProfilesStrict(json, out profiles, out error))
            {
                return new GbtLoadResult<Dictionary<string, GbtSettings>>
                {
                    FileExists = true,
                    IsCorrupt = true,
                    Value = NewProfiles(),
                    Error = "方案文件已损坏（" + path + "）：" + error,
                };
            }
            return new GbtLoadResult<Dictionary<string, GbtSettings>> { Success = true, Value = profiles, FileExists = true };
        }

        /// <summary>
        /// Reads raw bytes and decodes them as strict UTF-8 (optional BOM). Invalid byte sequences are
        /// corruption (never replaced with U+FFFD); an I/O failure is not.
        /// </summary>
        private static bool TryReadStrictUtf8(string path, out string text, out bool isCorrupt, out string error)
        {
            text = null;
            isCorrupt = false;
            error = null;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (Exception ex) { error = ex.Message; return false; }
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try { text = StrictUtf8.GetString(bytes, offset, bytes.Length - offset); }
            catch (DecoderFallbackException ex)
            {
                isCorrupt = true;
                error = "文件内容包含无效的 UTF-8 字节序列：" + ex.Message;
                return false;
            }
            return true;
        }

        private static Dictionary<string, GbtSettings> NewProfiles()
        {
            return new Dictionary<string, GbtSettings>(StringComparer.Ordinal);
        }

        // ---------------- infrastructure ----------------

        /// <summary>Temp file in the same directory + File.Replace/Move. Returns null on success, else an error.</summary>
        private string WriteAtomic(string fileName, string content)
        {
            string target = Path.Combine(_dataDir, fileName);
            string tmp = Path.Combine(_dataDir, fileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                Directory.CreateDirectory(_dataDir);
                if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReadOnly) != 0)
                    return "文件为只读，无法保存（" + target + "）。";
                byte[] bytes = Utf8.GetBytes(content);
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                if (File.Exists(target)) File.Replace(tmp, target, null, true);
                else File.Move(tmp, target);
                return null;
            }
            catch (Exception ex)
            {
                return "保存文件失败（" + target + "）：" + ex.Message;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>Runs body under the cross-process mutex. Returns null on success, else an error.</summary>
        private string Locked(Action body)
        {
            Mutex mutex;
            try { mutex = new Mutex(false, _lockName); }
            catch (Exception ex) { return "无法创建 GBTools 存储锁：" + ex.Message; }
            using (mutex)
            {
                bool owned = false;
                try
                {
                    try { owned = mutex.WaitOne(_lockTimeoutMs); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (!owned) return "等待 GBTools 设置文件锁超时（" + _lockTimeoutMs + " ms），请稍后重试。";
                    body();
                    return null;
                }
                catch (Exception ex)
                {
                    GbtLog.Error(ex);
                    return ex.Message;
                }
                finally
                {
                    if (owned) mutex.ReleaseMutex();
                }
            }
        }

        private static string BuildLockName(string fullDir)
        {
            string key = fullDir.TrimEnd('\\', '/').ToUpperInvariant();
            byte[] hash;
            using (SHA256 sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
            var sb = new StringBuilder("Local\\GBTools_Store_");
            for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
