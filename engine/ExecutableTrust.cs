using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public enum ExecutableTargetKind { ServiceCommand, CurrentUserCommand, TaskPath }
    public enum ExecutableTrustStatus { TrustedCached, NoEmbeddedSignature, TrustRejected, Unavailable, IdentityChanged, Cancelled }

    public sealed class ExecutableTrustObservation
    {
        public string Path { get; internal set; }
        public ExecutableTrustStatus Status { get; internal set; }
        public string Publisher { get; internal set; }
        public int? TrustResult { get; internal set; }
        public int? CloseResult { get; internal set; }
        public DateTime ObservedUtc { get; internal set; }
    }

    public static class ExecutableTrust
    {
        public static string Resolve(string value, ExecutableTargetKind kind)
        {
            return ResolveCore(value, kind, Environment.GetFolderPath(Environment.SpecialFolder.Windows), name =>
            {
                switch (name.ToUpperInvariant())
                {
                    case "PROGRAMFILES": return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                    case "PROGRAMFILES(X86)": return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                    case "PROGRAMDATA": return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                    case "USERPROFILE": return kind == ExecutableTargetKind.CurrentUserCommand ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : null;
                    case "LOCALAPPDATA": return kind == ExecutableTargetKind.CurrentUserCommand ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : null;
                    case "APPDATA": return kind == ExecutableTargetKind.CurrentUserCommand ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : null;
                    default: return null;
                }
            });
        }

        internal static string ResolveCore(string value, ExecutableTargetKind kind, string windows, Func<string, string> knownFolder)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length > 32767 || value.IndexOf('\0') >= 0 ||
                (kind != ExecutableTargetKind.ServiceCommand && kind != ExecutableTargetKind.CurrentUserCommand && kind != ExecutableTargetKind.TaskPath)) return null;
            string path = value.Trim();
            if (kind == ExecutableTargetKind.TaskPath && path != value) return null;
            bool direct = kind == ExecutableTargetKind.TaskPath;
            if (kind != ExecutableTargetKind.TaskPath)
            {
                if (path[0] == '"')
                {
                    int end = path.IndexOf('"', 1);
                    if (end <= 1 || (end + 1 < path.Length && !Char.IsWhiteSpace(path[end + 1]))) return null;
                    path = path.Substring(1, end - 1);
                    direct = true;
                }
                else
                {
                    int end = 0;
                    while (end < path.Length && !Char.IsWhiteSpace(path[end])) end++;
                    if (end < path.Length)
                    {
                        string arguments = path.Substring(end).TrimStart();
                        // A conventional flag delimiter establishes a direct path token. Unquoted
                        // paths with spaces or ambiguous positional suffixes remain unavailable.
                        if (arguments.Length != 0 && arguments[0] != '-' && arguments[0] != '/') return null;
                        path = path.Substring(0, end);
                    }
                }
            }
            if (kind == ExecutableTargetKind.ServiceCommand && path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                path = windows.TrimEnd('\\') + "\\" + path.Substring(@"\SystemRoot\".Length);
            if (path.StartsWith("%", StringComparison.Ordinal))
            {
                int end = path.IndexOf('%', 1);
                if (end <= 1 || end + 1 >= path.Length || path[end + 1] != '\\') return null;
                string name = path.Substring(1, end - 1);
                string folder = String.Equals(name, "SystemRoot", StringComparison.OrdinalIgnoreCase) || String.Equals(name, "windir", StringComparison.OrdinalIgnoreCase) ? windows :
                    String.Equals(name, "SystemDrive", StringComparison.OrdinalIgnoreCase) && windows.Length >= 3 ? windows.Substring(0, 3) : knownFolder(name);
                if (String.IsNullOrWhiteSpace(folder)) return null;
                path = folder.TrimEnd('\\') + "\\" + path.Substring(end + 2);
            }
            if (!direct && path.IndexOf(' ') >= 0) return null;
            if (path.Length < 4 || !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) ||
                path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0 ||
                path.IndexOfAny(new[] { '%', '"', '|', '<', '>', '*', '?', '/' }) >= 0) return null;
            for (int index = 0; index < path.Length; index++) if (Char.IsControl(path[index])) return null;
            try
            {
                string extension = Path.GetExtension(path);
                if (!String.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) && !String.Equals(extension, ".sys", StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase)) return null;
                return String.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ? path : null;
            }
            catch (Exception error) { if (!(error is ArgumentException || error is IOException || error is NotSupportedException)) throw; return null; }
        }

        public static ExecutableTrustObservation Read(string value, ExecutableTargetKind kind, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested) return new ExecutableTrustObservation { Status = ExecutableTrustStatus.Cancelled, ObservedUtc = DateTime.UtcNow };
            string path = Resolve(value, kind);
            if (path == null) return new ExecutableTrustObservation { Status = ExecutableTrustStatus.Unavailable, ObservedUtc = DateTime.UtcNow };
            return StorageCleanup.ReadExecutableTrust(path, cancellation);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfoNative
        {
            internal uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] internal string Path;
            internal IntPtr Handle, Subject;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal uint Size;
            internal IntPtr Policy, Sip;
            internal uint Ui, Revocation, Choice;
            internal IntPtr File;
            internal uint State;
            internal IntPtr StateData, Url;
            internal uint Flags, Context;
            internal IntPtr SignatureSettings;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProviderCertificate { internal uint Size; internal IntPtr Certificate; }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int VerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr ProviderData(IntPtr state);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr ProviderSigner(IntPtr data, uint index, [MarshalAs(UnmanagedType.Bool)] bool countersigner, uint counterIndex);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr ProviderCert(IntPtr signer, uint index);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, int capacity);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool FreeLibrary(IntPtr module);

        private static T ResolveExport<T>(IntPtr library, string name) where T : class
        {
            IntPtr pointer = GetProcAddress(library, name);
            if (pointer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            return (T)(object)Marshal.GetDelegateForFunctionPointer(pointer, typeof(T));
        }

        internal static ExecutableTrustObservation VerifyNative(string path, SafeFileHandle handle)
        {
            var result = new ExecutableTrustObservation { Path = path, Status = ExecutableTrustStatus.Unavailable };
            string system = Environment.SystemDirectory;
            if (!String.Equals(system, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"), StringComparison.OrdinalIgnoreCase))
                return result;
            string trustedLibrary = Path.Combine(system, "wintrust.dll");
            if (!File.Exists(trustedLibrary) || (File.GetAttributes(trustedLibrary) & FileAttributes.ReparsePoint) != 0) return result;
            IntPtr library = LoadLibraryExW(trustedLibrary, IntPtr.Zero, 0x100 | 0x800);
            if (library == IntPtr.Zero) return result;
            IntPtr memory = IntPtr.Zero;
            bool initialized = false, referenced = false;
            try
            {
                var actual = new StringBuilder(32768);
                uint size = GetModuleFileNameW(library, actual, actual.Capacity);
                if (size == 0 || size >= actual.Capacity || !String.Equals(actual.ToString(), trustedLibrary, StringComparison.OrdinalIgnoreCase)) return result;
                var verify = ResolveExport<VerifyTrust>(library, "WinVerifyTrust");
                handle.DangerousAddRef(ref referenced);
                var file = new FileInfoNative { Size = (uint)Marshal.SizeOf(typeof(FileInfoNative)), Path = path, Handle = handle.DangerousGetHandle() };
                memory = Marshal.AllocHGlobal((int)file.Size);
                Marshal.StructureToPtr(file, memory, false);
                initialized = true;
                // Local trust policy and cache only, no live revocation retrieval, no UI.
                var data = new TrustData { Size = (uint)Marshal.SizeOf(typeof(TrustData)), Ui = 2, Revocation = 0, Choice = 1,
                    File = memory, State = 1, Flags = 0x1000 | 0x10 };
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                try
                {
                    result.TrustResult = verify(new IntPtr(-1), ref action, ref data);
                    if (result.TrustResult == 0)
                    {
                        result.Status = ExecutableTrustStatus.TrustedCached;
                        result.Publisher = TryPublisher(library, data.StateData);
                    }
                    else if (unchecked((uint)result.TrustResult.Value) == 0x800B0100u) result.Status = ExecutableTrustStatus.NoEmbeddedSignature;
                    else result.Status = ExecutableTrustStatus.TrustRejected;
                }
                finally
                {
                    bool stateAllocated = data.StateData != IntPtr.Zero;
                    data.State = 2;
                    result.CloseResult = verify(new IntPtr(-1), ref action, ref data);
                    if (stateAllocated && result.CloseResult != 0) { result.Status = ExecutableTrustStatus.Unavailable; result.Publisher = null; }
                }
            }
            finally
            {
                if (initialized) Marshal.DestroyStructure(memory, typeof(FileInfoNative));
                if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory);
                if (referenced) handle.DangerousRelease();
                FreeLibrary(library);
            }
            return result;
        }

        private static string TryPublisher(IntPtr library, IntPtr state)
        {
            try
            {
                if (state == IntPtr.Zero) return null;
                IntPtr provider = ResolveExport<ProviderData>(library, "WTHelperProvDataFromStateData")(state);
                if (provider == IntPtr.Zero) return null;
                IntPtr signer = ResolveExport<ProviderSigner>(library, "WTHelperGetProvSignerFromChain")(provider, 0, false, 0);
                if (signer == IntPtr.Zero) return null;
                IntPtr certificate = ResolveExport<ProviderCert>(library, "WTHelperGetProvCertFromChain")(signer, 0);
                if (certificate == IntPtr.Zero) return null;
                var info = (ProviderCertificate)Marshal.PtrToStructure(certificate, typeof(ProviderCertificate));
                if (info.Size < Marshal.SizeOf(typeof(ProviderCertificate)) || info.Certificate == IntPtr.Zero) return null;
                using (var value = new X509Certificate2(info.Certificate))
                {
                    var name = value.GetNameInfo(X509NameType.SimpleName, false);
                    if (String.IsNullOrWhiteSpace(name) || name.Length > 512) return null;
                    foreach (char character in name)
                        if (Char.IsControl(character) || Char.GetUnicodeCategory(character) == UnicodeCategory.Format) return null;
                    return name;
                }
            }
            catch (Exception) { return null; }
        }

        private static string T(bool en, string ru, string english) { return en ? english : ru; }
        public static string Report(ExecutableTrustObservation result, bool en)
        {
            if (result == null) throw new ArgumentNullException("result");
            var text = new StringBuilder();
            text.AppendLine(T(en, "Подпись исполняемого файла", "Executable file signature"));
            if (result.Path != null) text.AppendLine(result.Path);
            text.AppendLine(T(en, "Наблюдение (UTC) ", "Observed (UTC) ") + result.ObservedUtc.ToString("u", CultureInfo.InvariantCulture));
            switch (result.Status)
            {
                case ExecutableTrustStatus.TrustedCached: text.AppendLine(T(en, "Локальная проверка Authenticode завершилась успешно.", "Local Authenticode policy verification succeeded.")); break;
                case ExecutableTrustStatus.NoEmbeddedSignature: text.AppendLine(T(en, "Встроенная подпись не обнаружена. Подписи каталогов проверяются отдельно.", "No embedded signature reported. Catalog signatures require a separate check.")); break;
                case ExecutableTrustStatus.TrustRejected: text.AppendLine(T(en, "Windows не подтвердила доверие подписи.", "Windows did not confirm signature trust.")); break;
                case ExecutableTrustStatus.IdentityChanged: text.AppendLine(T(en, "Идентификатор файла или путь изменился.", "File identity or path changed.")); break;
                case ExecutableTrustStatus.Cancelled: text.AppendLine(T(en, "Проверка отменена.", "Check cancelled.")); break;
                default: text.AppendLine(T(en, "Проверка недоступна для этого пути.", "Verification unavailable for this path.")); break;
            }
            if (result.Publisher != null) text.AppendLine(T(en, "Издатель выбранной Windows подписи ", "Publisher of Windows-selected signature ") + result.Publisher);
            if (result.TrustResult.HasValue) text.AppendLine("WinVerifyTrust 0x" + unchecked((uint)result.TrustResult.Value).ToString("X8", CultureInfo.InvariantCulture));
            if (result.CloseResult.HasValue && result.CloseResult != 0) text.AppendLine("WinVerifyTrust close 0x" + unchecked((uint)result.CloseResult.Value).ToString("X8", CultureInfo.InvariantCulture));
            text.AppendLine(T(en, "Проверка использует локальные данные доверия Windows. Свежая проверка отзыва и подписи каталогов выполняются отдельно.",
                "Verification uses local Windows trust data. Fresh revocation and catalog-signature checks require separate evidence."));
            return text.ToString();
        }
    }

    public static partial class StorageCleanup
    {
        internal static ExecutableTrustObservation ReadExecutableTrust(string path, CancellationToken cancellation)
        {
            var result = new ExecutableTrustObservation { Path = path, Status = ExecutableTrustStatus.Unavailable };
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var volume = FileSystemCheck.ReadMountedVolumeIdentity(Path.GetPathRoot(path), false);
                if (volume.Kind != DriveType.Fixed) return result;
                using (var parents = new DirectoryGuard(Path.GetDirectoryName(path)))
                using (var handle = OpenOrdinary(path, Read, ShareRead))
                {
                    var before = ExecutableIdentity(handle, path, volume);
                    cancellation.ThrowIfCancellationRequested();
                    var native = ExecutableTrust.VerifyNative(path, handle);
                    cancellation.ThrowIfCancellationRequested();
                    using (var fresh = new DirectoryGuard(Path.GetDirectoryName(path)))
                    using (var again = OpenOrdinary(path, Attributes, ShareRead))
                    {
                        var after = ExecutableIdentity(again, path, volume);
                        if (before.Volume != after.Volume || before.IndexHigh != after.IndexHigh || before.IndexLow != after.IndexLow ||
                            before.SizeHigh != after.SizeHigh || before.SizeLow != after.SizeLow || before.Modified.Value != after.Modified.Value ||
                            before.Created.Value != after.Created.Value || before.Attributes != after.Attributes ||
                            !volume.Matches(FileSystemCheck.ReadMountedVolumeIdentity(volume.Root, false)))
                        { result.Status = ExecutableTrustStatus.IdentityChanged; return result; }
                    }
                    result = native;
                }
            }
            catch (OperationCanceledException) { result.Status = ExecutableTrustStatus.Cancelled; result.Publisher = null; }
            catch (Exception error)
            {
                if (!Expected(error) && !(error is DllNotFoundException) && !(error is EntryPointNotFoundException) && !(error is BadImageFormatException)) throw;
                if (cancellation.IsCancellationRequested) result.Status = ExecutableTrustStatus.Cancelled;
            }
            finally { result.ObservedUtc = DateTime.UtcNow; }
            return result;
        }

        private static NativeInfo ExecutableIdentity(SafeFileHandle handle, string path, FileSystemCheckSnapshot volume)
        {
            var info = Info(handle);
            long size = ((long)info.SizeHigh << 32) | info.SizeLow;
            const uint excluded = 0x10 | 0x400 | 0x1000 | 0x40 | 0x40000 | 0x400000;
            if (GetFileType(handle) != 1 || (info.Attributes & excluded) != 0 || size <= 0 || size > 256L * 1024 * 1024)
                throw new IOException("Executable file metadata is unsupported.");
            VerifyPath(handle, path);
            VerifyVolumeHandle(handle, volume, path);
            return info;
        }
    }
}
