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
        internal Guid SourceVolumeId;
    }
    public sealed class StorageCleanupCategorySummary
    {
        public string Category { get; internal set; }
        public bool WasScanned { get; internal set; }
        public bool IsLimited { get; internal set; }
        public bool RootMissing { get; internal set; }
        public int ExaminedCount { get; internal set; }
        public int CandidateCount { get; internal set; }
        public long CandidateBytes { get; internal set; }
        public int ExcludedCount { get; internal set; }
        public int TooNewCount { get; internal set; }
        public int UnsupportedCount { get; internal set; }
        public int IneligibleSizeCount { get; internal set; }
        public int VerificationFailureCount { get; internal set; }
        public int TraversedDirectoryCount { get; internal set; }
        public int TraversalFailureCount { get; internal set; }
        public int SkippedCount { get { return ExcludedCount + TooNewCount + UnsupportedCount + IneligibleSizeCount + VerificationFailureCount + TraversalFailureCount; } }
    }
    public sealed class StorageCleanupPreview
    {
        private readonly StorageCleanupCandidate[] candidates;
        private readonly string[] categories;
        private readonly int minimumAgeDays;
        private readonly DateTime ageCutoffUtc;
        private readonly string exclusionRevision;
        private StorageCleanupCategorySummary[] categorySummaries = new StorageCleanupCategorySummary[0];
        public StorageCleanupCandidate[] Candidates { get { return (StorageCleanupCandidate[])candidates.Clone(); } }
        public string[] Categories { get { return (string[])categories.Clone(); } }
        public StorageCleanupCategorySummary[] CategorySummaries
        {
            get { return (StorageCleanupCategorySummary[])categorySummaries.Clone(); }
            internal set { categorySummaries = (StorageCleanupCategorySummary[])value.Clone(); }
        }
        public int MinimumAgeDays { get { return minimumAgeDays; } }
        internal DateTime AgeCutoffUtc { get { return ageCutoffUtc; } }
        public string ExclusionRevision { get { return exclusionRevision; } }
        public int ExcludedCount { get; internal set; }
        public int SkippedCount { get; internal set; }
        public int ExaminedCount { get; internal set; }
        public bool IsLimited { get; internal set; }
        public long TotalBytes { get; internal set; }
        public long FreeBytes { get; internal set; }
        public long BackupFreeBytes { get; internal set; }
        public StorageCleanupDestination Destination { get; internal set; }
        public string BackupDirectory { get; internal set; }
        internal string Scope;
        internal StorageCleanupPreview(StorageCleanupCandidate[] rows) : this(rows, StorageCleanup.AllCategories()) { }
        internal StorageCleanupPreview(StorageCleanupCandidate[] rows, string[] selectedCategories)
            : this(rows, selectedCategories, StorageCleanup.DefaultMinimumAgeDays) { }
        internal StorageCleanupPreview(StorageCleanupCandidate[] rows, string[] selectedCategories, int ageDays)
            : this(rows, selectedCategories, ageDays, StorageCleanup.CutoffForMinimumAge(ageDays)) { }
        internal StorageCleanupPreview(StorageCleanupCandidate[] rows, string[] selectedCategories, int ageDays, DateTime reviewedCutoffUtc)
            : this(rows, selectedCategories, ageDays, reviewedCutoffUtc, StorageCleanup.EmptyExclusionRevision) { }
        internal StorageCleanupPreview(StorageCleanupCandidate[] rows, string[] selectedCategories, int ageDays, DateTime reviewedCutoffUtc,
            string reviewedExclusionRevision)
        {
            candidates = (StorageCleanupCandidate[])rows.Clone();
            categories = (string[])selectedCategories.Clone();
            minimumAgeDays = ageDays;
            ageCutoffUtc = reviewedCutoffUtc;
            exclusionRevision = reviewedExclusionRevision;
        }
    }
    public sealed class StorageCleanupDestination
    {
        internal readonly FileSystemCheckSnapshot Snapshot;
        internal StorageCleanupDestination(FileSystemCheckSnapshot snapshot, string directory, long free)
        {
            Snapshot = new FileSystemCheckSnapshot { Root = snapshot.Root, Kind = snapshot.Kind, FileSystem = snapshot.FileSystem,
                VolumeId = snapshot.VolumeId, SerialNumber = snapshot.SerialNumber, CapacityBytes = snapshot.CapacityBytes,
                DeviceMapping = snapshot.DeviceMapping };
            BackupDirectory = directory;
            FreeBytes = free;
        }
        public string Root { get { return Snapshot.Root; } }
        public Guid VolumeId { get { return Snapshot.VolumeId; } }
        public uint SerialNumber { get { return Snapshot.SerialNumber; } }
        public string BackupDirectory { get; private set; }
        public long FreeBytes { get; private set; }
    }
    // The scoped test backend substitutes volume discovery and native paths only.
    // File data, identity, ACL, locking and journal operations remain real.
    internal sealed class CleanupDestinationAccess
    {
        internal Func<string[]> Roots;
        internal Func<string, FileSystemCheckSnapshot> ReadVolume;
        internal Func<string, string> DirectoryFor;
        internal Func<FileSystemCheckSnapshot, string, string> NativePath;
        internal Action<SafeFileHandle, FileSystemCheckSnapshot, string> VerifyVolume;
        internal Func<string, long> FreeBytes;
    }
    public sealed class StorageCleanupScanProgress
    {
        public string Category { get; internal set; }
        public int ExaminedCount { get; internal set; }
        public int SkippedCount { get; internal set; }
        public int ExcludedCount { get; internal set; }
        public int CandidateCount { get; internal set; }
        public long TotalBytes { get; internal set; }
        public bool IsLimited { get; internal set; }
        public bool IsComplete { get; internal set; }
    }
    public enum StorageCleanupRestorePhase { VerifyBackup, StageFile, PublishFile, RecordCompletion }

    public sealed class StorageCleanupHistoryItem
    {
        public StorageCleanupHistoryItem() { FreeBytesBefore = -1; FreeBytesAfter = -1; BackupFreeBytesBefore = -1; BackupFreeBytesAfter = -1; }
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
        [ScriptIgnore] public bool CanVerifyBackup { get; internal set; }
        [ScriptIgnore] public bool ArchiveVerified { get; internal set; }
        [ScriptIgnore] public bool RawArchiveHashVerified { get; internal set; }
        [ScriptIgnore] public DateTime? VerifiedUtc { get; internal set; }
        public bool ArchivePresent { get; set; }
        public long ArchiveReleasedBytes { get; set; }
        public long FreeBytesBefore { get; set; }
        public long FreeBytesAfter { get; set; }
        public long BackupFreeBytesBefore { get; set; }
        public long BackupFreeBytesAfter { get; set; }
        public Guid? ArchiveVolumeId { get; set; }
        public uint? ArchiveVolumeSerial { get; set; }
        public Guid? SourceVolumeId { get; set; }
        public bool ArchiveVolumeUnavailable { get; set; }
        public string Hash { get; set; }
        public string BackupHash { get; set; }
        public CleanupFileIdentity Identity { get; set; }
        internal ReleaseEvidence Review;
        internal string NativeBackupPath;
        internal FileSystemCheckSnapshot ArchiveVolume;
        internal CleanupDestinationAccess DestinationAccess;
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
    internal sealed class ExternalPreparation
    {
        public string ItemId { get; set; }
        public string SessionId { get; set; }
        public Guid VolumeId { get; set; }
        public uint SerialNumber { get; set; }
        public DateTime CreatedUtc { get; set; }
    }
    public sealed class StorageCleanupResult
    {
        public string SessionId { get; internal set; }
        public StorageCleanupHistoryItem[] Items { get; internal set; }
        public long RemovedBytes { get; internal set; }
        public long BackupBytes { get; internal set; }
        public long FreeBytesBefore { get; internal set; }
        public long FreeBytesAfter { get; internal set; }
        public long BackupFreeBytesBefore { get; internal set; }
        public long BackupFreeBytesAfter { get; internal set; }
        public bool UsesSeparateVolume { get; internal set; }
        public string DestinationRoot { get; internal set; }
        public bool IsCancelled { get; internal set; }
        public bool StoppedForExclusionChange { get; internal set; }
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
    public static partial class StorageCleanup
    {
        public const int DefaultMinimumAgeDays = 14;
        private const int MaxFiles = 2000, MaxVisited = 20000;
        private const long MaxFileBytes = 128L * 1024 * 1024, MaxBytes = 1024L * 1024 * 1024;
        private const long WorkspaceReserve = 32L * 1024 * 1024, WorkspaceFixedOverhead = 1024L * 1024;
        public const long ExternalJournalWorkspaceBytes = 4L * 1024 * 1024;
        private const uint Read = 0x80000000, Write = 0x40000000, Delete = 0x10000;
        private const uint Attributes = 0x80, ShareRead = 1, ShareWrite = 2;
        private const uint OpenExisting = 3, CreateNew = 1, OpenReparse = 0x00200000, BackupSemantics = 0x02000000;
        private const uint DirectoryAttribute = 0x10, ReparseAttribute = 0x400;
        private const uint AllowedFileAttributes = 0x80 | 0x20 | 0x100;
        private static readonly object MutationLock = new object();
        private static readonly CleanupDestinationAccess LocalAccess = new CleanupDestinationAccess {
            Roots = () => DriveInfo.GetDrives().Select(d => d.Name).ToArray(),
            ReadVolume = FileSystemCheck.ReadVolumeIdentity,
            DirectoryFor = root => Path.Combine(root, "Winquora-Cleanup-" + CurrentSid()),
            NativePath = VolumeNativePath,
            VerifyVolume = VerifyVolumeHandle,
            FreeBytes = FreeBytes
        };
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
        public static StorageCleanupPreview Preview(CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress, StorageCleanupDestination destination)
        { return Preview(LocalDirectory, cancel, progress, destination, LocalAccess); }
        public static StorageCleanupPreview Preview(CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            StorageCleanupDestination destination, IEnumerable<string> categories)
        { return Preview(LocalDirectory, cancel, progress, destination, LocalAccess, categories); }
        public static StorageCleanupPreview Preview(CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            StorageCleanupDestination destination, IEnumerable<string> categories, int minimumAgeDays)
        { return Preview(LocalDirectory, cancel, progress, destination, LocalAccess, categories, minimumAgeDays); }
        public static StorageCleanupDestination[] BackupDestinations() { return BackupDestinations(LocalDirectory, LocalAccess); }
        public static StorageCleanupDestination[] BackupDestinations(CancellationToken cancel)
        { return BackupDestinations(LocalDirectory, LocalAccess, cancel); }
        public static StorageCleanupResult Apply(StorageCleanupPreview preview, IEnumerable<StorageCleanupCandidate> selected, CancellationToken cancel)
        { RequireNormalUser(); return Apply(LocalDirectory, preview, selected, cancel); }
        public static StorageCleanupHistoryItem[] History() { return History(LocalDirectory); }
        public static StorageCleanupHistoryItem[] History(CancellationToken cancel) { return History(LocalDirectory, cancel); }
        public static StorageCleanupHistoryItem Restore(StorageCleanupHistoryItem item) { RequireNormalUser(); return Restore(LocalDirectory, item); }
        public static StorageCleanupHistoryItem Restore(StorageCleanupHistoryItem item, CancellationToken cancel,
            Action<StorageCleanupRestorePhase> report = null)
        {
            cancel.ThrowIfCancellationRequested();
            RequireNormalUser();
            return Restore(LocalDirectory, item, LocalAccess, cancel, report);
        }
        public static StorageCleanupHistoryItem ReleaseRestoredBackup(StorageCleanupHistoryItem reviewed)
        { RequireNormalUser(); return ReleaseRestoredBackup(LocalDirectory, reviewed); }
        public static StorageCleanupHistoryItem ReviewRestoredBackup(StorageCleanupHistoryItem reviewed)
        { RequireNormalUser(); return ReviewRestoredBackup(LocalDirectory, reviewed); }
        public static StorageCleanupHistoryItem ReviewRestoredBackup(StorageCleanupHistoryItem reviewed, CancellationToken cancel)
        { cancel.ThrowIfCancellationRequested(); RequireNormalUser(); return ReviewRestoredBackup(LocalDirectory, reviewed, LocalAccess, cancel); }
        public static StorageCleanupHistoryItem VerifyBackup(StorageCleanupHistoryItem reviewed)
        { return VerifyBackup(reviewed, CancellationToken.None); }
        public static StorageCleanupHistoryItem VerifyBackup(StorageCleanupHistoryItem reviewed, CancellationToken cancel)
        { return VerifyBackup(LocalDirectory, reviewed, LocalAccess, cancel); }

        // These three categories are the historical default scan selection. Crash dumps require opt-in.
        internal static string[] AllCategories() { return new[] { "Temp", "Shader", "Thumbnail" }; }
        private static string[] AllowedCategories() { return new[] { "Temp", "Shader", "Thumbnail", "CrashDump" }; }
        private static void ValidateMinimumAge(int minimumAgeDays)
        {
            if (minimumAgeDays != 14 && minimumAgeDays != 30 && minimumAgeDays != 90)
                throw new ArgumentOutOfRangeException("minimumAgeDays", "Select a minimum age of 14, 30 or 90 days.");
        }
        internal static DateTime CutoffForMinimumAge(int minimumAgeDays)
        {
            ValidateMinimumAge(minimumAgeDays);
            return DateTime.UtcNow.AddDays(-minimumAgeDays);
        }
        private static bool MeetsAge(CleanupFileIdentity identity, DateTime cutoffUtc)
        {
            long cutoff = cutoffUtc.ToFileTimeUtc();
            return identity.Created >= 0 && identity.Modified >= 0 && identity.Created <= cutoff && identity.Modified <= cutoff;
        }
        private static void RequireReviewedMinimumAge(CleanupFileIdentity identity, StorageCleanupPreview preview)
        {
            // Enforce both the original preview cutoff and current time. A
            // later clock change or a substituted cutoff cannot loosen scope.
            DateTime currentCutoff = DateTime.UtcNow.AddDays(-preview.MinimumAgeDays);
            DateTime cutoff = preview.AgeCutoffUtc < currentCutoff ? preview.AgeCutoffUtc : currentCutoff;
            if (!MeetsAge(identity, cutoff))
                throw new IOException("File no longer meets the reviewed minimum age.");
        }
        private static string[] ValidateCategories(IEnumerable<string> categories)
        {
            if (categories == null) throw new ArgumentNullException("categories");
            var allowed = AllowedCategories();
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (string category in categories)
            {
                if (!allowed.Contains(category, StringComparer.Ordinal) || !selected.Add(category))
                    throw new ArgumentException("Unknown or duplicate cleanup category.", "categories");
            }
            if (selected.Count == 0) throw new ArgumentException("Select at least one cleanup category.", "categories");
            return allowed.Where(selected.Contains).ToArray();
        }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel)
        { return Preview(scope, cancel, null); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress)
        { return Preview(scope, cancel, progress, null, LocalAccess); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            IEnumerable<string> categories)
        { return Preview(scope, cancel, progress, null, LocalAccess, categories); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            IEnumerable<string> categories, int minimumAgeDays)
        { return Preview(scope, cancel, progress, null, LocalAccess, categories, minimumAgeDays); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            StorageCleanupDestination destination, CleanupDestinationAccess access)
        { return Preview(scope, cancel, progress, destination, access, AllCategories()); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            StorageCleanupDestination destination, CleanupDestinationAccess access, IEnumerable<string> categories)
        { return Preview(scope, cancel, progress, destination, access, categories, DefaultMinimumAgeDays); }
        internal static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            StorageCleanupDestination destination, CleanupDestinationAccess access, IEnumerable<string> categories, int minimumAgeDays)
        { return Preview(scope, cancel, progress, destination, access, categories, minimumAgeDays, MaxVisited); }
        internal static StorageCleanupPreview PreviewWithVisitLimit(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            IEnumerable<string> categories, int visitLimit)
        { return Preview(scope, cancel, progress, null, LocalAccess, categories, DefaultMinimumAgeDays, visitLimit); }
        private static StorageCleanupPreview Preview(string scope, CancellationToken cancel, IProgress<StorageCleanupScanProgress> progress,
            StorageCleanupDestination destination, CleanupDestinationAccess access, IEnumerable<string> categories, int minimumAgeDays,
            int visitLimit)
        {
            cancel.ThrowIfCancellationRequested();
            if (visitLimit < 1 || visitLimit > MaxVisited) throw new ArgumentOutOfRangeException("visitLimit");
            var selectedCategories = ValidateCategories(categories);
            ValidateMinimumAge(minimumAgeDays);
            var exclusions = Exclusions(scope, cancel);
            RequireAvailableExclusions(exclusions);
            var excludedPaths = ExcludedPaths(exclusions);
            if (destination != null) ValidateDestination(scope, destination, access, cancel);
            var rows = new List<StorageCleanupCandidate>();
            var sourceVolumes = new Dictionary<string, FileSystemCheckSnapshot>(StringComparer.OrdinalIgnoreCase);
            int visited = 0;
            var summaries = selectedCategories.Select(category => new StorageCleanupCategorySummary { Category = category }).ToArray();
            long total = 0;
            bool limited = false;
            DateTime cutoff = DateTime.UtcNow.AddDays(-minimumAgeDays);
            var clock = Stopwatch.StartNew();
            long lastReport = 0;
            int intermediateReports = 0;
            bool reportingProgress = false;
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
                reportingProgress = true;
                progress.Report(new StorageCleanupScanProgress { Category = category, ExaminedCount = visited,
                    SkippedCount = summaries.Sum(s => s.SkippedCount), ExcludedCount = summaries.Sum(s => s.ExcludedCount), CandidateCount = rows.Count, TotalBytes = total,
                    IsLimited = limited, IsComplete = complete });
                reportingProgress = false;
            };
            string lastCategory = null;
            foreach (var summary in summaries)
            {
                if (limited) break;
                cancel.ThrowIfCancellationRequested();
                string category = summary.Category;
                summary.WasScanned = true;
                lastCategory = category;
                report(category, true, false);
                var pending = new Stack<string>();
                string root = CategoryRoot(scope, category);
                pending.Push(root);
                while (pending.Count > 0 && !limited)
                {
                    cancel.ThrowIfCancellationRequested();
                    string folder = pending.Pop();
                    try
                    {
                        try { File.GetAttributes(folder); }
                        catch (Exception e)
                        {
                            if (folder == root && (e is FileNotFoundException || e is DirectoryNotFoundException))
                            { summary.RootMissing = true; continue; }
                            throw;
                        }
                        using (var parents = new DirectoryGuard(folder))
                        foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (visited >= visitLimit || rows.Count >= MaxFiles || total >= MaxBytes)
                            { limited = true; summary.IsLimited = true; break; }
                            visited++;
                            summary.ExaminedCount++;
                            try
                            {
                                // Direct-file categories do not traverse subdirectories or inspect unrelated names.
                                if ((category == "Thumbnail" && !IsThumbnailName(path)) || (category == "CrashDump" && !IsCrashDumpName(path)))
                                { summary.UnsupportedCount++; continue; }
                                FileAttributes a = File.GetAttributes(path);
                                if ((a & FileAttributes.ReparsePoint) != 0) { summary.UnsupportedCount++; continue; }
                                if ((a & FileAttributes.Directory) != 0)
                                {
                                    if (category == "Thumbnail" || category == "CrashDump") summary.UnsupportedCount++;
                                    else { pending.Push(path); summary.TraversedDirectoryCount++; }
                                    continue;
                                }
                                if (excludedPaths.Contains(path)) { summary.ExcludedCount++; continue; }
                                StorageCleanupCandidate candidate;
                                using (SafeFileHandle handle = OpenOrdinary(path, Read, ShareRead))
                                {
                                    CleanupFileIdentity identity = Inspect(handle, path);
                                    DateTime stamp = DateTime.FromFileTimeUtc(identity.Modified);
                                    if (identity.Created < 0 || identity.Modified < 0) throw new IOException("File timestamps could not be verified.");
                                    if (!MeetsAge(identity, cutoff)) { summary.TooNewCount++; continue; }
                                    if (identity.Size <= 0 || identity.Size > MaxFileBytes || identity.Size > MaxBytes - total)
                                    { summary.IneligibleSizeCount++; continue; }
                                    string drive = Path.GetPathRoot(path);
                                    FileSystemCheckSnapshot sourceVolume;
                                    if (!sourceVolumes.TryGetValue(drive, out sourceVolume))
                                    {
                                        sourceVolume = ReadCleanupSourceVolume(path);
                                        sourceVolumes.Add(drive, sourceVolume);
                                    }
                                    VerifyVolumeHandle(handle, sourceVolume, path);
                                    using (var stream = new FileStream(handle, FileAccess.Read))
                                    {
                                        identity.SecurityDescriptor = SourceSecurity(stream);
                                        RequireCategoryContent(category, stream, identity.Size, cancel);
                                        string hash = HashStream(stream, identity.Size, cancel);
                                        if (!identity.Matches(Inspect(handle, path))) throw new IOException("File changed during verification.");
                                        candidate = new StorageCleanupCandidate { Path = path, Category = category, SizeBytes = identity.Size,
                                            LastWriteUtc = stamp, Identity = identity, Hash = hash, SourceVolumeId = sourceVolume.VolumeId };
                                    }
                                }
                                rows.Add(candidate);
                                total += candidate.SizeBytes;
                                summary.CandidateCount++;
                                summary.CandidateBytes += candidate.SizeBytes;
                            }
                            catch (UnsupportedCleanupFileException) { summary.UnsupportedCount++; }
                            catch (Exception e) { if (!Expected(e)) throw; summary.VerificationFailureCount++; }
                            finally { report(category, false, false); }
                        }
                    }
                    catch (Exception e) { if (reportingProgress || !Expected(e)) throw; summary.TraversalFailureCount++; }
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (destination != null) ValidateDestination(scope, destination, access, cancel);
            long free = access.FreeBytes(scope);
            cancel.ThrowIfCancellationRequested();
            long backupFree = destination == null ? free : ObservedDestinationFree(destination.Snapshot, access, cancel);
            cancel.ThrowIfCancellationRequested();
            report(lastCategory, true, true);
            cancel.ThrowIfCancellationRequested();
            return new StorageCleanupPreview(rows.ToArray(), selectedCategories, minimumAgeDays, cutoff, exclusions.Revision) { Scope = scope, Destination = destination,
                BackupDirectory = destination == null ? BackupRoot(scope) : destination.BackupDirectory,
                IsLimited = limited, SkippedCount = summaries.Sum(s => s.SkippedCount), ExcludedCount = summaries.Sum(s => s.ExcludedCount),
                TotalBytes = total, ExaminedCount = visited, FreeBytes = free, CategorySummaries = summaries,
                BackupFreeBytes = backupFree };
        }
        private static string CurrentSid()
        { using (var identity = WindowsIdentity.GetCurrent()) return identity.User.Value; }
        private static bool EligibleBackupVolume(FileSystemCheckSnapshot volume)
        {
            try
            {
                return volume != null && volume.Kind == DriveType.Fixed && volume.VolumeId != Guid.Empty &&
                    volume.CapacityBytes > 0 && String.Equals(volume.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase) &&
                    volume.Root == FileSystemCheck.CanonicalRoot(volume.Root);
            }
            catch (ArgumentException) { return false; }
        }
        private static FileSystemCheckSnapshot[] AvailableVolumes(CleanupDestinationAccess access, CancellationToken cancel = default(CancellationToken))
        {
            var volumes = new List<FileSystemCheckSnapshot>();
            cancel.ThrowIfCancellationRequested();
            var roots = access.Roots();
            cancel.ThrowIfCancellationRequested();
            if (roots == null) throw new InvalidOperationException("Backup volume inventory is unavailable.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string supplied in roots)
            {
                cancel.ThrowIfCancellationRequested();
                string root;
                try { root = FileSystemCheck.CanonicalRoot(supplied); }
                catch (ArgumentException) { continue; }
                // Only the 26 possible direct drive-letter roots are queried.
                if (!seen.Add(root)) continue;
                try
                {
                    var volume = access.ReadVolume(root);
                    cancel.ThrowIfCancellationRequested();
                    if (EligibleBackupVolume(volume) && String.Equals(volume.Root, root, StringComparison.OrdinalIgnoreCase))
                        volumes.Add(volume);
                }
                catch (Exception e) { if (!Expected(e)) throw; }
                if (seen.Count == 26) break;
            }
            cancel.ThrowIfCancellationRequested();
            return volumes.ToArray();
        }
        internal static StorageCleanupDestination[] BackupDestinations(string scope, CleanupDestinationAccess access)
        { return BackupDestinations(scope, access, CancellationToken.None); }
        internal static StorageCleanupDestination[] BackupDestinations(string scope, CleanupDestinationAccess access, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var source = access.ReadVolume(Path.GetPathRoot(scope));
                cancel.ThrowIfCancellationRequested();
                if (!EligibleBackupVolume(source)) return new StorageCleanupDestination[0];
                var available = AvailableVolumes(access, cancel).Where(v => v.VolumeId != source.VolumeId)
                    .GroupBy(v => v.VolumeId).Where(g => g.Count() == 1).Select(g => g.Single())
                    .OrderBy(v => v.Root);
                var destinations = new List<StorageCleanupDestination>();
                foreach (var volume in available)
                {
                    cancel.ThrowIfCancellationRequested();
                    string directory = access.DirectoryFor(volume.Root);
                    cancel.ThrowIfCancellationRequested();
                    destinations.Add(new StorageCleanupDestination(volume, directory, ObservedDestinationFree(volume, access, cancel)));
                }
                cancel.ThrowIfCancellationRequested();
                return destinations.ToArray();
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                cancel.ThrowIfCancellationRequested();
                return new StorageCleanupDestination[0];
            }
        }
        private static FileSystemCheckSnapshot ValidateDestination(string scope, StorageCleanupDestination destination, CleanupDestinationAccess access,
            CancellationToken cancel = default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var source = access.ReadVolume(Path.GetPathRoot(scope));
                cancel.ThrowIfCancellationRequested();
                var current = access.ReadVolume(destination.Root);
                cancel.ThrowIfCancellationRequested();
                if (!EligibleBackupVolume(source) || !EligibleBackupVolume(current) || source.VolumeId == current.VolumeId ||
                    !destination.Snapshot.Matches(current) || destination.BackupDirectory != access.DirectoryFor(current.Root))
                    throw new IOException("Volume identity or selected drive letter changed.");
                cancel.ThrowIfCancellationRequested();
                return current;
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                cancel.ThrowIfCancellationRequested();
                throw new InvalidOperationException("Backup destination is unavailable or has changed. Refresh the destination list.", e);
            }
        }
        internal static FileSystemCheckSnapshot ResolveArchiveVolume(Guid volumeId, uint serial, IEnumerable<FileSystemCheckSnapshot> volumes)
        {
            var matching = volumes.Where(v => EligibleBackupVolume(v) && v.VolumeId == volumeId && v.SerialNumber == serial).ToArray();
            return matching.Length == 1 ? matching[0] : null;
        }
        private static void SetArchiveLocation(string scope, StorageCleanupHistoryItem item, FileSystemCheckSnapshot volume,
            CleanupDestinationAccess access)
        {
            item.DestinationAccess = access;
            item.ArchiveVolume = volume;
            item.ArchiveVolumeUnavailable = item.ArchiveVolumeId.HasValue && volume == null;
            item.BackupPath = item.ArchiveVolumeUnavailable ? null : volume == null ? ArchivePath(scope, item) :
                Path.Combine(access.DirectoryFor(volume.Root), item.ItemId + ".gz");
            item.NativeBackupPath = item.BackupPath == null || volume == null ? item.BackupPath : access.NativePath(volume, item.BackupPath);
        }
        private static void EnsureCurrentArchiveVolume(StorageCleanupHistoryItem item)
        {
            if (item.ArchiveVolumeId.HasValue && (item.ArchiveVolume == null ||
                !item.ArchiveVolume.Matches(item.DestinationAccess.ReadVolume(item.ArchiveVolume.Root))))
                throw new IOException("Backup volume mapping changed or is unavailable.");
        }
        private static long ObservedDestinationFree(FileSystemCheckSnapshot volume, CleanupDestinationAccess access,
            CancellationToken cancel = default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (volume == null) return -1;
                var before = access.ReadVolume(volume.Root);
                cancel.ThrowIfCancellationRequested();
                if (!volume.Matches(before)) return -1;
                long bytes = access.FreeBytes(volume.Root);
                cancel.ThrowIfCancellationRequested();
                var after = access.ReadVolume(volume.Root);
                cancel.ThrowIfCancellationRequested();
                return volume.Matches(after) ? bytes : -1;
            }
            catch (Exception e) { if (!Expected(e)) throw; cancel.ThrowIfCancellationRequested(); return -1; }
        }
        private static string VolumeNativePath(FileSystemCheckSnapshot volume, string path)
        {
            if (!String.Equals(Path.GetPathRoot(path), volume.Root, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
                path.Substring(volume.Root.Length).IndexOf(':') >= 0)
                throw new IOException("Backup path does not identify the selected volume.");
            return @"\\?\Volume{" + volume.VolumeId.ToString("D") + @"}\" + path.Substring(volume.Root.Length);
        }
        private static CleanupFileIdentity InspectArchive(StorageCleanupHistoryItem item, SafeFileHandle handle)
        {
            var identity = Inspect(handle, item.BackupPath);
            if (item.ArchiveVolumeId.HasValue)
            {
                EnsureCurrentArchiveVolume(item);
                item.DestinationAccess.VerifyVolume(handle, item.ArchiveVolume, item.BackupPath);
            }
            return identity;
        }
        private static bool ArchivePathPresent(StorageCleanupHistoryItem item)
        {
            if (!item.ArchiveVolumeId.HasValue) return PathPresent(item.BackupPath);
            EnsureCurrentArchiveVolume(item);
            uint attributes = NativeFileAttributes(item.NativeBackupPath);
            if (attributes != UInt32.MaxValue) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == 2) return false;
            // Missing path/volume is different from a missing archive on a
            // verified connected volume whose private root is held open.
            throw new Win32Exception(error);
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
        { return Apply(scope, preview, selected, cancel, availableSpace, LocalAccess); }
        internal static StorageCleanupResult Apply(string scope, StorageCleanupPreview preview,
            IEnumerable<StorageCleanupCandidate> selected, CancellationToken cancel, Func<string, long> availableSpace, CleanupDestinationAccess access)
        {
            if (preview == null || selected == null || !String.Equals(scope, preview.Scope, StringComparison.Ordinal))
                throw new InvalidOperationException("A current cleanup preview is required.");
            ValidateMinimumAge(preview.MinimumAgeDays);
            if (preview.AgeCutoffUtc.Kind != DateTimeKind.Utc || preview.AgeCutoffUtc < DateTime.FromFileTimeUtc(0))
                throw new InvalidOperationException("Invalid cleanup preview age cutoff.");
            var approved = new HashSet<StorageCleanupCandidate>(preview.Candidates);
            var categories = new HashSet<string>(preview.Categories, StringComparer.Ordinal);
            var selection = selected.Distinct().ToArray();
            if (selection.Any(x => x == null || !approved.Contains(x) || !categories.Contains(x.Category) ||
                x.Identity == null || x.SourceVolumeId == Guid.Empty || x.LastWriteUtc.Kind != DateTimeKind.Utc ||
                x.LastWriteUtc != DateTime.FromFileTimeUtc(x.Identity.Modified)))
                throw new InvalidOperationException("Unknown preview selection.");
            var destination = preview.Destination;
            FileSystemCheckSnapshot volume = null;
            var result = new StorageCleanupResult { SessionId = Guid.NewGuid().ToString("N"),
                UsesSeparateVolume = destination != null, DestinationRoot = destination == null ? Path.GetPathRoot(scope) : destination.Root,
                FreeBytesBefore = -1, FreeBytesAfter = -1, BackupFreeBytesBefore = -1, BackupFreeBytesAfter = -1,
                SelectedCount = selection.Length };
            var items = new List<StorageCleanupHistoryItem>();
            bool started = false, cancelled = false;
            try
            {
                cancel.ThrowIfCancellationRequested();
                if (destination != null) volume = ValidateDestination(scope, destination, access, cancel);
                result.FreeBytesBefore = access.FreeBytes(scope);
                cancel.ThrowIfCancellationRequested();
                result.BackupFreeBytesBefore = volume == null ? result.FreeBytesBefore : ObservedDestinationFree(volume, access, cancel);
                using (var mutation = new MutationGuard(cancel))
                using (var processLock = new ProcessGuard(cancel))
                {
                    cancel.ThrowIfCancellationRequested();
                    var exclusions = ReadExclusions(scope, cancel);
                    RequireAvailableExclusions(exclusions);
                    var excludedPaths = ExcludedPaths(exclusions);
                    if (!String.Equals(preview.ExclusionRevision, exclusions.Revision, StringComparison.Ordinal) ||
                        selection.Any(candidate => excludedPaths.Contains(candidate.Path)))
                        throw new InvalidOperationException("Cleanup exclusions changed. Refresh the preview before cleanup.");
                    if (selection.Length > 0)
                    {
                        if (destination != null) volume = ValidateDestination(scope, destination, access, cancel);
                        bool localSpace = volume == null || availableSpace(BackupRoot(scope)) >= ExternalJournalWorkspaceBytes;
                        cancel.ThrowIfCancellationRequested();
                        started = true;
                        if (localSpace)
                        {
                            EnsureBackupRoot(scope);
                            cancel.ThrowIfCancellationRequested();
                            if (volume != null) EnsureExternalRoot(destination, volume, access);
                        }
                        cancel.ThrowIfCancellationRequested();
                        using (var guard = localSpace ? new DirectoryGuard(BackupRoot(scope)) : null)
                        using (var external = localSpace && volume != null ? new ExternalDirectoryGuard(volume, destination.BackupDirectory, access) : null)
                        foreach (var candidate in selection)
                        {
                            if (cancel.IsCancellationRequested) break;
                            var item = new StorageCleanupHistoryItem { SessionId = result.SessionId, ItemId = Guid.NewGuid().ToString("N"),
                                Path = candidate.Path, Category = candidate.Category, SizeBytes = candidate.SizeBytes, CreatedUtc = DateTime.UtcNow,
                                Identity = candidate.Identity, Hash = candidate.Hash, SourceVolumeId = candidate.SourceVolumeId, State = "Skipped" };
                            if (volume != null) { item.ArchiveVolumeId = volume.VolumeId; item.ArchiveVolumeSerial = volume.SerialNumber; }
                            SetArchiveLocation(scope, item, volume, access);
                            bool continueBatch = true;
                            if (!localSpace) item.Message = "Insufficient or unavailable local journal workspace.";
                            else continueBatch = RemoveOne(scope, item, preview, cancel, availableSpace);
                            items.Add(item);
                            if (!continueBatch)
                            {
                                result.StoppedForExclusionChange = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) { cancelled = true; }
            result.Items = items.ToArray();
            result.BackupBytes = items.Sum(i => i.BackupBytes);
            result.RemovedBytes = items.Where(i => i.State == "Removed").Sum(i => i.SizeBytes);
            result.IsCancelled = cancelled || cancel.IsCancellationRequested;
            if (started || !result.IsCancelled)
            {
                result.FreeBytesAfter = access.FreeBytes(scope);
                result.BackupFreeBytesAfter = volume == null ? result.FreeBytesAfter : ObservedDestinationFree(volume, access);
            }
            return result;
        }
        private static bool RemoveOne(string scope, StorageCleanupHistoryItem item, StorageCleanupPreview preview,
            CancellationToken cancel, Func<string, long> availableSpace)
        {
            bool ready = false, exclusionsChanged = false;
            string stage = "source allowlist", discardFailure = null;
            try
            {
                EnsureAllowed(scope, item.Path, item.Category);
                stage = "source directory validation";
                using (var guard = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                {
                    stage = "source open";
                    using (SafeFileHandle handle = OpenOrdinary(item.Path, Read | Delete, 0))
                    {
                        stage = "source identity verification";
                        var currentIdentity = Inspect(handle, item.Path);
                        if (!item.Identity.Matches(currentIdentity)) throw new IOException("File changed after preview.");
                        VerifyVolumeHandle(handle, RequireJournalSourceVolume(item), item.Path);
                        stage = "reviewed minimum age verification";
                        RequireReviewedMinimumAge(currentIdentity, preview);
                        stage = "source read stream";
                        using (var source = new FileStream(handle, FileAccess.Read))
                        {
                            stage = "source category verification";
                            RequireCategoryContent(item.Category, source, item.SizeBytes, cancel);
                            stage = "source content verification";
                            if (HashStream(source, item.SizeBytes, cancel) != item.Hash)
                                throw new IOException("File content changed after preview.");
                            source.Position = 0;
                            stage = "backup workspace check";
                            if (!HasWorkspace(availableSpace(item.ArchiveVolume == null ? BackupRoot(scope) : item.ArchiveVolume.Root), item.SizeBytes))
                                throw new IOException("Insufficient or unavailable backup-volume free space. Required workspace: " +
                                    WorkspaceBytes(item.SizeBytes).ToString() + " bytes.");
                            cancel.ThrowIfCancellationRequested();
                            if (item.ArchiveVolume != null)
                            {
                                stage = "backup volume verification before preparation";
                                EnsureCurrentArchiveVolume(item);
                                stage = "local journal workspace check";
                                if (availableSpace(BackupRoot(scope)) < ExternalJournalWorkspaceBytes)
                                    throw new IOException("Insufficient or unavailable local journal workspace.");
                            }
                            cancel.ThrowIfCancellationRequested();
                            stage = "local preparation record";
                            using (var preparation = item.ArchiveVolume == null ? null : WritePreparation(scope, item))
                            {
                                cancel.ThrowIfCancellationRequested();
                                stage = "archive creation";
                                using (var archiveHandle = item.ArchiveVolume == null
                                    ? OpenNative(item.NativeBackupPath, Read | Write | Delete, 0, CreateNew, OpenReparse)
                                    : CreateExplicitPrivateFile(item.NativeBackupPath))
                                {
                                    stage = "archive stream";
                                    FileStream archive;
                                    try { archive = new FileStream(archiveHandle, FileAccess.ReadWrite); }
                                    catch
                                    {
                                        discardFailure = DiscardIncompleteArchive(archiveHandle, item);
                                        throw;
                                    }
                                    bool archiveFailed = false;
                                    string createdArchiveSecurity = null;
                                    try
                                    {
                                        if (item.ArchiveVolume != null)
                                        {
                                            stage = "archive canonical path verification";
                                            VerifyPath(archiveHandle, item.BackupPath);
                                            stage = "archive volume identity verification";
                                            item.DestinationAccess.VerifyVolume(archiveHandle, item.ArchiveVolume, item.BackupPath);
                                            stage = "archive private permissions before writing";
                                            createdArchiveSecurity = ExplicitPrivateFileSecurity(archive);
                                        }
                                        stage = "archive compression";
                                        using (var gzip = new GZipStream(archive, CompressionLevel.Optimal, true))
                                            CopyChecked(source, gzip, item.SizeBytes, cancel);
                                        stage = "archive durable flush";
                                        archive.Flush(true);
                                        item.BackupBytes = archive.Length;
                                        // The archive and journal reside on the source volume. Skip when even
                                        // the compressed payload plus conservative bookkeeping would cost more.
                                        stage = "archive storage gain check";
                                        if (item.ArchiveVolume == null && item.BackupBytes + 4096 >= item.SizeBytes)
                                            throw new IOException("Compressed backup would not save storage.");
                                        stage = "archive native file verification";
                                        InspectArchive(item, archiveHandle);
                                        archive.Position = 0;
                                        stage = "archive content verification";
                                        using (var gzip = new GZipStream(archive, CompressionMode.Decompress, true))
                                            if (HashStream(gzip, item.SizeBytes, cancel) != item.Hash)
                                                throw new IOException("Backup verification failed.");
                                        archive.Position = 0;
                                        stage = "compressed archive hash";
                                        item.BackupHash = HashStream(archive, item.BackupBytes, cancel);
                                        stage = "archive private permissions after writing";
                                        if (createdArchiveSecurity == null) PrivateFileSecurity(archive);
                                        else if (ExplicitPrivateFileSecurity(archive) != createdArchiveSecurity)
                                            throw new IOException("Archive permissions changed after creation.");
                                        stage = "source identity and permissions recheck";
                                        if (!item.Identity.Matches(Inspect(handle, item.Path)) || SourceSecurity(source) != item.Identity.SecurityDescriptor)
                                            throw new IOException("File changed after preview.");
                                        if (item.ArchiveVolume != null)
                                        {
                                            stage = "backup volume verification before ready journal";
                                            EnsureCurrentArchiveVolume(item);
                                            stage = "local ready journal workspace check";
                                            if (availableSpace(BackupRoot(scope)) < ExternalJournalWorkspaceBytes)
                                                throw new IOException("Insufficient or unavailable local journal workspace.");
                                        }
                                        cancel.ThrowIfCancellationRequested();
                                        item.State = "BackupReady";
                                        item.CanRestore = true;
                                        stage = "local ready journal";
                                        using (var journal = WriteJournal(scope, item))
                                        {
                                            ready = true;
                                            item.ArchivePresent = true;
                                            cancel.ThrowIfCancellationRequested();
                                            stage = "final source identity and permissions verification";
                                            var finalIdentity = Inspect(handle, item.Path);
                                            if (!item.Identity.Matches(finalIdentity) || SourceSecurity(source) != item.Identity.SecurityDescriptor)
                                                throw new IOException("File changed after backup.");
                                            stage = "final reviewed minimum age verification";
                                            RequireReviewedMinimumAge(finalIdentity, preview);
                                            stage = "final backup volume verification";
                                            EnsureCurrentArchiveVolume(item);
                                            stage = "final archive native file verification";
                                            InspectArchive(item, archiveHandle);
                                            stage = "final archive permissions verification";
                                            if (createdArchiveSecurity == null) PrivateFileSecurity(archive);
                                            else if (ExplicitPrivateFileSecurity(archive) != createdArchiveSecurity)
                                                throw new IOException("Archive permissions changed after creation.");
                                            stage = "final exclusion verification";
                                            var finalExclusions = ReadExclusions(scope, cancel);
                                            if (!finalExclusions.IsAvailable || !ValidHash(finalExclusions.Revision) ||
                                                !String.Equals(preview.ExclusionRevision, finalExclusions.Revision, StringComparison.Ordinal) ||
                                                ExcludedPaths(finalExclusions).Contains(item.Path))
                                            {
                                                exclusionsChanged = true;
                                                throw new IOException("Cleanup exclusions changed or became unavailable. Original and verified backup retained.");
                                            }
                                            cancel.ThrowIfCancellationRequested();
                                            stage = "final original volume verification";
                                            VerifyVolumeHandle(handle, RequireJournalSourceVolume(item), item.Path);
                                            stage = "source native removal";
                                            MarkDelete(handle);
                                            // Hold both verified backup and durable journal open until the source handle closes.
                                            source.Dispose();
                                        }
                                    }
                                    catch
                                    {
                                        archiveFailed = true;
                                        if (!ready) discardFailure = DiscardIncompleteArchive(archiveHandle, item);
                                        throw;
                                    }
                                    finally
                                    {
                                        if (!archiveFailed) stage = "archive stream close";
                                        try { archive.Dispose(); }
                                        catch (Exception closeError)
                                        {
                                            if (!archiveFailed) throw;
                                            discardFailure = (discardFailure == null ? "" : discardFailure + " ") +
                                                "Archive stream close failed: " + OperationError(closeError);
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                item.State = "Removed";
                item.Message = "";
                stage = "local removal marker";
                WriteMarker(scope, item, "removed");
            }
            catch (Exception e)
            {
                if (!Expected(e) && !(e is OperationCanceledException)) throw;
                item.State = ready ? (exclusionsChanged ? "BackupReady" : "Uncertain") : "Skipped";
                item.CanRestore = ready;
                item.Message = stage + ": " + OperationError(e);
                if (discardFailure != null) item.Message += " Incomplete archive cleanup: " + discardFailure;
            }
            return !exclusionsChanged;
        }
        private static string OperationError(Exception error)
        {
            var native = error as Win32Exception;
            return native != null ? "Win32 " + native.NativeErrorCode + " — " + native.Message :
                "HRESULT 0x" + unchecked((uint)error.HResult).ToString("X8") + " — " + error.Message;
        }
        private static string TryDiscardOwnedHandle(SafeFileHandle handle)
        {
            if (handle == null || handle.IsInvalid || handle.IsClosed)
                return "The owned file handle is unavailable; the copy may remain for review.";
            try { MarkDelete(handle); return null; }
            catch (Exception e) { return OperationError(e); }
        }
        private static string DiscardIncompleteArchive(SafeFileHandle handle, StorageCleanupHistoryItem item)
        {
            string failure = TryDiscardOwnedHandle(handle);
            if (failure == null)
            {
                item.BackupBytes = 0;
                item.ArchivePresent = false;
            }
            else
            {
                // A failed cleanup alone does not establish that the copy is
                // still present. Only observe its size through the owned handle.
                item.ArchivePresent = false;
                item.BackupBytes = 0;
                try
                {
                    if (handle != null && !handle.IsInvalid && !handle.IsClosed)
                    {
                        var info = Info(handle);
                        item.BackupBytes = ((long)info.SizeHigh << 32) | info.SizeLow;
                        item.ArchivePresent = true;
                    }
                }
                catch (Exception) { }
            }
            return failure;
        }
        internal static StorageCleanupHistoryItem[] History(string scope)
        { return History(scope, CancellationToken.None); }
        internal static StorageCleanupHistoryItem[] History(string scope, CancellationToken cancel)
        { return History(scope, cancel, LocalAccess); }
        internal static StorageCleanupHistoryItem[] History(string scope, CancellationToken cancel, CleanupDestinationAccess access)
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
            using (var mutation = new MutationGuard(cancel))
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
                        var volumes = new Lazy<FileSystemCheckSnapshot[]>(() => AvailableVolumes(access, cancel));
                        cancel.ThrowIfCancellationRequested();
                        foreach (string path in Directory.EnumerateFileSystemEntries(root, "*.json"))
                        {
                            cancel.ThrowIfCancellationRequested();
                            string id = Path.GetFileNameWithoutExtension(path);
                            if (!String.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase) ||
                                !ValidId(id) || !known.Add(id)) continue;
                            try
                            {
                                var item = ReadJournal(scope, path, access, () => volumes.Value);
                                Reconcile(scope, item, cancel);
                                items.Add(item);
                            }
                            catch (Exception e)
                            {
                                if (!JournalReadFailure(e)) throw;
                                items.Add(UnreadableJournalHistory(scope, id, path, access, () => volumes.Value, cancel));
                            }
                        }
                        cancel.ThrowIfCancellationRequested();
                        foreach (string path in Directory.EnumerateFileSystemEntries(root, "*.prepare"))
                        {
                            cancel.ThrowIfCancellationRequested();
                            string id = Path.GetFileNameWithoutExtension(path);
                            if (!String.Equals(Path.GetExtension(path), ".prepare", StringComparison.OrdinalIgnoreCase) ||
                                !ValidId(id) || !known.Add(id)) continue;
                            try { items.Add(PreparationHistory(scope, id, path, access, () => volumes.Value)); }
                            catch (Exception e)
                            {
                                if (!JournalReadFailure(e)) throw;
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
                        foreach (string staging in Directory.EnumerateFileSystemEntries(root, ".wsm-record-*"))
                        {
                            cancel.ThrowIfCancellationRequested();
                            string name = Path.GetFileName(staging);
                            if (!name.StartsWith(".wsm-record-", StringComparison.Ordinal) || !ValidId(name.Substring(".wsm-record-".Length))) continue;
                            CleanupFileIdentity identity;
                            bool verified = TryPrivateStagedRecord(staging, false, out identity);
                            items.Add(new StorageCleanupHistoryItem { Path = staging, Category = "Unknown", State = verified ? "StagedRecord" : "MarkerUnavailable",
                                CreatedUtc = verified ? DateTime.FromFileTimeUtc(identity.Created) : DateTime.MinValue,
                                Message = verified ? "Unpublished private record retained for review." : "Unpublished record could not be verified." });
                        }
                        cancel.ThrowIfCancellationRequested();
                        var ordered = items.OrderByDescending(i => i.CreatedUtc).ToArray();
                        cancel.ThrowIfCancellationRequested();
                        return ordered;
                    }
                }
            }
        }
        private static bool JournalReadFailure(Exception error)
        {
            return Expected(error) || error is FormatException || error is OverflowException || error is InvalidCastException;
        }
        private static StorageCleanupHistoryItem UnreadableJournalHistory(string scope, string id, string journalPath,
            CleanupDestinationAccess access, Func<FileSystemCheckSnapshot[]> volumes, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            // A local external preparation can locate an archive even when the
            // later ready journal is corrupt, without granting recovery actions.
            string preparationPath = Path.Combine(BackupRoot(scope), id + ".prepare");
            try
            {
                if (PathPresent(preparationPath))
                {
                    var unavailable = PreparationHistory(scope, id, preparationPath, access, volumes);
                    unavailable.Path = journalPath;
                    unavailable.Message = "Completed journal is unreadable. External preparation identifies only the archive location.";
                    cancel.ThrowIfCancellationRequested();
                    return unavailable;
                }
            }
            catch (Exception e) { if (!JournalReadFailure(e)) throw; }
            cancel.ThrowIfCancellationRequested();
            var result = UnavailableHistoryItem(scope, id, journalPath);
            cancel.ThrowIfCancellationRequested();
            return result;
        }
        private static StorageCleanupHistoryItem PreparationHistory(string scope, string id, string path,
            CleanupDestinationAccess access, Func<FileSystemCheckSnapshot[]> volumes)
        {
            var preparation = ReadCanonicalRecord<ExternalPreparation>(ReadPrivateRecord(path));
            if (preparation == null || !String.Equals(id, preparation.ItemId, StringComparison.OrdinalIgnoreCase) ||
                !ValidId(preparation.SessionId) || preparation.VolumeId == Guid.Empty)
                throw new IOException("Invalid external backup preparation.");
            var item = new StorageCleanupHistoryItem { ItemId = id, SessionId = preparation.SessionId, Category = "Unknown",
                Path = path, CreatedUtc = preparation.CreatedUtc, ArchiveVolumeId = preparation.VolumeId,
                ArchiveVolumeSerial = preparation.SerialNumber, State = "Uncertain",
                Message = "External archive preparation has no completed journal. Original path cannot be verified." };
            SetArchiveLocation(scope, item, ResolveArchiveVolume(preparation.VolumeId, preparation.SerialNumber, volumes()), access);
            try
            {
                using (var guard = OpenArchiveGuard(item))
                {
                    item.ArchivePresent = ArchivePathPresent(item);
                    if (!item.ArchivePresent) item.State = "BackupUnavailable";
                    else
                    {
                        using (var handle = OpenOrdinary(item.NativeBackupPath, Read, ShareRead))
                        using (var stream = new FileStream(handle, FileAccess.Read))
                        {
                            item.BackupBytes = InspectArchive(item, handle).Size;
                            PrivateFileSecurity(stream);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                item.State = "BackupUnavailable";
                item.ArchiveVolumeUnavailable = true;
                item.BackupPath = null;
                item.NativeBackupPath = null;
            }
            return item;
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
        { return Restore(scope, requested, LocalAccess); }
        internal static StorageCleanupHistoryItem Restore(string scope, StorageCleanupHistoryItem requested, CleanupDestinationAccess access)
        { return Restore(scope, requested, access, CancellationToken.None); }
        internal static StorageCleanupHistoryItem Restore(string scope, StorageCleanupHistoryItem requested, CancellationToken cancel,
            Action<StorageCleanupRestorePhase> report = null)
        { return Restore(scope, requested, LocalAccess, cancel, report); }
        private static StorageCleanupHistoryItem Restore(string scope, StorageCleanupHistoryItem requested, CleanupDestinationAccess access,
            CancellationToken cancel, Action<StorageCleanupRestorePhase> report = null)
        {
            cancel.ThrowIfCancellationRequested();
            if (requested == null || !ValidId(requested.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            using (var mutation = new MutationGuard(cancel))
            using (var processLock = new ProcessGuard(cancel))
            using (var backups = new DirectoryGuard(BackupRoot(scope)))
            {
                cancel.ThrowIfCancellationRequested();
                VerifyPrivateBackup(scope);
                var item = ReadJournal(scope, JournalPath(scope, requested), access, () => AvailableVolumes(access, cancel));
                if (!ReviewedJournalMatches(item, requested) &&
                    !(item.ArchiveVolumeUnavailable && ReviewedJournalIdentityMatches(item, requested)))
                    throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                Reconcile(scope, item, cancel);
                if (!item.CanRestore) return item;
                if (requested.State == "RestorePending" && item.State != "RestorePending")
                {
                    item.Message = "The restored file observation changed. Refresh the history before choosing another recovery action.";
                    return item;
                }
                try
                {
                    ReportRestoreProgress(report, StorageCleanupRestorePhase.VerifyBackup);
                    cancel.ThrowIfCancellationRequested();
                    using (var archiveGuard = OpenArchiveGuard(item))
                    using (var archiveHandle = OpenOrdinary(item.NativeBackupPath, Read, ShareRead))
                    using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                    using (var parents = new CleanupRestoreDirectory(Path.GetDirectoryName(item.Path), RequireJournalSourceVolume(item)))
                    {
                        string archiveHash;
                        var verifiedArchive = VerifyArchive(item, archiveHandle, archive, out archiveHash, cancel);
                        bool published = false;
                        if (!PathPresent(item.Path))
                        {
                            if (requested.State == "RestorePending" || item.State == "RestorePending")
                                throw new IOException("The previously observed restored file is absent. Refresh the recovery history.");
                            string temporary = Path.Combine(Path.GetDirectoryName(item.Path), ".wsm-restore-" + Guid.NewGuid().ToString("N"));
                            using (SafeFileHandle handle = parents.CreateTemporary(temporary))
                            using (var output = new FileStream(handle, FileAccess.ReadWrite))
                            {
                                try
                                {
                                    parents.VerifyFile(handle, temporary);
                                    if (SourceSecurity(output) != item.Identity.SecurityDescriptor)
                                        throw new IOException("Original security permissions no longer match the parent directory.");
                                    ReportRestoreProgress(report, StorageCleanupRestorePhase.StageFile);
                                    cancel.ThrowIfCancellationRequested();
                                    archive.Position = 0;
                                    using (var gzip = new GZipStream(archive, CompressionMode.Decompress, true))
                                        CopyChecked(gzip, output, item.SizeBytes, cancel);
                                    output.Flush(true);
                                    output.Position = 0;
                                    if (HashStream(output, item.SizeBytes, cancel) != item.Hash)
                                        throw new IOException("Restored content did not match the backup.");
                                    RequireCategoryContent(item.Category, output, item.SizeBytes, cancel);
                                    // Keep the same read-locked archive handle throughout
                                    // verification and copy, including the final raw hash.
                                    archive.Position = 0;
                                    if (HashStream(archive, item.BackupBytes, cancel) != archiveHash)
                                        throw new IOException("Backup archive content changed during restoration.");
                                    ReportRestoreProgress(report, StorageCleanupRestorePhase.PublishFile);
                                    cancel.ThrowIfCancellationRequested();
                                    VerifyArchiveUnchanged(item, archiveHandle, archive, verifiedArchive);
                                    EnsureCurrentArchiveVolume(item);
                                    parents.Publish(handle, temporary, item.Path, cancel);
                                    // Set the recorded times after rename because NTFS can tunnel
                                    // an earlier creation time when the original name is reused.
                                    SetOriginalMetadata(handle, item.Identity);
                                    output.Flush(true);
                                    parents.VerifyFile(handle, item.Path);
                                    if (SourceSecurity(output) != item.Identity.SecurityDescriptor)
                                        throw new IOException("Restored security permissions changed during publication.");
                                    published = true;
                                }
                                catch (Exception primary)
                                {
                                    string cleanup = TryDiscardOwnedHandle(handle);
                                    if (cleanup != null)
                                        throw new IOException("Restoration failed: " + OperationError(primary) + ". Temporary file cleanup: " + cleanup, primary);
                                    throw;
                                }
                            }
                        }
                        ReportRestoreProgress(report, StorageCleanupRestorePhase.RecordCompletion);
                        // Once a new original is published, finish the verified marker.
                        // Finalizing an already-existing original can stop until the marker write.
                        var completion = published ? CancellationToken.None : cancel;
                        completion.ThrowIfCancellationRequested();
                        // Keep the observed original and archive read-locked through the durable
                        // completion marker. This also finalizes a crash after original creation.
                        using (var originalHandle = OpenOrdinary(item.Path, Read, ShareRead))
                        using (var original = new FileStream(originalHandle, FileAccess.Read))
                        {
                            parents.VerifyFile(originalHandle, item.Path);
                            VerifyRestoredOriginal(item, originalHandle, original, completion);
                            VerifyArchiveUnchanged(item, archiveHandle, archive, verifiedArchive);
                            EnsureCurrentArchiveVolume(item);
                            parents.VerifyFile(originalHandle, item.Path);
                            completion.ThrowIfCancellationRequested();
                            WriteMarker(scope, item, "restored");
                        }
                        Reconcile(scope, item);
                    }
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
        private static void ReportRestoreProgress(Action<StorageCleanupRestorePhase> report, StorageCleanupRestorePhase phase)
        {
            if (report == null) return;
            try { report(phase); }
            catch (Exception) { /* Progress display cannot interrupt a verified transaction. */ }
        }
        private static void Reconcile(string scope, StorageCleanupHistoryItem item)
        { Reconcile(scope, item, CancellationToken.None); }
        private static void Reconcile(string scope, StorageCleanupHistoryItem item, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            item.CanRestore = false;
            item.CanReviewRelease = false;
            item.CanReleaseBackup = false;
            item.CanVerifyBackup = false;
            item.ArchiveVerified = false;
            item.RawArchiveHashVerified = false;
            item.VerifiedUtc = null;
            item.ArchiveReleasedBytes = 0;
            item.Review = null;
            IDisposable archiveGuard;
            try { archiveGuard = OpenArchiveGuard(item); }
            catch (Exception e)
            {
                if (!Expected(e) || !item.ArchiveVolumeId.HasValue) throw;
                ExternalUnavailable(scope, item);
                cancel.ThrowIfCancellationRequested();
                return;
            }
            using (archiveGuard)
            try
            {
                item.ArchivePresent = ArchivePathPresent(item);
                var restoredMarker = ObserveMarker(scope, item, "restored");
                var removedMarker = ObserveMarker(scope, item, "removed");
                var releasedMarker = ObserveMarker(scope, item, "released");
                if (restoredMarker == MarkerObservation.Invalid || removedMarker == MarkerObservation.Invalid || releasedMarker == MarkerObservation.Invalid ||
                    (restoredMarker != MarkerObservation.Valid && releasedMarker != MarkerObservation.Absent))
                {
                    item.State = "MarkerUnavailable";
                    item.Message = "A completion marker is unreadable, malformed or inconsistent. Original and backup are retained for manual review.";
                    if (item.ArchivePresent)
                    {
                        using (var archive = OpenArchive(item)) item.CanVerifyBackup = archive.Length == item.BackupBytes;
                    }
                    cancel.ThrowIfCancellationRequested();
                    return;
                }
                if (restoredMarker == MarkerObservation.Valid)
                {
                    ReconcileRestored(scope, item);
                    if (!ArchiveVolumeCurrent(item)) ExternalUnavailable(scope, item);
                    cancel.ThrowIfCancellationRequested();
                    return;
                }
                using (var archive = OpenArchive(item))
                    if (archive.Length != item.BackupBytes) throw new IOException("Backup size changed.");
                item.CanVerifyBackup = true;
                if (!ObserveJournalSourceVolume(item)) return;
                string parent = Path.GetDirectoryName(item.Path);
                try { File.GetAttributes(parent); }
                catch (FileNotFoundException)
                {
                    item.State = "ParentUnavailable";
                    item.Message = "The original parent directory is absent. Recreate the original ordinary directory with its original inherited permissions, then refresh review.";
                    return;
                }
                catch (DirectoryNotFoundException)
                {
                    item.State = "ParentUnavailable";
                    item.Message = "The original parent directory is absent. Recreate the original ordinary directory with its original inherited permissions, then refresh review.";
                    return;
                }
                using (var guard = new DirectoryGuard(parent))
                {
                    if (PathPresent(item.Path))
                    {
                        if (OriginalMatches(item, cancel))
                        {
                            item.State = restoredMarker == MarkerObservation.EmptyPrivate || removedMarker == MarkerObservation.Valid ? "RestorePending" : "BackupReady";
                            item.CanRestore = true;
                            if (item.State == "RestorePending")
                                item.Message = "The original matches the recorded backup. Explicitly verify both files to finalize restoration.";
                        }
                        else
                        {
                            item.State = restoredMarker == MarkerObservation.EmptyPrivate ? "MarkerUnavailable" : "Conflict";
                            item.CanRestore = restoredMarker != MarkerObservation.EmptyPrivate;
                            if (!item.CanRestore) item.Message = "A previous restore marker is incomplete and the original has changed. Retain the archive for review.";
                        }
                    }
                    else
                    {
                        item.State = restoredMarker == MarkerObservation.EmptyPrivate ? "MarkerUnavailable" :
                            removedMarker == MarkerObservation.Valid ? "Removed" : "Uncertain";
                        item.CanRestore = restoredMarker != MarkerObservation.EmptyPrivate;
                        if (!item.CanRestore) item.Message = "A previous restore marker is incomplete and the original is now absent. Retain the archive for review.";
                    }
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                if (!ArchiveVolumeCurrent(item)) ExternalUnavailable(scope, item);
                else { item.State = "Conflict"; item.Message = e.Message; }
            }
            cancel.ThrowIfCancellationRequested();
        }
        private static bool ArchiveVolumeCurrent(StorageCleanupHistoryItem item)
        {
            try { EnsureCurrentArchiveVolume(item); return true; }
            catch (Exception e) { if (!Expected(e)) throw; return false; }
        }
        private static void ExternalUnavailable(string scope, StorageCleanupHistoryItem item)
        {
            item.ArchiveVolumeUnavailable = true;
            item.BackupPath = null;
            item.NativeBackupPath = null;
            item.ArchivePresent = false;
            item.CanRestore = false;
            item.CanReviewRelease = false;
            item.CanReleaseBackup = false;
            item.CanVerifyBackup = false;
            item.ArchiveVerified = false;
            item.RawArchiveHashVerified = false;
            item.VerifiedUtc = null;
            item.Review = null;
            bool released = MarkerExists(scope, item, "restored") && MarkerExists(scope, item, "released");
            item.State = released ? "Released" : "BackupUnavailable";
            item.Message = released ? "Completed release recorded. Backup volume is unavailable." : "Backup volume or its private directory is unavailable.";
        }
        private static bool ReviewedJournalMatches(StorageCleanupHistoryItem item, StorageCleanupHistoryItem reviewed)
        { return item.BackupPath == reviewed.BackupPath && ReviewedJournalIdentityMatches(item, reviewed); }
        private static bool ReviewedJournalIdentityMatches(StorageCleanupHistoryItem item, StorageCleanupHistoryItem reviewed)
        {
            return item.SessionId == reviewed.SessionId && item.Path == reviewed.Path &&
                item.Category == reviewed.Category && item.SourceVolumeId == reviewed.SourceVolumeId &&
                item.ArchiveVolumeId == reviewed.ArchiveVolumeId && item.ArchiveVolumeSerial == reviewed.ArchiveVolumeSerial &&
                item.Hash == reviewed.Hash && item.BackupHash == reviewed.BackupHash && item.SizeBytes == reviewed.SizeBytes &&
                item.BackupBytes == reviewed.BackupBytes && item.Identity.Matches(reviewed.Identity) &&
                item.Identity.SecurityDescriptor == reviewed.Identity.SecurityDescriptor;
        }
        internal static StorageCleanupHistoryItem VerifyBackup(string scope, StorageCleanupHistoryItem reviewed, CancellationToken cancel)
        { return VerifyBackup(scope, reviewed, LocalAccess, cancel); }
        internal static StorageCleanupHistoryItem VerifyBackup(string scope, StorageCleanupHistoryItem reviewed,
            CleanupDestinationAccess access, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (reviewed == null || !ValidId(reviewed.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            using (var mutation = new MutationGuard(cancel))
            using (var processLock = new ProcessGuard(cancel))
            {
                cancel.ThrowIfCancellationRequested();
                using (var backups = new DirectoryGuard(BackupRoot(scope)))
                {
                    VerifyPrivateBackup(scope);
                    cancel.ThrowIfCancellationRequested();
                    StorageCleanupHistoryItem item;
                    var volumes = new Lazy<FileSystemCheckSnapshot[]>(() => AvailableVolumes(access, cancel));
                    try { item = ReadJournal(scope, JournalPath(scope, reviewed), access, () => volumes.Value); }
                    catch (Exception e)
                    {
                        if (!JournalReadFailure(e)) throw;
                        cancel.ThrowIfCancellationRequested();
                        var unavailable = UnreadableJournalHistory(scope, reviewed.ItemId, JournalPath(scope, reviewed),
                            access, () => volumes.Value, cancel);
                        cancel.ThrowIfCancellationRequested();
                        return unavailable;
                    }
                    cancel.ThrowIfCancellationRequested();
                    if (!ReviewedJournalMatches(item, reviewed) &&
                        !(item.ArchiveVolumeUnavailable && ReviewedJournalIdentityMatches(item, reviewed)))
                        throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                    Reconcile(scope, item, cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (!item.CanVerifyBackup) return item;
                    try
                    {
                        using (var archiveGuard = OpenArchiveGuard(item))
                        using (var handle = OpenOrdinary(item.NativeBackupPath, Read, ShareRead))
                        using (var archive = new FileStream(handle, FileAccess.Read))
                        {
                            string currentHash;
                            VerifyArchive(item, handle, archive, out currentHash, cancel);
                        }
                        cancel.ThrowIfCancellationRequested();
                        item.ArchiveVerified = true;
                        item.RawArchiveHashVerified = item.BackupHash != null;
                        item.VerifiedUtc = DateTime.UtcNow;
                    }
                    catch (Exception e)
                    {
                        if (!Expected(e)) throw;
                        cancel.ThrowIfCancellationRequested();
                        if (!ArchiveVolumeCurrent(item)) ExternalUnavailable(scope, item);
                        else
                        {
                            item.State = "BackupUnavailable";
                            item.Message = e.Message;
                            item.CanVerifyBackup = false;
                            item.CanRestore = false;
                            item.CanReviewRelease = false;
                            item.CanReleaseBackup = false;
                        }
                    }
                    cancel.ThrowIfCancellationRequested();
                    return item;
                }
            }
        }
        private static void ReconcileRestored(string scope, StorageCleanupHistoryItem item)
        {
            item.State = "Restored";
            ReleaseEvidence intent = null;
            try
            {
                bool intentPathPresent = PathPresent(ReleaseIntentPath(scope, item));
                if (intentPathPresent) item.State = "ReleasePending";
                intent = ReadReleaseIntent(scope, item);
                bool releasedMarker = MarkerExists(scope, item, "released");
                if (ObserveMarker(scope, item, "released") == MarkerObservation.EmptyPrivate && intent == null)
                {
                    item.State = "MarkerUnavailable";
                    item.Message = "The release marker is incomplete and its verified intent is absent.";
                    if (item.ArchivePresent)
                    {
                        using (var archive = OpenArchive(item)) item.CanVerifyBackup = archive.Length == item.BackupBytes;
                    }
                    return;
                }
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
                using (var archiveHandle = OpenOrdinary(item.NativeBackupPath, Read, ShareRead))
                using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                {
                    var archiveIdentity = ArchiveIdentity(item, archiveHandle, archive);
                    item.CanVerifyBackup = true;
                    if (!ObserveJournalSourceVolume(item)) return;
                    item.State = intentPathPresent ? "ReleasePending" : "Restored";
                    bool originalPresent;
                    try { originalPresent = PathPresent(item.Path); }
                    catch (DirectoryNotFoundException) { originalPresent = false; }
                    if (!originalPresent)
                    {
                        if (intent == null) item.State = "RestoredOriginalMissing";
                        item.Message = "Restoration was recorded, but the original is now absent. The archive is retained for review.";
                        return;
                    }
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
        { return ReviewRestoredBackup(scope, reviewed, LocalAccess); }
        internal static StorageCleanupHistoryItem ReviewRestoredBackup(string scope, StorageCleanupHistoryItem reviewed, CleanupDestinationAccess access)
        { return ReviewRestoredBackup(scope, reviewed, access, CancellationToken.None); }
        internal static StorageCleanupHistoryItem ReviewRestoredBackup(string scope, StorageCleanupHistoryItem reviewed, CancellationToken cancel)
        { return ReviewRestoredBackup(scope, reviewed, LocalAccess, cancel); }
        internal static StorageCleanupHistoryItem ReviewRestoredBackup(string scope, StorageCleanupHistoryItem reviewed, CleanupDestinationAccess access,
            CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (reviewed == null || !ValidId(reviewed.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            using (var mutation = new MutationGuard(cancel))
            using (var processLock = new ProcessGuard(cancel))
            {
                cancel.ThrowIfCancellationRequested();
                using (var backups = new DirectoryGuard(BackupRoot(scope)))
                {
                    VerifyPrivateBackup(scope);
                    cancel.ThrowIfCancellationRequested();
                    var item = ReadJournal(scope, JournalPath(scope, reviewed), access, () => AvailableVolumes(access, cancel));
                    cancel.ThrowIfCancellationRequested();
                    if (!ReviewedJournalMatches(item, reviewed) &&
                        !(item.ArchiveVolumeUnavailable && ReviewedJournalIdentityMatches(item, reviewed)))
                        throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                    Reconcile(scope, item, cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (!item.CanReviewRelease) return item;
                    try
                    {
                        var intent = ReadReleaseIntent(scope, item);
                        cancel.ThrowIfCancellationRequested();
                        using (var archiveGuard = OpenArchiveGuard(item))
                        using (var parents = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                        using (var originalHandle = OpenOrdinary(item.Path, Read, ShareRead))
                        using (var original = new FileStream(originalHandle, FileAccess.Read))
                        using (var archiveHandle = OpenOrdinary(item.NativeBackupPath, Read, ShareRead))
                        using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                        {
                            var originalIdentity = VerifyRestoredOriginal(item, originalHandle, original, cancel);
                            string archiveHash;
                            CleanupFileIdentity archiveIdentity;
                            try { archiveIdentity = VerifyArchive(item, archiveHandle, archive, out archiveHash, cancel); }
                            catch (Exception e)
                            {
                                if (!Expected(e)) throw;
                                cancel.ThrowIfCancellationRequested();
                                item.State = "BackupUnavailable"; item.Message = e.Message;
                                return item;
                            }
                            var evidence = new ReleaseEvidence { ItemId = item.ItemId, SessionId = item.SessionId, Path = item.Path,
                                Original = originalIdentity, Archive = archiveIdentity, ArchiveHash = archiveHash };
                            if (intent != null && !intent.Matches(evidence))
                                throw new IOException("Files differ from the interrupted release intent.");
                            cancel.ThrowIfCancellationRequested();
                            item.Review = evidence;
                            item.CanReleaseBackup = true;
                        }
                    }
                    catch (Exception e)
                    {
                        if (!Expected(e)) throw;
                        cancel.ThrowIfCancellationRequested();
                        item.Message = e.Message;
                    }
                    cancel.ThrowIfCancellationRequested();
                    return item;
                }
            }
        }
        internal static StorageCleanupHistoryItem ReleaseRestoredBackup(string scope, StorageCleanupHistoryItem reviewed)
        { return ReleaseRestoredBackup(scope, reviewed, LocalAccess); }
        internal static StorageCleanupHistoryItem ReleaseRestoredBackup(string scope, StorageCleanupHistoryItem reviewed, CleanupDestinationAccess access)
        {
            if (reviewed == null || !ValidId(reviewed.ItemId)) throw new ArgumentException("Unknown cleanup backup.");
            lock (MutationLock)
            using (var processLock = new ProcessGuard())
            using (var backups = new DirectoryGuard(BackupRoot(scope)))
            {
                VerifyPrivateBackup(scope);
                var item = ReadJournal(scope, JournalPath(scope, reviewed), access);
                if (!ReviewedJournalMatches(item, reviewed) &&
                    !(item.ArchiveVolumeUnavailable && ReviewedJournalIdentityMatches(item, reviewed)))
                    throw new InvalidOperationException("The reviewed cleanup backup has changed. Refresh the history.");
                Reconcile(scope, item);
                item.FreeBytesBefore = access.FreeBytes(scope);
                item.BackupFreeBytesBefore = item.ArchiveVolumeId.HasValue ? ObservedDestinationFree(item.ArchiveVolume, access) : item.FreeBytesBefore;
                if (item.State == "Released")
                {
                    item.FreeBytesAfter = access.FreeBytes(scope);
                    item.BackupFreeBytesAfter = item.ArchiveVolumeId.HasValue ? ObservedDestinationFree(item.ArchiveVolume, access) : item.FreeBytesAfter;
                    return item;
                }
                if (!MarkerExists(scope, item, "restored") || !reviewed.CanReleaseBackup ||
                    !item.CanReviewRelease || reviewed.Review == null)
                    throw new InvalidOperationException("The reviewed restored file or backup has changed or is unavailable. Refresh the history.");
                bool removed = false;
                bool intentStarted = false;
                string failure = null;
                try
                {
                    using (var archiveGuard = OpenArchiveGuard(item))
                    using (var parents = new DirectoryGuard(Path.GetDirectoryName(item.Path)))
                    using (var originalHandle = OpenOrdinary(item.Path, Read, 0))
                    using (var original = new FileStream(originalHandle, FileAccess.Read))
                    using (var archiveHandle = OpenOrdinary(item.NativeBackupPath, Read | Delete, 0))
                    using (var archive = new FileStream(archiveHandle, FileAccess.Read))
                    {
                        string archiveHash;
                        var evidence = new ReleaseEvidence { ItemId = item.ItemId, SessionId = item.SessionId, Path = item.Path,
                            Original = VerifyRestoredOriginal(item, originalHandle, original),
                            Archive = VerifyArchive(item, archiveHandle, archive, out archiveHash), ArchiveHash = archiveHash };
                        if (!reviewed.Review.Matches(evidence))
                            throw new IOException("The reviewed restored file or archive has changed.");
                        using (var intent = OpenReleaseIntent(scope, item, evidence))
                        {
                            intentStarted = true;
                            original.Position = 0;
                            var finalOriginal = VerifyRestoredOriginal(item, originalHandle, original);
                            var finalReleaseMarker = ObserveMarker(scope, item, "released");
                            if (!evidence.Original.Matches(finalOriginal) ||
                                finalOriginal.SecurityDescriptor != evidence.Original.SecurityDescriptor ||
                                !evidence.Archive.Matches(InspectArchive(item, archiveHandle)) ||
                                PrivateFileSecurity(archive) != evidence.Archive.SecurityDescriptor ||
                                !MarkerExists(scope, item, "restored") || finalReleaseMarker == MarkerObservation.Invalid || finalReleaseMarker == MarkerObservation.Valid)
                                throw new IOException("The restored file or backup changed during release.");
                            VerifyVolumeHandle(originalHandle, RequireJournalSourceVolume(item), item.Path);
                            MarkDelete(archiveHandle);
                            archive.Dispose();
                            if (ArchivePathPresent(item)) throw new IOException("Archive removal could not be confirmed.");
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
                item.FreeBytesAfter = access.FreeBytes(scope);
                item.BackupFreeBytesAfter = item.ArchiveVolumeId.HasValue ? ObservedDestinationFree(item.ArchiveVolume, access) : item.FreeBytesAfter;
                return item;
            }
        }
        private static CleanupFileIdentity VerifyRestoredOriginal(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream stream,
            CancellationToken cancel = default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            var identity = RestoredOriginalIdentity(item, handle, stream);
            if (HashStream(stream, item.SizeBytes, cancel) != item.Hash ||
                !identity.Matches(Inspect(handle, item.Path)) || SourceSecurity(stream) != identity.SecurityDescriptor)
                throw new IOException("The restored original differs from the verified backup.");
            cancel.ThrowIfCancellationRequested();
            return identity;
        }
        private static CleanupFileIdentity RestoredOriginalIdentity(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream stream)
        {
            VerifyVolumeHandle(handle, RequireJournalSourceVolume(item), item.Path);
            var identity = Inspect(handle, item.Path);
            identity.SecurityDescriptor = SourceSecurity(stream);
            if (identity.Size != item.SizeBytes || identity.Created != item.Identity.Created ||
                identity.Modified != item.Identity.Modified || identity.Attributes != item.Identity.Attributes ||
                identity.SecurityDescriptor != item.Identity.SecurityDescriptor)
                throw new IOException("The restored original differs from the verified backup.");
            return identity;
        }
        internal static CleanupFileIdentity VerifyArchive(StorageCleanupHistoryItem item, SafeFileHandle handle,
            FileStream archive, out string hash, CancellationToken cancel = default(CancellationToken))
        {
            cancel.ThrowIfCancellationRequested();
            var identity = ArchiveIdentity(item, handle, archive);
            hash = HashStream(archive, item.BackupBytes, cancel);
            if (item.BackupHash != null && hash != item.BackupHash) throw new IOException("Compressed backup hash changed.");
            archive.Position = 0;
            using (var gzip = new GZipStream(archive, CompressionMode.Decompress, true))
                if (HashStream(gzip, item.SizeBytes, cancel) != item.Hash)
                    throw new IOException("Backup verification failed.");
            VerifyArchiveUnchanged(item, handle, archive, identity);
            cancel.ThrowIfCancellationRequested();
            return identity;
        }
        private static void VerifyArchiveUnchanged(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream archive,
            CleanupFileIdentity identity)
        {
            if (!identity.Matches(InspectArchive(item, handle)) || PrivateFileSecurity(archive) != identity.SecurityDescriptor)
                throw new IOException("Backup archive changed during verification.");
        }
        private static CleanupFileIdentity ArchiveIdentity(StorageCleanupHistoryItem item, SafeFileHandle handle, FileStream archive)
        {
            var identity = InspectArchive(item, handle);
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
            {
                if (Inspect(handle, path).Size == 0) { PrivateFileSecurity(stream); return null; }
                return ReadReleaseIntent(item, path, handle, stream);
            }
        }
        private static ReleaseEvidence ReadReleaseIntent(StorageCleanupHistoryItem item, string path, SafeFileHandle handle, FileStream stream)
        {
            long size = Inspect(handle, path).Size;
            PrivateFileSecurity(stream);
            if (size <= 0 || size > 32768) throw new IOException("Invalid backup release intent.");
            ReleaseEvidence evidence;
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, true))
                evidence = ReadCanonicalRecord<ReleaseEvidence>(reader.ReadToEnd());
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
                var existingHandle = OpenOrdinary(path, Read | Delete, 0);
                var existing = new FileStream(existingHandle, FileAccess.Read);
                try
                {
                    if (Inspect(existingHandle, path).Size == 0)
                    {
                        // The explicit release review has just reverified both files.
                        // Replace only the exact empty private legacy intent, using atomic publication.
                        PrivateFileSecurity(existing);
                        MarkDelete(existingHandle);
                        existing.Dispose();
                    }
                    else
                    {
                        if (!evidence.Matches(ReadReleaseIntent(item, path, existingHandle, existing)))
                            throw new IOException("Files differ from the interrupted release intent.");
                        return existing;
                    }
                }
                catch { existing.Dispose(); throw; }
            }
            var stream = WritePrivateRecord(path, evidence);
            try
            {
                stream.Position = 0;
                if (!evidence.Matches(ReadReleaseIntent(item, path, stream.SafeFileHandle, stream)))
                    throw new IOException("Backup release intent verification failed.");
                return stream;
            }
            catch { try { MarkDelete(stream.SafeFileHandle); } finally { stream.Dispose(); } throw; }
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
            SafeFileHandle handle = OpenOrdinary(item.NativeBackupPath, Read, ShareRead);
            try
            {
                InspectArchive(item, handle);
                var stream = new FileStream(handle, FileAccess.Read);
                try { PrivateFileSecurity(stream); return stream; }
                catch { stream.Dispose(); throw; }
            }
            catch { handle.Dispose(); throw; }
        }
        internal static string HashStream(Stream source, long length, CancellationToken cancel)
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
            if (category == "CrashDump") return Path.Combine(scope, "CrashDumps");
            throw new ArgumentException("Unknown cleanup category.");
        }
        private static bool IsThumbnailName(string path)
        {
            string name = Path.GetFileName(path);
            return name.Length > "thumbcache_.db".Length && name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".db", StringComparison.OrdinalIgnoreCase);
        }
        private static bool IsCrashDumpName(string path)
        {
            string name = Path.GetFileName(path);
            return name.Length > ".dmp".Length && name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase);
        }
        private static void RequireCategoryContent(string category, Stream stream, long length, CancellationToken cancel)
        {
            if (category == "CrashDump" && !RecognizableMinidump(stream, length, cancel))
                throw new UnsupportedCleanupFileException("Windows minidump header or bounded stream directory could not be recognized.");
        }
        internal static bool RecognizableMinidump(Stream stream, long length, CancellationToken cancel)
        {
            const int headerSize = 32, directoryEntrySize = 12, maxStreams = 256;
            cancel.ThrowIfCancellationRequested();
            if (!stream.CanRead || !stream.CanSeek || length < headerSize + directoryEntrySize) return false;
            long originalPosition = stream.Position;
            try
            {
                var header = new byte[headerSize];
                stream.Position = 0;
                if (!ReadMinidumpMetadata(stream, header, cancel) ||
                    BitConverter.ToUInt32(header, 0) != 0x504D444D || (BitConverter.ToUInt32(header, 4) & 0xFFFF) != 0xA793)
                    return false;
                uint count = BitConverter.ToUInt32(header, 8);
                long directoryStart = BitConverter.ToUInt32(header, 12);
                if (count == 0 || count > maxStreams || directoryStart < headerSize) return false;
                long directoryEnd = directoryStart + count * directoryEntrySize;
                if (directoryEnd > length) return false;
                stream.Position = directoryStart;
                var entry = new byte[directoryEntrySize];
                bool hasData = false;
                for (int i = 0; i < count; i++)
                {
                    if (!ReadMinidumpMetadata(stream, entry, cancel)) return false;
                    uint streamType = BitConverter.ToUInt32(entry, 0);
                    long dataSize = BitConverter.ToUInt32(entry, 4), dataStart = BitConverter.ToUInt32(entry, 8);
                    if (dataSize == 0)
                    {
                        if (dataStart != 0 && (dataStart < headerSize || dataStart > length)) return false;
                        continue;
                    }
                    long dataEnd = dataStart + dataSize;
                    if (dataStart < headerSize || dataEnd > length || (dataStart < directoryEnd && dataEnd > directoryStart)) return false;
                    if (streamType != 0) hasData = true;
                }
                cancel.ThrowIfCancellationRequested();
                return hasData;
            }
            finally { stream.Position = originalPosition; }
        }
        private static bool ReadMinidumpMetadata(Stream stream, byte[] bytes, CancellationToken cancel)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                cancel.ThrowIfCancellationRequested();
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) return false;
                offset += count;
            }
            cancel.ThrowIfCancellationRequested();
            return true;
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
            if (category == "CrashDump" && (!String.Equals(Path.GetDirectoryName(path), categoryRoot, StringComparison.OrdinalIgnoreCase) ||
                !IsCrashDumpName(path))) throw new IOException("Path is outside the crash dump allowlist.");
        }
        private static void EnsureBackupRoot(string scope)
        {
            using (var local = new DirectoryGuard(scope))
            {
                string app = Path.Combine(scope, "WindowsSetupManager");
                Directory.CreateDirectory(app);
                using (var appGuard = new DirectoryGuard(app))
                {
                    Directory.CreateDirectory(BackupRoot(scope), PrivateDirectorySecurity());
                    using (var backup = new DirectoryGuard(BackupRoot(scope))) VerifyPrivateBackup(scope);
                }
            }
        }
        private static DirectorySecurity PrivateDirectorySecurity()
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            using (var identity = WindowsIdentity.GetCurrent())
            {
                security.SetOwner(identity.User);
                security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            }
            return security;
        }
        private static SafeFileHandle CreateExplicitPrivateFile(string nativePath)
        {
            byte[] descriptor = ExplicitPrivateFileDescriptor();
            GCHandle pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
            try
            {
                var attributes = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    SecurityDescriptor = pinned.AddrOfPinnedObject() };
                SafeFileHandle handle = CreateFilePrivate(nativePath, Read | Write | Delete, 0, ref attributes, CreateNew, OpenReparse, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new Win32Exception(error);
                }
                return handle;
            }
            finally { pinned.Free(); }
        }
        private static byte[] ExplicitPrivateFileDescriptor()
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(true, false);
            using (var identity = WindowsIdentity.GetCurrent())
            {
                security.SetOwner(identity.User);
                security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl, AccessControlType.Allow));
            }
            return security.GetSecurityDescriptorBinaryForm();
        }
        private static string ExplicitPrivateFileSecurity(FileStream stream)
        {
            var security = stream.GetAccessControl();
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
                if (!identity.User.Equals(security.GetOwner(typeof(SecurityIdentifier))) || !security.AreAccessRulesProtected ||
                    rules.Count != 1)
                    throw new IOException("File must have explicit private permissions.");
                var rule = (FileSystemAccessRule)rules[0];
                if (!identity.User.Equals(rule.IdentityReference) || rule.AccessControlType != AccessControlType.Allow ||
                    (rule.FileSystemRights & FileSystemRights.FullControl) != FileSystemRights.FullControl || rule.IsInherited ||
                    rule.InheritanceFlags != InheritanceFlags.None || rule.PropagationFlags != PropagationFlags.None)
                    throw new IOException("File must have explicit private permissions.");
            }
            return security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        }
        private static void EnsureExternalRoot(StorageCleanupDestination destination, FileSystemCheckSnapshot volume, CleanupDestinationAccess access)
        {
            string directory = destination.BackupDirectory;
            string nativePath = access.NativePath(volume, directory);
            // Native GUID path creation prevents a reassigned drive letter from
            // sending even the directory creation to a different volume.
            byte[] descriptor = PrivateDirectorySecurity().GetSecurityDescriptorBinaryForm();
            GCHandle pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
            try
            {
                var attributes = new SecurityAttributes { Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    SecurityDescriptor = pinned.AddrOfPinnedObject() };
                if (!CreateDirectoryNative(nativePath, ref attributes))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != 183) throw new Win32Exception(error);
                }
            }
            finally { pinned.Free(); }
            using (var guard = new ExternalDirectoryGuard(volume, directory, access)) { }
        }
        private sealed class ExternalDirectoryGuard : IDisposable
        {
            private readonly DirectoryGuard directories;
            private SafeFileHandle rootHandle;
            internal ExternalDirectoryGuard(FileSystemCheckSnapshot volume, string directory, CleanupDestinationAccess access)
            {
                if (!volume.Matches(access.ReadVolume(volume.Root))) throw new IOException("Backup volume mapping changed.");
                directories = new DirectoryGuard(directory);
                try
                {
                    rootHandle = OpenNative(access.NativePath(volume, directory), Attributes | 0x20000, ShareRead | ShareWrite,
                        OpenExisting, OpenReparse | BackupSemantics);
                    if ((Info(rootHandle).Attributes & (DirectoryAttribute | ReparseAttribute)) != DirectoryAttribute)
                        throw new IOException("Backup directory is redirected or invalid.");
                    VerifyPath(rootHandle, directory);
                    access.VerifyVolume(rootHandle, volume, directory);
                    VerifyPrivateDirectory(ReadDirectorySecurity(rootHandle));
                    if (!volume.Matches(access.ReadVolume(volume.Root))) throw new IOException("Backup volume mapping changed.");
                }
                catch { Dispose(); throw; }
            }
            public void Dispose()
            {
                if (rootHandle != null) rootHandle.Dispose();
                directories.Dispose();
            }
        }
        private static IDisposable OpenArchiveGuard(StorageCleanupHistoryItem item)
        {
            if (!item.ArchiveVolumeId.HasValue) return null;
            if (item.ArchiveVolume == null || item.BackupPath == null) throw new IOException("Backup volume is unavailable.");
            return new ExternalDirectoryGuard(item.ArchiveVolume, Path.GetDirectoryName(item.BackupPath), item.DestinationAccess);
        }
        private static DirectorySecurity ReadDirectorySecurity(SafeFileHandle handle)
        {
            IntPtr owner, group, dacl, sacl, descriptor;
            uint error = GetSecurityInfo(handle, 1, 5, out owner, out group, out dacl, out sacl, out descriptor);
            if (error != 0) throw new Win32Exception((int)error);
            try
            {
                uint size = GetSecurityDescriptorLength(descriptor);
                if (size == 0 || size > 65536) throw new IOException("Invalid backup directory security descriptor.");
                var bytes = new byte[size];
                Marshal.Copy(descriptor, bytes, 0, bytes.Length);
                var security = new DirectorySecurity();
                security.SetSecurityDescriptorBinaryForm(bytes, AccessControlSections.Owner | AccessControlSections.Access);
                return security;
            }
            finally { LocalFree(descriptor); }
        }
        private static string SourceSecurity(FileStream stream)
        {
            var security = stream.GetAccessControl();
            using (var identity = WindowsIdentity.GetCurrent())
                // A new file inherits the token's default owner. Require that same owner
                // so restore cannot silently substitute a different security descriptor.
                if (identity.Owner==null || !identity.Owner.Equals(security.GetOwner(typeof(SecurityIdentifier))) ||
                    security.AreAccessRulesProtected || security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count != 0)
                    throw new UnsupportedCleanupFileException("File ownership or explicit permissions are unsupported.");
            return security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access);
        }
        private static void VerifyPrivateBackup(string scope)
        { VerifyPrivateDirectory(Directory.GetAccessControl(BackupRoot(scope))); }
        private static void VerifyPrivateDirectory(DirectorySecurity security)
        {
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
        { return WritePrivateRecord(JournalPath(scope, item), item); }
        private static FileStream WritePreparation(string scope, StorageCleanupHistoryItem item)
        {
            var preparation = new ExternalPreparation { ItemId = item.ItemId, SessionId = item.SessionId,
                VolumeId = item.ArchiveVolumeId.Value, SerialNumber = item.ArchiveVolumeSerial.Value, CreatedUtc = item.CreatedUtc };
            return WritePrivateRecord(MarkerPath(scope, item, "prepare"), preparation);
        }
        private static FileStream WritePrivateRecord(string path, object record, bool explicitPermissions = false)
        {
            byte[] json = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(record));
            if (json.Length == 0 || json.Length > 32768) throw new IOException("Invalid cleanup journal size.");
            return PublishPrivateBytes(path, json, explicitPermissions);
        }

        internal static FileStream PublishPrivateBytes(string path, byte[] bytes, bool explicitPermissions)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > 32768) throw new IOException("Invalid private record size.");
            string directory = Path.GetDirectoryName(path);
            string temporary = Path.Combine(directory, ".wsm-record-" + Guid.NewGuid().ToString("N"));
            using (var guard = new DirectoryGuard(directory))
            using (var destination = OpenNative(directory, Attributes | 0x20 | 0x20000, ShareRead | ShareWrite, OpenExisting, OpenReparse | BackupSemantics))
            {
                var targetIdentity = Info(destination);
                VerifyRecordDirectory(destination, directory, targetIdentity);
                // A durable staging entry in the same verified private directory
                // is promoted without replacing an existing final journal.
                var handle = CreateRelativeFile(destination, Path.GetFileName(temporary), explicitPermissions);
                FileStream file = null;
                try
                {
                    file = new FileStream(handle, FileAccess.ReadWrite);
                    var staged = Inspect(handle, temporary);
                    if (staged.Volume != targetIdentity.Volume || staged.Size != 0) throw new IOException("Staged record identity could not be verified.");
                    if (explicitPermissions) ExplicitPrivateFileSecurity(file); else PrivateFileSecurity(file);
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                    var verified = VerifyPrivateBytes(handle, file, temporary, bytes, explicitPermissions);
                    VerifyRecordDirectory(destination, directory, targetIdentity);
                    RenameRelativeNoReplace(handle, destination, Path.GetFileName(path));
                    file.Flush(true);
                    var published = VerifyPrivateBytes(handle, file, path, bytes, explicitPermissions);
                    // NTFS filename tunneling may preserve a prior creation time at the new name.
                    // The record is bound by the held file ID, exact bytes, attributes and ACL.
                    if (verified.Volume != published.Volume || verified.Index != published.Index || verified.Size != published.Size ||
                        verified.Attributes != published.Attributes || verified.SecurityDescriptor != published.SecurityDescriptor)
                        throw new IOException("Published cleanup record identity changed.");
                    return file;
                }
                catch (Exception primary)
                {
                    string cleanup = TryDiscardOwnedHandle(handle);
                    try { if (file != null) file.Dispose(); else handle.Dispose(); }
                    catch (Exception closeError)
                    {
                        cleanup = (cleanup == null ? "" : cleanup + " ") + "Record close failed: " + OperationError(closeError);
                    }
                    if (cleanup != null)
                        throw new IOException("Primary record error: " + OperationError(primary) + ". Incomplete record cleanup: " + cleanup, primary);
                    throw;
                }
            }
        }

        private static void VerifyRecordDirectory(SafeFileHandle handle, string path, NativeInfo original)
        {
            var current = Info(handle);
            if ((current.Attributes & (DirectoryAttribute | ReparseAttribute)) != DirectoryAttribute || current.Volume != original.Volume ||
                current.IndexHigh != original.IndexHigh || current.IndexLow != original.IndexLow)
                throw new IOException("Private record directory identity changed.");
            VerifyPath(handle, path);
            VerifyPrivateDirectory(ReadDirectorySecurity(handle));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RecordUnicodeString { internal ushort Length, MaximumLength; internal IntPtr Buffer; }
        [StructLayout(LayoutKind.Sequential)]
        private struct RecordObjectAttributes
        { internal int Length; internal IntPtr Root, Name; internal uint Flags; internal IntPtr SecurityDescriptor, SecurityQuality; }
        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern int NtCreateFile(out IntPtr handle, uint access, ref RecordObjectAttributes attributes,
            out StartupIoStatusBlock status, IntPtr allocationSize, uint fileAttributes, uint shareAccess, uint disposition,
            uint options, IntPtr eaBuffer, uint eaLength);

        private static SafeFileHandle CreateRelativeFile(SafeFileHandle directory, string name, bool explicitPermissions)
        {
            if (String.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name == "." || name == "..")
                throw new IOException("Invalid direct staging filename.");
            int bytes = Encoding.Unicode.GetByteCount(name);
            if (bytes > UInt16.MaxValue - 2) throw new IOException("Staging filename is too long.");
            IntPtr characters = Marshal.StringToHGlobalUni(name);
            IntPtr unicode = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(RecordUnicodeString)));
            GCHandle pinned = default(GCHandle);
            bool referenced = false;
            try
            {
                if (explicitPermissions) pinned = GCHandle.Alloc(ExplicitPrivateFileDescriptor(), GCHandleType.Pinned);
                directory.DangerousAddRef(ref referenced);
                Marshal.StructureToPtr(new RecordUnicodeString { Length = (ushort)bytes, MaximumLength = (ushort)(bytes + 2), Buffer = characters }, unicode, false);
                var attributes = new RecordObjectAttributes { Length = Marshal.SizeOf(typeof(RecordObjectAttributes)), Root = directory.DangerousGetHandle(),
                    Name = unicode, Flags = 0x40, SecurityDescriptor = pinned.IsAllocated ? pinned.AddrOfPinnedObject() : IntPtr.Zero };
                IntPtr raw;
                StartupIoStatusBlock status;
                // FILE_CREATE, FILE_NON_DIRECTORY_FILE, FILE_SYNCHRONOUS_IO_NONALERT, FILE_OPEN_REPARSE_POINT.
                int result = NtCreateFile(out raw, Read | Write | Delete | 0x100000, ref attributes, out status, IntPtr.Zero, 0x80, 0, 2,
                    OpenReparse | 0x40 | 0x20, IntPtr.Zero, 0);
                if (result != 0) throw new Win32Exception(unchecked((int)RtlNtStatusToDosError(result)));
                return new SafeFileHandle(raw, true);
            }
            finally
            {
                if (pinned.IsAllocated) pinned.Free();
                if (referenced) directory.DangerousRelease();
                Marshal.FreeHGlobal(unicode);
                Marshal.FreeHGlobal(characters);
            }
        }

        private static CleanupFileIdentity VerifyPrivateBytes(SafeFileHandle handle, FileStream file, string path, byte[] bytes, bool explicitPermissions)
        {
            var identity = Inspect(handle, path);
            if (identity.Size != bytes.Length) throw new IOException("Cleanup record size changed.");
            identity.SecurityDescriptor = explicitPermissions ? ExplicitPrivateFileSecurity(file) : PrivateFileSecurity(file);
            file.Position = 0;
            byte[] readback = new byte[bytes.Length];
            int offset = 0;
            while (offset < readback.Length)
            {
                int count = file.Read(readback, offset, readback.Length - offset);
                if (count == 0) throw new IOException("Cleanup record readback ended early.");
                offset += count;
            }
            if (!bytes.SequenceEqual(readback)) throw new IOException("Cleanup record readback differs from the written record.");
            return identity;
        }

        private static bool TryPrivateStagedRecord(string path, bool explicitPermissions, out CleanupFileIdentity identity)
        {
            identity = null;
            string name = Path.GetFileName(path);
            if (!name.StartsWith(".wsm-record-", StringComparison.Ordinal) || !ValidId(name.Substring(".wsm-record-".Length))) return false;
            try
            {
                using (var handle = OpenOrdinary(path, Read, ShareRead))
                using (var file = new FileStream(handle, FileAccess.Read))
                {
                    var observed = Inspect(handle, path);
                    if (observed.Size < 0 || observed.Size > 32768) return false;
                    observed.SecurityDescriptor = explicitPermissions ? ExplicitPrivateFileSecurity(file) : PrivateFileSecurity(file);
                    identity = observed;
                    return true;
                }
            }
            catch (Exception error) { if (!Expected(error)) throw; return false; }
        }
        private static string ReadPrivateRecord(string path)
        {
            using (var handle = OpenOrdinary(path, Read, ShareRead))
            using (var stream = new FileStream(handle, FileAccess.Read))
            {
                long size = Inspect(handle, path).Size;
                if (size <= 0 || size > 32768) throw new IOException("Invalid cleanup journal.");
                PrivateFileSecurity(stream);
                var bytes = new byte[(int)size];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0) throw new IOException("Incomplete cleanup journal.");
                    offset += read;
                }
                if (stream.ReadByte() != -1) throw new IOException("Cleanup journal changed during read.");
                return new UTF8Encoding(false, true).GetString(bytes);
            }
        }
        private static T ReadCanonicalRecord<T>(string json) where T : class
        {
            var serializer = new JavaScriptSerializer();
            var record = serializer.Deserialize<T>(json);
            if (record == null || !StrictJournalJson.Equivalent(json, serializer.Serialize(record)))
                throw new IOException("Invalid or noncanonical cleanup journal.");
            return record;
        }

        // Exact layouts emitted by alpha.11, alpha.12–14, and alpha.15–27.
        // Reconstruct historical layout from typed values, including nested identity,
        // to reject duplicate keys, unknown fields, ambiguous types and changed casing.
        private static readonly string[][] LegacyJournalFields = {
            new[] { "SessionId", "ItemId", "Path", "Category", "BackupPath", "State", "Message", "SizeBytes", "BackupBytes",
                "CreatedUtc", "CanRestore", "Hash", "Identity" },
            new[] { "SessionId", "ItemId", "Path", "Category", "BackupPath", "State", "Message", "SizeBytes", "BackupBytes",
                "CreatedUtc", "CanRestore", "CanReviewRelease", "CanReleaseBackup", "ArchivePresent", "ArchiveReleasedBytes",
                "FreeBytesBefore", "FreeBytesAfter", "Hash", "BackupHash", "Identity" }
        };
        private static StorageCleanupHistoryItem ReadCanonicalJournal(string json)
        {
            var serializer = new JavaScriptSerializer();
            var item = serializer.Deserialize<StorageCleanupHistoryItem>(json);
            if (item == null) throw new IOException("Invalid cleanup journal.");
            string canonical = serializer.Serialize(item);
            if (item.SourceVolumeId.HasValue && StrictJournalJson.Equivalent(json, canonical) && ValidHash(item.BackupHash)) return item;
            var fields = serializer.Deserialize<Dictionary<string, object>>(canonical);
            fields.Remove("SourceVolumeId");
            if (ValidHash(item.BackupHash) && StrictJournalJson.Equivalent(json, serializer.Serialize(fields))) return item;
            foreach (var layout in LegacyJournalFields)
            {
                string projected = "{" + String.Join(",", layout.Select(key => serializer.Serialize(key) + ":" + serializer.Serialize(fields[key]))) + "}";
                if (StrictJournalJson.Equivalent(json, projected) && (!layout.Contains("BackupHash") || ValidHash(item.BackupHash))) return item;
            }
            throw new IOException("Invalid or noncanonical cleanup journal.");
        }
        private static StorageCleanupHistoryItem ReadJournal(string scope, string path, CleanupDestinationAccess access,
            Func<FileSystemCheckSnapshot[]> volumes = null)
        {
            var item = ReadCanonicalJournal(ReadPrivateRecord(path));
            if (item == null || !ValidId(item.ItemId) || !ValidId(item.SessionId) ||
                !String.Equals(path, JournalPath(scope, item), StringComparison.OrdinalIgnoreCase) ||
                item.Identity == null || String.IsNullOrEmpty(item.Identity.SecurityDescriptor) || item.SizeBytes <= 0 || item.SizeBytes > MaxFileBytes ||
                item.Identity.Size != item.SizeBytes || !ValidHash(item.Hash) || (item.BackupHash != null && !ValidHash(item.BackupHash)) ||
                item.BackupBytes <= 0 || item.State != "BackupReady" ||
                item.ArchiveVolumeId.HasValue != item.ArchiveVolumeSerial.HasValue ||
                item.ArchiveVolumeId == Guid.Empty || item.SourceVolumeId == Guid.Empty)
                throw new IOException("Invalid cleanup journal.");
            EnsureAllowed(scope, item.Path, item.Category);
            var volume = item.ArchiveVolumeId.HasValue ? ResolveArchiveVolume(item.ArchiveVolumeId.Value,
                item.ArchiveVolumeSerial.Value, volumes == null ? AvailableVolumes(access) : volumes()) : null;
            SetArchiveLocation(scope, item, volume, access);
            item.Message = "";
            item.FreeBytesBefore = -1;
            item.FreeBytesAfter = -1;
            item.BackupFreeBytesBefore = -1;
            item.BackupFreeBytesAfter = -1;
            item.CanVerifyBackup = false;
            item.ArchiveVerified = false;
            item.RawArchiveHashVerified = false;
            item.VerifiedUtc = null;
            return item;
        }
        private enum MarkerObservation { Absent, Valid, EmptyPrivate, Invalid }

        private static void WriteMarker(string scope, StorageCleanupHistoryItem item, string state)
        {
            string path = MarkerPath(scope, item, state);
            var observation = ObserveMarker(scope, item, state);
            if (observation == MarkerObservation.Valid) return;
            if (observation == MarkerObservation.Invalid) throw new IOException("An invalid completion marker already exists. It will be retained for review.");
            if (observation == MarkerObservation.EmptyPrivate)
            {
                // A legacy torn marker is completed only on the exact ordinary private
                // empty file, while the approved operation's evidence is still held.
                using (var handle = OpenOrdinary(path, Read | Write, 0))
                using (var file = new FileStream(handle, FileAccess.ReadWrite))
                {
                    if (Inspect(handle, path).Size != 0) throw new IOException("The incomplete marker changed before finalization.");
                    PrivateFileSecurity(file);
                    file.WriteByte(1);
                    file.Flush(true);
                    VerifyPrivateBytes(handle, file, path, new byte[] { 1 }, false);
                }
                return;
            }
            using (var stream = PublishPrivateBytes(path, new byte[] { 1 }, false)) { }
        }
        private static bool MarkerExists(string scope, StorageCleanupHistoryItem item, string state)
        { return ObserveMarker(scope, item, state) == MarkerObservation.Valid; }

        private static MarkerObservation ObserveMarker(string scope, StorageCleanupHistoryItem item, string state)
        {
            string path = MarkerPath(scope, item, state);
            try
            {
                if (!PathPresent(path)) return MarkerObservation.Absent;
                using (var h = OpenOrdinary(path, Read, ShareRead))
                {
                    long size = Inspect(h, path).Size;
                    using (var stream = new FileStream(h, FileAccess.Read))
                    {
                        PrivateFileSecurity(stream);
                        if (size == 0) return MarkerObservation.EmptyPrivate;
                        return size == 1 && stream.ReadByte() == 1 ? MarkerObservation.Valid : MarkerObservation.Invalid;
                    }
                }
            }
            catch (Exception e) { if (!Expected(e)) throw; return MarkerObservation.Invalid; }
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
        private sealed class MutationGuard : IDisposable
        {
            internal MutationGuard(CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                while (!Monitor.TryEnter(MutationLock, 50)) cancel.ThrowIfCancellationRequested();
                try { cancel.ThrowIfCancellationRequested(); }
                catch { Monitor.Exit(MutationLock); throw; }
            }
            public void Dispose() { Monitor.Exit(MutationLock); }
        }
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
        private sealed class UnsupportedCleanupFileException : IOException
        {
            internal UnsupportedCleanupFileException(string message) : base(message) { }
        }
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
                throw new UnsupportedCleanupFileException("Unsupported file type, attributes or hard links.");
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
            if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (size >= result.Capacity || !String.Equals(result.ToString(), @"\\?\" + expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Canonical path could not be verified.");
        }
        private static void VerifyVolumeHandle(SafeFileHandle handle, FileSystemCheckSnapshot volume, string path)
        {
            if (Info(handle).Volume != volume.SerialNumber) throw new IOException("Backup volume serial changed.");
            var result = new StringBuilder(32768);
            uint size = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 1);
            string expected = LocalAccess.NativePath(volume, path);
            if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (size >= result.Capacity ||
                !String.Equals(result.ToString(), expected, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Backup volume or canonical path changed.");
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
                    throw new UnsupportedCleanupFileException("Alternate data streams are unsupported.");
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
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        { public int Length; public IntPtr SecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle; }
        [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateDirectoryNative(string path, ref SecurityAttributes attributes);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFilePrivate(string path, uint access, uint share, ref SecurityAttributes attributes,
            uint disposition, uint flags, IntPtr template);
        [DllImport("advapi32.dll")]
        private static extern uint GetSecurityInfo(SafeFileHandle handle, int objectType, uint information, out IntPtr owner,
            out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
        [DllImport("advapi32.dll")]
        private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
        [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint NativeFileAttributes(string path);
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
        private static extern bool SetFileTime(SafeFileHandle handle, ref long created, IntPtr accessed, ref long modified);
    }
}
