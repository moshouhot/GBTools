using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace GBToolsInstaller
{
    /// <summary>Embedded payload manifest + strictly read-only plugin DLL inspection (PE header + CLR metadata, never loaded).</summary>
    internal static class ManagedPayload
    {
        public const string ExpectedAssemblyName = "GbtTemplates.AutoCAD";
        private const string ResourceName = "GBToolsInstaller.payload.json";
        private const string TargetFrameworkAttributeName = "System.Runtime.Versioning.TargetFrameworkAttribute";
        private const long MaxDllBytes = 256L * 1024 * 1024;
        private static readonly object Gate = new object();
        private static PayloadManifest _manifest;

        public static PayloadManifest Manifest
        {
            get { lock (Gate) { return _manifest ?? (_manifest = LoadManifest()); } }
        }

        public static string InstallerVersion
        {
            get
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                var fileVersion = asm.GetCustomAttribute<AssemblyFileVersionAttribute>();
                return fileVersion != null && !string.IsNullOrEmpty(fileVersion.Version) ? fileVersion.Version : asm.GetName().Version.ToString();
            }
        }

        private static PayloadManifest LoadManifest()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
            {
                if (s == null) throw new InvalidOperationException("Embedded payload manifest not found: " + ResourceName);
                using (var reader = new StreamReader(s, Encoding.UTF8))
                {
                    var m = new JavaScriptSerializer().Deserialize<PayloadManifest>(reader.ReadToEnd());
                    if (m == null || m.Targets == null || m.Targets.Count == 0) throw new InvalidOperationException("Embedded payload manifest has no targets.");
                    foreach (TargetSpec t in m.Targets)
                        if (string.IsNullOrEmpty(t.Id) || string.IsNullOrEmpty(t.Artifact) || string.IsNullOrEmpty(t.Framework) || t.Releases == null || t.Releases.Count == 0)
                            throw new InvalidOperationException("Embedded payload manifest has an incomplete target: " + t.Id);
                    return m;
                }
            }
        }

        public static string ResolveArtifactPath(string baseDir, TargetSpec target)
        {
            return Path.GetFullPath(Path.Combine(baseDir, target.Artifact.Replace('/', Path.DirectorySeparatorChar)));
        }

        public static List<PayloadInfo> Inventory(string baseDir)
        {
            var list = new List<PayloadInfo>();
            foreach (TargetSpec t in Manifest.Targets) list.Add(Inspect(ResolveArtifactPath(baseDir, t), t));
            return list;
        }

        public static PayloadInfo Inspect(string dllPath, TargetSpec expectedTarget)
        {
            var info = new PayloadInfo { TargetId = expectedTarget?.Id, Path = dllPath };
            if (expectedTarget == null) { info.Reason = "No expected target specified."; return info; }
            if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath)) { info.Reason = "Plugin DLL not found: " + dllPath; return info; }
            info.Exists = true;

            byte[] bytes;
            try
            {
                using (var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length > MaxDllBytes) { info.Reason = "Plugin DLL is unexpectedly large (" + fs.Length + " bytes)."; return info; }
                    bytes = ReadFully(fs, (int)fs.Length);
                }
            }
            catch (Exception ex) { info.Reason = "Plugin DLL is not readable: " + ex.Message; return info; }

            string error = CheckManagedX64Dll(bytes) ?? ReadMetadata(bytes, info);
            if (error != null) { info.Reason = error; return info; }

            if (!string.Equals(info.AssemblyName, ExpectedAssemblyName, StringComparison.OrdinalIgnoreCase))
                info.Reason = "Wrong assembly name: actual '" + info.AssemblyName + "', expected '" + ExpectedAssemblyName + "'.";
            else if (!string.Equals(info.TargetFramework, expectedTarget.Framework, StringComparison.OrdinalIgnoreCase))
                info.Reason = "Target framework mismatch: actual '" + (info.TargetFramework ?? "(none)") + "', expected '" + expectedTarget.Framework + "'.";
            else
                info.Valid = true;
            return info;
        }

        /// <summary>True when the file is an x64 PE image that is NOT a DLL (used to validate acad.exe).</summary>
        internal static bool IsX64PeExecutable(string exePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;
                byte[] head;
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    head = ReadFully(fs, (int)Math.Min(fs.Length, 64 * 1024));
                return ReadPeHeader(head, out _, out ushort machine, out ushort characteristics) == null
                    && machine == 0x8664 && (characteristics & 0x2000) == 0;
            }
            catch (Exception) { return false; }
        }

        private static byte[] ReadFully(Stream s, int count)
        {
            var buffer = new byte[count];
            int read = 0, n;
            while (read < count && (n = s.Read(buffer, read, count - read)) > 0) read += n;
            if (read == count) return buffer;
            Array.Resize(ref buffer, read);
            return buffer;
        }

        private static ushort U16(byte[] b, int o) { return (ushort)(b[o] | (b[o + 1] << 8)); }
        private static uint U32(byte[] b, int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }

        private static string ReadPeHeader(byte[] b, out int peOff, out ushort machine, out ushort characteristics)
        {
            peOff = 0; machine = 0; characteristics = 0;
            if (b == null || b.Length < 0x40 || b[0] != (byte)'M' || b[1] != (byte)'Z') return "Not a PE image (missing MZ header).";
            uint off = U32(b, 0x3C);
            if (off > (uint)(b.Length - 24)) return "Not a PE image (PE header offset out of range).";
            peOff = (int)off;
            if (b[peOff] != (byte)'P' || b[peOff + 1] != (byte)'E' || b[peOff + 2] != 0 || b[peOff + 3] != 0) return "Not a PE image (missing PE signature).";
            machine = U16(b, peOff + 4);
            characteristics = U16(b, peOff + 22);
            return null;
        }

        private static string CheckManagedX64Dll(byte[] b)
        {
            string error = ReadPeHeader(b, out int peOff, out ushort machine, out ushort characteristics);
            if (error != null) return error;
            if (machine != 0x8664) return string.Format("Not an x64 image (Machine=0x{0:X4}, expected 0x8664).", machine);
            if ((characteristics & 0x2000) == 0) return "Not a DLL (IMAGE_FILE_DLL flag missing).";
            int opt = peOff + 24;
            if (opt + 2 > b.Length || U16(b, opt) != 0x020B) return "Not a PE32+ image (unexpected optional header magic).";
            if (opt + 112 > b.Length || U32(b, opt + 108) <= 14) return "Not a managed assembly (no CLR data directory).";
            int clr = opt + 112 + 14 * 8;
            if (clr + 8 > b.Length) return "Not a managed assembly (truncated data directories).";
            if (U32(b, clr) == 0 || U32(b, clr + 4) < 72) return "Not a managed assembly (no CLR header).";
            return null;
        }

        /// <summary>Reads simple name, 4-part version and TargetFrameworkAttribute via the unmanaged metadata API over an in-memory copy.</summary>
        private static string ReadMetadata(byte[] bytes, PayloadInfo info)
        {
            object dispenserObj = null, importObj = null;
            GCHandle pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            IntPtr asmMeta = Marshal.AllocHGlobal(64);
            try
            {
                Marshal.Copy(new byte[64], 0, asmMeta, 64); // zeroed ASSEMBLYMETADATA: no locale/processor/OS buffers requested
                dispenserObj = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("E5CB7A31-7512-11d2-89CE-0080C792E5D8"), true));
                var dispenser = (IMetaDataDispenser)dispenserObj;
                Guid iid = typeof(IMetaDataImport).GUID;
                int hr = dispenser.OpenScopeOnMemory(pin.AddrOfPinnedObject(), (uint)bytes.Length, 0x10 /* ofReadOnly */, ref iid, out importObj);
                if (hr < 0 || importObj == null) return string.Format("CLR metadata could not be opened (HRESULT 0x{0:X8}).", hr);

                var asmImport = (IMetaDataAssemblyImport)importObj;
                hr = asmImport.GetAssemblyFromScope(out uint tkAssembly);
                if (hr < 0) return string.Format("No assembly manifest found (HRESULT 0x{0:X8}).", hr);

                var name = new char[1024];
                hr = asmImport.GetAssemblyProps(tkAssembly, out _, out _, out _, name, (uint)name.Length, out uint nameLen, asmMeta, out _);
                if (hr < 0) return string.Format("Assembly properties could not be read (HRESULT 0x{0:X8}).", hr);
                info.AssemblyName = new string(name, 0, (int)Math.Min(nameLen, (uint)name.Length)).TrimEnd('\0');
                info.Version = string.Format("{0}.{1}.{2}.{3}", (ushort)Marshal.ReadInt16(asmMeta, 0), (ushort)Marshal.ReadInt16(asmMeta, 2),
                    (ushort)Marshal.ReadInt16(asmMeta, 4), (ushort)Marshal.ReadInt16(asmMeta, 6));

                hr = ((IMetaDataImport)importObj).GetCustomAttributeByName(tkAssembly, TargetFrameworkAttributeName, out IntPtr blob, out uint blobLen);
                if (hr == 0 && blob != IntPtr.Zero && blobLen > 0)
                {
                    var data = new byte[blobLen];
                    Marshal.Copy(blob, data, 0, (int)blobLen);
                    info.TargetFramework = ParseFirstStringArg(data);
                }
                return null;
            }
            catch (Exception ex) { return "CLR metadata could not be read: " + ex.Message; }
            finally
            {
                if (importObj != null && Marshal.IsComObject(importObj)) Marshal.ReleaseComObject(importObj);
                if (dispenserObj != null && Marshal.IsComObject(dispenserObj)) Marshal.ReleaseComObject(dispenserObj);
                Marshal.FreeHGlobal(asmMeta);
                pin.Free();
            }
        }

        /// <summary>Custom attribute blob: prolog 0x0001, compressed length (0xFF = null), UTF-8 bytes.</summary>
        private static string ParseFirstStringArg(byte[] d)
        {
            if (d.Length < 3 || d[0] != 0x01 || d[1] != 0x00 || d[2] == 0xFF) return null;
            int p = 2, len;
            if ((d[p] & 0x80) == 0) { len = d[p]; p += 1; }
            else if ((d[p] & 0xC0) == 0x80 && p + 1 < d.Length) { len = ((d[p] & 0x3F) << 8) | d[p + 1]; p += 2; }
            else if ((d[p] & 0xE0) == 0xC0 && p + 3 < d.Length) { len = ((d[p] & 0x1F) << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3]; p += 4; }
            else return null;
            return p + len <= d.Length ? Encoding.UTF8.GetString(d, p, len) : null;
        }
    }

    // ---- Host-verified COM metadata interop (exact vtable layout; see .agent/api-contract-V14-S1.md §2) ----

    [ComImport, Guid("809c652e-7396-11d2-9771-00a0c9b4d50c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMetaDataDispenser
    {
        void DefineScope_Placeholder();
        [PreserveSig]
        int OpenScope([MarshalAs(UnmanagedType.LPWStr)] string szScope, uint dwOpenFlags, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppIUnk);
        [PreserveSig]
        int OpenScopeOnMemory(IntPtr pData, uint cbData, uint dwOpenFlags, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppIUnk);
    }

    // EXACTLY 57 methods (CloseEnum + M01..M56) before GetCustomAttributeByName.
    [ComImport, Guid("7DAC8207-D3AE-4c75-9B67-92801A497D44"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMetaDataImport
    {
        void CloseEnum(IntPtr hEnum);
        void M01(); void M02(); void M03(); void M04(); void M05(); void M06(); void M07(); void M08(); void M09(); void M10();
        void M11(); void M12(); void M13(); void M14(); void M15(); void M16(); void M17(); void M18(); void M19(); void M20();
        void M21(); void M22(); void M23(); void M24(); void M25(); void M26(); void M27(); void M28(); void M29(); void M30();
        void M31(); void M32(); void M33(); void M34(); void M35(); void M36(); void M37(); void M38(); void M39(); void M40();
        void M41(); void M42(); void M43(); void M44(); void M45(); void M46(); void M47(); void M48(); void M49(); void M50();
        void M51(); void M52(); void M53(); void M54(); void M55(); void M56();
        [PreserveSig]
        int GetCustomAttributeByName(uint tkObj, [MarshalAs(UnmanagedType.LPWStr)] string szName, out IntPtr ppData, out uint pcbData);
    }

    // EXACTLY 1 method (GetAssemblyProps) + 8 placeholders (M01..M08) before GetAssemblyFromScope.
    [ComImport, Guid("EE62470B-E94B-424e-9B7C-2F00C9249F93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMetaDataAssemblyImport
    {
        [PreserveSig]
        int GetAssemblyProps(uint mda, out IntPtr ppbPublicKey, out uint pcbPublicKey, out uint pulHashAlgId,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 5)] char[] szName, uint cchName, out uint pchName,
            IntPtr pMetaData, out uint pdwAssemblyFlags);
        void M01(); void M02(); void M03(); void M04(); void M05(); void M06(); void M07(); void M08();
        [PreserveSig]
        int GetAssemblyFromScope(out uint ptkAssembly);
    }
}
