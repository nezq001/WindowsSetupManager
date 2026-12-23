using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public sealed class StorageCleanupCandidate
    {
        public string Path { get; internal set; }
        public string Category { get; internal set; }
        public long SizeBytes { get; internal set; }
        public DateTime LastWriteUtc { get; internal set; }
        internal CleanupFileIdentity Identity;
        internal string Hash;
    }
    public sealed class StorageCleanupPreview
    {
        private readonly StorageCleanupCandidate[] candidates;
        public StorageCleanupCandidate[] Candidates { get { return (StorageCleanupCandidate[])candidates.Clone(); } }
        public int SkippedCount { get; internal set; }
        public int ExaminedCount { get; internal set; }
        public bool IsLimited { get; internal set; }
        public long TotalBytes { get; internal set; }
        public long FreeBytes { get; internal set; }
        public string BackupDirectory { get; internal set; }
        internal string Scope;
        internal StorageCleanupPreview(StorageCleanupCandidate[] rows) { candidates = rows; }
    }
    public sealed class StorageCleanupScanProgress
    {
        public string Category { get; internal set; }
        public int ExaminedCount { get; internal set; }
        public int SkippedCount { get; internal set; }
        public int CandidateCount { get; internal set; }
        public long TotalBytes { get; internal set; }
        public bool IsLimited { get; internal set; }
        public bool IsComplete { get; internal set; }
    }
    public sealed class StorageCleanupHistoryItem
    {
        public StorageCleanupHistoryItem() { FreeBytesBefore = -1; FreeBytesAfter = -1; }
        public string SessionId { get; set; }
        public string ItemId { get; set; }
        public string Path { get; set; }
        public string Category { get; set; }
        public string BackupPath { get; set; }
        public string State { get; set; }
        public string Message { get; set; }
        public long SizeBytes { get; set; }
        public long BackupBytes { get; set; }
        public DateTime CreatedUtc { get; set; }
        public bool CanRestore { get; set; }
        public bool CanReviewRelease { get; set; }
        public bool CanReleaseBackup { get; set; }
        public bool ArchivePresent { get; set; }
        public long ArchiveReleasedBytes { get; set; }
        public long FreeBytesBefore { get; set; }
        public long FreeBytesAfter { get; set; }
        public string Hash { get; set; }
        public string BackupHash { get; set; }
        public CleanupFileIdentity Identity { get; set; }
        internal ReleaseEvidence Review;
    }
    internal sealed class ReleaseEvidence
    {
        public string ItemId { get; set; }
        public string SessionId { get; set; }
        public string Path { get; set; }
        public string ArchiveHash { get; set; }
        public CleanupFileIdentity Original { get; set; }
        public CleanupFileIdentity Archive { get; set; }
        internal bool Matches(ReleaseEvidence other)
        {
            return other != null && ItemId == other.ItemId && SessionId == other.SessionId && Path == other.Path &&
                ArchiveHash == other.ArchiveHash && Original != null && Original.Matches(other.Original) &&
                Original.SecurityDescriptor == other.Original.SecurityDescriptor &&
                Archive != null && Archive.Matches(other.Archive) && Archive.SecurityDescriptor == other.Archive.SecurityDescriptor;
        }
    }
    public sealed class StorageCleanupResult
    {
        public string SessionId { get; internal set; }
        public StorageCleanupHistoryItem[] Items { get; internal set; }
        public long RemovedBytes { get; internal set; }
        public long BackupBytes { get; internal set; }
        public long FreeBytesBefore { get; internal set; }
        public long FreeBytesAfter { get; internal set; }
        public bool IsCancelled { get; internal set; }
        public int SelectedCount { get; internal set; }
    }
    public sealed class CleanupFileIdentity
    {
        public uint Volume { get; set; }
        public ulong Index { get; set; }
        public long Size { get; set; }
        public long Created { get; set; }
        public long Modified { get; set; }
        public uint Attributes { get; set; }
        public string SecurityDescriptor { get; set; }
        internal bool Matches(CleanupFileIdentity other)
        {
            return other != null && Volume == other.Volume && Index == other.Index &&
                Size == other.Size && Created == other.Created && Modified == other.Modified && Attributes == other.Attributes;
        }
    }
    public static class StorageCleanup
    {
        private const int AgeDays = 14, MaxFiles = 2000, MaxVisited = 20000;
        private const long MaxFileBytes = 128L * 1024 * 1024, MaxBytes = 1024L * 1024 * 1024;
        private const long WorkspaceReserve = 32L * 1024 * 1024, WorkspaceFixedOverhead = 1024L * 1024;
        private const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000;
        private const uint Attributes = 0x80, ShareRead = 1, ShareWrite = 2;
        private const uint OpenExisting = 3, CreateNew = 1, OpenReparse = 0x00200000, BackupSemantics = 0x02000000;
        private const uint DirectoryAttribute = 0x10, ReparseAttribute = 0x400;
        private const uint AllowedFileAttributes = 0x80 | 0x20 | 0x100;
        private static readonly object MutationLock = new object();
        private static string LocalDirectory { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
        public static string BackupDirectory { get { return BackupRoot(LocalDirectory); } }
        public static bool CanMutate
        {
            get { using (var identity = WindowsIdentity.GetCurrent()) return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator); }
        }
        private static void RequireNormalUser() { if (!CanMutate) throw new InvalidOperationException("Cleanup requires a non-elevated process."); }
        private static string BackupRoot(string scope) { return Path.Combine(scope, "WindowsSetupManager", "CleanupBackups"); }
        public static StorageCleanupPreview Preview(CancellationToken cancel) { return Preview(LocalDirectory, cancel); }
        public static StorageCleanupPreview Preview(CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress)
        { return Preview(LocalDirectory, cancel, progress); }
        public static StorageCleanupResult Apply(StorageCleanupPreview preview, IEnumerable<StorageCleanupCandidate> selected, CancellationToken cancel)
        { RequireNormalUser(); return Apply(LocalDirectory, preview, selected, cancel); }
        public static StorageCleanupHistoryItem[] History() { return History(LocalDirectory); }
        public static StorageCleanupHistoryItem[] History(CancellationToken cancel) { return History(LocalDirectory, cancel); }
        public static StorageCleanupHistoryItem Restore(StorageCleanupHistoryItem item) { RequireNormalUser(); return Restore(LocalDirectory, item); }
        public static StorageCleanupHistoryItem ReleaseRestoredBackup(StorageCleanupHistoryItem reviewed)
        { RequireNormalUser(); return ReleaseRestoredBackup(LocalDirectory, reviewed); }
        public static StorageCleanupHistoryItem ReviewRestoredBackup(StorageCleanupHistoryItem reviewed)
        { RequireNormalUser(); return ReviewRestoredBackup(LocalDirectory, reviewed); }

        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel)
        { return Preview(scope, cancel, null); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress)
        {
            var rows = new List<StorageCleanupCandidate>();
            int visited = 0, skipped = 0;
            long total = 0;
            bool limited = false;
            DateTime cutoff = DateTime.UtcNow.AddDays(-AgeDays);
            var clock = Stopwatch.StartNew();
            long lastReport = 0;
            int intermediateReports = 0;
            Action<string, bool, bool> report = (category, force, complete) =>
            {
                if (progress == null) return;
                if (!force)
                {
                    // Cap queued UI updates and rate-limit them even on fast volumes.
                    if (intermediateReports >= 120 || clock.ElapsedMilliseconds - lastReport < 250) return;
                    intermediateReports++;
                }
                lastReport = clock.ElapsedMilliseconds;
                progress.Report(new StorageCleanupScanProgress { Category = category, ExaminedCount = visited,
                    SkippedCount = skipped, CandidateCount = rows.Count, TotalBytes = total, IsLimited = limited, IsComplete = complete });
            };
            string lastCategory = null;
            foreach (string category in new[] { "Temp", "Shader", "Thumbnail" })
            {
                if (limited) break;
                cancel.ThrowIfCancellationRequested();
                lastCategory = category;
                report(category, true, false);
                var pending = new Stack<string>();
                pending.Push(CategoryRoot(scope, category));
                while (pending.Count > 0 && !limited)
                {
                    cancel.ThrowIfCancellationRequested();
                    string folder = pending.Pop();
                    if (!Directory.Exists(folder)) continue;
                    try
                    {
                        using (var parents = new DirectoryGuard(folder))
                        foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (visited >= MaxVisited || rows.Count >= MaxFiles || total >= MaxBytes)
                            { limited = true; break; }
                            visited++;
                            try
                            {
                                // Explorer's thumbnail category covers only matching direct files.
                                if (category == "Thumbnail" && !IsThumbnailName(path)) { skipped++; continue; }
                                FileAttributes a = File.GetAttributes(path);
                                if ((a & FileAttributes.ReparsePoint) != 0) { skipped++; continue; }
                                if ((a & FileAttributes.Directory) != 0)
                                {
                                    if (category == "Thumbnail") skipped++;
                                    else pending.Push(path);
                                    continue;
                                }
                                using (SafeFileHandle handle = OpenOrdinary(path, Read, ShareRead))
                                {
                                    CleanupFileIdentity identity = Inspect(handle, path);
                                    DateTime stamp = DateTime.FromFileTimeUtc(identity.Modified);
                                    if (stamp > cutoff || DateTime.FromFileTimeUtc(identity.Created) > cutoff ||
                                        identity.Size <= 0 || identity.Size > MaxFileBytes || identity.Size > MaxBytes - total)
                                    { skipped++; continue; }
                                    using (var stream = new FileStream(handle, FileAccess.Read))
                                    {
                                        identity.SecurityDescriptor = SourceSecurity(stream);
                                        string hash = HashStream(stream, identity.Size, cancel);
                                        if (!identity.Matches(Inspect(handle, path))) { skipped++; continue; }
                                        rows.Add(new StorageCleanupCandidate { Path = path, Category = category, SizeBytes = identity.Size,
                                            LastWriteUtc = stamp, Identity = identity, Hash = hash });
                                        total += identity.Size;
                                    }
                                }
                            }
                            catch (Exception e) { if (!Expected(e)) throw; skipped++; }
                            finally { report(category, false, false); }
                        }
                    }
                    catch (Exception e) { if (!Expected(e)) throw; skipped++; }
                }
            }
            cancel.ThrowIfCancellationRequested();
            report(lastCategory, true, true);
            return new StorageCleanupPreview(rows.ToArray()) { Scope = scope, BackupDirectory = BackupRoot(scope),
                IsLimited = limited, SkippedCount = skipped, TotalBytes = total, ExaminedCount = visited, FreeBytes = FreeBytes(scope) };
        }
        // Items are backed up one at a time. Include conservative gzip growth,
        // filesystem/journal bookkeeping and a reserve for other disk users.
        internal static long WorkspaceBytes(long sourceBytes)
        {
            if (sourceBytes <= 0 || sourceBytes > MaxFileBytes) throw new ArgumentOutOfRangeException("sourceBytes");
            return sourceBytes + (sourceBytes + 99) / 100 + WorkspaceFixedOverhead + WorkspaceReserve;
        }
        internal static bool HasWorkspace(long freeBytes, long sourceBytes)
        { return freeBytes >= WorkspaceBytes(sourceBytes); }
        public static long EstimateWorkspaceBytes(IEnumerable<StorageCleanupCandidate> selected)
        {
            if (selected == null) throw new ArgumentNullException("selected");
            long maximum = 0;
            foreach (var item in selected)
            {
                if (item == null) throw new ArgumentException("Unknown cleanup selection.", "selected");
                maximum = Math.Max(maximum, WorkspaceBytes(item.SizeBytes));
            }
            return maximum;
        }
        internal static StorageCleanupResult Apply(string scope, StorageCleanupPreview preview,
            IEnumerable<StorageCleanupCandidate> selected, CancellationToken cancel)
        { return Apply(scope, preview, selected, cancel, FreeBytes); }
        internal static StorageCleanupResult Apply(string scope, StorageCleanupPreview preview,
            IEnumerable<StorageCleanupCandidate> selected, CancellationToken cancel, Func<string, long> availableSpace)
        {
            if (preview == null || selected == null || !String.Equals(scope, preview.Scope, StringComparison.Ordinal))
                throw new InvalidOperationException("A current cleanup preview is required.");
            var approved = new HashSet<StorageCleanupCandidate>(preview.Candidates);
            var selection = selected.Distinct().ToArray();
            if (selection.Any(x => x == null || !approved.Contains(x))) throw new InvalidOperationException("Unknown preview selection.");
            var result = new StorageCleanupResult { SessionId = Guid.NewGuid().ToString("N"), FreeBytesBefore = FreeBytes(scope) };
            var items = new List<StorageCleanupHistoryItem>();
            lock (MutationLock)
            using (var processLock = new ProcessGuard())
            {
                if (selection.Length > 0 && !cancel.IsCancellationRequested)
                {
                    EnsureBackupRoot(scope);
                    using (var guard = new DirectoryGuard(BackupRoot(scope)))
                    foreach (var candidate in selection)
                    {
                        if (cancel.IsCancellationRequested) break;
                        var item = new StorageCleanupHistoryItem { SessionId = result.SessionId, ItemId = Guid.NewGuid().ToString("N"),
                            Path = candidate.Path, Category = candidate.Category, SizeBytes = candidate.SizeBytes, CreatedUtc = DateTime.UtcNow,
                            Identity = candidate.Identity, Hash = candidate.Hash, State = "Skipped" };
                        item.BackupPath = ArchivePath(scope, item);
                        RemoveOne(scope, item, cancel, availableSpace);
                        items.Add(item);
                    }
                }
            }
            result.Items = items.ToArray();
            result.BackupBytes = items.Sum(i => i.BackupBytes);
            result.RemovedBytes = items.Where(i => i.State == "Removed").Sum(i => i.SizeBytes);
            result.FreeBytesAfter = FreeBytes(scope);
            result.IsCancelled = cancel.IsCancellationRequested;
            result.SelectedCount = selection.Length;
            return result;
        }
        private static void RemoveOne(string scope, StorageCleanupHistoryItem item, CancellationToken cancel, Func<string, long> availableSpace)
        {
            bool ready = false;
            try
            {
                EnsureAllowed(scope, item.Path, item.Category);
                using (var guard = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                using (SafeFileHandle handle = OpenOrdinary(item.Path, Read | Delete, 0))
                {
                    if (!item.Identity.Matches(Inspect(handle, item.Path))) throw new IOException("File changed after preview.");
                    using (var source = new FileStream(handle, FileAccess.Read))
                    {
                        if (HashStream(source, item.SizeBytes, cancel) != item.Hash)
                            throw new IOException("File content changed after preview.");
                        source.Position = 0;
                        if (!HasWorkspace(availableSpace(BackupRoot(scope)), item.SizeBytes))
                            throw new IOException("Insufficient or unavailable backup-volume free space. Required workspace: " +
                                WorkspaceBytes(item.SizeBytes).ToString() + " bytes.");
                        cancel.ThrowIfCancellationRequested();
                        using (var archiveHandle = OpenNative(item.BackupPath, Read | Write | Delete, 0, CreateNew, OpenReparse))
                        using (var archive = new FileStream(archiveHandle, FileAccess.ReadWrite))
                        {
                            try
                            {
                                using (var gzip = new GZipStream(archive, CompressionLevel.Optimal, true))
                                    CopyChecked(source, gzip, item.SizeBytes, cancel);
                                archive.Flush(true);
                                item.BackupBytes = archive.Length;
                                // The archive and journal reside on the source volume. Skip when even
                                // the compressed payload plus conservative bookkeeping would cost more.
                                if (item.BackupBytes + 4096 >= item.SizeBytes) throw new IOException("Compressed backup would not save storage.");
                                Inspect(archiveHandle, item.BackupPath);
                                archive.Position = 0;
                                using (var gzip = new GZipStream(archive, CompressionMode.Decompress, true))
                                    if (HashStream(gzip, item.SizeBytes, cancel) != item.Hash)
                                        throw new IOException("Backup verification failed.");
                                archive.Position = 0;
                                item.BackupHash = HashStream(archive, item.BackupBytes, cancel);
                                PrivateFileSecurity(archive);
                                if (!item.Identity.Matches(Inspect(handle, item.Path)) || SourceSecurity(source) != item.Identity.SecurityDescriptor)
                                    throw new IOException("File changed after preview.");
                                item.State = "BackupReady";
                                item.CanRestore = true;
                                using (var journal = WriteJournal(scope, item))
                                {
                                    ready = true;
                                    item.ArchivePresent = true;
                                    cancel.ThrowIfCancellationRequested();
                                    if (!item.Identity.Matches(Inspect(handle, item.Path)) || SourceSecurity(source) != item.Identity.SecurityDescriptor)
                                        throw new IOException("File changed after backup.");
                                    MarkDelete(handle);
                                    // Hold both verified backup and durable journal open until the source handle closes.
                                    source.Dispose();
                                }
                            }
                            catch
                            {
                                if (!ready) { MarkDelete(archiveHandle); item.BackupBytes = 0; }
                                throw;
                            }
                        }
                    }
                }
                item.State = "Removed";
                item.Message = "";
                WriteMarker(scope, item, "removed");
            }
            catch (Exception e)
            {
                if (!Expected(e) && !(e is OperationCanceledException)) throw;
                item.State = ready ? "Uncertain" : "Skipped";
                item.CanRestore = ready;
                item.Message = e.Message;
            }
        }
        internal static StorageCleanupHistoryItem[] History(string scope)
        { return History(scope, CancellationToken.None); }
        internal static StorageCleanupHistoryItem[] History(string scope, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            string root = BackupRoot(scope);
            try
            {
                var attributes=File.GetAttributes(root);
                if((attributes&FileAttributes.Directory)==0||(attributes&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Cleanup backup directory is not an ordinary directory.");
            }
            catch(FileNotFoundException){cancel.ThrowIfCancellationRequested();return new StorageCleanupHistoryItem[0];}
            catch(DirectoryNotFoundException){cancel.ThrowIfCancellationRequested();return new StorageCleanupHistoryItem[0];}
            // History is read-only, but shares the mutation locks to observe a
            // coherent journal. A superseded UI request need not wait for cleanup.
            cancel.ThrowIfCancellationRequested();
            while (!Monitor.TryEnter(MutationLock, 50)) cancel.ThrowIfCancellationRequested();
            try
            {
                cancel.ThrowIfCancellationRequested();
                using (var processLock = new ProcessGuard(cancel))
                {
                    cancel.ThrowIfCancellationRequested();
                    using (var guard = new DirectoryGuard(root))
                    {
                        VerifyPrivateBackup(scope);
                        var items = new List<StorageCleanupHistoryItem>();
                        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        cancel.ThrowIfCancellationRequested();
                        foreach (string path in Directory.EnumerateFileSystemEntries(root, "*.json"))
                        {
                            cancel.ThrowIfCancellationRequested();
                            string id = Path.GetFileNameWithoutExtension(path);
                            if (!String.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase) ||
                                !ValidId(id) || !known.Add(id)) continue;
                            try
                            {
                                var item = ReadJournal(scope, path);
                                Reconcile(scope, item, cancel);
                                items.Add(item);
                            }
                            catch (Exception e)
                            {
                                if (!Expected(e) && !(e is FormatException) && !(e is OverflowException) && !(e is InvalidCastException)) throw;
                                cancel.ThrowIfCancellationRequested();
                                items.Add(UnavailableHistoryItem(scope, id, path));
                            }
                        }
                        cancel.ThrowIfCancellationRequested();
                        foreach (string archive in Directory.EnumerateFileSystemEntries(root, "*.gz"))
                        {
                            cancel.ThrowIfCancellationRequested();
                            string id = Path.GetFileNameWithoutExtension(archive);
                            if (!String.Equals(Path.GetExtension(archive), ".gz", StringComparison.OrdinalIgnoreCase) ||
                                !ValidId(id) || !known.Add(id)) continue;
                            items.Add(UnavailableHistoryItem(scope, id, null));
                        }
                        cancel.ThrowIfCancellationRequested();
                        var ordered = items.OrderByDescending(i => i.CreatedUtc).ToArray();
                        cancel.ThrowIfCancellationRequested();
                        return ordered;
                    }
                }
            }
            finally { Monitor.Exit(MutationLock); }
        }
        private static StorageCleanupHistoryItem UnavailableHistoryItem(string scope, string id, string journal)
        {
            // Never copy fields, exception details or paths from an unreadable
            // journal. Only use the enumerated GUID and private backup directory.
            var item = new StorageCleanupHistoryItem { ItemId = id, Category = "Unknown", State = "Uncertain",
                Message = journal == null ? "Archive has no readable completed journal. Original path cannot be verified." :
                    "Cleanup journal is unreadable or invalid. Original path cannot be verified." };
            item.BackupPath = ArchivePath(scope, item);
            item.Path = journal ?? item.BackupPath;
            try
            {
                item.ArchivePresent = PathPresent(item.BackupPath);
                if (!item.ArchivePresent) item.State = "BackupUnavailable";
            }
            catch (Exception e) { if (!Expected(e)) throw; }
            if (item.ArchivePresent)
            {
                try
                {
                    using (var handle = OpenOrdinary(item.BackupPath, Read, ShareRead))
                    using (var stream = new FileStream(handle, FileAccess.Read))
                    {
                        var info = Inspect(handle, item.BackupPath);
                        PrivateFileSecurity(stream);
                        item.BackupBytes = info.Size;
                        item.CreatedUtc = DateTime.FromFileTimeUtc(info.Created);
                    }
                }
                catch (Exception e) { if (!Expected(e)) throw; }
            }
            if (item.CreatedUtc == DateTime.MinValue && journal != null)
            {
                try
                {
                    using (var handle = OpenOrdinary(journal, Read, ShareRead))
                    using (var stream = new FileStream(handle, FileAccess.Read))
                    {
                        var info = Inspect(handle, journal);
                        PrivateFileSecurity(stream);
                        item.CreatedUtc = DateTime.FromFileTimeUtc(info.Created);
                    }
                }
                catch (Exception e) { if (!Expected(e)) throw; }
            }
            return item;
        }
        internal static StorageCleanupHistoryItem Restore(string scope, StorageCleanupHistoryItem requested)
        {
            if (requested == null || !ValidId(requested.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            lock (MutationLock)
            using (var processLock = new ProcessGuard())
            using (var backups = new DirectoryGuard(BackupRoot(scope)))
            {
                VerifyPrivateBackup(scope);
                var item = ReadJournal(scope, JournalPath(scope, requested));
                if (!ReviewedJournalMatches(item, requested))
                    throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                Reconcile(scope, item);
                if (!item.CanRestore) return item;
                try
                {
                    VerifyArchive(item, CancellationToken.None);
                    using (var parents = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                    {
                        if (PathPresent(item.Path))
                        {
                            if (!OriginalMatches(item)) throw new IOException("A different file already exists at the original path.");
                        }
                        else
                        {
                            string temporary = Path.Combine(Path.GetDirectoryName(item.Path), ".wsm-restore-" + Guid.NewGuid().ToString("N"));
                            using (SafeFileHandle handle = OpenNative(temporary, Read | Write | Delete, 0, CreateNew, OpenReparse))
                            using (var output = new FileStream(handle, FileAccess.ReadWrite))
                            {
                                try
                                {
                                    if (SourceSecurity(output) != item.Identity.SecurityDescriptor)
                                        throw new IOException("Original security permissions no longer match the parent directory.");
                                    using (var archive = OpenArchive(item))
                                    using (var gzip = new GZipStream(archive, CompressionMode.Decompress))
                                        CopyChecked(gzip, output, item.SizeBytes, CancellationToken.None);
                                    output.Flush(true);
                                    output.Position = 0;
                                    if (HashStream(output, item.SizeBytes, CancellationToken.None) != item.Hash)
                                        throw new IOException("Restored content did not match the backup.");
                                    SetOriginalMetadata(handle, item.Identity);
                                    Rename(handle, item.Path);
                                    VerifyPath(handle, item.Path);
                                }
                                catch { MarkDelete(handle); throw; }
                            }
                        }
                    }
                    if (!OriginalMatches(item)) throw new IOException("Restored file readback differs from the backup.");
                    item.State = "Restored";
                    item.CanRestore = false;
                    WriteMarker(scope, item, "restored");
                    Reconcile(scope, item);
                }
                catch (Exception e)
                {
                    if (!Expected(e)) throw;
                    item.State = "Conflict";
                    item.Message = e.Message;
                    item.CanRestore = true;
                }
                return item;
            }
        }
        private static void Reconcile(string scope, StorageCleanupHistoryItem item)
        { Reconcile(scope, item, CancellationToken.None); }
        private static void Reconcile(string scope, StorageCleanupHistoryItem item, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            item.CanRestore = false;
            item.CanReviewRelease = false;
            item.CanReleaseBackup = false;
            item.ArchiveReleasedBytes = 0;
            item.Review = null;
            try
            {
                item.ArchivePresent = PathPresent(item.BackupPath);
                if (MarkerExists(scope, item, "restored"))
                {
                    ReconcileRestored(scope, item);
                    cancel.ThrowIfCancellationRequested();
                    return;
                }
                using (var archive = OpenArchive(item))
                    if (archive.Length != item.BackupBytes) throw new IOException("Backup size changed.");
                using (var guard = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                {
                    if (PathPresent(item.Path))
                    {
                        if (OriginalMatches(item, cancel))
                        {
                            item.State = MarkerExists(scope, item, "removed") ? "Restored" : "BackupReady";
                            item.CanRestore = item.State != "Restored";
                        }
                        else { item.State = "Conflict"; item.CanRestore = true; }
                    }
                    else
                    {
                        item.State = MarkerExists(scope, item, "removed") ? "Removed" : "Uncertain";
                        item.CanRestore = true;
                    }
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                item.State = "Conflict"; item.Message = e.Message;
            }
            cancel.ThrowIfCancellationRequested();
        }
        private static bool ReviewedJournalMatches(StorageCleanupHistoryItem item, StorageCleanupHistoryItem reviewed)
        {
            return item.SessionId == reviewed.SessionId && item.Path == reviewed.Path &&
                item.Category == reviewed.Category && item.BackupPath == reviewed.BackupPath &&
                item.Hash == reviewed.Hash && item.BackupHash == reviewed.BackupHash && item.SizeBytes == reviewed.SizeBytes &&
                item.BackupBytes == reviewed.BackupBytes && item.Identity.Matches(reviewed.Identity) &&
                item.Identity.SecurityDescriptor == reviewed.Identity.SecurityDescriptor;
        }
        private static void ReconcileRestored(string scope, StorageCleanupHistoryItem item)
        {
            item.State = "Restored";
            ReleaseEvidence intent = null;
            try
            {
                if (PathPresent(ReleaseIntentPath(scope, item))) item.State = "ReleasePending";
                intent = ReadReleaseIntent(scope, item);
                bool releasedMarker = MarkerExists(scope, item, "released");
                if (!item.ArchivePresent)
                {
                    item.State = intent != null ? "Released" : "BackupUnavailable";
                    item.Message = intent != null ? "Release intent recorded and archive absent." : "Backup archive is missing.";
                    return;
                }
                if (releasedMarker)
                {
                    item.State = "BackupUnavailable";
                    item.Message = "A different entry occupies the archive path after release. It will be retained.";
                    return;
                }
                item.State = "BackupUnavailable";
                using (var archiveHandle = OpenOrdinary(item.BackupPath, Read, ShareRead))
                using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                {
                    var archiveIdentity = ReleaseArchiveIdentity(item, archiveHandle, archive);
                    item.State = intent != null ? "ReleasePending" : "Restored";
                    using (var parents = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                    using (var originalHandle = OpenOrdinary(item.Path, Read, ShareRead))
                    using (var original = new FileStream(originalHandle, FileAccess.Read))
                    {
                        var originalIdentity = RestoredOriginalIdentity(item, originalHandle, original);
                        if (intent != null && (!intent.Original.Matches(originalIdentity) ||
                            intent.Original.SecurityDescriptor != originalIdentity.SecurityDescriptor ||
                            !intent.Archive.Matches(archiveIdentity) || intent.Archive.SecurityDescriptor != archiveIdentity.SecurityDescriptor))
                            throw new IOException("Files differ from the interrupted release intent.");
                        item.CanReviewRelease = true;
                        item.Message = "";
                    }
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                item.Message = e.Message;
                if (!item.ArchivePresent) item.State = "BackupUnavailable";
            }
        }
        internal static StorageCleanupHistoryItem ReviewRestoredBackup(string scope, StorageCleanupHistoryItem reviewed)
        {
            if (reviewed == null || !ValidId(reviewed.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            lock (MutationLock)
            using (var processLock = new ProcessGuard())
            using (var backups = new DirectoryGuard(BackupRoot(scope)))
            {
                VerifyPrivateBackup(scope);
                var item = ReadJournal(scope, JournalPath(scope, reviewed));
                if (!ReviewedJournalMatches(item, reviewed))
                    throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                Reconcile(scope, item);
                if (!item.CanReviewRelease) return item;
                try
                {
                    var intent = ReadReleaseIntent(scope, item);
                    using (var parents = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                    using (var originalHandle = OpenOrdinary(item.Path, Read, ShareRead))
                    using (var original = new FileStream(originalHandle, FileAccess.Read))
                    using (var archiveHandle = OpenOrdinary(item.BackupPath, Read, ShareRead))
                    using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                    {
                        var originalIdentity = VerifyRestoredOriginal(item, originalHandle, original);
                        string archiveHash;
                        CleanupFileIdentity archiveIdentity;
                        try { archiveIdentity = VerifyReleaseArchive(item, archiveHandle, archive, out archiveHash); }
                        catch (Exception e)
                        {
                            if (!Expected(e)) throw;
                            item.State = "BackupUnavailable"; item.Message = e.Message;
                            return item;
                        }
                        var evidence = new ReleaseEvidence { ItemId = item.ItemId, SessionId = item.SessionId, Path = item.Path,
                            Original = originalIdentity, Archive = archiveIdentity, ArchiveHash = archiveHash };
                        if (intent != null && !intent.Matches(evidence))
                            throw new IOException("Files differ from the interrupted release intent.");
                        item.Review = evidence;
                        item.CanReleaseBackup = true;
                    }
                }
                catch (Exception e)
                {
                    if (!Expected(e)) throw;
                    item.Message = e.Message;
                }
                return item;
            }
        }
        internal static StorageCleanupHistoryItem ReleaseRestoredBackup(string scope, StorageCleanupHistoryItem reviewed)
        {
            if (reviewed == null || !ValidId(reviewed.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            lock (MutationLock)
            using (var processLock = new ProcessGuard())
            using (var backups = new DirectoryGuard(BackupRoot(scope)))
            {
                VerifyPrivateBackup(scope);
                var item = ReadJournal(scope, JournalPath(scope, reviewed));
                if (!ReviewedJournalMatches(item, reviewed))
                    throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                Reconcile(scope, item);
                item.FreeBytesBefore = FreeBytes(scope);
                if (item.State == "Released") { item.FreeBytesAfter = FreeBytes(scope); return item; }
                if (!MarkerExists(scope, item, "restored") || !reviewed.CanReleaseBackup ||
                    !item.CanReviewRelease || reviewed.Review == null)
                    throw new InvalidOperationException("The reviewed restored file or backup has changed or is unavailable. Refresh the history.");
                bool removed = false;
                bool intentStarted = false;
                string failure = null;
                try
                {
                    using (var parents = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                    using (var originalHandle = OpenOrdinary(item.Path, Read, 0))
                    using (var original = new FileStream(originalHandle, FileAccess.Read))
                    using (var archiveHandle = OpenOrdinary(item.BackupPath, Read | Delete, 0))
                    using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                    {
                        string archiveHash;
                        var evidence = new ReleaseEvidence { ItemId = item.ItemId, SessionId = item.SessionId, Path = item.Path,
                            Original = VerifyRestoredOriginal(item, originalHandle, original),
                            Archive = VerifyReleaseArchive(item, archiveHandle, archive, out archiveHash), ArchiveHash = archiveHash };
                        if (!reviewed.Review.Matches(evidence))
                            throw new IOException("The reviewed restored file or archive has changed.");
                        using (var intent = OpenReleaseIntent(scope, item, evidence))
                        {
                            intentStarted = true;
                            original.Position = 0;
                            var finalOriginal = VerifyRestoredOriginal(item, originalHandle, original);
                            if (!evidence.Original.Matches(finalOriginal) ||
                                finalOriginal.SecurityDescriptor != evidence.Original.SecurityDescriptor ||
                                !evidence.Archive.Matches(Inspect(archiveHandle, item.BackupPath)) ||
                                PrivateFileSecurity(archive) != evidence.Archive.SecurityDescriptor ||
                                !MarkerExists(scope, item, "restored"))
                                throw new IOException("The restored file or backup changed during release.");
                            MarkDelete(archiveHandle);
                            archive.Dispose();
                            if (PathPresent(item.BackupPath)) throw new IOException("Archive removal could not be confirmed.");
                            removed = true;
                        }
                        WriteMarker(scope, item, "released");
                    }
                }
                catch (Exception e)
                {
                    if (!Expected(e)) throw;
                    if (!intentStarted) throw new InvalidOperationException("The reviewed restored file or backup could not be verified. " + e.Message, e);
                    failure = e.Message;
                }
                Reconcile(scope, item);
                if (item.State != "Released" && !String.IsNullOrEmpty(failure)) item.Message = failure;
                item.ArchiveReleasedBytes = removed ? item.BackupBytes : 0;
                item.FreeBytesAfter = FreeBytes(scope);
                return item;
            }
        }
        private static CleanupFileIdentity VerifyRestoredOriginal(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream stream)
        {
            var identity = RestoredOriginalIdentity(item, handle, stream);
            if (HashStream(stream, item.SizeBytes, CancellationToken.None) != item.Hash ||
                !identity.Matches(Inspect(handle, item.Path)) || SourceSecurity(stream) != identity.SecurityDescriptor)
                throw new IOException("The restored original differs from the verified backup.");
            return identity;
        }
        private static CleanupFileIdentity RestoredOriginalIdentity(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream stream)
        {
            var identity = Inspect(handle, item.Path);
            identity.SecurityDescriptor = SourceSecurity(stream);
            if (identity.Size != item.SizeBytes || identity.Created != item.Identity.Created ||
                identity.Modified != item.Identity.Modified || identity.Attributes != item.Identity.Attributes ||
                identity.SecurityDescriptor != item.Identity.SecurityDescriptor)
                throw new IOException("The restored original differs from the verified backup.");
            return identity;
        }
        private static CleanupFileIdentity VerifyReleaseArchive(StorageCleanupHistoryItem item, SafeFileHandle handle,
            FileStream archive, out string hash)
        {
            var identity = ReleaseArchiveIdentity(item, handle, archive);
            hash = HashStream(archive, item.BackupBytes, CancellationToken.None);
            if (item.BackupHash != null && hash != item.BackupHash) throw new IOException("Compressed backup hash changed.");
            archive.Position = 0;
            using (var gzip = new GZipStream(archive, CompressionMode.Decompress, true))
                if (HashStream(gzip, item.SizeBytes, CancellationToken.None) != item.Hash)
                    throw new IOException("Backup verification failed.");
            if (!identity.Matches(Inspect(handle, item.BackupPath)) || PrivateFileSecurity(archive) != identity.SecurityDescriptor)
                throw new IOException("Backup archive changed during verification.");
            return identity;
        }
        private static CleanupFileIdentity ReleaseArchiveIdentity(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream archive)
        {
            var identity = Inspect(handle, item.BackupPath);
            identity.SecurityDescriptor = PrivateFileSecurity(archive);
            if (identity.Size != item.BackupBytes) throw new IOException("Backup size changed.");
            return identity;
        }
        private static string ReleaseIntentPath(string scope, StorageCleanupHistoryItem item)
        { return MarkerPath(scope, item, "release-intent"); }
        private static ReleaseEvidence ReadReleaseIntent(string scope, StorageCleanupHistoryItem item)
        {
            string path = ReleaseIntentPath(scope, item);
            if (!PathPresent(path)) return null;
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var stream = new FileStream(handle, FileAccess.Read))
                return ReadReleaseIntent(item, path, handle, stream);
        }
        private static ReleaseEvidence ReadReleaseIntent(StorageCleanupHistoryItem item, string path, SafeFileHandle handle, FileStream stream)
        {
            long size = Inspect(handle, path).Size;
            PrivateFileSecurity(stream);
            if (size <= 0 || size > 32768) throw new IOException("Invalid backup release intent.");
            ReleaseEvidence evidence;
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, true))
                evidence = new JavaScriptSerializer().Deserialize<ReleaseEvidence>(reader.ReadToEnd());
            if (evidence == null || evidence.ItemId != item.ItemId || evidence.SessionId != item.SessionId ||
                evidence.Path != item.Path || evidence.Original == null || evidence.Archive == null ||
                evidence.Archive.Size != item.BackupBytes || evidence.Original.Size != item.SizeBytes ||
                evidence.Original.Created != item.Identity.Created || evidence.Original.Modified != item.Identity.Modified ||
                evidence.Original.Attributes != item.Identity.Attributes ||
                evidence.Original.SecurityDescriptor != item.Identity.SecurityDescriptor ||
                String.IsNullOrEmpty(evidence.Archive.SecurityDescriptor) || !ValidHash(evidence.ArchiveHash) ||
                (item.BackupHash != null && evidence.ArchiveHash != item.BackupHash))
                throw new IOException("Invalid backup release intent.");
            return evidence;
        }
        private static FileStream OpenReleaseIntent(string scope, StorageCleanupHistoryItem item, ReleaseEvidence evidence)
        {
            string path = ReleaseIntentPath(scope, item);
            if (PathPresent(path))
            {
                var existingHandle = OpenOrdinary(path, Read, 0);
                var existing = new FileStream(existingHandle, FileAccess.Read);
                try
                {
                    if (!evidence.Matches(ReadReleaseIntent(item, path, existingHandle, existing)))
                        throw new IOException("Files differ from the interrupted release intent.");
                    return existing;
                }
                catch { existing.Dispose(); throw; }
            }
            var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(evidence));
            var handle = OpenNative(path, Read | Write | Delete, 0, CreateNew, OpenReparse);
            var stream = new FileStream(handle, FileAccess.ReadWrite);
            try
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
                stream.Position = 0;
                if (!evidence.Matches(ReadReleaseIntent(item, path, handle, stream)))
                    throw new IOException("Backup release intent verification failed.");
                return stream;
            }
            catch { try { MarkDelete(handle); } finally { stream.Dispose(); } throw; }
        }
        private static bool ValidHash(string hash)
        { return hash != null && hash.Length == 64 && hash.All(c => c >= '0' && c <= '9' || c >= 'A' && c <= 'F'); }
        private static bool OriginalMatches(StorageCleanupHistoryItem item)
        { return OriginalMatches(item, CancellationToken.None); }
        private static bool OriginalMatches(StorageCleanupHistoryItem item, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using (SafeFileHandle handle = OpenOrdinary(item.Path, Read, ShareRead))
                {
                    var identity = Inspect(handle, item.Path);
                    if (identity.Size != item.SizeBytes || identity.Created != item.Identity.Created ||
                        identity.Modified != item.Identity.Modified || identity.Attributes != item.Identity.Attributes) return false;
                    using (var stream = new FileStream(handle, FileAccess.Read))
                        return SourceSecurity(stream) == item.Identity.SecurityDescriptor && HashStream(stream, item.SizeBytes, cancel) == item.Hash;
                }
            }
            catch (Exception e) { if (!Expected(e)) throw; return false; }
        }
        private static FileStream OpenArchive(StorageCleanupHistoryItem item)
        {
            SafeFileHandle handle = OpenOrdinary(item.BackupPath, Read, ShareRead);
            try { Inspect(handle, item.BackupPath); return new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
        }
        private static void VerifyArchive(StorageCleanupHistoryItem item, CancellationToken cancel)
        {
            using (var archive = OpenArchive(item))
            using (var gzip = new GZipStream(archive, CompressionMode.Decompress))
            {
                if (archive.Length != item.BackupBytes || HashStream(gzip, item.SizeBytes, cancel) != item.Hash)
                    throw new IOException("Backup verification failed.");
            }
        }
        private static string HashStream(Stream source, long length, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using (var sha = SHA256.Create())
            {
                var buffer = new byte[65536];
                long count = 0;
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    count += read;
                    if (count > length) throw new IOException("Unexpected file size.");
                    sha.TransformBlock(buffer, 0, read, buffer, 0);
                }
                cancel.ThrowIfCancellationRequested();
                if (count != length) throw new IOException("Unexpected file size.");
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }
        private static void CopyChecked(Stream from, Stream to, long length, CancellationToken cancel)
        {
            byte[] buffer = new byte[65536];
            long count = 0;
            int read;
            while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancel.ThrowIfCancellationRequested();
                count += read;
                if (count > length) throw new IOException("Unexpected file size.");
                to.Write(buffer, 0, read);
            }
            if (count != length) throw new IOException("Unexpected file size.");
        }
        private static string CategoryRoot(string scope, string category)
        {
            if (category == "Temp") return Path.Combine(scope, "Temp");
            if (category == "Shader") return Path.Combine(scope, "D3DSCache");
            if (category == "Thumbnail") return Path.Combine(scope, "Microsoft", "Windows", "Explorer");
            throw new ArgumentException("Unknown cleanup category.");
        }
        private static bool IsThumbnailName(string path)
        {
            string name = Path.GetFileName(path);
            return name.Length > "thumbcache_.db".Length && name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".db", StringComparison.OrdinalIgnoreCase);
        }
        private static void EnsureAllowed(string scope, string path, string category)
        {
            string categoryRoot = CategoryRoot(scope, category), root = categoryRoot + Path.DirectorySeparatorChar;
            if (!String.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
                !path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                path.Substring(root.Length).IndexOf(':') >= 0)
                throw new IOException("Path is outside the cleanup allowlist.");
            if (category == "Thumbnail" && (!String.Equals(Path.GetDirectoryName(path), categoryRoot, StringComparison.OrdinalIgnoreCase) ||
                !IsThumbnailName(path))) throw new IOException("Path is outside the thumbnail cache allowlist.");
        }
        private static void EnsureBackupRoot(string scope)
        {
            using (var local = new DirectoryGuard(scope))
            {
                string app = Path.Combine(scope, "WindowsSetupManager");
                Directory.CreateDirectory(app);
                using (var appGuard = new DirectoryGuard(app))
                {
                    var security = new DirectorySecurity();
                    security.SetAccessRuleProtection(true, false);
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        security.SetOwner(identity.User);
                        security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                    }
                    Directory.CreateDirectory(BackupRoot(scope), security);
                    using (var backup = new DirectoryGuard(BackupRoot(scope))) VerifyPrivateBackup(scope);
                }
            }
        }
        private static string SourceSecurity(FileStream stream)
        {
            var security = stream.GetAccessControl();
            using (var identity = WindowsIdentity.GetCurrent())
                // A new file inherits the token's default owner. Require that same owner
                // so restore cannot silently substitute a different security descriptor.
                if (identity.Owner==null || !identity.Owner.Equals(security.GetOwner(typeof(SecurityIdentifier))) ||
                    security.AreAccessRulesProtected || security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count != 0)
                    throw new IOException("File ownership or explicit permissions are unsupported.");
            return security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        }
        private static void VerifyPrivateBackup(string scope)
        {
            var security = Directory.GetAccessControl(BackupRoot(scope));
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (!identity.User.Equals(security.GetOwner(typeof(SecurityIdentifier))) || !security.AreAccessRulesProtected)
                    throw new IOException("Backup directory must have private permissions.");
                bool ownerAllowed = false;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (!identity.User.Equals(rule.IdentityReference))
                        throw new IOException("Backup directory must have private permissions.");
                    if (rule.AccessControlType == AccessControlType.Allow &&
                        (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl &&
                        (rule.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) ==
                        (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit) && rule.PropagationFlags == PropagationFlags.None)
                        ownerAllowed = true;
                }
                if (!ownerAllowed) throw new IOException("Backup directory must have private permissions.");
            }
        }
        private static string PrivateFileSecurity(FileStream stream)
        {
            var security = stream.GetAccessControl();
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var owner = security.GetOwner(typeof(SecurityIdentifier));
                if (!identity.User.Equals(owner) && !identity.Owner.Equals(owner))
                    throw new IOException("Backup file ownership could not be verified.");
                bool ownerAllowed = false;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (!identity.User.Equals(rule.IdentityReference))
                        throw new IOException("Backup file permissions are not private.");
                    if (rule.AccessControlType == AccessControlType.Allow &&
                        (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                        ownerAllowed = true;
                }
                if (!ownerAllowed) throw new IOException("Backup file permissions are not private.");
            }
            return security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        }
        private static bool ValidId(string id) { Guid parsed; return id != null && id.Length == 32 && Guid.TryParseExact(id, "N", out parsed) && parsed != Guid.Empty; }
        private static string ArchivePath(string scope, StorageCleanupHistoryItem item) { return Path.Combine(BackupRoot(scope), item.ItemId + ".gz"); }
        private static string JournalPath(string scope, StorageCleanupHistoryItem item) { return Path.Combine(BackupRoot(scope), item.ItemId + ".json"); }
        private static string MarkerPath(string scope, StorageCleanupHistoryItem item, string state) { return Path.Combine(BackupRoot(scope), item.ItemId + "." + state); }
        private static FileStream WriteJournal(string scope, StorageCleanupHistoryItem item)
        {
            byte[] json = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(item));
            var handle = OpenNative(JournalPath(scope, item), Read | Write | Delete, 0, CreateNew, OpenReparse);
            var file = new FileStream(handle, FileAccess.ReadWrite);
            try
            {
                file.Write(json, 0, json.Length);
                file.Flush(true);
                Inspect(handle, JournalPath(scope, item));
                PrivateFileSecurity(file);
                return file;
            }
            catch { try { MarkDelete(handle); } finally { file.Dispose(); } throw; }
        }
        private static StorageCleanupHistoryItem ReadJournal(string scope, string path)
        {
            string json;
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var stream = new FileStream(handle, FileAccess.Read))
            {
                if (Inspect(handle, path).Size > 32768) throw new IOException("Invalid cleanup journal.");
                PrivateFileSecurity(stream);
                using (var reader = new StreamReader(stream, Encoding.UTF8)) json = reader.ReadToEnd();
            }
            var item = new JavaScriptSerializer().Deserialize<StorageCleanupHistoryItem>(json);
            if (item == null || !ValidId(item.ItemId) || !ValidId(item.SessionId) ||
                !String.Equals(path, JournalPath(scope, item), StringComparison.OrdinalIgnoreCase) ||
                item.Identity == null || String.IsNullOrEmpty(item.Identity.SecurityDescriptor) || item.SizeBytes <= 0 || item.SizeBytes > MaxFileBytes ||
                item.Identity.Size != item.SizeBytes || !ValidHash(item.Hash) || (item.BackupHash != null && !ValidHash(item.BackupHash)) ||
                item.BackupBytes <= 0 || item.State != "BackupReady")
                throw new IOException("Invalid cleanup journal.");
            EnsureAllowed(scope, item.Path, item.Category);
            item.BackupPath = ArchivePath(scope, item);
            item.Message = "";
            item.FreeBytesBefore = -1;
            item.FreeBytesAfter = -1;
            return item;
        }
        private static void WriteMarker(string scope, StorageCleanupHistoryItem item, string state)
        {
            string path = MarkerPath(scope, item, state);
            if (MarkerExists(scope, item, state)) return;
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.WriteByte(1); stream.Flush(true); }
        }
        private static bool MarkerExists(string scope, StorageCleanupHistoryItem item, string state)
        {
            string path = MarkerPath(scope, item, state);
            try
            {
                using (var h = OpenOrdinary(path, Read, ShareRead))
                {
                    if (Inspect(h, path).Size != 1) return false;
                    using (var stream = new FileStream(h, FileAccess.Read))
                    {
                        PrivateFileSecurity(stream);
                        return stream.ReadByte() == 1;
                    }
                }
            }
            catch (Exception e) { if (!Expected(e)) throw; return false; }
        }
        private static bool PathPresent(string path)
        {
            try { File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
        }
        private static long FreeBytes(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace; }
            catch (Exception e) { if (!Expected(e)) throw; return -1; }
        }
        private static bool Expected(Exception e)
        { return e is IOException || e is InvalidDataException || e is UnauthorizedAccessException || e is Win32Exception ||
            e is ArgumentException || e is InvalidOperationException || e is System.Security.SecurityException || e is NotSupportedException; }
        private sealed class ProcessGuard : IDisposable
        {
            private readonly Mutex mutex;
            internal ProcessGuard() : this(CancellationToken.None) { }
            internal ProcessGuard(CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                string sid;
                using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
                mutex = new Mutex(false, @"Global\Winquora-Cleanup-" + sid);
                try
                {
                    var deadline = Stopwatch.StartNew();
                    while (true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int remaining = (int)(2000 - deadline.ElapsedMilliseconds);
                        if (remaining <= 0) throw new IOException("Another cleanup operation is running.");
                        if (mutex.WaitOne(Math.Min(100, remaining))) break;
                    }
                }
                catch (AbandonedMutexException) { }
                catch { mutex.Dispose(); throw; }
            }
            public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
        }
        private sealed class DirectoryGuard : IDisposable
        {
            private readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();
            internal DirectoryGuard(string directory)
            {
                try
                {
                    string root = Path.GetPathRoot(directory);
                    if (root == null || root.Length != 3 || root[1] != ':' || new DriveInfo(root).DriveType != DriveType.Fixed)
                        throw new IOException("Only local fixed drives are supported.");
                    string current = root;
                    foreach (string part in directory.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        current = Path.Combine(current, part);
                        SafeFileHandle handle = OpenNative(current, Attributes, ShareRead | ShareWrite, OpenExisting, OpenReparse | BackupSemantics);
                        handles.Add(handle);
                        var info = Info(handle);
                        if ((info.Attributes & (DirectoryAttribute | ReparseAttribute)) != DirectoryAttribute)
                            throw new IOException("A directory is redirected or invalid.");
                        VerifyPath(handle, current);
                    }
                }
                catch { Dispose(); throw; }
            }
            public void Dispose()
            { for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose(); }
        }
        private static SafeFileHandle OpenOrdinary(string path, uint access, uint share)
        { return OpenNative(path, access, share, OpenExisting, OpenReparse); }
        private static SafeFileHandle OpenNative(string path, uint access, uint share, uint disposition, uint flags)
        {
            SafeFileHandle handle = CreateFile(path, access, share, IntPtr.Zero, disposition, flags, IntPtr.Zero);
            if (handle.IsInvalid) { int code = Marshal.GetLastWin32Error(); handle.Dispose(); throw new Win32Exception(code); }
            return handle;
        }
        private static CleanupFileIdentity Inspect(SafeFileHandle handle, string path)
        {
            var info = Info(handle);
            if (GetFileType(handle) != 1 || (info.Attributes & ~AllowedFileAttributes) != 0 || info.Links != 1)
                throw new IOException("Unsupported file type, attributes or hard links.");
            VerifyPath(handle, path);
            VerifySingleStream(handle);
            return new CleanupFileIdentity { Volume = info.Volume, Index = ((ulong)info.IndexHigh << 32) | info.IndexLow,
                Size = ((long)info.SizeHigh << 32) | info.SizeLow, Created = info.Created.Value,
                Modified = info.Modified.Value, Attributes = info.Attributes };
        }
        private static void VerifyPath(SafeFileHandle handle, string expected)
        {
            var result = new StringBuilder(32768);
            uint size = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 0);
            if (size == 0 || size >= result.Capacity || !String.Equals(result.ToString(), @"\\?\" + expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Canonical path could not be verified.");
        }
        private static void VerifySingleStream(SafeFileHandle handle)
        {
            IntPtr buffer = Marshal.AllocHGlobal(65536);
            try
            {
                if (!GetFileInformationByHandleEx(handle, 7, buffer, 65536))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                int nameBytes = Marshal.ReadInt32(buffer, 4);
                if (Marshal.ReadInt32(buffer) != 0 || nameBytes != 14 ||
                    Marshal.PtrToStringUni(IntPtr.Add(buffer, 24), nameBytes / 2) != "::$DATA")
                    throw new IOException("Alternate data streams are unsupported.");
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        private static NativeInfo Info(SafeFileHandle handle)
        {
            NativeInfo info;
            if (!GetFileInformationByHandle(handle, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return info;
        }
        private static void MarkDelete(SafeFileHandle handle)
        {
            byte delete = 1;
            if (!SetFileInformationByHandle(handle, 4, ref delete, 1))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        private static void SetOriginalMetadata(SafeFileHandle handle, CleanupFileIdentity identity)
        {
            long created = identity.Created, modified = identity.Modified;
            if (!SetFileTime(handle, ref created, IntPtr.Zero, ref modified)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var basic = new BasicInfo { Attributes = identity.Attributes };
            if (!SetFileInformationByHandle(handle, 0, ref basic, (uint)Marshal.SizeOf(typeof(BasicInfo))))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        private static void Rename(SafeFileHandle handle, string destination)
        {
            byte[] name = Encoding.Unicode.GetBytes(destination);
            int rootOffset = IntPtr.Size == 8 ? 8 : 4, sizeOffset = rootOffset + IntPtr.Size, nameOffset = sizeOffset + 4;
            int size = nameOffset + name.Length + sizeof(char);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt32(buffer, 0, 0);
                Marshal.WriteIntPtr(buffer, rootOffset, IntPtr.Zero);
                Marshal.WriteInt32(buffer, sizeOffset, name.Length);
                Marshal.Copy(name, 0, IntPtr.Add(buffer, nameOffset), name.Length);
                Marshal.WriteInt16(buffer, nameOffset + name.Length, 0);
                if (!SetFileInformationByHandle(handle, 3, buffer, (uint)size))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeTime { public uint Low, High; public long Value { get { return ((long)High << 32) | Low; } } }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeInfo
        {
            public uint Attributes;
            public NativeTime Created, Accessed, Modified;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo { public long Created, Accessed, Modified, Changed; public uint Attributes; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetFileType(SafeFileHandle handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out NativeInfo info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int type, IntPtr info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref byte info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref BasicInfo info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, IntPtr info, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileTime(SafeFileHandle handle, ref long created, IntPtr accessed, ref long modified);
    }
}
