using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace GBToolsInstaller
{
    /// <summary>state.json / pending.json / operations.log under %LOCALAPPDATA%\GBToolsInstaller (live) or the demo dir.
    /// Saves are atomic; loads fail closed (corrupt file => InvalidDataException, never treated as empty).</summary>
    internal sealed class InstallerState
    {
        public InstallerState(string demoDir)
        {
            bool demo = !string.IsNullOrWhiteSpace(demoDir);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            StateDirectory = demo ? Path.GetFullPath(demoDir) : Path.Combine(localAppData, "GBToolsInstaller");
            // Demo mode keeps the pack roots inside the demo dir: the live user cache is never read or written.
            string packBase = Path.Combine(demo ? StateDirectory : localAppData, "GBTools");
            PackCacheRoot = Path.Combine(packBase, "packs");
            PackSourceRoot = Path.Combine(packBase, "pack-sources");
        }

        public string StateDirectory { get; }
        public string PackCacheRoot { get; }
        public string PackSourceRoot { get; }
        public string StatePath => Path.Combine(StateDirectory, "state.json");
        public string PendingPath => Path.Combine(StateDirectory, "pending.json");
        public string LogPath => Path.Combine(StateDirectory, "operations.log");
        public bool PendingExists => File.Exists(PendingPath);

        public InstallerStateData LoadState() => File.Exists(StatePath) ? ReadJson<InstallerStateData>(StatePath) : new InstallerStateData();

        public void SaveState(InstallerStateData data) => AtomicWriteText(StatePath, Serializer().Serialize(data));

        public PendingTransaction LoadPending()
        {
            if (!File.Exists(PendingPath)) return null;
            PendingTransaction p = ReadJson<PendingTransaction>(PendingPath);
            if (string.IsNullOrWhiteSpace(p.TransactionId) || p.Targets == null || p.Targets.Count == 0
                || p.Targets.Any(t => t == null || string.IsNullOrWhiteSpace(t.RegistryPath)))
                throw Corrupt(PendingPath, null);
            return p;
        }

        public void SavePending(PendingTransaction tx) => AtomicWriteText(PendingPath, Serializer().Serialize(tx));

        public void DeletePending() { if (File.Exists(PendingPath)) File.Delete(PendingPath); }

        /// <summary>Best-effort append; never throws.</summary>
        public void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(StateDirectory);
                File.AppendAllText(LogPath, DateTime.UtcNow.ToString("o") + " " + line + "\n", new UTF8Encoding(false));
            }
            catch (Exception) { }
        }

        /// <summary>Cross-process lock: Local\GBToolsInstaller.&lt;sha256(normalized state dir)[0..32]&gt;.</summary>
        public IDisposable AcquireWriteLock(TimeSpan timeout)
        {
            string norm = StateDirectory.TrimEnd('\\', '/').ToUpperInvariant();
            byte[] hash;
            using (SHA256 sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
            var mutex = new Mutex(false, @"Local\GBToolsInstaller." + string.Concat(hash.Take(16).Select(b => b.ToString("x2"))));
            bool owned;
            try { owned = mutex.WaitOne(timeout); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned)
            {
                mutex.Dispose();
                throw new TimeoutException("另一个 GBTools 安装器进程正在修改安装状态，请稍后重试。");
            }
            return new Releaser(mutex);
        }

        internal static JavaScriptSerializer Serializer() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

        internal static T ReadJson<T>(string path) where T : class
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            T value;
            try { value = string.IsNullOrWhiteSpace(text) ? null : Serializer().Deserialize<T>(text); }
            catch (Exception ex) { throw Corrupt(path, ex); }
            return value ?? throw Corrupt(path, null);
        }

        /// <summary>Temp file in the same directory, Flush(true), then File.Replace / File.Move.</summary>
        internal static void AtomicWriteText(string path, string text)
        {
            path = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(path);
            Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null, true);
                else File.Move(tmp, path);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            }
        }

        private static InvalidDataException Corrupt(string path, Exception inner) =>
            new InvalidDataException("安装器状态文件已损坏，拒绝继续（文件未被修改）：" + path, inner);

        private sealed class Releaser : IDisposable
        {
            private Mutex _mutex;
            public Releaser(Mutex mutex) { _mutex = mutex; }
            public void Dispose()
            {
                Mutex m = Interlocked.Exchange(ref _mutex, null);
                if (m == null) return;
                try { m.ReleaseMutex(); } finally { m.Dispose(); }
            }
        }
    }
}
