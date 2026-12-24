using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    // A scan walks directory objects, not mutable DOS paths. File opens request
    // attributes only, while validated directory handles permit enumeration.
    internal sealed class LargeFileMetadataScan : IDisposable
    {
        private const uint Attributes = 0x80, Synchronize = 0x100000, Traverse = 0x20, ListDirectory = 1;
        private const uint DirectoryAttribute = 0x10, ShareAll = 7;
        private const uint Excluded = 0x400 | 0x1000 | 0x40 | 0x40000 | 0x400000; // reparse, offline, device, recall on open/access
        private const uint OpenReparse = 0x00200000, BackupSemantics = 0x02000000;
        private const int DirectoryBufferBytes = 65536;
        private readonly FileSystemCheckSnapshot volume;
        private readonly string volumePath;
        private readonly CancellationToken cancel;
        private readonly int entryLimit, depthLimit;
        private readonly LargeFileAssessment result;
        private readonly Action<LargeFileEntry, string, bool> observe;
        private readonly Action<string> beforeChild;
        private readonly Func<string, bool> omitAllocation;
        private readonly List<FolderFrame> chain = new List<FolderFrame>();
        private readonly StringBuilder finalPath = new StringBuilder(32768);
        private int visited;

        internal static void Run(string root, CancellationToken cancel, int entryLimit, int depthLimit, LargeFileAssessment result,
            Action<LargeFileEntry, string, bool> observe, Action<string> beforeChild, Func<string, bool> omitAllocation)
        {
            uint previous;
            if (!SetThreadErrorMode(GetThreadErrorMode() | 1U | 0x8000U, out previous)) throw NativeError();
            try
            {
                using (var scan = new LargeFileMetadataScan(root, cancel, entryLimit, depthLimit, result, observe, beforeChild, omitAllocation))
                {
                    try
                    {
                        scan.ScanDirectory(0, root);
                        scan.VerifyVolume();
                    }
                    catch (VolumeChangedException) { result.UnavailableEntries++; }
                }
            }
            finally { uint ignored; SetThreadErrorMode(previous, out ignored); }
        }

        private LargeFileMetadataScan(string root, CancellationToken cancel, int entryLimit, int depthLimit, LargeFileAssessment result,
            Action<LargeFileEntry, string, bool> observe, Action<string> beforeChild, Func<string, bool> omitAllocation)
        {
            this.cancel = cancel;
            this.entryLimit = entryLimit;
            this.depthLimit = depthLimit;
            this.result = result;
            this.observe = observe;
            this.beforeChild = beforeChild;
            this.omitAllocation = omitAllocation;
            cancel.ThrowIfCancellationRequested();
            try
            {
                volume = FileSystemCheck.ReadMountedVolumeIdentity(Path.GetPathRoot(root), false);
                volumePath = @"\\?\Volume{" + volume.VolumeId.ToString("D") + @"}\";
                string[] parts = root.Substring(volume.Root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                var driveHandle = CreateFile(volumePath, Attributes | Synchronize | Traverse | (parts.Length == 0 ? ListDirectory : 0), ShareAll,
                    IntPtr.Zero, 3, OpenReparse | BackupSemantics, IntPtr.Zero);
                AddFrame(driveHandle, volume.Root);
                for (int i = 0; i < parts.Length; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    VerifyChain();
                    var parent = chain[chain.Count - 1];
                    string path = Path.Combine(parent.Path, parts[i]);
                    using (var child = OpenRelative(parent.Handle, parts[i], true))
                    {
                        var identity = Inspect(child, path, true);
                        var reopened = OpenRelative(parent.Handle, parts[i], true, i == parts.Length - 1 ? ListDirectory | Traverse : Traverse);
                        AddFrame(reopened, path, identity);
                    }
                }
                VerifyChain();
                VerifyVolume();
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            for (int i = chain.Count - 1; i >= 0; i--) chain[i].Handle.Dispose();
            chain.Clear();
        }

        private void AddFrame(SafeFileHandle handle, string path, NativeFileInfo? expected = null)
        {
            try
            {
                if (handle.IsInvalid) throw NativeError();
                var identity = Inspect(handle, path, true);
                if (expected.HasValue && !SameIdentity(identity, expected.Value)) throw new IOException("Directory changed while opening metadata.");
                chain.Add(new FolderFrame { Handle = handle, Path = path, Identity = identity });
            }
            catch { handle.Dispose(); throw; }
        }

        private void VerifyVolume()
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (!volume.Matches(FileSystemCheck.ReadMountedVolumeIdentity(volume.Root, false)))
                    throw new IOException("Drive identity changed during the scan.");
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                throw new VolumeChangedException();
            }
        }

        private void VerifyChain()
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                foreach (var frame in chain)
                {
                    var identity = ReadInfo(frame.Handle);
                    if (!SameIdentity(identity, frame.Identity) || !Ordinary(identity.Attributes, true))
                        throw new IOException("A selected directory changed or became redirected.");
                }
                // The current directory's final normalized volume path binds the
                // entire ancestry, even if an ancestor was renamed in place.
                var last = chain[chain.Count - 1];
                VerifyPath(last.Handle, last.Path);
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                throw new DirectoryChangedException();
            }
        }

        private void ScanDirectory(int depth, string groupPath)
        {
            try
            {
                VerifyChain();
                var folder = chain[chain.Count - 1];
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in Enumerate(folder.Handle))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (entry.Name == "." || entry.Name == "..") continue;
                    if (visited == entryLimit) { result.LimitReached = true; break; }
                    visited++;
                    if ((visited & 255) == 0) VerifyVolume();
                    if (!SafeName(entry.Name)) { result.UnavailableEntries++; continue; }
                    if (!names.Add(entry.Name)) { result.UnavailableEntries++; continue; }
                    bool directory = (entry.Attributes & DirectoryAttribute) != 0;
                    if ((entry.Attributes & Excluded) != 0 || (directory && depth >= depthLimit)) { result.ExcludedEntries++; continue; }
                    try
                    {
                        string path = Path.Combine(folder.Path, entry.Name);
                        if (beforeChild != null) beforeChild(path);
                        VerifyChain();
                        using (var handle = OpenRelative(folder.Handle, entry.Name, false))
                        {
                            var info = Inspect(handle, path, directory);
                            if (!entry.Matches(info)) throw new IOException("Entry changed after directory enumeration.");
                            if (directory)
                            {
                                AddFrame(OpenRelative(folder.Handle, entry.Name, false, ListDirectory | Traverse), path, info);
                                try { ScanDirectory(depth + 1, depth == 0 ? path : groupPath); }
                                finally { chain[chain.Count - 1].Handle.Dispose(); chain.RemoveAt(chain.Count - 1); }
                                if (result.LimitReached) break;
                            }
                            else
                            {
                                var file = ReadFile(handle, path, info);
                                VerifyChain();
                                using (var current = OpenRelative(folder.Handle, entry.Name, false))
                                {
                                    var currentInfo = Inspect(current, path, false);
                                    if (!SameIdentity(info, currentInfo) || info.Size != currentInfo.Size || info.Modified.Value != currentInfo.Modified.Value ||
                                        info.Attributes != currentInfo.Attributes || info.Links != currentInfo.Links)
                                        throw new IOException("File name changed while reading metadata.");
                                }
                                VerifyChain();
                                observe(file, groupPath, depth == 0);
                            }
                        }
                    }
                    catch (DirectoryChangedException) { throw; }
                    catch (VolumeChangedException) { throw; }
                    catch (Exception error) { if (!Expected(error)) throw; result.UnavailableEntries++; }
                }
                VerifyChain();
            }
            catch (VolumeChangedException) { throw; }
            catch (Exception error) { if (!Expected(error)) throw; result.UnavailableEntries++; }
        }

        private LargeFileEntry ReadFile(SafeFileHandle handle, string path, NativeFileInfo info)
        {
            long? allocated = null;
            uint? links = info.Links > 0 ? (uint?)info.Links : null;
            StandardInfo standard;
            if ((omitAllocation == null || !omitAllocation(path)) && GetStandardInfo(handle, 1, out standard, (uint)Marshal.SizeOf(typeof(StandardInfo))))
            {
                if (standard.DeletePending || standard.Directory || standard.EndOfFile != info.Size || (links.HasValue && standard.NumberOfLinks != links.Value))
                    throw new IOException("File changed while reading allocation metadata.");
                if (standard.AllocationSize >= 0) allocated = standard.AllocationSize;
                if (standard.NumberOfLinks > 0) links = standard.NumberOfLinks;
            }
            var after = Inspect(handle, path, false);
            if (!SameIdentity(info, after) || info.Size != after.Size || info.Modified.Value != after.Modified.Value || info.Attributes != after.Attributes || info.Links != after.Links)
                throw new IOException("File changed during metadata verification.");
            return new LargeFileEntry { Path = path, SizeBytes = info.Size, AllocationBytes = allocated, LinkCount = links,
                LastWriteUtc = DateTime.FromFileTimeUtc(info.Modified.Value) };
        }

        private NativeFileInfo Inspect(SafeFileHandle handle, string path, bool directory)
        {
            var info = ReadInfo(handle);
            if (GetFileType(handle) != 1 || !Ordinary(info.Attributes, directory) || info.Volume != volume.SerialNumber || (!directory && info.Size < 0))
                throw new IOException("Unsupported or changed file-system object.");
            VerifyPath(handle, path);
            return info;
        }

        private void VerifyPath(SafeFileHandle handle, string path)
        {
            finalPath.Clear();
            uint length = GetFinalPathNameByHandle(handle, finalPath, (uint)finalPath.Capacity, 1);
            string expected = volumePath + path.Substring(volume.Root.Length);
            if (length == 0) throw NativeError();
            if (length >= finalPath.Capacity || !String.Equals(finalPath.ToString().TrimEnd('\\'), expected.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("The native object path no longer matches the selected volume and folder.");
        }

        private static bool Ordinary(uint attributes, bool directory)
        { return (attributes & Excluded) == 0 && ((attributes & DirectoryAttribute) != 0) == directory; }

        private static bool SameIdentity(NativeFileInfo first, NativeFileInfo second)
        { return first.Volume == second.Volume && first.Id == second.Id && first.Created.Value == second.Created.Value; }

        private static NativeFileInfo ReadInfo(SafeFileHandle handle)
        {
            NativeFileInfo info;
            if (!GetFileInformationByHandle(handle, out info)) throw NativeError();
            return info;
        }

        private static bool SafeName(string name)
        {
            return !String.IsNullOrEmpty(name) && name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                name.IndexOf('\\') < 0 && name.IndexOf('/') < 0 && name.IndexOf(':') < 0 &&
                !name.EndsWith(".", StringComparison.Ordinal) && !name.EndsWith(" ", StringComparison.Ordinal);
        }

        private static SafeFileHandle OpenRelative(SafeFileHandle directory, string name, bool ignoreCase, uint extraAccess = 0)
        {
            if (!SafeName(name)) throw new IOException("Invalid direct directory entry name.");
            byte[] bytes = Encoding.Unicode.GetBytes(name);
            if (bytes.Length > UInt16.MaxValue - 2) throw new IOException("Native entry name is too long.");
            IntPtr characters = Marshal.StringToHGlobalUni(name), unicode = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UnicodeString)));
            bool referenced = false;
            try
            {
                directory.DangerousAddRef(ref referenced);
                Marshal.StructureToPtr(new UnicodeString { Length = (ushort)bytes.Length, MaximumLength = (ushort)(bytes.Length + 2), Buffer = characters }, unicode, false);
                var attributes = new ObjectAttributes { Length = Marshal.SizeOf(typeof(ObjectAttributes)), Root = directory.DangerousGetHandle(),
                    Name = unicode, Flags = ignoreCase ? 0x40U : 0U };
                IoStatus status;
                IntPtr raw;
                // Type-neutral, synchronous, attributes-only open of a single name relative to the pinned directory.
                int result = NtCreateFile(out raw, Attributes | Synchronize | extraAccess, ref attributes, out status, IntPtr.Zero, 0, ShareAll, 1,
                    OpenReparse | 0x20, IntPtr.Zero, 0);
                if (result != 0) throw new Win32Exception(unchecked((int)RtlNtStatusToDosError(result)));
                return new SafeFileHandle(raw, true);
            }
            finally
            {
                if (referenced) directory.DangerousRelease();
                Marshal.FreeHGlobal(unicode);
                Marshal.FreeHGlobal(characters);
            }
        }

        private IEnumerable<DirectoryEntry> Enumerate(SafeFileHandle handle)
        {
            IntPtr buffer = Marshal.AllocHGlobal(DirectoryBufferBytes);
            var empty = new byte[DirectoryBufferBytes];
            bool withIds = true, first = true;
            try
            {
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    Marshal.Copy(empty, 0, buffer, empty.Length);
                    // FileIdBothDirectoryInfo includes a 64-bit file ID. Filesystems
                    // without that information class may expose ordinary FullDirectoryInfo.
                    if (!GetDirectoryInfo(handle, withIds ? 10 : 14, buffer, DirectoryBufferBytes))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 18) yield break; // ERROR_NO_MORE_FILES
                        if (first && withIds && (error == 1 || error == 50 || error == 87 || error == 124)) { withIds = false; continue; }
                        throw new Win32Exception(error);
                    }
                    first = false;
                    int offset = 0, nameOffset = withIds ? 104 : 68;
                    while (true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (offset < 0 || offset > DirectoryBufferBytes - nameOffset) throw new IOException("Invalid native directory metadata.");
                        IntPtr row = IntPtr.Add(buffer, offset);
                        int next = Marshal.ReadInt32(row, 0), nameBytes = Marshal.ReadInt32(row, 60);
                        if (nameBytes <= 0 || (nameBytes & 1) != 0 || nameBytes > DirectoryBufferBytes - offset - nameOffset ||
                            (next != 0 && (next < nameOffset + nameBytes || next > DirectoryBufferBytes - offset)))
                            throw new IOException("Invalid native directory entry name or extent.");
                        string name = Marshal.PtrToStringUni(IntPtr.Add(row, nameOffset), nameBytes / 2);
                        yield return new DirectoryEntry { Name = name, Attributes = unchecked((uint)Marshal.ReadInt32(row, 56)),
                            Created = Marshal.ReadInt64(row, 8), Modified = Marshal.ReadInt64(row, 24), Size = Marshal.ReadInt64(row, 40),
                            Id = withIds ? unchecked((ulong)Marshal.ReadInt64(row, 96)) : 0 };
                        if (next == 0) break;
                        offset += next;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static bool Expected(Exception error)
        { return error is IOException || error is UnauthorizedAccessException || error is Win32Exception || error is InvalidOperationException || error is ArgumentException || error is System.Security.SecurityException || error is NotSupportedException; }

        private static Win32Exception NativeError() { return new Win32Exception(Marshal.GetLastWin32Error()); }
        private sealed class DirectoryChangedException : IOException { }
        private sealed class VolumeChangedException : IOException { }
        private sealed class FolderFrame { internal SafeFileHandle Handle; internal string Path; internal NativeFileInfo Identity; }
        private sealed class DirectoryEntry
        {
            internal string Name;
            internal uint Attributes;
            internal long Created, Modified, Size;
            internal ulong Id;
            internal bool Matches(NativeFileInfo info)
            {
                if ((Attributes & DirectoryAttribute) != 0) return (Id == 0 || Id == info.Id) && Created == info.Created.Value;
                return (Id == 0 || Id == info.Id) && Created == info.Created.Value && Modified == info.Modified.Value && Attributes == info.Attributes &&
                    Size == info.Size;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeTime { internal uint Low, High; internal long Value { get { return ((long)High << 32) | Low; } } }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileInfo
        {
            internal uint Attributes;
            internal NativeTime Created, Accessed, Modified;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
            internal long Size { get { return ((long)SizeHigh << 32) | SizeLow; } }
            internal ulong Id { get { return ((ulong)IndexHigh << 32) | IndexLow; } }
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StandardInfo
        {
            internal long AllocationSize, EndOfFile;
            internal uint NumberOfLinks;
            [MarshalAs(UnmanagedType.U1)] internal bool DeletePending;
            [MarshalAs(UnmanagedType.U1)] internal bool Directory;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString { internal ushort Length, MaximumLength; internal IntPtr Buffer; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes { internal int Length; internal IntPtr Root, Name; internal uint Flags; internal IntPtr SecurityDescriptor, SecurityQuality; }
        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatus { internal IntPtr Status; internal UIntPtr Information; }

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern int NtCreateFile(out IntPtr handle, uint access, ref ObjectAttributes attributes, out IoStatus status, IntPtr allocationSize,
            uint fileAttributes, uint share, uint disposition, uint options, IntPtr ea, uint eaLength);
        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern uint RtlNtStatusToDosError(int status);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW", ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out NativeFileInfo info);
        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetDirectoryInfo(SafeFileHandle handle, int informationClass, IntPtr buffer, uint length);
        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
        private static extern bool GetStandardInfo(SafeFileHandle handle, int informationClass, out StandardInfo info, uint length);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW", ExactSpelling = true, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern uint GetFileType(SafeFileHandle handle);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern uint GetThreadErrorMode();
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetThreadErrorMode(uint mode, out uint previous);
    }
}
