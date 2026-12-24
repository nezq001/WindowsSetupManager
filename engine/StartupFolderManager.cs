using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public enum StartupFolderState { Registered, Unsupported, Prepared, Disabled, RestorePending, Restored, Conflict, Unavailable, StagedRecord }

    public sealed class StartupFolderEntry
    {
        public string Name { get; internal set; }
        public string Path { get; internal set; }
        public string BackupPath { get; internal set; }
        public string BackupId { get; internal set; }
        public StartupFolderState State { get; internal set; }
        public bool CanDisable { get; internal set; }
        public bool CanRestore { get; internal set; }
        public bool JournalVerified { get; internal set; }
        public long SizeBytes { get; internal set; }
        public DateTime LastWriteUtc { get; internal set; }
        public DateTime? RecordedUtc { get; internal set; }
        public string Message { get; internal set; }
        internal CleanupFileIdentity Identity;
        internal string Hash, JournalHash, RootEvidence, RootSecurity, ObservedAcl;
    }

    public sealed class StartupFolderSnapshot
    {
        public string Root { get; internal set; }
        public string BackupDirectory { get; internal set; }
        public StartupFolderEntry[] Entries { get; internal set; }
        public bool IsLimited { get; internal set; }
        public bool IsAvailable { get; internal set; }
        public string Message { get; internal set; }
    }

    public static class StartupFolderManager
    {
        public static bool CanMutate { get { return StorageCleanup.CanMutate; } }
        private static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        private static string Profile { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }
        private static string StartupRoot()
        {
            Guid folder = new Guid("B97D20BB-F46A-4C97-BA10-5E3608430854");
            IntPtr path;
            int result = SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out path);
            try
            {
                Marshal.ThrowExceptionForHR(result);
                string root = Marshal.PtrToStringUni(path);
                string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify);
                if (String.Equals(root, common, StringComparison.OrdinalIgnoreCase)) throw new IOException("Shared Startup folders are unsupported.");
                return root;
            }
            finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }
        }
        public static StartupFolderSnapshot List() { return List(CancellationToken.None); }
        public static StartupFolderSnapshot List(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            string root;
            try { root = StartupRoot(); }
            catch (Exception error)
            {
                if (!(error is COMException) && !(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                return StorageCleanup.ListStartupFolder(Local, Profile, null, cancel);
            }
            return StorageCleanup.ListStartupFolder(Local, Profile, root, cancel);
        }
        public static StartupFolderEntry Disable(StartupFolderEntry reviewed) { return Disable(reviewed, CancellationToken.None); }
        public static StartupFolderEntry Disable(StartupFolderEntry reviewed, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!CanMutate) throw new InvalidOperationException("Startup folder changes require a non-elevated process.");
            return StorageCleanup.ChangeStartupFolder(Local, Profile, StartupRoot(), reviewed, false, cancel, StartupRoot);
        }
        public static StartupFolderEntry Restore(StartupFolderEntry reviewed) { return Restore(reviewed, CancellationToken.None); }
        public static StartupFolderEntry Restore(StartupFolderEntry reviewed, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!CanMutate) throw new InvalidOperationException("Startup folder changes require a non-elevated process.");
            return StorageCleanup.ChangeStartupFolder(Local, Profile, StartupRoot(), reviewed, true, cancel, StartupRoot);
        }
        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }

    public static partial class StorageCleanup
    {
        private const int StartupEntryLimit = 256, StartupFileLimit = 1024 * 1024, StartupTotalLimit = 32 * 1024 * 1024;
        private sealed class StartupRecord
        {
            public int Version { get; set; }
            public string Id { get; set; }
            public string Sid { get; set; }
            public string Root { get; set; }
            public string RootEvidence { get; set; }
            public string RootSecurity { get; set; }
            public string Name { get; set; }
            public CleanupFileIdentity Identity { get; set; }
            public string Hash { get; set; }
            public DateTime RecordedUtc { get; set; }
        }
        private sealed class StartupIntent
        {
            public int Version { get; set; }
            public string Id { get; set; }
            public string JournalHash { get; set; }
            public string Kind { get; set; }
        }
        private sealed class StartupQuarantineEvidence
        {
            public int Version { get; set; }
            public string Id { get; set; }
            public string JournalHash { get; set; }
            public string SecurityDescriptor { get; set; }
        }
        private sealed class StartupScope : IDisposable
        {
            internal readonly string Root, Backup, Evidence, RootSecurity;
            private readonly FileSystemCheckSnapshot volume;
            private readonly DirectoryGuard rootGuard, localGuard;
            private readonly SafeFileHandle rootHandle;
            private readonly NativeInfo rootIdentity;
            private NativeInfo backupIdentity;
            private bool backupIdentitySet;
            internal StartupScope(string local, string profile, string root)
            {
                Root = root;
                Backup = Path.Combine(local, "WindowsSetupManager", "StartupFolderBackups");
                if ((!StartupDescendant(profile, local) && !String.Equals(profile, local, StringComparison.OrdinalIgnoreCase)) ||
                    !StartupDescendant(profile, root) || StartupDescendant(root, Backup) || StartupDescendant(Backup, root) ||
                    String.Equals(root, Backup, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The Startup folder must be inside the current user profile and separate from its backup directory.");
                if (!String.Equals(Path.GetFullPath(root), root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid Startup folder path.");
                try
                {
                    localGuard = new DirectoryGuard(local);
                    rootGuard = new DirectoryGuard(root);
                    volume = FileSystemCheck.ReadVolumeIdentity(Path.GetPathRoot(root));
                    if (!EligibleBackupVolume(volume) || !String.Equals(Path.GetPathRoot(local), volume.Root, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The Startup folder and backup directory must be on the same fixed local NTFS volume.");
                    rootHandle = OpenNative(root, Attributes | 0x20000, ShareRead | ShareWrite, OpenExisting, OpenReparse | BackupSemantics);
                    var info = Info(rootHandle);
                    rootIdentity = info;
                    if ((info.Attributes & (DirectoryAttribute | ReparseAttribute)) != DirectoryAttribute || info.Volume != volume.SerialNumber)
                        throw new IOException("Startup folder identity could not be verified.");
                    VerifyPath(rootHandle, root);
                    VerifyVolumeHandle(rootHandle, volume, root);
                    RequireStartupCaseInsensitive(rootHandle);
                    RootSecurity = ReadStartupRootSecurity(rootHandle);
                    Evidence = volume.VolumeId.ToString("N") + ":" + info.Volume.ToString("X8") + ":" + info.IndexHigh.ToString("X8") + info.IndexLow.ToString("X8") + ":" + info.Created.Value.ToString("X16");
                }
                catch { Dispose(); throw; }
            }
            internal void Verify()
            {
                if (!volume.Matches(FileSystemCheck.ReadVolumeIdentity(volume.Root))) throw new IOException("Startup volume mapping changed.");
                VerifyDirectory(rootHandle, Root, rootIdentity);
                if (ReadStartupRootSecurity(rootHandle) != RootSecurity) throw new IOException("Startup folder permissions changed during review.");
            }
            private static string ReadStartupRootSecurity(SafeFileHandle handle)
            { return ReadDirectorySecurity(handle).GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access); }
            private void VerifyDirectory(SafeFileHandle handle, string path, NativeInfo expected)
            {
                var current = Info(handle);
                if ((current.Attributes & (DirectoryAttribute | ReparseAttribute)) != DirectoryAttribute ||
                    current.Volume != expected.Volume || current.IndexHigh != expected.IndexHigh || current.IndexLow != expected.IndexLow ||
                    current.Created.Value != expected.Created.Value)
                    throw new IOException("Startup directory identity changed or became redirected.");
                VerifyPath(handle, path);
                VerifyVolumeHandle(handle, volume, path);
                RequireStartupCaseInsensitive(handle);
            }
            internal DirectoryGuard GuardBackup()
            {
                var guard = new DirectoryGuard(Backup);
                try
                {
                    VerifyBackup();
                    return guard;
                }
                catch { guard.Dispose(); throw; }
            }
            internal void VerifyBackup()
            {
                using (var handle = OpenNative(Backup, Attributes | 0x20000, ShareRead | ShareWrite, OpenExisting, OpenReparse | BackupSemantics))
                {
                    var identity = Info(handle);
                    if (!backupIdentitySet) { backupIdentity = identity; backupIdentitySet = true; }
                    VerifyDirectory(handle, Backup, backupIdentity);
                    VerifyPrivateDirectory(ReadDirectorySecurity(handle));
                }
            }
            internal SafeFileHandle OpenRenameTarget(bool restore)
            {
                string path = restore ? Root : Backup;
                // FILE_TRAVERSE | FILE_READ_ATTRIBUTES; the kernel opens the destination child relative to this handle.
                var handle = OpenNative(VolumeNativePath(volume, path), Attributes | 0x20 | (restore ? 0U : 0x20000), ShareRead | ShareWrite,
                    OpenExisting, OpenReparse | BackupSemantics);
                try { VerifyRenameTarget(handle, restore); return handle; }
                catch { handle.Dispose(); throw; }
            }
            internal void VerifyRenameTarget(SafeFileHandle handle, bool restore)
            {
                VerifyDirectory(handle, restore ? Root : Backup, restore ? rootIdentity : backupIdentity);
                if (!restore) VerifyPrivateDirectory(ReadDirectorySecurity(handle));
            }
            internal void EnsureBackup()
            {
                string app = Path.GetDirectoryName(Backup);
                Directory.CreateDirectory(app);
                using (var guard = new DirectoryGuard(app)) Directory.CreateDirectory(Backup, PrivateDirectorySecurity());
            }
            public void Dispose()
            {
                if (rootHandle != null) rootHandle.Dispose();
                if (rootGuard != null) rootGuard.Dispose();
                if (localGuard != null) localGuard.Dispose();
            }
        }
        private static void RequireStartupCaseInsensitive(SafeFileHandle handle)
        {
            IntPtr buffer = Marshal.AllocHGlobal(sizeof(uint));
            try
            {
                // FileCaseSensitiveInfo (FILE_INFO_BY_HANDLE_CLASS) returns directory flags.
                if (!GetFileInformationByHandleEx(handle, 23, buffer, sizeof(uint)) || Marshal.ReadInt32(buffer) != 0)
                    throw new IOException("Case-insensitive Startup directory semantics could not be verified.");
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StartupIoStatusBlock { internal IntPtr Status; internal UIntPtr Information; }
        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern int NtSetInformationFile(SafeFileHandle file, out StartupIoStatusBlock ioStatus, IntPtr information, uint length, int informationClass);
        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern uint RtlNtStatusToDosError(int status);
        private static void RenameRelativeNoReplace(SafeFileHandle source, SafeFileHandle targetDirectory, string name)
        {
            if (String.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name == "." || name == "..") throw new IOException("Rename target is not a direct filename.");
            byte[] bytes = Encoding.Unicode.GetBytes(name);
            int rootOffset = IntPtr.Size == 8 ? 8 : 4;
            int sizeOffset = rootOffset + IntPtr.Size, nameOffset = sizeOffset + sizeof(uint), size = nameOffset + bytes.Length + sizeof(char);
            // FILE_RENAME_INFORMATION, ReplaceIfExists = FALSE, FileRenameInformation class = 10.
            var data = new byte[size];
            IntPtr buffer = Marshal.AllocHGlobal(size);
            bool referenced = false;
            try
            {
                targetDirectory.DangerousAddRef(ref referenced);
                Marshal.Copy(data, 0, buffer, size);
                Marshal.WriteIntPtr(buffer, rootOffset, targetDirectory.DangerousGetHandle());
                Marshal.WriteInt32(buffer, sizeOffset, bytes.Length);
                Marshal.Copy(bytes, 0, IntPtr.Add(buffer, nameOffset), bytes.Length);
                StartupIoStatusBlock result;
                int status = NtSetInformationFile(source, out result, buffer, (uint)size, 10);
                if (status != 0) throw new System.ComponentModel.Win32Exception(unchecked((int)RtlNtStatusToDosError(status)));
            }
            finally
            {
                if (referenced) targetDirectory.DangerousRelease();
                Marshal.FreeHGlobal(buffer);
            }
        }
        private static bool StartupDescendant(string parent, string path)
        { return !String.IsNullOrEmpty(parent) && !String.IsNullOrEmpty(path) && path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }
        private static bool StartupName(string name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 240 || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.EndsWith(" ") || name.EndsWith(".") || name.StartsWith(" ")) return false;
            var stem = name.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "CONIN$" || stem == "CONOUT$" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")))) return false;
            string extension = Path.GetExtension(name);
            return extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || extension.Equals(".url", StringComparison.OrdinalIgnoreCase);
        }
        private static Dictionary<SecurityIdentifier, uint> StartupAccessMasks(RawSecurityDescriptor descriptor, bool original, WindowsIdentity identity)
        {
            var allowed = new[] { identity.User, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) };
            if (identity.Owner == null || !identity.Owner.Equals(descriptor.Owner) || descriptor.Group == null ||
                (descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0 || descriptor.DiscretionaryAcl == null || descriptor.DiscretionaryAcl.Count == 0)
                throw new UnsupportedCleanupFileException("Startup shortcut has unsupported ownership or discretionary permissions.");
            var masks = new Dictionary<SecurityIdentifier, uint>();
            foreach (GenericAce entry in descriptor.DiscretionaryAcl)
            {
                var rule = entry as CommonAce;
                if (rule == null || rule.IsCallback || !allowed.Contains(rule.SecurityIdentifier) || rule.AceQualifier != AceQualifier.AccessAllowed ||
                    (entry.AceFlags & ~AceFlags.Inherited) != 0 || (original && !rule.IsInherited))
                    throw new UnsupportedCleanupFileException("Startup shortcut permissions include unsupported access.");
                uint prior;
                masks.TryGetValue(rule.SecurityIdentifier, out prior);
                masks[rule.SecurityIdentifier] = prior | unchecked((uint)rule.AccessMask);
            }
            uint userMask;
            if (!masks.TryGetValue(identity.User, out userMask) || (userMask & (uint)FileSystemRights.FullControl) != (uint)FileSystemRights.FullControl)
                throw new UnsupportedCleanupFileException("Startup shortcut must grant the current user inherited full control.");
            return masks;
        }
        private static void VerifyStartupSecurityDescriptor(string security, string originalSecurity)
        {
            var actual = new RawSecurityDescriptor(security);
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var actualMasks = StartupAccessMasks(actual, originalSecurity == null, identity);
                if (originalSecurity == null) return;
                var original = new RawSecurityDescriptor(originalSecurity);
                var originalMasks = StartupAccessMasks(original, true, identity);
                if (!original.Owner.Equals(actual.Owner) || !original.Group.Equals(actual.Group))
                    throw new UnsupportedCleanupFileException("Startup shortcut ownership changed after quarantine.");
                foreach (var entry in actualMasks)
                {
                    uint originalMask;
                    if (!originalMasks.TryGetValue(entry.Key, out originalMask) || (entry.Value & ~originalMask) != 0)
                        throw new UnsupportedCleanupFileException("Startup shortcut has access grants outside the reviewed original permissions.");
                }
            }
        }
        private static string StartupSecurity(FileStream stream, string originalSecurity)
        {
            var security = stream.GetAccessControl();
            string descriptor = security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
            VerifyStartupSecurityDescriptor(descriptor, originalSecurity);
            return descriptor;
        }
        private static CleanupFileIdentity StartupIdentity(SafeFileHandle handle, FileStream stream, string path, CancellationToken cancel, out string hash,
            string stage = null, string originalSecurity = null)
        {
            try
            {
                var identity = Inspect(handle, path);
                if (identity.Size <= 0 || identity.Size > StartupFileLimit) throw new UnsupportedCleanupFileException("Startup shortcut size is outside the supported bounds.");
                identity.SecurityDescriptor = StartupSecurity(stream, originalSecurity);
                stream.Position = 0;
                hash = HashStream(stream, identity.Size, cancel);
                if (!identity.Matches(Inspect(handle, path)) || identity.SecurityDescriptor != StartupSecurity(stream, originalSecurity)) throw new IOException("Startup shortcut changed during review.");
                return identity;
            }
            catch (UnsupportedCleanupFileException error)
            {
                if (stage == null) throw;
                throw new UnsupportedCleanupFileException(stage + ": " + error.Message);
            }
        }
        private static CleanupFileIdentity ReadStartupFile(string path, CancellationToken cancel, out string hash, string originalSecurity = null)
        {
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var stream = new FileStream(handle, FileAccess.Read)) return StartupIdentity(handle, stream, path, cancel, out hash, null, originalSecurity);
        }
        private static bool StartupPayloadMatches(CleanupFileIdentity expected, string expectedHash, CleanupFileIdentity actual, string actualHash)
        { return expected != null && expected.Matches(actual) && expectedHash == actualHash; }
        private static bool StartupMatches(CleanupFileIdentity expected, string expectedHash, CleanupFileIdentity actual, string actualHash)
        { return StartupPayloadMatches(expected, expectedHash, actual, actualHash) && expected.SecurityDescriptor == actual.SecurityDescriptor; }
        private static T ReadStartupMetadata<T>(FileStream stream, string path, CancellationToken cancel, out string hash)
        {
            var identity = Inspect(stream.SafeFileHandle, path);
            long size = identity.Size;
            string security = ExplicitPrivateFileSecurity(stream);
            if (size <= 0 || size > 32768) throw new IOException("Invalid Startup transaction metadata.");
            var bytes = new byte[(int)size];
            int offset = 0;
            stream.Position = 0;
            while (offset < bytes.Length)
            {
                cancel.ThrowIfCancellationRequested();
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) throw new IOException("Incomplete Startup transaction metadata.");
                offset += count;
            }
            var serializer = new JavaScriptSerializer();
            T value = serializer.Deserialize<T>(new UTF8Encoding(false, true).GetString(bytes));
            if (value == null || !bytes.SequenceEqual(Encoding.UTF8.GetBytes(serializer.Serialize(value)))) throw new IOException("Startup transaction metadata is not canonical.");
            stream.Position = 0;
            hash = HashStream(stream, size, cancel);
            if (!identity.Matches(Inspect(stream.SafeFileHandle, path)) || security != ExplicitPrivateFileSecurity(stream))
                throw new IOException("Startup transaction metadata changed during review.");
            return value;
        }
        private static StartupRecord ReadStartupRecord(FileStream stream, string path, CancellationToken cancel, out string hash)
        {
            var record = ReadStartupMetadata<StartupRecord>(stream, path, cancel, out hash);
            if (record.Version != 2 || !ValidId(record.Id) || Path.GetFileName(path) != record.Id + ".json" || record.Sid != CurrentSid() ||
                !StartupName(record.Name) || record.Identity == null || record.Identity.Size <= 0 || record.Identity.Size > StartupFileLimit ||
                String.IsNullOrEmpty(record.Identity.SecurityDescriptor) || !ValidHash(record.Hash) || String.IsNullOrEmpty(record.RootEvidence) || String.IsNullOrEmpty(record.Root) || String.IsNullOrEmpty(record.RootSecurity) ||
                record.RecordedUtc.Kind != DateTimeKind.Utc || record.RecordedUtc < DateTime.FromFileTimeUtc(0) ||
                record.Identity.Created < 0 || record.Identity.Modified < 0 || (record.Identity.Attributes & ~AllowedFileAttributes) != 0)
                throw new IOException("Invalid Startup transaction journal.");
            VerifyStartupSecurityDescriptor(record.Identity.SecurityDescriptor, null);
            var rootSecurity = new RawSecurityDescriptor(record.RootSecurity);
            if (rootSecurity.Owner == null || rootSecurity.DiscretionaryAcl == null) throw new IOException("Invalid Startup parent security evidence.");
            return record;
        }
        private static bool StartupIntentExists(string path, StartupRecord record, string journalHash, string kind, CancellationToken cancel)
        {
            if (!PathPresent(path)) return false;
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var stream = new FileStream(handle, FileAccess.Read))
            {
                if (Inspect(handle, path).Size == 0) { ExplicitPrivateFileSecurity(stream); return false; }
                ValidateStartupIntent(stream, path, record, journalHash, kind, cancel);
                return true;
            }
        }

        private static bool EmptyStartupMarker(string path)
        {
            if (!PathPresent(path)) return false;
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var file = new FileStream(handle, FileAccess.Read))
            {
                long size = Inspect(handle, path).Size;
                ExplicitPrivateFileSecurity(file);
                return size == 0;
            }
        }

        private static FileStream OpenOrPublishStartupMarker(string path, object record)
        {
            if (!PathPresent(path)) return WritePrivateRecord(path, record, true);
            var observed = new FileStream(OpenOrdinary(path, Read, ShareRead), FileAccess.Read);
            try
            {
                if (Inspect(observed.SafeFileHandle, path).Size != 0) return observed;
                ExplicitPrivateFileSecurity(observed);
            }
            catch { observed.Dispose(); throw; }
            observed.Dispose();
            // Empty private markers from older versions carry no bytes of intent.
            // Explicit recovery has already revalidated the journal and exact shortcut.
            using (var handle = OpenOrdinary(path, Read | Delete, 0))
            using (var empty = new FileStream(handle, FileAccess.Read))
            {
                if (Inspect(handle, path).Size != 0) throw new IOException("The incomplete Startup marker changed during review.");
                ExplicitPrivateFileSecurity(empty);
                MarkDelete(handle);
            }
            return WritePrivateRecord(path, record, true);
        }
        private static void ValidateStartupIntent(FileStream stream, string path, StartupRecord record, string journalHash, string kind, CancellationToken cancel)
        {
            string hash;
            var marker = ReadStartupMetadata<StartupIntent>(stream, path, cancel, out hash);
            if (marker.Version != 2 || marker.Id != record.Id || marker.JournalHash != journalHash || marker.Kind != kind)
                throw new IOException("Startup transaction marker is invalid.");
        }
        private static FileStream OpenStartupIntent(string path, StartupRecord record, string journalHash, CancellationToken cancel)
        {
            var stream = OpenOrPublishStartupMarker(path, new StartupIntent { Version = 2, Id = record.Id, JournalHash = journalHash, Kind = "Restore" });
            try { ValidateStartupIntent(stream, path, record, journalHash, "Restore", cancel); return stream; }
            catch { stream.Dispose(); throw; }
        }
        private static string ReadQuarantineEvidence(FileStream stream, string path, StartupRecord record, string journalHash, CancellationToken cancel)
        {
            string hash;
            var evidence = ReadStartupMetadata<StartupQuarantineEvidence>(stream, path, cancel, out hash);
            if (evidence.Version != 2 || evidence.Id != record.Id || evidence.JournalHash != journalHash || String.IsNullOrEmpty(evidence.SecurityDescriptor))
                throw new IOException("Startup quarantine security evidence is invalid.");
            VerifyStartupSecurityDescriptor(evidence.SecurityDescriptor, record.Identity.SecurityDescriptor);
            return evidence.SecurityDescriptor;
        }
        private static string QuarantineEvidence(string path, StartupRecord record, string journalHash, CancellationToken cancel)
        {
            if (!PathPresent(path)) return null;
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var stream = new FileStream(handle, FileAccess.Read))
            {
                if (Inspect(handle, path).Size == 0) { ExplicitPrivateFileSecurity(stream); return null; }
                return ReadQuarantineEvidence(stream, path, record, journalHash, cancel);
            }
        }
        private static FileStream OpenQuarantineEvidence(string path, StartupRecord record, string journalHash, string observed, CancellationToken cancel)
        {
            var stream = OpenOrPublishStartupMarker(path, new StartupQuarantineEvidence { Version = 2, Id = record.Id, JournalHash = journalHash, SecurityDescriptor = observed });
            try
            {
                if (ReadQuarantineEvidence(stream, path, record, journalHash, cancel) != observed)
                    throw new IOException("The quarantined shortcut permissions changed after verification.");
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }
        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern uint SetSecurityInfo(SafeFileHandle handle, int objectType, uint securityInfo,
            IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
        private static void RestoreStartupSecurity(SafeFileHandle handle, string originalSecurity)
        {
            VerifyStartupSecurityDescriptor(originalSecurity, null);
            var acl = new RawSecurityDescriptor(originalSecurity).DiscretionaryAcl;
            byte[] bytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(bytes, 0);
            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                // Restore only the reviewed discretionary ACL on the exact owned inode; leave owner and group unchanged.
                uint result = SetSecurityInfo(handle, 1, 0x20000004, IntPtr.Zero, IntPtr.Zero, pinned.AddrOfPinnedObject(), IntPtr.Zero);
                if (result != 0) throw new System.ComponentModel.Win32Exception((int)result);
            }
            finally { pinned.Free(); }
        }
        private static StartupFolderEntry StartupRow(StartupScope scope, StartupRecord record, string journalHash)
        {
            return new StartupFolderEntry { Name = record.Name, Path = Path.Combine(scope.Root, record.Name),
                BackupId = record.Id, BackupPath = Path.Combine(scope.Backup, record.Id + ".held"), RootEvidence = record.RootEvidence,
                JournalHash = journalHash, Identity = record.Identity, Hash = record.Hash, SizeBytes = record.Identity.Size, RootSecurity = record.RootSecurity,
                LastWriteUtc = DateTime.FromFileTimeUtc(record.Identity.Modified), RecordedUtc = record.RecordedUtc, JournalVerified = true };
        }
        private static StartupFolderEntry ReconcileStartup(StartupScope scope, StartupRecord record, string journalHash, CancellationToken cancel)
        {
            var item = StartupRow(scope, record, journalHash);
            if (record.Root != scope.Root || record.RootEvidence != scope.Evidence)
            {
                item.Path = Path.Combine(scope.Backup, record.Id + ".json");
                item.State = StartupFolderState.Conflict;
                item.Message = "The original Startup folder identity changed.";
                return item;
            }
            try
            {
                string intent = Path.Combine(scope.Backup, record.Id + ".intent"), restored = Path.Combine(scope.Backup, record.Id + ".restored");
                bool hasIntent = StartupIntentExists(intent, record, journalHash, "Restore", cancel);
                bool hasRestored = StartupIntentExists(restored, record, journalHash, "Restored", cancel);
                bool emptyIntent = !hasIntent && EmptyStartupMarker(intent);
                bool emptyRestored = !hasRestored && EmptyStartupMarker(restored);
                bool held = PathPresent(item.BackupPath), source = PathPresent(item.Path);
                if (hasRestored)
                {
                    item.State = hasIntent && !held ? StartupFolderState.Restored : StartupFolderState.Conflict;
                    return item;
                }
                if (record.RootSecurity != scope.RootSecurity)
                { item.State = StartupFolderState.Conflict; item.Message = "Startup folder permissions changed after the shortcut was reviewed."; return item; }
                if (held == source) { item.State = StartupFolderState.Conflict; item.Message = "Both paths exist or neither path is available."; return item; }
                if (emptyRestored && (held || (!hasIntent && !emptyIntent)))
                { item.State = StartupFolderState.Conflict; item.Message = "An incomplete restoration marker conflicts with the current shortcut or intent."; return item; }
                string actualHash;
                bool moved = held || hasIntent || emptyIntent;
                var actual = ReadStartupFile(held ? item.BackupPath : item.Path, cancel, out actualHash, moved ? record.Identity.SecurityDescriptor : null);
                if (!StartupPayloadMatches(record.Identity, record.Hash, actual, actualHash) || (!moved && actual.SecurityDescriptor != record.Identity.SecurityDescriptor))
                { item.State = StartupFolderState.Conflict; item.Message = "The saved shortcut identity or content changed."; return item; }
                string quarantine = Path.Combine(scope.Backup, record.Id + ".quarantine");
                string evidence = QuarantineEvidence(quarantine, record, journalHash, cancel);
                if ((held && evidence != null && evidence != actual.SecurityDescriptor) || (!moved && (evidence != null || EmptyStartupMarker(quarantine))))
                { item.State = StartupFolderState.Conflict; item.Message = "The quarantined shortcut permissions changed after verification."; return item; }
                item.ObservedAcl = actual.SecurityDescriptor;
                item.State = held ? (hasIntent || emptyIntent ? StartupFolderState.RestorePending : StartupFolderState.Disabled) :
                    (hasIntent || emptyIntent ? StartupFolderState.RestorePending : StartupFolderState.Prepared);
                item.CanDisable = item.State == StartupFolderState.Prepared;
                item.CanRestore = held || hasIntent || emptyIntent;
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                item.State = StartupFolderState.Unavailable;
                item.Message = "Startup transaction could not be verified.";
            }
            return item;
        }
        private static StartupFolderEntry UnavailableStartup(string path)
        { return new StartupFolderEntry { State = StartupFolderState.Unavailable, Name = Path.GetFileName(path), Path = path, BackupPath = path,
            BackupId = ValidId(Path.GetFileNameWithoutExtension(path)) ? Path.GetFileNameWithoutExtension(path) : null, Message = "Startup recovery metadata is unavailable." }; }
        private static string[] StartupPaths(string directory, int limit, CancellationToken cancel)
        {
            var paths = new List<string>();
            foreach (string path in Directory.EnumerateFileSystemEntries(directory))
            {
                cancel.ThrowIfCancellationRequested();
                paths.Add(path);
                if (paths.Count > limit) break;
            }
            return paths.ToArray();
        }
        private static StartupFolderSnapshot ReadStartupSnapshot(StartupScope scope, CancellationToken cancel)
        {
            var result = new StartupFolderSnapshot { Root = scope.Root, BackupDirectory = scope.Backup, IsAvailable = true };
            var rows = new List<StartupFolderEntry>();
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var journals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (PathPresent(Path.GetDirectoryName(scope.Backup)) && PathPresent(scope.Backup))
            using (var guard = scope.GuardBackup())
            {
                var paths = StartupPaths(scope.Backup, StartupEntryLimit * 5, cancel);
                if (paths.Length > StartupEntryLimit * 5) result.IsLimited = true;
                long journalBytes = 0;
                foreach (string path in paths.Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).Take(StartupEntryLimit))
                {
                    cancel.ThrowIfCancellationRequested();
                    journals.Add(Path.GetFileNameWithoutExtension(path));
                    try
                    {
                        string hash;
                        using (var handle = OpenOrdinary(path, Read, ShareRead))
                        using (var stream = new FileStream(handle, FileAccess.Read))
                        {
                            var record = ReadStartupRecord(stream, path, cancel, out hash);
                            bool completed = StartupIntentExists(Path.Combine(scope.Backup, record.Id + ".restored"), record, hash, "Restored", cancel);
                            if (!completed) journalBytes += record.Identity.Size;
                            if (journalBytes > StartupTotalLimit)
                            { result.IsLimited = true; rows.Add(UnavailableStartup(path)); continue; }
                            rows.Add(ReconcileStartup(scope, record, hash, cancel));
                        }
                    }
                    catch (Exception error) { if (!Expected(error)) throw; rows.Add(UnavailableStartup(path)); }
                }
                if (paths.Count(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) > StartupEntryLimit) result.IsLimited = true;
                foreach (string path in paths.Where(p => !p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
                {
                    cancel.ThrowIfCancellationRequested();
                    CleanupFileIdentity staged;
                    if (TryPrivateStagedRecord(path, true, out staged))
                    {
                        rows.Add(new StartupFolderEntry { State = StartupFolderState.StagedRecord, Name = Path.GetFileName(path), Path = path,
                            BackupPath = path, SizeBytes = staged.Size, RecordedUtc = DateTime.FromFileTimeUtc(staged.Created),
                            LastWriteUtc = DateTime.FromFileTimeUtc(staged.Modified),
                            Message = "Unpublished private record retained for review." });
                        continue;
                    }
                    string extension = Path.GetExtension(path);
                    if ((extension != ".held" && extension != ".intent" && extension != ".restored" && extension != ".quarantine") || !journals.Contains(Path.GetFileNameWithoutExtension(path)))
                        rows.Add(UnavailableStartup(path));
                }
            }
            foreach (var group in rows.Where(r => r.Identity != null && r.State != StartupFolderState.Restored).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
            {
                claimed.Add(group.Key);
                if (group.Count() > 1) foreach (var item in group)
                { item.State = StartupFolderState.Conflict; item.CanDisable = item.CanRestore = false; item.Message = "Multiple unfinished Startup transactions claim this name."; }
            }
            int examined = 0;
            long bytes = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.EnumerateFileSystemEntries(scope.Root))
            {
                cancel.ThrowIfCancellationRequested();
                if (++examined > StartupEntryLimit || bytes >= StartupTotalLimit) { result.IsLimited = true; break; }
                string name = Path.GetFileName(path);
                if (!StartupName(name) || claimed.Contains(name)) continue;
                var row = new StartupFolderEntry { Name = name, Path = path, RootEvidence = scope.Evidence, RootSecurity = scope.RootSecurity, State = StartupFolderState.Unsupported };
                rows.Add(row);
                if (!names.Add(name)) { result.IsLimited = true; continue; }
                try
                {
                    string hash;
                    var identity = ReadStartupFile(path, cancel, out hash);
                    bytes += identity.Size;
                    row.Identity = identity; row.Hash = hash; row.ObservedAcl = identity.SecurityDescriptor; row.SizeBytes = identity.Size; row.LastWriteUtc = DateTime.FromFileTimeUtc(identity.Modified);
                    row.State = StartupFolderState.Registered; row.CanDisable = true;
                }
                catch (UnsupportedCleanupFileException error) { row.Message = error.Message; }
                catch (Exception error) { if (!Expected(error)) throw; row.State = StartupFolderState.Unavailable; row.Message = "Shortcut identity, permissions or content could not be verified."; }
            }
            if (result.IsLimited || rows.Any(r => r.State == StartupFolderState.Unavailable && r.Identity == null && r.BackupPath != null))
            {
                foreach (var row in rows) { row.CanDisable = false; row.CanRestore = false; }
                result.Message = "Startup inventory is incomplete or contains unreadable transaction metadata.";
            }
            else
            {
                long retained = rows.Where(r => r.BackupId != null && r.State != StartupFolderState.Restored).Sum(r => r.SizeBytes);
                foreach (var row in rows.Where(r => r.BackupId == null && r.CanDisable))
                    if (journals.Count >= StartupEntryLimit || row.SizeBytes > StartupTotalLimit - retained)
                    { row.CanDisable = false; row.Message = "Startup transaction capacity reached. Existing verified backups can still be restored."; }
            }
            result.Entries = rows.ToArray();
            return result;
        }
        internal static StartupFolderSnapshot ListStartupFolder(string local, string profile, string root, CancellationToken cancel)
        {
            try
            {
                using (var mutation = new MutationGuard(cancel))
                using (var process = new ProcessGuard(cancel))
                using (var scope = new StartupScope(local, profile, root)) return ReadStartupSnapshot(scope, cancel);
            }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                return ReadUnavailableStartup(local, profile, root, cancel);
            }
        }
        private static StartupFolderSnapshot ReadUnavailableStartup(string local, string profile, string root, CancellationToken cancel)
        {
            string backup = Path.Combine(local, "WindowsSetupManager", "StartupFolderBackups");
            var result = new StartupFolderSnapshot { Root = root, BackupDirectory = backup, Entries = new StartupFolderEntry[0],
                Message = "Startup folder or its private recovery directory could not be verified." };
            try
            {
                using (var mutation = new MutationGuard(cancel))
                using (var process = new ProcessGuard(cancel))
                {
                    if ((!StartupDescendant(profile, local) && profile != local) || !PathPresent(Path.GetDirectoryName(backup)) || !PathPresent(backup)) return result;
                    using (var guard = new DirectoryGuard(backup))
                    {
                        VerifyPrivateDirectory(Directory.GetAccessControl(backup));
                        string[] paths = StartupPaths(backup, StartupEntryLimit * 5, cancel);
                        result.IsLimited = paths.Length > StartupEntryLimit * 5;
                        result.Entries = paths.Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                            !paths.Any(j => String.Equals(j, Path.ChangeExtension(p, ".json"), StringComparison.OrdinalIgnoreCase)))
                            .Select(UnavailableStartup).ToArray();
                    }
                }
            }
            catch (Exception error) { if (!Expected(error)) throw; }
            return result;
        }
        internal static StartupFolderEntry ChangeStartupFolder(string local, string profile, string root, StartupFolderEntry reviewed, bool restore, CancellationToken cancel,
            Func<string> currentKnownFolder = null)
        {
            cancel.ThrowIfCancellationRequested();
            if (reviewed == null || !StartupName(reviewed.Name) || reviewed.Identity == null || !ValidHash(reviewed.Hash) ||
                (restore ? !reviewed.CanRestore : !reviewed.CanDisable)) throw new InvalidOperationException("Review an available Startup shortcut first.");
            using (var mutation = new MutationGuard(cancel))
            using (var process = new ProcessGuard(cancel))
            using (var scope = new StartupScope(local, profile, root))
            {
                var snapshot = ReadStartupSnapshot(scope, cancel);
                var current = snapshot.Entries.SingleOrDefault(e => e.Name == reviewed.Name && e.BackupId == reviewed.BackupId && e.State == reviewed.State);
                if (current == null || (restore ? !current.CanRestore : !current.CanDisable) || current.RootEvidence != reviewed.RootEvidence ||
                    current.RootSecurity != reviewed.RootSecurity || current.ObservedAcl != reviewed.ObservedAcl ||
                    current.JournalHash != reviewed.JournalHash || !StartupMatches(reviewed.Identity, reviewed.Hash, current.Identity, current.Hash))
                    throw new InvalidOperationException("Startup shortcut or transaction changed. Refresh the inventory.");
                if (!restore) scope.EnsureBackup();
                using (var guard = scope.GuardBackup())
                {
                    bool fresh = current.BackupId == null;
                    string id = fresh ? Guid.NewGuid().ToString("N") : current.BackupId;
                    string journal = Path.Combine(scope.Backup, id + ".json"), held = Path.Combine(scope.Backup, id + ".held");
                    string source = Path.Combine(scope.Root, current.Name);
                    bool finalize = restore && current.State == StartupFolderState.RestorePending && !PathPresent(held);
                    string from = restore && !finalize ? held : source, to = restore ? source : held;
                    using (var handle = OpenOrdinary(from, Read | Write | Delete | 0x40000, 0)) // WRITE_DAC for exact inherited-permission restoration
                    using (var file = new FileStream(handle, FileAccess.ReadWrite))
                    {
                        string hash;
                        string originalSecurity = current.Identity.SecurityDescriptor;
                        var identity = StartupIdentity(handle, file, from, cancel, out hash, "Initial exclusive shortcut review", restore ? originalSecurity : null);
                        if (!StartupPayloadMatches(current.Identity, current.Hash, identity, hash) || identity.SecurityDescriptor != current.ObservedAcl ||
                            (!finalize && PathPresent(to))) throw new IOException("Startup shortcut changed or target already exists.");
                        file.Flush(true);
                        var record = new StartupRecord { Version = 2, Id = id, Sid = CurrentSid(), Root = scope.Root, RootEvidence = scope.Evidence, RootSecurity = scope.RootSecurity,
                            Name = current.Name, Identity = current.Identity, Hash = hash, RecordedUtc = DateTime.UtcNow };
                        cancel.ThrowIfCancellationRequested();
                        using (var journalFile = fresh ? WritePrivateRecord(journal, record, true) : new FileStream(OpenOrdinary(journal, Read, ShareRead), FileAccess.Read))
                        {
                            string journalHash;
                            record = ReadStartupRecord(journalFile, journal, cancel, out journalHash);
                            if (!fresh && journalHash != current.JournalHash) throw new IOException("Startup journal changed after review.");
                            if (record.RootSecurity != scope.RootSecurity) throw new IOException("Startup folder permissions changed after the shortcut was reviewed.");
                            string intent = Path.Combine(scope.Backup, id + ".intent");
                            string quarantine = Path.Combine(scope.Backup, id + ".quarantine");
                            using (var quarantineFile = restore && !finalize ? OpenQuarantineEvidence(quarantine, record, journalHash, current.ObservedAcl, cancel) : null)
                            using (var intentFile = restore ? OpenStartupIntent(intent, record, journalHash, cancel) : null)
                            using (var targetDirectory = finalize ? null : scope.OpenRenameTarget(restore))
                            {
                                var checkedIdentity = StartupIdentity(handle, file, from, cancel, out hash, "Shortcut review before known-folder recheck", restore ? originalSecurity : null);
                                if ((!finalize && PathPresent(to)) || (finalize && PathPresent(held)) || !StartupPayloadMatches(record.Identity, record.Hash, checkedIdentity, hash) || checkedIdentity.SecurityDescriptor != current.ObservedAcl)
                                    throw new IOException("Startup shortcut changed before the native rename.");
                                if (currentKnownFolder != null && currentKnownFolder() != scope.Root) throw new IOException("The current user's Startup folder changed.");
                                // A callback or an unrelated same-user process can change a directory's reparse metadata in place.
                                // Keep the exact destination handle pinned and revalidate both directory chains after the callback.
                                using (var rootRecheck = new DirectoryGuard(scope.Root))
                                using (var backupRecheck = new DirectoryGuard(scope.Backup))
                                {
                                    scope.Verify();
                                    scope.VerifyBackup();
                                    if (targetDirectory != null) scope.VerifyRenameTarget(targetDirectory, restore);
                                    checkedIdentity = StartupIdentity(handle, file, from, cancel, out hash, "Final shortcut review before native move", restore ? originalSecurity : null);
                                    if (!StartupPayloadMatches(record.Identity, record.Hash, checkedIdentity, hash) || checkedIdentity.SecurityDescriptor != current.ObservedAcl)
                                        throw new IOException("Startup shortcut changed before the native rename.");
                                    ExplicitPrivateFileSecurity(journalFile);
                                    if (intentFile != null) ExplicitPrivateFileSecurity(intentFile);
                                    if (quarantineFile != null) ExplicitPrivateFileSecurity(quarantineFile);
                                    cancel.ThrowIfCancellationRequested();
                                    if (!finalize) RenameRelativeNoReplace(handle, targetDirectory, Path.GetFileName(to));
                                }
                                file.Flush(true);
                                var moved = StartupIdentity(handle, file, to, CancellationToken.None, out hash, "Shortcut review after native move", originalSecurity);
                                if (!StartupPayloadMatches(record.Identity, record.Hash, moved, hash)) throw new IOException("The quarantined shortcut requires recovery review.");
                                if (restore)
                                {
                                    scope.Verify();
                                    if (moved.SecurityDescriptor != originalSecurity)
                                    {
                                        RestoreStartupSecurity(handle, originalSecurity);
                                        file.Flush(true);
                                        moved = StartupIdentity(handle, file, to, CancellationToken.None, out hash, "Final shortcut permission verification");
                                    }
                                    if (!StartupMatches(record.Identity, record.Hash, moved, hash)) throw new IOException("Original shortcut permissions require recovery review.");
                                    scope.Verify();
                                    string completedPath = Path.Combine(scope.Backup, id + ".restored");
                                    using (var marker = OpenOrPublishStartupMarker(completedPath, new StartupIntent { Version = 2, Id = id, JournalHash = journalHash, Kind = "Restored" }))
                                        ValidateStartupIntent(marker, completedPath, record, journalHash, "Restored", CancellationToken.None);
                                }
                                else using (var evidence = OpenQuarantineEvidence(quarantine, record, journalHash, moved.SecurityDescriptor, CancellationToken.None)) { }
                                var result = StartupRow(scope, record, journalHash);
                                result.State = restore ? StartupFolderState.Restored : StartupFolderState.Disabled;
                                result.CanRestore = !restore;
                                result.ObservedAcl = moved.SecurityDescriptor;
                                return result;
                            }
                        }
                    }
                }
            }
        }
    }
}
