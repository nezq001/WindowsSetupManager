using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Wsm;

internal static class StorageCleanupTests
{
    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("Storage cleanup: " + label);
        Console.WriteLine("PASS storage cleanup: " + label);
    }
    private static void Age(string path)
    { SetAge(path, 30, 30); }
    private static string Alpha11Journal(string raw)
    {
        var serializer = new JavaScriptSerializer();
        var fields = serializer.Deserialize<Dictionary<string, object>>(raw);
        var layout = new[] { "SessionId", "ItemId", "Path", "Category", "BackupPath", "State", "Message", "SizeBytes", "BackupBytes",
            "CreatedUtc", "CanRestore", "Hash", "Identity" };
        return "{" + String.Join(",", layout.Select(key => serializer.Serialize(key) + ":" + serializer.Serialize(fields[key]))) + "}";
    }
    private static void TestStrictJournalShape()
    {
        string expected = "{\"a\":1,\"nested\":{\"first\":true,\"second\":[0,\"text\"]}}";
        Check(StrictJournalJson.Equivalent("{\"nested\":{\"second\":[0,\"text\"],\"first\":true},\"a\":1}", expected),
            "journal shape accepts property reordering at all depths");
        Check(!StrictJournalJson.Equivalent("{\"a\":1,\"a\":1}", "{\"a\":1}") &&
            !StrictJournalJson.Equivalent("{\"a\":1,\"\\u0061\":1}", "{\"a\":1}"),
            "literal and escaped duplicate keys rejected");
        Check(!StrictJournalJson.Equivalent("{\"a\":\"1\"}", "{\"a\":1}") &&
            !StrictJournalJson.Equivalent("{\"A\":1}", "{\"a\":1}") &&
            !StrictJournalJson.Equivalent("{\"a\":1,\"other\":null}", "{\"a\":1}"),
            "journal scalar types, exact field casing and known fields enforced");
        Check(!StrictJournalJson.Equivalent("{\"a\":[1,2]}", "{\"a\":[2,1]}") &&
            !StrictJournalJson.Equivalent("{\"a\":1}{}", "{\"a\":1}") &&
            !StrictJournalJson.Equivalent("{\"\\q\":1}", "{\"q\":1}"),
            "array order, trailing data and invalid escapes rejected");
    }
    private static void SetAge(string path, int createdDays, int modifiedDays)
    {
        DateTime now = DateTime.UtcNow;
        File.SetCreationTimeUtc(path, now.AddDays(-createdDays));
        File.SetLastWriteTimeUtc(path, now.AddDays(-modifiedDays));
    }
    private static void TestRecordPublicationAndMissingParent(string scope, string backup)
    {
        string collision = Path.Combine(backup, "record-collision-" + Guid.NewGuid().ToString("N") + ".fixture");
        byte[] sentinel = Encoding.UTF8.GetBytes("synthetic existing record");
        byte[] replacement = Encoding.UTF8.GetBytes("synthetic new private record");
        File.WriteAllBytes(collision, sentinel);
        bool refused = false;
        try { using (var record = StorageCleanup.PublishPrivateBytes(collision, replacement, true)) { } }
        catch (IOException) { refused = true; }
        catch (Win32Exception) { refused = true; }
        Check(refused && File.ReadAllBytes(collision).SequenceEqual(sentinel) && !Directory.EnumerateFiles(backup, ".wsm-record-*").Any(),
            "atomic record publication collision preserves existing target and discards only owned staging file");
        File.Delete(collision);
        using (var record = StorageCleanup.PublishPrivateBytes(collision, replacement, true)) { }
        Check(File.ReadAllBytes(collision).SequenceEqual(replacement) && !Directory.EnumerateFiles(backup, ".wsm-record-*").Any(),
            "durable staged bytes publish to final direct path without residual staging entries");
        File.Delete(collision);
        string staged = Path.Combine(backup, ".wsm-record-" + Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(staged, replacement);
        var orphan = StorageCleanup.History(scope).Single(i => i.Path == staged);
        Check(orphan.State == "StagedRecord" && orphan.SessionId == null && NoRecoveryActions(orphan) && File.ReadAllBytes(staged).SequenceEqual(replacement),
            "interrupted unpublished record is retained without granting recovery actions");
        File.Delete(staged);
        string directory = Directory.CreateDirectory(Path.Combine(scope, "Temp", "missing-parent-" + Guid.NewGuid().ToString("N"))).FullName;
        string source = Path.Combine(directory, "fixture.tmp");
        File.WriteAllBytes(source, Enumerable.Repeat((byte)0x73, 16384).ToArray());
        Age(source);
        var preview = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" });
        var candidate = preview.Candidates.Single(i => i.Path == source);
        var nativeVolume = FileSystemCheck.ReadMountedVolumeIdentity(Path.GetPathRoot(source), false);
        Check(candidate.SourceVolumeId == nativeVolume.VolumeId, "preview records the native original volume GUID");
        candidate.SourceVolumeId = Guid.NewGuid();
        var refusedSource = StorageCleanup.Apply(scope, preview, new[] { candidate }, CancellationToken.None).Items.Single();
        Check(refusedSource.State == "Skipped" && File.Exists(source) && !File.Exists(refusedSource.BackupPath),
            "cleanup refuses a different original volume GUID before archive preparation");
        candidate.SourceVolumeId = nativeVolume.VolumeId;
        var removed = StorageCleanup.Apply(scope, preview, new[] { candidate }, CancellationToken.None).Items.Single();
        Check(removed.State == "Removed" && removed.SourceVolumeId == nativeVolume.VolumeId, "missing-parent fixture backed up before deletion with original volume evidence");
        string journal = Path.Combine(backup, removed.ItemId + ".json");
        string canonical = File.ReadAllText(journal);
        var serializer = new JavaScriptSerializer();
        var recordFields = serializer.Deserialize<Dictionary<string, object>>(canonical);
        recordFields["SourceVolumeId"] = Guid.NewGuid().ToString();
        File.WriteAllText(journal, serializer.Serialize(recordFields));
        var wrongVolume = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(wrongVolume.State == "SourceVolumeUnavailable" && wrongVolume.CanVerifyBackup && !wrongVolume.CanRestore &&
            StorageCleanup.VerifyBackup(scope, wrongVolume, CancellationToken.None).ArchiveVerified &&
            StorageCleanup.Restore(scope, wrongVolume).State == "SourceVolumeUnavailable" && !File.Exists(source),
            "different original volume blocks restoration while retained archive verification remains available");
        recordFields.Remove("SourceVolumeId");
        File.WriteAllText(journal, serializer.Serialize(recordFields));
        var legacy = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(!legacy.SourceVolumeId.HasValue && legacy.CanRestore && StorageCleanup.VerifyBackup(scope, legacy, CancellationToken.None).ArchiveVerified,
            "canonical prior journal without a GUID continues to use the recorded original serial");
        File.WriteAllText(journal, canonical);
        Directory.Delete(directory);
        var missing = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(missing.State == "ParentUnavailable" && !missing.CanRestore && missing.CanVerifyBackup &&
            StorageCleanup.VerifyBackup(scope, missing, CancellationToken.None).ArchiveVerified &&
            StorageCleanup.Restore(scope, missing).State == "ParentUnavailable" && !Directory.Exists(directory),
            "missing original parent distinctly reported, archive verified and parent not silently recreated");
        Directory.CreateDirectory(directory);
        var fresh = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(fresh.CanRestore && StorageCleanup.Restore(scope, fresh).State == "Restored" && File.ReadAllBytes(source).All(value => value == 0x73),
            "explicit restore works after ordinary original parent is recreated");
        var completed = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        var releaseReview = StorageCleanup.ReviewRestoredBackup(scope, completed);
        recordFields["SourceVolumeId"] = Guid.NewGuid().ToString();
        File.WriteAllText(journal, serializer.Serialize(recordFields));
        var changedAfterRestore = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(releaseReview.CanReleaseBackup && changedAfterRestore.State == "SourceVolumeUnavailable" &&
            changedAfterRestore.CanVerifyBackup && !changedAfterRestore.CanReviewRelease &&
            StorageCleanup.VerifyBackup(scope, changedAfterRestore, CancellationToken.None).ArchiveVerified,
            "original volume mismatch after restoration retains an independently verifiable archive and blocks release review");
        RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, releaseReview),
            "stale release approval cannot consume an archive after its original volume evidence changes");
        Check(File.Exists(releaseReview.BackupPath) && File.ReadAllBytes(source).All(value => value == 0x73),
            "stale release refusal leaves both restored source and archive intact");
        File.WriteAllText(journal, canonical);
        File.Delete(source);
        Directory.Delete(directory);
    }

    private static void TestPinnedRestoreDirectory(string scope)
    {
        string root = Directory.CreateDirectory(Path.Combine(scope, "restore-directory-fixture")).FullName;
        string parent = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(root, "unrelated")).FullName;
        string temporary = Path.Combine(parent, ".wsm-restore-fixture");
        string original = Path.Combine(parent, "recovered.tmp");
        string redirected = Path.Combine(outside, "recovered.tmp");
        File.WriteAllText(redirected, "unrelated original");
        using (var pinned = new StorageCleanup.CleanupRestoreDirectory(parent))
        {
            int junctionError = StartupFolderTests.SetJunction(parent, outside);
            if (junctionError == 0)
            {
                bool refused = false;
                try { using (var staged = pinned.CreateTemporary(temporary)) { } }
                catch (IOException) { refused = true; }
                catch (Win32Exception) { refused = true; }
                finally { StartupFolderTests.ClearJunction(parent); }
                Check(refused && !File.Exists(Path.Combine(outside, Path.GetFileName(temporary))) &&
                    File.ReadAllText(redirected) == "unrelated original", "pinned restoration rejects an in-place parent junction without any writes outside");
            }
            else Console.WriteLine("SKIP storage cleanup: Windows blocked in-place restore junction fixture (" + junctionError + ")");

            bool escaped = false;
            try { using (var staged = pinned.CreateTemporary(Path.Combine(outside, ".escaped"))) { } }
            catch (IOException) { escaped = true; }
            Check(escaped && !File.Exists(Path.Combine(outside, ".escaped")), "restore staging accepts only direct children of the pinned parent");
            using (var staged = pinned.CreateTemporary(temporary))
            using (var output = new FileStream(staged, FileAccess.ReadWrite))
            {
                output.WriteByte(0x42);
                output.Flush(true);
                File.WriteAllText(original, "independent replacement");
                bool refused = false;
                try { pinned.Publish(staged, temporary, original); }
                catch (Win32Exception) { refused = true; }
                Check(refused && File.ReadAllText(original) == "independent replacement",
                    "native relative restore publication preserves a destination created after staging");
                File.Delete(original);
                pinned.Publish(staged, temporary, original);
            }
        }
        Check(!File.Exists(temporary) && File.ReadAllBytes(original).SequenceEqual(new byte[] { 0x42 }) &&
            File.ReadAllText(redirected) == "unrelated original", "relative publication moves only the exact staged handle to the approved original name");
        File.Delete(original);
        File.Delete(redirected);
        Directory.Delete(parent);
        Directory.Delete(outside);
        Directory.Delete(root);
    }

    private static void TestPinnedArchiveDirectory(string scope)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        SecurityIdentifier owner;
        using (var identity = WindowsIdentity.GetCurrent()) owner = identity.User;
        security.SetOwner(owner);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        string directory = Directory.CreateDirectory(Path.Combine(scope, "bound-archive-fixture"), security).FullName;
        string outside = Directory.CreateDirectory(Path.Combine(scope, "unrelated-archive-fixture")).FullName;
        string path = Path.Combine(directory, "archive-fixture.gz"), unrelated = Path.Combine(outside, "archive-fixture.gz");
        File.WriteAllText(unrelated, "unrelated fixture");
        using (var parent = new StorageCleanup.CleanupArchiveDirectory(directory))
        {
            int junctionError = StartupFolderTests.SetJunction(directory, outside);
            if (junctionError == 0)
            {
                bool refused = false;
                try { using (var file = parent.Create(path)) { } }
                catch (IOException) { refused = true; }
                catch (Win32Exception) { refused = true; }
                finally { StartupFolderTests.ClearJunction(directory); }
                Check(refused && !File.Exists(path) && File.ReadAllText(unrelated) == "unrelated fixture",
                    "late backup directory junction is refused before writing any archive bytes");
            }
            else Console.WriteLine("SKIP storage cleanup: Windows blocked in-place archive junction fixture (" + junctionError + ")");

            File.WriteAllText(path, "existing fixture");
            bool collision = false;
            try { using (var file = parent.Create(path)) { } }
            catch (Win32Exception) { collision = true; }
            Check(collision && File.ReadAllText(path) == "existing fixture",
                "relative backup creation preserves an occupied destination");
            File.Delete(path);
            using (var handle = parent.Create(path))
            using (var archive = new FileStream(handle, FileAccess.ReadWrite))
            {
                var permissions = archive.GetAccessControl();
                var rules = permissions.GetAccessRules(true, true, typeof(SecurityIdentifier));
                Check(archive.Length == 0 && permissions.AreAccessRulesProtected &&
                    owner.Equals(permissions.GetOwner(typeof(SecurityIdentifier))) && rules.Count == 1 &&
                    owner.Equals(rules[0].IdentityReference) && !rules[0].IsInherited,
                    "both backup code paths create an empty explicitly private file before archiving data");
            }
        }
        File.Delete(path);
        File.Delete(unrelated);
        Directory.Delete(directory);
        Directory.Delete(outside);
    }
    private static void RejectRelease(Action action, string label)
    {
        try { action(); }
        catch (InvalidOperationException e)
        {
            Check(e.Message.Contains("reviewed"), label);
            return;
        }
        throw new InvalidOperationException("Storage cleanup release accepted: " + label);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CreateSymbolicLink(string path, string target, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    private static bool TrySymbolicLink(string path, string target, bool directory)
    {
        uint flags = directory ? 1U : 0U;
        if (CreateSymbolicLink(path, target, flags | 2U) || CreateSymbolicLink(path, target, flags)) return true;
        int error = Marshal.GetLastWin32Error();
        if (error != 5 && error != 1314) throw new Win32Exception(error);
        using (var identity = WindowsIdentity.GetCurrent())
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                throw new Win32Exception(error);
        Console.WriteLine("SKIP storage cleanup: symbolic link fixture requires local privilege (" + error + ")");
        return false;
    }
    private sealed class ScanRecorder : IProgress<StorageCleanupScanProgress>
    {
        internal readonly List<StorageCleanupScanProgress> Reports = new List<StorageCleanupScanProgress>();
        internal Action<StorageCleanupScanProgress> OnReport;
        public void Report(StorageCleanupScanProgress report) { Reports.Add(report); if (OnReport != null) OnReport(report); }
    }
    private sealed class BatchRecorder : IProgress<StorageCleanupBatchVerificationProgress>
    {
        private readonly Action<StorageCleanupBatchVerificationProgress> report;
        internal BatchRecorder(Action<StorageCleanupBatchVerificationProgress> report) { this.report = report; }
        public void Report(StorageCleanupBatchVerificationProgress value) { report(value); }
    }
    private static void RejectCategories(Action action, string label)
    {
        try { action(); }
        catch (ArgumentException) { Check(true, label); return; }
        throw new InvalidOperationException("Invalid cleanup categories accepted.");
    }
    private sealed class CancellingReadStream : MemoryStream
    {
        private readonly CancellationTokenSource cancel;
        internal int Reads;
        internal CancellingReadStream(byte[] bytes, CancellationTokenSource cancel) : base(bytes, false)
        { this.cancel = cancel; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            Reads++;
            cancel.Cancel();
            return read;
        }
    }
    private sealed class CancellingArchiveStream : FileStream
    {
        private readonly CancellationTokenSource cancel;
        private readonly int cancelRead;
        internal int Reads;
        internal CancellingArchiveStream(SafeFileHandle handle, CancellationTokenSource cancel, int cancelRead)
            : base(handle, FileAccess.Read)
        { this.cancel = cancel; this.cancelRead = cancelRead; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            if (++Reads == cancelRead) cancel.Cancel();
            return read;
        }
    }
    private static bool Cancelled(Action action)
    {
        try { action(); return false; }
        catch (OperationCanceledException) { return true; }
    }
    private static bool NoRecoveryActions(StorageCleanupHistoryItem item)
    {
        return !item.CanRestore && !item.CanReviewRelease && !item.CanReleaseBackup && !item.CanVerifyBackup && item.Review == null &&
            item.ArchiveReleasedBytes == 0;
    }

    private static void TestRestoreCancellation(string scope, string backupDirectory)
    {
        string parent = Directory.CreateDirectory(Path.Combine(scope, "Temp", "restore-cancellation")).FullName;
        string original = Path.Combine(parent, "restore-cancellation.tmp");
        byte[] contents = Enumerable.Repeat((byte)0x51, 256 * 1024).ToArray();
        File.WriteAllBytes(original, contents);
        Age(original);
        var preview = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" });
        var candidate = preview.Candidates.Single(item => item.Path == original);
        var removed = StorageCleanup.Apply(scope, preview, new[] { candidate }, CancellationToken.None).Items.Single();
        Check(removed.State == "Removed", "cancellable restore fixture archived");
        var reviewed = StorageCleanup.History(scope).Single(item => item.ItemId == removed.ItemId);
        string journal = Path.Combine(backupDirectory, removed.ItemId + ".json");
        string marker = Path.Combine(backupDirectory, removed.ItemId + ".restored");
        byte[] journalBytes = File.ReadAllBytes(journal), archiveBytes = File.ReadAllBytes(reviewed.BackupPath);
        Check(Cancelled(() => StorageCleanup.Restore(scope, reviewed, new CancellationToken(true))),
            "pre-cancelled restore starts no work");

        foreach (var target in new[] { StorageCleanupRestorePhase.VerifyBackup, StorageCleanupRestorePhase.StageFile, StorageCleanupRestorePhase.PublishFile })
        {
            using (var source = new CancellationTokenSource())
            {
                var observed = new List<StorageCleanupRestorePhase>();
                bool cancelled = Cancelled(() => StorageCleanup.Restore(scope, reviewed, source.Token, phase =>
                {
                    observed.Add(phase);
                    if (phase == target) source.Cancel();
                }));
                Check(cancelled && observed.LastOrDefault() == target && observed.Count > 0 && !File.Exists(original) &&
                    !File.Exists(marker) && !Directory.EnumerateFileSystemEntries(parent).Any() &&
                    File.ReadAllBytes(journal).SequenceEqual(journalBytes) && File.ReadAllBytes(reviewed.BackupPath).SequenceEqual(archiveBytes),
                    "restore cancellation at " + target + " leaves no staged or original file and preserves recovery evidence");
            }
        }

        using (var afterPublication = new CancellationTokenSource())
        {
            var phases = new List<StorageCleanupRestorePhase>();
            var completed = StorageCleanup.Restore(scope, reviewed, afterPublication.Token, phase =>
            {
                phases.Add(phase);
                if (phase == StorageCleanupRestorePhase.RecordCompletion)
                {
                    afterPublication.Cancel();
                    throw new InvalidOperationException("Synthetic unavailable progress display.");
                }
            });
            Check(afterPublication.IsCancellationRequested && phases.SequenceEqual(new[] { StorageCleanupRestorePhase.VerifyBackup,
                StorageCleanupRestorePhase.StageFile, StorageCleanupRestorePhase.PublishFile, StorageCleanupRestorePhase.RecordCompletion }) &&
                completed.State == "Restored" && File.ReadAllBytes(marker).SequenceEqual(new byte[] { 1 }) &&
                File.ReadAllBytes(original).SequenceEqual(contents), "cancellation and progress errors after publication let the exact file finalize durably");
        }
        File.Delete(marker);
        var pending = StorageCleanup.History(scope).Single(item => item.ItemId == removed.ItemId);
        using (var finalize = new CancellationTokenSource())
        {
            Check(pending.State == "RestorePending" && Cancelled(() => StorageCleanup.Restore(scope, pending, finalize.Token, phase =>
            {
                if (phase == StorageCleanupRestorePhase.RecordCompletion) finalize.Cancel();
            })) && !File.Exists(marker) && File.ReadAllBytes(original).SequenceEqual(contents),
                "cancellation before finalizing an existing exact original preserves the file and pending marker state");
        }
        Check(StorageCleanup.Restore(scope, pending).State == "Restored" && File.Exists(marker),
            "explicit retry after cancelled finalization completes from original evidence");
        File.Delete(original);
        Directory.Delete(parent);
    }
    private static void TestArchiveVerification(string scope, string backupDirectory)
    {
        string source = Path.Combine(scope, "Temp", "verification-fixture-" + Guid.NewGuid().ToString("N") + ".bin");
        byte[] expected = Enumerable.Repeat((byte)'v', 16384).ToArray();
        File.WriteAllBytes(source, expected);
        Age(source);
        var preview = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" });
        var removed = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == source),
            CancellationToken.None).Items.Single();
        Check(removed.State == "Removed" && !File.Exists(source), "verification fixture archive created through normal cleanup");
        var history = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(history.CanVerifyBackup && !history.ArchiveVerified && !history.RawArchiveHashVerified && !history.VerifiedUtc.HasValue,
            "history offers verification without inventing prior hash evidence");
        string journalPath = Path.Combine(backupDirectory, history.ItemId + ".json");
        byte[] archiveBytes = File.ReadAllBytes(history.BackupPath), journalBytes = File.ReadAllBytes(journalPath);
        var before = Directory.GetFiles(backupDirectory).OrderBy(p => p).Select(path =>
            new { Path = path, Bytes = File.ReadAllBytes(path) }).ToArray();
        var verified = StorageCleanup.VerifyBackup(scope, history, CancellationToken.None);
        Check(verified.State == "Removed" && verified.ArchiveVerified && verified.RawArchiveHashVerified && verified.VerifiedUtc.HasValue &&
            verified.VerifiedUtc.Value.Kind == DateTimeKind.Utc && !verified.CanReleaseBackup && verified.Review == null && !File.Exists(source),
            "explicit archive verification checks raw and payload hashes without release evidence");
        var serializer = new JavaScriptSerializer();
        string transient = serializer.Serialize(verified);
        Check(!transient.Contains("\"CanVerifyBackup\"") && !transient.Contains("\"ArchiveVerified\"") &&
            !transient.Contains("\"RawArchiveHashVerified\"") && !transient.Contains("\"VerifiedUtc\""),
            "verification flags and time never serialize into journal data");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            Check(Cancelled(() => StorageCleanup.VerifyBackup(scope, history, cancel.Token)), "pre-cancelled verification returns no evidence");
        }
        CancelWhileProcessLockHeld(token => Cancelled(() => StorageCleanup.VerifyBackup(scope, history, token)),
            "archive verification cancellation interrupts process-lock wait");
        foreach (int cancelRead in new[] { 1, 3 })
        {
            using (var cancel = new CancellationTokenSource())
            using (var handle = CreateFile(history.BackupPath, 0x80000000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
            using (var stream = new CancellingArchiveStream(handle, cancel, cancelRead))
            {
                string hash;
                Check(Cancelled(() => StorageCleanup.VerifyArchive(history, handle, stream, out hash, cancel.Token)) &&
                    stream.Reads == cancelRead, cancelRead == 1 ? "raw archive hash cancellation returns no evidence" :
                    "decompressed payload hash cancellation returns no evidence");
            }
        }
        Check(Directory.GetFiles(backupDirectory).OrderBy(p => p).SequenceEqual(before.Select(p => p.Path)) &&
            before.All(p => File.ReadAllBytes(p.Path).SequenceEqual(p.Bytes)) && !File.Exists(source),
            "successful and cancelled verification leave original and every backup artifact untouched");

        File.WriteAllText(source, "fixture conflict");
        var conflict = StorageCleanup.History(scope).Single(i => i.ItemId == history.ItemId);
        var verifiedConflict = StorageCleanup.VerifyBackup(scope, conflict, CancellationToken.None);
        Check(conflict.State == "Conflict" && conflict.CanVerifyBackup && verifiedConflict.State == "Conflict" &&
            verifiedConflict.ArchiveVerified && File.ReadAllText(source) == "fixture conflict",
            "valid archive verification preserves an original-file conflict without overwrite");
        File.Delete(source);
        var headerTampered = (byte[])archiveBytes.Clone();
        headerTampered[4] ^= 1; // gzip MTIME field, outside the compressed payload.
        using (var compressed = new MemoryStream(headerTampered))
        using (var gzip = new GZipStream(compressed, CompressionMode.Decompress))
        using (var output = new MemoryStream())
        {
            gzip.CopyTo(output);
            Check(headerTampered.Length == archiveBytes.Length && !headerTampered.SequenceEqual(archiveBytes) &&
                output.ToArray().SequenceEqual(expected), "same-length gzip header change leaves decompressed payload unchanged");
        }
        File.WriteAllBytes(history.BackupPath, headerTampered);
        var corrupted = StorageCleanup.History(scope).Single(i => i.ItemId == history.ItemId);
        var failed = StorageCleanup.VerifyBackup(scope, corrupted, CancellationToken.None);
        Check(corrupted.CanVerifyBackup && failed.State == "BackupUnavailable" && !failed.ArchiveVerified &&
            !failed.VerifiedUtc.HasValue && failed.Message.Contains("Compressed backup hash changed") &&
            NoRecoveryActions(failed) && File.ReadAllBytes(history.BackupPath).SequenceEqual(headerTampered),
            "same-length gzip header tampering fails explicit raw hash verification");
        var refusedRestore = StorageCleanup.Restore(scope, corrupted);
        Check(refusedRestore.State == "Conflict" && refusedRestore.Message.Contains("Compressed backup hash changed") &&
            !File.Exists(source) && File.ReadAllBytes(journalPath).SequenceEqual(journalBytes) &&
            File.ReadAllBytes(history.BackupPath).SequenceEqual(headerTampered),
            "actual restoration refuses same-length changed compressed archive even with identical payload");

        File.WriteAllText(journalPath, "{unreadable fixture journal");
        var unavailable = StorageCleanup.VerifyBackup(scope, corrupted, CancellationToken.None);
        Check(unavailable.State == "Uncertain" && !unavailable.ArchiveVerified && NoRecoveryActions(unavailable) &&
            unavailable.Path == journalPath && unavailable.BackupPath == history.BackupPath,
            "journal unreadable after review returns safe unavailable record");
        File.WriteAllBytes(journalPath, journalBytes);
        string validJournal = File.ReadAllText(journalPath);
        string duplicatePath = validJournal.Substring(0, validJournal.Length - 1) + ",\"Path\":" + serializer.Serialize(source + ".substituted") + "}";
        string duplicateIdentity = validJournal.Replace("\"Identity\":{", "\"Identity\":{\"Size\":1,");
        string coercedSize = validJournal.Replace("\"SizeBytes\":" + history.SizeBytes, "\"SizeBytes\":\"" + history.SizeBytes + "\"");
        string forgedFlags = validJournal.Substring(0, validJournal.Length - 1) + ",\"ArchiveVerified\":true,\"RawArchiveHashVerified\":true}";
        foreach (string malformed in new[] { duplicatePath, duplicateIdentity, coercedSize, forgedFlags })
        {
            Check(malformed != validJournal, "malformed journal fixture differs from canonical bytes");
            File.WriteAllText(journalPath, malformed);
            var rejected = StorageCleanup.History(scope).Single(i => i.ItemId == history.ItemId);
            Check(rejected.State == "Uncertain" && NoRecoveryActions(rejected) && rejected.Path == journalPath &&
                !File.Exists(source) && !File.Exists(source + ".substituted") && File.Exists(history.BackupPath),
                "duplicate, coerced or unknown journal field cannot authorize recovery");
        }
        File.WriteAllText(journalPath, Alpha11Journal(validJournal));
        try
        {
            StorageCleanup.VerifyBackup(scope, corrupted, CancellationToken.None);
            throw new InvalidOperationException("Stale backup verification accepted.");
        }
        catch (InvalidOperationException e)
        {
            Check(e.Message.Contains("reviewed cleanup backup"), "verification rejects stale journal identity");
        }
        var legacyHistory = StorageCleanup.History(scope).Single(i => i.ItemId == history.ItemId);
        Check(legacyHistory.BackupHash == null && legacyHistory.CanVerifyBackup && !legacyHistory.ArchiveVerified &&
            !legacyHistory.RawArchiveHashVerified && !legacyHistory.VerifiedUtc.HasValue,
            "exact alpha.11 journal layout is compatible with fresh verification evidence only");
        var legacyVerified = StorageCleanup.VerifyBackup(scope, legacyHistory, CancellationToken.None);
        Check(legacyVerified.ArchiveVerified && !legacyVerified.RawArchiveHashVerified && legacyVerified.VerifiedUtc.HasValue,
            "legacy archive without stored raw hash verifies exact decompressed payload only");
        var legacyRestored = StorageCleanup.Restore(scope, legacyHistory);
        Check(legacyRestored.State == "Restored" && File.ReadAllBytes(source).SequenceEqual(expected) &&
            File.GetLastWriteTimeUtc(source).ToFileTimeUtc() == history.Identity.Modified,
            "legacy archive restores exact original with payload hash and original metadata");
        var retained = StorageCleanup.History(scope).Single(i => i.ItemId == history.ItemId);
        Check(retained.State == "Restored" && retained.CanVerifyBackup &&
            StorageCleanup.VerifyBackup(scope, retained, CancellationToken.None).ArchiveVerified &&
            File.ReadAllBytes(source).SequenceEqual(expected), "retained finalized backup remains independently verifiable");
    }
    private static void TestBatchVerification(string scope, string backupDirectory)
    {
        string prefix = Path.Combine(scope, "Temp", "batch-verification-fixture-" + Guid.NewGuid().ToString("N"));
        string first = prefix + "-a.bin", second = prefix + "-b.bin", tamperedPath = prefix + "-tampered.bin",
            missingPath = prefix + "-missing.bin", legacyPath = prefix + "-legacy.bin";
        string[] paths = { first, second, tamperedPath, missingPath, legacyPath };
        byte[] expected = Enumerable.Repeat((byte)'b', 16384).ToArray();
        foreach (string path in paths) { File.WriteAllBytes(path, expected); Age(path); }
        var preview = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" });
        var cleanup = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => paths.Contains(c.Path)), CancellationToken.None);
        Check(cleanup.Items.Length == paths.Length && cleanup.Items.All(i => i.State == "Removed" && i.SessionId == cleanup.SessionId),
            "batch integrity fixture archives share one cleanup session");
        Func<StorageCleanupHistoryItem[]> selection = () =>
        {
            var history = StorageCleanup.History(scope);
            return paths.Select(path =>
            {
                var matches = history.Where(i => i.SessionId == cleanup.SessionId && i.Path == path).ToArray();
                if (matches.Length != 1)
                {
                    var id = cleanup.Items.Single(i => i.Path == path).ItemId;
                    var observed = history.SingleOrDefault(i => i.ItemId == id);
                    throw new InvalidOperationException("Batch fixture journal observation changed: " + Path.GetFileName(path) +
                        "; state=" + (observed == null ? "absent" : observed.State) + "; detail=" + (observed == null ? "" : observed.Message));
                }
                return matches[0];
            }).ToArray();
        };
        var originalRows = selection();
        var tampered = File.ReadAllBytes(originalRows[2].BackupPath);
        tampered[4] ^= 1;
        File.WriteAllBytes(originalRows[2].BackupPath, tampered);
        File.Delete(originalRows[3].BackupPath);
        string legacyJournal = Path.Combine(backupDirectory, originalRows[4].ItemId + ".json");
        File.WriteAllText(legacyJournal, Alpha11Journal(File.ReadAllText(legacyJournal)));
        File.WriteAllText(first, "batch source conflict fixture");
        var reviewed = selection();
        var ids = reviewed.Select(i => i.ItemId).ToArray();
        reviewed[2].ArchiveVerified = true; // caller evidence must never be trusted.
        reviewed[2].RawArchiveHashVerified = true;
        reviewed[2].VerifiedUtc = DateTime.UtcNow;
        var evidence = Directory.GetFiles(backupDirectory).OrderBy(path => path).Select(path =>
            new { Path = path, Bytes = File.ReadAllBytes(path) }).ToArray();
        var reports = new List<StorageCleanupBatchVerificationProgress>();
        var result = StorageCleanup.VerifyBackupBatch(scope, reviewed, CancellationToken.None, new BatchRecorder(progress =>
        {
            reports.Add(progress);
            if (progress.CompletedCount == 1)
            {
                // Changes to the caller DTO after validation must not change
                // the next reviewed item, its identity or the verification order.
                reviewed[1].ItemId = Guid.NewGuid().ToString("N");
                reviewed[1].Path = missingPath;
                reviewed[1].Identity.Size = 1;
                reviewed[1].SourceVolumeId = Guid.NewGuid();
            }
        }));
        var expectedStates = new[] { StorageCleanupBatchVerificationState.RawAndPayloadVerified,
            StorageCleanupBatchVerificationState.RawAndPayloadVerified, StorageCleanupBatchVerificationState.Failed,
            StorageCleanupBatchVerificationState.Unavailable, StorageCleanupBatchVerificationState.PayloadOnlyVerified };
        Check(result.SessionId == cleanup.SessionId && result.SelectedCount == 5 && result.CompletedCount == 5 && !result.IsCancelled &&
            result.Items.Select(i => i.ItemId).SequenceEqual(ids) && result.Items.Select(i => i.State).SequenceEqual(expectedStates),
            "batch freezes reviewed identities and distinguishes verified, tampered, missing and legacy archives");
        Check(reports.Count == 5 && reports.Select(p => p.CompletedCount).SequenceEqual(Enumerable.Range(1, 5)) &&
            reports.All(p => p.SelectedCount == 5) && reports.Select(p => p.Item.ItemId).SequenceEqual(ids),
            "batch progress reports each completed reviewed item exactly once");
        Check(result.Items[0].HistoryItem.State == "Conflict" && result.Items[0].VerifiedUtc.HasValue &&
            result.Items[2].VerifiedUtc == null && result.Items[2].Message.Contains("Compressed backup hash changed") &&
            result.Items[3].VerifiedUtc == null && result.Items[4].VerifiedUtc.HasValue,
            "batch integrity outcomes preserve original conflict and provide observed verification evidence only");
        var fresh = selection();
        // A stale reviewed identity is a reported failure, while other members
        // remain verifiable and the journal-derived path is still authoritative.
        fresh[1].Hash = new string('0', 64);
        var stale = StorageCleanup.VerifyBackupBatch(scope, fresh.Take(2), CancellationToken.None, null);
        Check(stale.CompletedCount == 2 && stale.Items[0].State == StorageCleanupBatchVerificationState.RawAndPayloadVerified &&
            stale.Items[1].State == StorageCleanupBatchVerificationState.Failed && stale.Items[1].HistoryItem == null,
            "stale reviewed journal produces a per-item failure without discarding other outcomes");
        fresh = selection();
        int rejected = 0;
        foreach (var invalid in new[] {
            new StorageCleanupHistoryItem[0],
            new[] { fresh[0], fresh[0] },
            new[] { fresh[0], new StorageCleanupHistoryItem { SessionId = Guid.NewGuid().ToString("N"), ItemId = Guid.NewGuid().ToString("N") } },
            new[] { new StorageCleanupHistoryItem { SessionId = cleanup.SessionId, ItemId = "invalid" } }
        })
            try { StorageCleanup.VerifyBackupBatch(scope, invalid, CancellationToken.None, null); }
            catch (ArgumentException) { rejected++; }
        Check(rejected == 4, "empty, duplicate, mixed-session and invalid-ID batches rejected");
        string syntheticSession = Guid.NewGuid().ToString("N");
        var oversized = Enumerable.Range(0, 2001).Select(i => new StorageCleanupHistoryItem {
            SessionId = syntheticSession, ItemId = Guid.NewGuid().ToString("N") }).ToArray();
        try
        {
            StorageCleanup.VerifyBackupBatch(scope, oversized, CancellationToken.None, null);
            throw new InvalidOperationException("Oversized verification batch accepted.");
        }
        catch (ArgumentException) { Check(true, "verification batch cap rejects more than 2000 unique records"); }
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            int progressCalls = 0;
            var cancelled = StorageCleanup.VerifyBackupBatch(scope, oversized.Take(2000), cancel.Token,
                new BatchRecorder(p => progressCalls++));
            Check(cancelled.IsCancelled && cancelled.SelectedCount == 2000 && cancelled.CompletedCount == 0 &&
                cancelled.Items.Length == 2000 && cancelled.Items.All(i => i.State == StorageCleanupBatchVerificationState.Cancelled &&
                    i.HistoryItem == null && !i.VerifiedUtc.HasValue) && progressCalls == 0,
                "pre-cancelled maximum-size batch returns bounded placeholders without reads or progress");
        }
        using (var cancel = new CancellationTokenSource())
        {
            var cancelled = StorageCleanup.VerifyBackupBatch(scope, fresh, cancel.Token,
                new BatchRecorder(p => cancel.Cancel()));
            Check(cancelled.IsCancelled && cancelled.CompletedCount == 1 && cancelled.Items.Length == 5 &&
                cancelled.Items[0].State == StorageCleanupBatchVerificationState.RawAndPayloadVerified &&
                cancelled.Items.Skip(1).All(i => i.State == StorageCleanupBatchVerificationState.Cancelled && i.HistoryItem == null &&
                    !i.VerifiedUtc.HasValue), "batch cancellation after first result preserves completed evidence and stops further checks");
        }
        CancelWhileProcessLockHeld(token =>
        {
            var cancelled = StorageCleanup.VerifyBackupBatch(scope, fresh, token, null);
            return cancelled.IsCancelled && cancelled.CompletedCount == 0 &&
                cancelled.Items.All(i => i.State == StorageCleanupBatchVerificationState.Cancelled && i.HistoryItem == null);
        }, "batch cancellation during first archive lock returns only cancelled outcomes");
        int observerCalls = 0;
        var observerFailure = StorageCleanup.VerifyBackupBatch(scope, fresh, CancellationToken.None, new BatchRecorder(p =>
        {
            observerCalls++;
            throw new InvalidOperationException("private progress observer failure");
        }));
        Check(observerFailure.ProgressUnavailable && !observerFailure.IsCancelled && observerCalls == 1 &&
            observerFailure.CompletedCount == 5 && observerFailure.Items.Select(i => i.State).SequenceEqual(expectedStates),
            "failed progress observer cannot discard verification results or stop requested checks");
        var observerCancel = StorageCleanup.VerifyBackupBatch(scope, fresh, CancellationToken.None,
            new BatchRecorder(p => { throw new OperationCanceledException(); }));
        Check(observerCancel.IsCancelled && observerCancel.CompletedCount == 1 &&
            observerCancel.Items.Skip(1).All(i => i.State == StorageCleanupBatchVerificationState.Cancelled),
            "cancelling progress observer stops further archive reads");
        Check(Directory.GetFiles(backupDirectory).OrderBy(path => path).SequenceEqual(evidence.Select(i => i.Path)) &&
            evidence.All(i => File.ReadAllBytes(i.Path).SequenceEqual(i.Bytes)) &&
            File.ReadAllText(first) == "batch source conflict fixture" && paths.Skip(1).All(path => !File.Exists(path)),
            "all batch outcomes and cancellations leave archive, journal and source contents unchanged");
    }
    private static void TestMinimumAge(string scope, string backupDirectory)
    {
        string prefix = Path.Combine(scope, "Temp", "age-fixture-" + Guid.NewGuid().ToString("N"));
        string recent = prefix + "-recent.bin", boundary = prefix + "-boundary.bin", twenty = prefix + "-20.bin",
            thirtyFive = prefix + "-35.bin", veryOld = prefix + "-95.bin",
            newCreation = prefix + "-new-creation.bin", newWrite = prefix + "-new-write.bin";
        var expected = new string('a', 16384);
        foreach (string path in new[] { recent, boundary, twenty, thirtyFive, veryOld, newCreation, newWrite })
            File.WriteAllText(path, expected);
        SetAge(recent, 13, 13);
        SetAge(boundary, 14, 14);
        SetAge(twenty, 20, 20);
        SetAge(thirtyFive, 35, 35);
        SetAge(veryOld, 95, 95);
        SetAge(newCreation, 8, 100);
        SetAge(newWrite, 100, 8);
        var legacy = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" });
        var fourteen = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" }, 14);
        var thirty = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" }, 30);
        var ninety = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" }, 90);
        Func<StorageCleanupPreview, string[]> ageRows = preview => preview.Candidates.Where(c =>
            c.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(c => c.Path).OrderBy(p => p).ToArray();
        Check(legacy.MinimumAgeDays == 14 && fourteen.MinimumAgeDays == 14 && thirty.MinimumAgeDays == 30 &&
            ninety.MinimumAgeDays == 90 && !typeof(StorageCleanupPreview).GetProperty("MinimumAgeDays").CanWrite &&
            ageRows(legacy).SequenceEqual(ageRows(fourteen)), "legacy 14-day default and immutable selected minimum age");
        Check(ageRows(fourteen).SequenceEqual(new[] { boundary, twenty, thirtyFive, veryOld }.OrderBy(p => p)) &&
            ageRows(thirty).SequenceEqual(new[] { thirtyFive, veryOld }.OrderBy(p => p)) &&
            ageRows(ninety).SequenceEqual(new[] { veryOld }),
            "14, 30 and 90 day previews enforce both creation and last-write age");
        int rejected = 0;
        foreach (int age in new[] { -1, 0, 13, 15, 60, 91, Int32.MaxValue })
        {
            try { StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" }, age); }
            catch (ArgumentOutOfRangeException) { rejected++; }
        }
        Check(rejected == 7, "unsupported minimum age values refused before scan");
        var before = Directory.GetFiles(backupDirectory).OrderBy(p => p).Select(path =>
            new { Path = path, Bytes = File.ReadAllBytes(path) }).ToArray();
        var young = fourteen.Candidates.Single(c => c.Path == twenty);
        var forgedCutoff = new StorageCleanupPreview(new[] { young }, new[] { "Temp" }, 90, DateTime.UtcNow.AddDays(1))
            { Scope = scope, BackupDirectory = backupDirectory };
        var rejectedCutoff = StorageCleanup.Apply(scope, forgedCutoff, forgedCutoff.Candidates, CancellationToken.None).Items.Single();
        Check(rejectedCutoff.State == "Skipped" && rejectedCutoff.Message.Contains("minimum age") && File.Exists(twenty),
            "forged broad cutoff cannot admit a native file younger than selected age");
        var forgedAge = new StorageCleanupPreview(new[] { young }, new[] { "Temp" }, 14, ninety.AgeCutoffUtc)
            { Scope = scope, BackupDirectory = backupDirectory };
        var rejectedAge = StorageCleanup.Apply(scope, forgedAge, forgedAge.Candidates, CancellationToken.None).Items.Single();
        Check(rejectedAge.State == "Skipped" && rejectedAge.Message.Contains("minimum age") && File.Exists(twenty),
            "lowered preview age cannot override original stricter cutoff");
        var invalid = new StorageCleanupPreview(new[] { young }, new[] { "Temp" }, 1, DateTime.UtcNow)
            { Scope = scope, BackupDirectory = backupDirectory };
        try
        {
            StorageCleanup.Apply(scope, invalid, invalid.Candidates, CancellationToken.None);
            throw new InvalidOperationException("Invalid preview minimum age accepted.");
        }
        catch (ArgumentOutOfRangeException) { Check(true, "tampered unsupported preview age refused at Apply"); }
        var nonUtc = new StorageCleanupPreview(new[] { young }, new[] { "Temp" }, 14, DateTime.Now)
            { Scope = scope, BackupDirectory = backupDirectory };
        try
        {
            StorageCleanup.Apply(scope, nonUtc, nonUtc.Candidates, CancellationToken.None);
            throw new InvalidOperationException("Non-UTC preview cutoff accepted.");
        }
        catch (InvalidOperationException error)
        { Check(error.Message == "Invalid cleanup preview age cutoff.", "tampered non-UTC preview cutoff refused"); }
        DateTime displayed = young.LastWriteUtc;
        try
        {
            young.LastWriteUtc = DateTime.UtcNow.AddDays(-100);
            StorageCleanup.Apply(scope, fourteen, new[] { young }, CancellationToken.None);
            throw new InvalidOperationException("Tampered displayed timestamp accepted.");
        }
        catch (InvalidOperationException error)
        { Check(error.Message == "Unknown preview selection.", "displayed age cannot differ from reviewed native identity"); }
        finally { young.LastWriteUtc = displayed; }
        File.SetLastWriteTimeUtc(veryOld, DateTime.UtcNow.AddDays(-1));
        var stale = StorageCleanup.Apply(scope, ninety, ninety.Candidates.Where(c => c.Path == veryOld), CancellationToken.None).Items.Single();
        Check(stale.State == "Skipped" && stale.Message.Contains("File changed after preview") && File.ReadAllText(veryOld) == expected,
            "newer native timestamp invalidates previously eligible 90-day preview");
        Check(Directory.GetFiles(backupDirectory).OrderBy(p => p).SequenceEqual(before.Select(p => p.Path)) &&
            before.All(p => File.ReadAllBytes(p.Path).SequenceEqual(p.Bytes)) &&
            File.ReadAllText(twenty) == expected && File.ReadAllText(veryOld) == expected,
            "invalid, tampered and stale age selections produce no backup or source-content writes");
        SetAge(veryOld, 95, 95);
        var refreshed = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp" }, 90);
        var removed = StorageCleanup.Apply(scope, refreshed, refreshed.Candidates.Where(c => c.Path == veryOld),
            CancellationToken.None).Items.Single();
        Check(removed.State == "Removed" && !File.Exists(veryOld) && File.Exists(twenty) && File.Exists(thirtyFive),
            "fresh 90-day selection removes only eligible reviewed file");
        var history = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
        Check(StorageCleanup.Restore(scope, history).State == "Restored" && File.ReadAllText(veryOld) == expected &&
            File.GetLastWriteTimeUtc(veryOld).ToFileTimeUtc() == history.Identity.Modified,
            "90-day cleanup retains exact rollback behavior");
    }
    private static void TestCategorySummaries(string parentScope)
    {
        string scope = Path.Combine(parentScope, "category-summary-lab");
        string temp = Path.Combine(scope, "Temp"), nested = Path.Combine(temp, "nested"), shader = Path.Combine(scope, "D3DSCache");
        string thumbnail = Path.Combine(scope, "Microsoft", "Windows", "Explorer");
        string app = Path.Combine(scope, "WindowsSetupManager"), backup = Path.Combine(app, "CleanupBackups");
        Directory.CreateDirectory(nested);
        string candidate = Path.Combine(temp, "candidate.bin"), excluded = Path.Combine(temp, "excluded.bin"),
            recent = Path.Combine(temp, "recent.bin"), empty = Path.Combine(temp, "empty.bin"), locked = Path.Combine(temp, "locked.bin"),
            hard = Path.Combine(temp, "hard.bin"), original = Path.Combine(scope, "hard-original.bin"), nestedCandidate = Path.Combine(nested, "nested.bin");
        try
        {
            foreach (string path in new[] { candidate, excluded, locked, original, nestedCandidate })
            { File.WriteAllBytes(path, new byte[16384]); Age(path); }
            Check(CreateHardLink(hard, original, IntPtr.Zero), "category summary hardlink fixture");
            File.WriteAllBytes(recent, new byte[16384]);
            File.WriteAllBytes(empty, new byte[0]); Age(empty);
            File.WriteAllText(shader, "invalid category root fixture");
            var before = StorageCleanup.Preview(scope, CancellationToken.None);
            StorageCleanup.Exclude(scope, before, before.Candidates.Single(c => c.Path == excluded));
            using (var exclusive = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var progress = new ScanRecorder();
                var preview = StorageCleanup.Preview(scope, CancellationToken.None, progress);
                var summaries = preview.CategorySummaries;
                var t = summaries.Single(s => s.Category == "Temp");
                var sRoot = summaries.Single(s => s.Category == "Shader");
                var missing = summaries.Single(s => s.Category == "Thumbnail");
                Check(t.WasScanned && !t.IsLimited && !t.RootMissing && t.ExaminedCount == 8 && t.CandidateCount == 2 && t.CandidateBytes == 32768 &&
                    t.ExcludedCount == 1 && t.TooNewCount == 1 && t.UnsupportedCount == 1 && t.IneligibleSizeCount == 1 &&
                    t.VerificationFailureCount == 1 && t.TraversedDirectoryCount == 1 && t.TraversalFailureCount == 0 && t.SkippedCount == 5,
                    "non-overlapping factual counts for directory, age, exclusion, size, hardlink and inaccessible file");
                Check(sRoot.WasScanned && !sRoot.RootMissing && sRoot.ExaminedCount == 0 && sRoot.TraversalFailureCount == 1 && sRoot.SkippedCount == 1 &&
                    missing.WasScanned && missing.RootMissing && missing.ExaminedCount == 0 && missing.TraversalFailureCount == 0,
                    "invalid category root reports traversal failure and absent root is distinguished");
                Check(summaries.Sum(s => s.ExaminedCount) == preview.ExaminedCount && summaries.Sum(s => s.SkippedCount) == preview.SkippedCount &&
                    summaries.Sum(s => s.CandidateCount) == preview.Candidates.Length && summaries.Sum(s => s.CandidateBytes) == preview.TotalBytes &&
                    summaries.Sum(s => s.ExcludedCount) == preview.ExcludedCount && progress.Reports.Last().SkippedCount == preview.SkippedCount,
                    "category breakdown reconciles with preview and final progress");
                summaries[0] = missing;
                Check(preview.CategorySummaries[0] == t, "category breakdown array snapshot is immutable to caller");
                var limited = StorageCleanup.PreviewWithVisitLimit(scope, CancellationToken.None, null, new[] { "Temp", "Shader", "Thumbnail" }, 1);
                Check(limited.IsLimited && limited.ExaminedCount == 1 && limited.CategorySummaries[0].WasScanned && limited.CategorySummaries[0].IsLimited &&
                    limited.CategorySummaries.Skip(1).All(s => !s.WasScanned && !s.IsLimited && s.ExaminedCount == 0 && s.SkippedCount == 0),
                    "limited scan reports factual partial category and subsequent categories unscanned");
                using (var cancel = new CancellationTokenSource())
                {
                    var observer = new ScanRecorder { OnReport = p => { if (p.Category == "Shader") cancel.Cancel(); } };
                    Check(Cancelled(() => StorageCleanup.Preview(scope, cancel.Token, observer)) &&
                        observer.Reports.Any(p => p.Category == "Shader") && !observer.Reports.Any(p => p.IsComplete || p.Category == "Thumbnail"),
                        "mid-scan cancellation does not return completed breakdown");
                }
            }
            Directory.CreateDirectory(thumbnail);
            File.WriteAllBytes(Path.Combine(thumbnail, "thumbcache_32.db"), new byte[16384]);
            Age(Path.Combine(thumbnail, "thumbcache_32.db"));
            File.WriteAllText(Path.Combine(thumbnail, "iconcache_32.db"), "unmatched fixture");
            Directory.CreateDirectory(Path.Combine(thumbnail, "nested"));
            var thumbs = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Thumbnail" }).CategorySummaries.Single();
            Check(thumbs.WasScanned && !thumbs.RootMissing && thumbs.ExaminedCount == 3 && thumbs.CandidateCount == 1 && thumbs.CandidateBytes == 16384 &&
                thumbs.UnsupportedCount == 2 && thumbs.TraversedDirectoryCount == 0 && thumbs.SkippedCount == 2,
                "thumbnail direct-name policy counts unmatched entries without traversing subfolders");
        }
        finally
        {
            // Only exact ordinary paths created by this dedicated fixture are removed.
            foreach (string path in new[] { hard, original, candidate, excluded, recent, empty, locked, nestedCandidate, shader })
                File.Delete(path);
            if (Directory.Exists(nested)) Directory.Delete(nested);
            if (Directory.Exists(temp)) Directory.Delete(temp);
            if (Directory.Exists(thumbnail))
            {
                File.Delete(Path.Combine(thumbnail, "thumbcache_32.db"));
                File.Delete(Path.Combine(thumbnail, "iconcache_32.db"));
                string thumbnailNested = Path.Combine(thumbnail, "nested");
                if (Directory.Exists(thumbnailNested)) Directory.Delete(thumbnailNested);
                Directory.Delete(thumbnail);
                Directory.Delete(Path.GetDirectoryName(thumbnail));
                Directory.Delete(Path.Combine(scope, "Microsoft"));
            }
            if (Directory.Exists(backup))
            {
                foreach (string path in Directory.GetFiles(backup)) File.Delete(path);
                Directory.Delete(backup);
            }
            if (Directory.Exists(app)) Directory.Delete(app);
            Directory.Delete(scope);
        }
    }
    private static byte[] DumpFixture()
    {
        var bytes = new byte[65536];
        // Synthetic recognizable minidump metadata; no dump of a real process is involved.
        Array.Copy(BitConverter.GetBytes(0x504D444DU), 0, bytes, 0, 4);
        Array.Copy(BitConverter.GetBytes(0x0123A793U), 0, bytes, 4, 4);
        Array.Copy(BitConverter.GetBytes(1U), 0, bytes, 8, 4);
        Array.Copy(BitConverter.GetBytes(32U), 0, bytes, 12, 4);
        Array.Copy(BitConverter.GetBytes(7U), 0, bytes, 32, 4);
        Array.Copy(BitConverter.GetBytes(16U), 0, bytes, 36, 4);
        Array.Copy(BitConverter.GetBytes(44U), 0, bytes, 40, 4);
        return bytes;
    }
    private sealed class DumpMetadataStream : MemoryStream
    {
        internal int ReadBytes;
        internal DumpMetadataStream(byte[] bytes) : base(bytes, false) { }
        public override int Read(byte[] buffer, int offset, int count)
        { int read = base.Read(buffer, offset, count); ReadBytes += read; return read; }
    }
    private static void TestCrashDumps(string parentScope)
    {
        byte[] valid = DumpFixture();
        using (var stream = new DumpMetadataStream(valid))
        {
            stream.Position = 11;
            Check(StorageCleanup.RecognizableMinidump(stream, stream.Length, CancellationToken.None) && stream.Position == 11 && stream.ReadBytes == 44,
                "recognizable minidump check reads only header and bounded stream-directory metadata");
        }
        foreach (var invalid in new[] { new { Offset = 0, Value = 0U }, new { Offset = 4, Value = 0U }, new { Offset = 8, Value = 0U },
            new { Offset = 8, Value = 257U }, new { Offset = 12, Value = UInt32.MaxValue }, new { Offset = 12, Value = 12U },
            new { Offset = 32, Value = 0U }, new { Offset = 36, Value = UInt32.MaxValue }, new { Offset = 40, Value = 0U }, new { Offset = 40, Value = 32U } })
        {
            byte[] bytes = (byte[])valid.Clone();
            Array.Copy(BitConverter.GetBytes(invalid.Value), 0, bytes, invalid.Offset, 4);
            using (var stream = new MemoryStream(bytes))
                Check(!StorageCleanup.RecognizableMinidump(stream, stream.Length, CancellationToken.None), "invalid minidump metadata rejected at offset " + invalid.Offset + " value " + invalid.Value);
        }
        using (var stream = new MemoryStream(new byte[32]))
            Check(!StorageCleanup.RecognizableMinidump(stream, stream.Length, CancellationToken.None), "truncated directory rejected");
        using (var cancel = new CancellationTokenSource())
        using (var stream = new CancellingReadStream(valid, cancel))
            Check(Cancelled(() => StorageCleanup.RecognizableMinidump(stream, stream.Length, cancel.Token)) && stream.Reads == 1 && stream.Position == 0,
                "minidump metadata cancellation stops before further reads and restores stream position");

        string scope = Path.Combine(parentScope, "crash-dump-lab"), dumps = Path.Combine(scope, "CrashDumps"), nested = Path.Combine(dumps, "nested.dmp"),
            app = Path.Combine(scope, "WindowsSetupManager"), backup = Path.Combine(app, "CleanupBackups");
        Directory.CreateDirectory(nested);
        string selected = Path.Combine(dumps, "application.exe.123.dmp"), excluded = Path.Combine(dumps, "second.DMP"),
            wrongName = Path.Combine(dumps, "notes.bin"), malformed = Path.Combine(dumps, "bad.dmp"), nestedFile = Path.Combine(nested, "nested.dmp"),
            recent = Path.Combine(dumps, "recent.dmp"), locked = Path.Combine(dumps, "locked.dmp"), hard = Path.Combine(dumps, "hard.dmp"),
            original = Path.Combine(scope, "hard-original.bin"), linked = Path.Combine(dumps, "symlink.dmp");
        bool symbolic = false;
        try
        {
            foreach (string path in new[] { selected, excluded, wrongName, nestedFile, recent, locked, original })
            { File.WriteAllBytes(path, valid); if (path != recent) Age(path); }
            File.WriteAllBytes(malformed, new byte[valid.Length]); Age(malformed);
            Check(CreateHardLink(hard, original, IntPtr.Zero), "crash dump hardlink fixture created");
            symbolic = TrySymbolicLink(linked, original, false);
            var legacyProgress = new ScanRecorder();
            var legacy = StorageCleanup.Preview(scope, CancellationToken.None, legacyProgress);
            Check(legacy.Categories.SequenceEqual(new[] { "Temp", "Shader", "Thumbnail" }) && legacy.Candidates.Length == 0 &&
                legacyProgress.Reports.All(p => p.Category != "CrashDump") && !Directory.Exists(app), "default scan leaves CrashDumps unexamined and creates no backup metadata");
            StorageCleanupPreview preview;
            using (var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                preview = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "CrashDump" });
                var summary = preview.CategorySummaries.Single();
                Check(preview.Categories.SequenceEqual(new[] { "CrashDump" }) && preview.Candidates.Select(c => c.Path).OrderBy(p => p).SequenceEqual(new[] { selected, excluded }.OrderBy(p => p)) &&
                    summary.CandidateCount == 2 && summary.CandidateBytes == 2L * valid.Length && summary.TooNewCount == 1 &&
                    summary.VerificationFailureCount == 1 && summary.UnsupportedCount == 4 + (symbolic ? 1 : 0) && summary.TraversedDirectoryCount == 0,
                    "opt-in direct crash dump scan rejects nested, wrong name, malformed, hardlink, locked and recent entries");
                var explicitAll = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "CrashDump", "Temp", "Thumbnail", "Shader" });
                Check(explicitAll.Categories.SequenceEqual(new[] { "Temp", "Shader", "Thumbnail", "CrashDump" }), "explicitly selected fourth category uses canonical category ordering");
            }
            var selectedCandidate = preview.Candidates.Single(c => c.Path == selected);
            var forgedDefault = new StorageCleanupPreview(new[] { selectedCandidate }) { Scope = scope, BackupDirectory = backup };
            try { StorageCleanup.Apply(scope, forgedDefault, forgedDefault.Candidates, CancellationToken.None); throw new InvalidOperationException("Crash dump accepted by default preview."); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("Unknown preview selection") && !Directory.Exists(app), "default preview cannot authorize opt-in crash dump apply"); }
            var excludeRecord = StorageCleanup.Exclude(scope, preview, preview.Candidates.Single(c => c.Path == excluded));
            Check(excludeRecord.Category == "CrashDump" && excludeRecord.State == "Active", "exact crash dump exclusion persisted under direct-file allowlist");
            try { StorageCleanup.Apply(scope, preview, new[] { selectedCandidate }, CancellationToken.None); throw new InvalidOperationException("Stale exclusions accepted."); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("exclusions changed") && File.Exists(selected), "crash dump Apply enforces revised exclusion snapshot"); }
            var filtered = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "CrashDump" });
            Check(filtered.ExcludedCount == 1 && !filtered.Candidates.Any(c => c.Path == excluded), "crash dump exact exclusion blocks future matching path");
            StorageCleanup.RemoveExclusion(scope, excludeRecord);
            var stale = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "CrashDump" });
            var staleChoice = stale.Candidates.Single(c => c.Path == selected);
            File.WriteAllBytes(selected, new byte[valid.Length]);
            File.SetCreationTimeUtc(selected, DateTime.FromFileTimeUtc(staleChoice.Identity.Created));
            File.SetLastWriteTimeUtc(selected, staleChoice.LastWriteUtc);
            var rejected = StorageCleanup.Apply(scope, stale, new[] { staleChoice }, CancellationToken.None).Items.Single();
            Check(rejected.State == "Skipped" && rejected.Message.Contains("source category verification") && File.Exists(selected) && !File.Exists(rejected.BackupPath),
                "exclusive Apply revalidates crash dump metadata before archive creation even with retained size and timestamp");
            File.WriteAllBytes(selected, valid); Age(selected);
            var fresh = StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "CrashDump" });
            var removed = StorageCleanup.Apply(scope, fresh, fresh.Candidates.Where(c => c.Path == selected), CancellationToken.None).Items.Single();
            Check(removed.State == "Removed" && !File.Exists(selected) && File.Exists(removed.BackupPath) && File.Exists(excluded) && File.Exists(nestedFile),
                "selected direct crash dump removed only with verified private backup and sibling preserved");
            var history = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
            Check(history.Category == "CrashDump" && StorageCleanup.VerifyBackup(scope, history, CancellationToken.None).ArchiveVerified &&
                StorageCleanup.Restore(scope, history).State == "Restored" && File.ReadAllBytes(selected).SequenceEqual(valid), "crash dump archive verifies and restores exact synthetic bytes");
        }
        finally
        {
            if (symbolic) File.Delete(linked);
            foreach (string path in new[] { selected, excluded, wrongName, malformed, nestedFile, recent, locked, hard, original }) File.Delete(path);
            Directory.Delete(nested);
            Directory.Delete(dumps);
            if (Directory.Exists(backup)) { foreach (string path in Directory.GetFiles(backup)) File.Delete(path); Directory.Delete(backup); }
            if (Directory.Exists(app)) Directory.Delete(app);
            Directory.Delete(scope);
        }
    }
    private static void TestPersistentExclusions(string parentScope)
    {
        string scope = Path.Combine(parentScope, "exclusion-lab");
        string temp = Path.Combine(scope, "Temp"), nested = Path.Combine(temp, "nested"),
            shader = Path.Combine(scope, "D3DSCache"), outside = Path.Combine(scope, "outside");
        Directory.CreateDirectory(nested);
        Directory.CreateDirectory(shader);
        Directory.CreateDirectory(outside);
        string root = Path.Combine(scope, "WindowsSetupManager", "CleanupBackups");
        string protectedPath = Path.Combine(temp, "keep.bin"), similar = Path.Combine(nested, "keep.bin"),
            otherCategory = Path.Combine(shader, "keep.bin"), other = Path.Combine(temp, "another.bin"),
            rollback = Path.Combine(temp, "rollback.bin"), sentinel = Path.Combine(outside, "sentinel.bin");
        foreach (string path in new[] { protectedPath, similar, otherCategory, other, rollback, sentinel })
        {
            File.WriteAllText(path, new string('k', 16384));
            Age(path);
        }
        string fileLink = null, directoryLink = null, hardLink = null;
        bool fileLinkCreated = false, directoryLinkCreated = false, hardLinkCreated = false;
        try
        {
            var empty = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(empty.IsAvailable && empty.Records.Length == 0 && empty.Revision == StorageCleanup.EmptyExclusionRevision &&
                !Directory.Exists(Path.Combine(scope, "WindowsSetupManager")), "absent exclusion list is read-only and empty");
            string invalidParent = Path.Combine(scope, "WindowsSetupManager");
            Directory.CreateDirectory(invalidParent);
            File.WriteAllText(root, "fixture invalid exclusion root");
            var invalidRoot = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(!invalidRoot.IsAvailable && invalidRoot.Revision == null && File.ReadAllText(root) == "fixture invalid exclusion root",
                "invalid private exclusion root fails closed and is not treated as empty");
            File.Delete(root);
            Directory.Delete(invalidParent);
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Check(Cancelled(() => StorageCleanup.Exclusions(scope, cancel.Token)) && !Directory.Exists(root),
                    "pre-cancelled exclusions read writes no directory or record");
            }
            var initial = StorageCleanup.Preview(scope, CancellationToken.None);
            var keep = initial.Candidates.Single(c => c.Path == protectedPath);
            Check(initial.ExclusionRevision == empty.Revision && initial.ExcludedCount == 0,
                "preview binds available empty exclusion revision");
            var added = StorageCleanup.Exclude(scope, initial, keep);
            Check(added.State == "Active" && added.CanRemove && added.Path == protectedPath && added.Category == "Temp" &&
                File.Exists(added.RecordPath) && File.ReadAllText(protectedPath) == new string('k', 16384) &&
                Directory.GetFiles(root).SequenceEqual(new[] { added.RecordPath }),
                "explicit exact-file exclusion creates only private metadata");
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var security = File.GetAccessControl(added.RecordPath);
                var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
                Check(security.AreAccessRulesProtected && identity.User.Equals(security.GetOwner(typeof(SecurityIdentifier))) &&
                    rules.Count == 1 && identity.User.Equals(((FileSystemAccessRule)rules[0]).IdentityReference),
                    "exclusion record has explicit protected current-user-only permissions");
            }
            var available = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(available.IsAvailable && available.Records.Length == 1 && available.Revision != initial.ExclusionRevision,
                "persistent exclusion revision changes when record is added");
            try
            {
                StorageCleanup.Apply(scope, initial, new[] { keep }, CancellationToken.None);
                throw new InvalidOperationException("Stale exclusion preview accepted.");
            }
            catch (InvalidOperationException error)
            {
                Check(error.Message.Contains("exclusions changed") && File.Exists(protectedPath) && Directory.GetFiles(root).Length == 1,
                    "new exclusion rejects previous reviewed cleanup before archive creation");
            }
            var filtered = StorageCleanup.Preview(scope, CancellationToken.None);
            Check(filtered.ExclusionRevision == available.Revision && filtered.ExcludedCount == 1 &&
                !filtered.Candidates.Any(c => c.Path == protectedPath) &&
                filtered.Candidates.Any(c => c.Path == similar) && filtered.Candidates.Any(c => c.Path == otherCategory),
                "exact path exclusion leaves matching names in other folders/categories eligible");
            string uppercase = Path.Combine(temp, "KEEP.BIN"), intermediate = Path.Combine(temp, "fixture-rename.bin");
            File.Move(protectedPath, intermediate);
            File.Move(intermediate, uppercase);
            File.Delete(uppercase);
            File.WriteAllText(uppercase, new string('r', 16384));
            Age(uppercase);
            var replaced = StorageCleanup.Preview(scope, CancellationToken.None);
            Check(replaced.ExcludedCount == 1 && !replaced.Candidates.Any(c => String.Equals(c.Path, uppercase, StringComparison.OrdinalIgnoreCase)) &&
                File.ReadAllText(uppercase) == new string('r', 16384), "exact-path exclusion protects case-renamed replacement file");
            var forged = new StorageCleanupPreview(new[] { keep }, new[] { "Temp" }, 14, initial.AgeCutoffUtc, available.Revision)
                { Scope = scope, BackupDirectory = root };
            try
            {
                StorageCleanup.Apply(scope, forged, forged.Candidates, CancellationToken.None);
                throw new InvalidOperationException("Excluded candidate accepted.");
            }
            catch (InvalidOperationException error)
            {
                Check(error.Message.Contains("exclusions changed") && File.Exists(uppercase) && Directory.GetFiles(root).Length == 1,
                    "forged matching-revision preview cannot clean an explicitly excluded path");
            }
            byte[] beforeCancel = File.ReadAllBytes(added.RecordPath);
            CancelWhileProcessLockHeld(token => Cancelled(() => StorageCleanup.Exclusions(scope, token)),
                "exclusion read cancellation interrupts process-lock wait");
            CancelWhileProcessLockHeld(token => Cancelled(() => StorageCleanup.Preview(scope, token)),
                "preview exclusion preflight cancellation interrupts process-lock wait");
            Check(File.ReadAllBytes(added.RecordPath).SequenceEqual(beforeCancel) && File.Exists(uppercase),
                "cancelled exclusion list and preview leave record and source unchanged");
            StorageCleanup.RemoveExclusion(scope, available.Records.Single());
            var cleared = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(cleared.IsAvailable && cleared.Records.Length == 0 && !File.Exists(added.RecordPath) && File.Exists(uppercase),
                "explicit removal deletes only reviewed exclusion metadata");
            try
            {
                StorageCleanup.Apply(scope, replaced, replaced.Candidates.Where(c => c.Path == other), CancellationToken.None);
                throw new InvalidOperationException("Stale preview accepted after exclusion removal.");
            }
            catch (InvalidOperationException error)
            { Check(error.Message.Contains("exclusions changed") && File.Exists(other), "exclusion removal requires fresh preview"); }
            var refreshed = StorageCleanup.Preview(scope, CancellationToken.None);
            Check(refreshed.Candidates.Any(c => String.Equals(c.Path, uppercase, StringComparison.OrdinalIgnoreCase)),
                "removed exact exclusion allows file in a fresh preview");

            var beforeRollback = StorageCleanup.Preview(scope, CancellationToken.None);
            var rollbackCandidate = beforeRollback.Candidates.Single(c => c.Path == rollback);
            var removed = StorageCleanup.Apply(scope, beforeRollback, new[] { rollbackCandidate }, CancellationToken.None).Items.Single();
            Check(removed.State == "Removed" && !File.Exists(rollback), "prior cleanup backup fixture created");
            var rollbackExclusion = StorageCleanup.Exclude(scope, beforeRollback, rollbackCandidate);
            var oldHistory = StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId);
            Check(rollbackExclusion.State == "Active" && StorageCleanup.Restore(scope, oldHistory).State == "Restored" &&
                File.Exists(rollback) && !StorageCleanup.Preview(scope, CancellationToken.None).Candidates.Any(c => c.Path == rollback),
                "exclusion protects future regenerated path without blocking prior cleanup restoration");
            Check(StorageCleanup.VerifyBackup(scope, StorageCleanup.History(scope).Single(i => i.ItemId == removed.ItemId),
                CancellationToken.None).ArchiveVerified, "backup verification unaffected by current exclusion");

            var malformedPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var malformed = StorageCleanup.Exclude(scope, malformedPreview, malformedPreview.Candidates.Single(c => c.Path == other));
            File.WriteAllText(malformed.RecordPath, "{untrusted content " + sentinel);
            var broken = StorageCleanup.Exclusions(scope, CancellationToken.None);
            var brokenRow = broken.Records.Single(r => r.Id == malformed.Id);
            byte[] malformedBytes = File.ReadAllBytes(malformed.RecordPath);
            Check(!broken.IsAvailable && broken.Revision == null && brokenRow.State == "Unavailable" && brokenRow.CanRemove &&
                brokenRow.Path == malformed.RecordPath && !brokenRow.Message.Contains(sentinel),
                "bounded private malformed record is visible with safe diagnostic and explicit removal");
            var blockedProgress = new ScanRecorder();
            try { StorageCleanup.Preview(scope, CancellationToken.None, blockedProgress); throw new InvalidOperationException("Corrupt exclusions accepted."); }
            catch (InvalidOperationException error)
            { Check(error.Message.Contains("could not be verified") && blockedProgress.Reports.Count == 0, "unreadable exclusions fail closed before scanning"); }
            var filesBeforeBlocked = Directory.GetFiles(root).OrderBy(p => p).ToArray();
            try
            {
                StorageCleanup.Apply(scope, malformedPreview, malformedPreview.Candidates.Where(c => c.Path == similar), CancellationToken.None);
                throw new InvalidOperationException("Corrupt exclusions accepted at Apply.");
            }
            catch (InvalidOperationException error)
            {
                Check(error.Message.Contains("could not be verified") && File.Exists(similar) &&
                    Directory.GetFiles(root).OrderBy(p => p).SequenceEqual(filesBeforeBlocked),
                    "corrupt exclusions fail closed before any archive or journal write");
            }
            try { StorageCleanup.RemoveExclusion(scope, malformed); throw new InvalidOperationException("Changed exclusion accepted."); }
            catch (InvalidOperationException error)
            { Check(error.Message.Contains("changed") && File.ReadAllBytes(malformed.RecordPath).SequenceEqual(malformedBytes), "stale reviewed exclusion removal is refused"); }
            StorageCleanup.RemoveExclusion(scope, brokenRow);
            Check(StorageCleanup.Exclusions(scope, CancellationToken.None).IsAvailable && !File.Exists(malformed.RecordPath) && File.Exists(other),
                "explicit observed malformed record removal restores safe exclusion inventory");

            var aclPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var aclRecord = StorageCleanup.Exclude(scope, aclPreview, aclPreview.Candidates.Single(c => c.Path == other));
            var acl = File.GetAccessControl(aclRecord.RecordPath);
            var extra = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Read, AccessControlType.Allow);
            acl.AddAccessRule(extra);
            File.SetAccessControl(aclRecord.RecordPath, acl);
            var unsafeAcl = StorageCleanup.Exclusions(scope, CancellationToken.None);
            var unsafeRow = unsafeAcl.Records.Single(r => r.Id == aclRecord.Id);
            Check(!unsafeAcl.IsAvailable && unsafeRow.State == "Unavailable" && !unsafeRow.CanRemove &&
                unsafeRow.Message.Contains("permissions"), "nonprivate exclusion ACL fails closed without automatic removal");
            try { StorageCleanup.RemoveExclusion(scope, unsafeRow); throw new InvalidOperationException("Unsafe ACL removal accepted."); }
            catch (InvalidOperationException error)
            { Check(error.Message.Contains("unavailable") && File.Exists(aclRecord.RecordPath), "unverified ACL record is not deleted"); }
            acl = File.GetAccessControl(aclRecord.RecordPath);
            acl.RemoveAccessRuleSpecific(extra);
            File.SetAccessControl(aclRecord.RecordPath, acl);
            var validAcl = StorageCleanup.Exclusions(scope, CancellationToken.None).Records.Single(r => r.Id == aclRecord.Id);
            StorageCleanup.RemoveExclusion(scope, validAcl);

            var firstPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var first = StorageCleanup.Exclude(scope, firstPreview, firstPreview.Candidates.Single(c => c.Path == similar));
            var secondPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var second = StorageCleanup.Exclude(scope, secondPreview, secondPreview.Candidates.Single(c => c.Path == otherCategory));
            var serializer = new JavaScriptSerializer();
            var duplicate = serializer.Deserialize<StorageCleanupExclusionRecord>(File.ReadAllText(first.RecordPath));
            duplicate.Id = second.Id;
            File.WriteAllText(second.RecordPath, serializer.Serialize(duplicate));
            var duplicated = StorageCleanup.Exclusions(scope, CancellationToken.None);
            var duplicateRows = duplicated.Records.Where(r => r.Id == first.Id || r.Id == second.Id).ToArray();
            Check(!duplicated.IsAvailable && duplicateRows.Length == 2 &&
                duplicateRows.All(r => r.State == "Unavailable" && r.CanRemove && r.Message.Contains("Duplicate") && r.Path == r.RecordPath),
                "duplicate exact-path records fail closed and expose individually reviewed metadata");
            StorageCleanup.RemoveExclusion(scope, duplicateRows.Single(r => r.Id == second.Id));
            var remaining = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(remaining.IsAvailable && remaining.Records.Any(r => r.Id == first.Id && r.State == "Active"),
                "removing one duplicate retains other exact-path protection");
            var limited = StorageCleanup.Exclusions(scope, CancellationToken.None, 1);
            Check(!limited.IsAvailable && limited.Records.Length == 1 && limited.Revision == null &&
                limited.Message.Contains("limit"), "bounded exclusion record enumeration fails closed at limit");
            StorageCleanup.RemoveExclusion(scope, remaining.Records.Single(r => r.Id == first.Id));

            foreach (string kind in new[] { "duplicate path", "unknown field", "wrong timestamp type" })
            {
                var strictPreview = StorageCleanup.Preview(scope, CancellationToken.None);
                var strict = StorageCleanup.Exclude(scope, strictPreview, strictPreview.Candidates.Single(c => c.Path == other));
                string json = File.ReadAllText(strict.RecordPath);
                if (kind == "duplicate path") json = json.Substring(0, json.Length - 1) + ",\"RelativePath\":" + serializer.Serialize("nested\\keep.bin") + "}";
                else if (kind == "unknown field") json = json.Substring(0, json.Length - 1) + ",\"Unexpected\":true}";
                else
                {
                    var fields = serializer.Deserialize<Dictionary<string, object>>(json);
                    fields["AddedUtc"] = "2020-01-01T00:00:00Z";
                    json = serializer.Serialize(fields);
                }
                File.WriteAllText(strict.RecordPath, json);
                var invalid = StorageCleanup.Exclusions(scope, CancellationToken.None);
                var invalidRow = invalid.Records.Single(r => r.Id == strict.Id);
                Check(!invalid.IsAvailable && invalidRow.State == "Unavailable" && invalidRow.CanRemove && invalidRow.Path == strict.RecordPath,
                    "strict malformed exclusion is unavailable: " + kind);
                var before = Directory.GetFiles(root).OrderBy(p => p).ToArray();
                try
                {
                    StorageCleanup.Apply(scope, strictPreview, strictPreview.Candidates.Where(c => c.Path == similar), CancellationToken.None);
                    throw new InvalidOperationException("Malformed exclusion accepted.");
                }
                catch (InvalidOperationException error)
                { Check(error.Message.Contains("could not be verified") && File.Exists(similar) && Directory.GetFiles(root).OrderBy(p => p).SequenceEqual(before), "strict malformed exclusion blocks cleanup: " + kind); }
                StorageCleanup.RemoveExclusion(scope, invalidRow);
                Check(StorageCleanup.Exclusions(scope, CancellationToken.None).IsAvailable && !File.Exists(strict.RecordPath), "reviewed malformed record recovery: " + kind);
            }

            var racePreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var raceCandidate = racePreview.Candidates.Single(c => c.Path == similar);
            StorageCleanupExclusion inserted = null;
            var raceResult = StorageCleanup.Apply(scope, racePreview, new[] { raceCandidate, racePreview.Candidates.Single(c => c.Path == otherCategory) },
                CancellationToken.None, path =>
                {
                    if (inserted == null) inserted = StorageCleanup.Exclude(scope, racePreview, raceCandidate);
                    return 1024L * 1024 * 1024;
                });
            var raceItem = raceResult.Items.Single();
            Check(raceResult.StoppedForExclusionChange && raceResult.SelectedCount == 2 && raceResult.RemovedBytes == 0 &&
                raceItem.State == "BackupReady" && raceItem.ArchivePresent && File.Exists(raceItem.BackupPath) &&
                File.ReadAllText(similar) == new string('k', 16384) && File.ReadAllText(otherCategory) == new string('k', 16384),
                "new exclusion during archive preparation retains original and stops remaining cleanup");
            var retained = StorageCleanup.History(scope).Single(i => i.ItemId == raceItem.ItemId);
            Check(retained.State == "BackupReady" && StorageCleanup.VerifyBackup(scope, retained, CancellationToken.None).ArchiveVerified,
                "final exclusion gate retains durable verified recovery evidence");
            StorageCleanup.RemoveExclusion(scope, inserted);

            var traversalPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var traversalRecord = StorageCleanup.Exclude(scope, traversalPreview, traversalPreview.Candidates.Single(c => c.Path == other));
            var traversal = serializer.Deserialize<StorageCleanupExclusionRecord>(File.ReadAllText(traversalRecord.RecordPath));
            traversal.RelativePath = "..\\outside\\sentinel.bin";
            File.WriteAllText(traversalRecord.RecordPath, serializer.Serialize(traversal));
            var invalidPath = StorageCleanup.Exclusions(scope, CancellationToken.None).Records.Single(r => r.Id == traversalRecord.Id);
            Check(invalidPath.State == "Unavailable" && invalidPath.CanRemove && invalidPath.Path == traversalRecord.RecordPath &&
                !invalidPath.Message.Contains(sentinel), "traversal exclusion metadata is unavailable without exposing target path");
            StorageCleanup.RemoveExclusion(scope, invalidPath);
            var oversizedPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var oversized = StorageCleanup.Exclude(scope, oversizedPreview, oversizedPreview.Candidates.Single(c => c.Path == other));
            File.WriteAllBytes(oversized.RecordPath, new byte[16385]);
            var tooLarge = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(!tooLarge.IsAvailable && !tooLarge.Records.Single(r => r.Id == oversized.Id).CanRemove &&
                tooLarge.Records.Single(r => r.Id == oversized.Id).Message.Contains("size limit"),
                "oversized record cannot be removed without bounded hash evidence");
            File.Delete(oversized.RecordPath); // isolated fixture record only
            string invalidName = Path.Combine(root, "not-a-guid.exclude");
            File.WriteAllText(invalidName, "fixture");
            var invalidNamed = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(!invalidNamed.IsAvailable && invalidNamed.Records.Any(r => r.RecordPath == invalidName && !r.CanRemove),
                "unknown exclusion filename is unavailable and not automatically removable");
            File.Delete(invalidName);
            fileLink = Path.Combine(root, Guid.NewGuid().ToString("N") + ".exclude");
            directoryLink = Path.Combine(root, Guid.NewGuid().ToString("N") + ".exclude");
            hardLink = Path.Combine(root, Guid.NewGuid().ToString("N") + ".exclude");
            fileLinkCreated = TrySymbolicLink(fileLink, sentinel, false);
            directoryLinkCreated = TrySymbolicLink(directoryLink, outside, true);
            hardLinkCreated = CreateHardLink(hardLink, sentinel, IntPtr.Zero);
            Check(hardLinkCreated, "exclusion hardlink fixture");
            var linked = StorageCleanup.Exclusions(scope, CancellationToken.None);
            Check(!linked.IsAvailable && linked.Records.Any(r => r.RecordPath == hardLink && !r.CanRemove) &&
                (!fileLinkCreated || linked.Records.Any(r => r.RecordPath == fileLink && !r.CanRemove)) &&
                (!directoryLinkCreated || linked.Records.Any(r => r.RecordPath == directoryLink && !r.CanRemove)) &&
                File.ReadAllText(sentinel) == new string('k', 16384),
                "hardlinked and reparse exclusion records cannot be removed or redirect to outside fixture data");
            if (fileLinkCreated) { File.Delete(fileLink); fileLinkCreated = false; }
            if (directoryLinkCreated) { Directory.Delete(directoryLink, false); directoryLinkCreated = false; }
            File.Delete(hardLink); hardLinkCreated = false;
            Check(StorageCleanup.Exclusions(scope, CancellationToken.None).IsAvailable && File.Exists(rollback),
                "remaining valid exclusions survive malformed-record fixture recovery");
        }
        finally
        {
            if (fileLinkCreated) File.Delete(fileLink);
            if (directoryLinkCreated) Directory.Delete(directoryLink, false);
            if (hardLinkCreated) File.Delete(hardLink);
            foreach (string directory in new[] { nested, temp, shader, outside, root })
                if (Directory.Exists(directory))
                {
                    foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                    Directory.Delete(directory);
                }
            string app = Path.Combine(scope, "WindowsSetupManager");
            if (Directory.Exists(app)) Directory.Delete(app);
            Directory.Delete(scope);
        }
    }
    private static void TestHistoryCancellation(string scope, string backupDirectory)
    {
        var before = Directory.GetFiles(backupDirectory).OrderBy(p => p).Select(path =>
            new { Path = path, Bytes = File.ReadAllBytes(path) }).ToArray();
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            try { StorageCleanup.History(scope, cancel.Token); throw new InvalidOperationException("Cancelled history returned."); }
            catch (OperationCanceledException) { Check(true, "history pre-cancellation"); }
        }
        string sid;
        using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
        using (var held = new Mutex(false, @"Global\Winquora-Cleanup-" + sid))
        using (var cancel = new CancellationTokenSource())
        using (var started = new ManualResetEvent(false))
        using (var finished = new ManualResetEvent(false))
        {
            Check(held.WaitOne(3000), "history contention fixture lock");
            Exception error = null;
            var worker = new Thread(() =>
            {
                started.Set();
                try { StorageCleanup.History(scope, cancel.Token); }
                catch (Exception e) { error = e; }
                finally { finished.Set(); }
            }) { IsBackground = true };
            try
            {
                worker.Start();
                Check(started.WaitOne(1000) && SpinWait.SpinUntil(
                    () => (worker.ThreadState & ThreadState.WaitSleepJoin) != 0, 1000) && !finished.WaitOne(0),
                    "history started and waiting on held process lock");
                cancel.Cancel();
                Check(finished.WaitOne(1000) && error is OperationCanceledException, "history mid-operation cancellation interrupts lock wait");
            }
            finally
            {
                cancel.Cancel();
                held.ReleaseMutex();
                if (worker.IsAlive) worker.Join(3000);
            }
        }
        Check(Directory.GetFiles(backupDirectory).OrderBy(p => p).SequenceEqual(before.Select(p => p.Path)) &&
            before.All(p => File.ReadAllBytes(p.Path).SequenceEqual(p.Bytes)), "cancelled history did not modify backup evidence");
    }
    private static void CancelWhileProcessLockHeld(Func<CancellationToken, bool> operation, string label)
    {
        string sid;
        using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
        using (var held = new Mutex(false, @"Global\Winquora-Cleanup-" + sid))
        using (var cancel = new CancellationTokenSource())
        using (var started = new ManualResetEvent(false))
        using (var finished = new ManualResetEvent(false))
        {
            if (!held.WaitOne(3000)) throw new InvalidOperationException("Could not acquire isolated contention fixture mutex.");
            Exception failure = null;
            bool cancelled = false;
            var worker = new Thread(() =>
            {
                started.Set();
                try { cancelled = operation(cancel.Token); }
                catch (Exception e) { failure = e; }
                finally { finished.Set(); }
            }) { IsBackground = true };
            try
            {
                worker.Start();
                if (!started.WaitOne(1000) || !SpinWait.SpinUntil(
                    () => (worker.ThreadState & ThreadState.WaitSleepJoin) != 0, 1000) || finished.WaitOne(0))
                    throw new InvalidOperationException("Operation did not wait on isolated process lock.");
                cancel.Cancel();
                Check(finished.WaitOne(1000) && cancelled && failure == null, label);
            }
            finally
            {
                cancel.Cancel();
                held.ReleaseMutex();
                if (worker.IsAlive) worker.Join(3000);
            }
        }
    }
    private static void TestExternalDestination(string scope, string localBackup)
    {
        string sourceRoot = Path.GetPathRoot(scope);
        string firstRoot = sourceRoot == @"X:\" ? @"W:\" : @"X:\";
        string secondRoot = sourceRoot == @"Y:\" ? @"Z:\" : @"Y:\";
        string currentRoot = firstRoot;
        Guid sourceId = Guid.NewGuid(), destinationId = Guid.NewGuid(), mappedId = destinationId;
        const uint serial = 918273;
        uint mappedSerial = serial;
        bool connected = true;
        bool injectArchiveFailure = false, closeArchiveOnFailure = false;
        long sourceFree = StorageCleanup.ExternalJournalWorkspaceBytes - 1, destinationFree = 512L * 1024 * 1024;
        Func<string, string> mockRoot = root => Path.Combine(scope, "alternate-fixture-" + root[0]);
        string nativePrefix = null;
        try
        {
            var actual = FileSystemCheck.ReadVolumeIdentity(sourceRoot);
            nativePrefix = @"\\?\Volume{" + actual.VolumeId.ToString("D") + @"}\";
        }
        catch (Exception)
        { Console.WriteLine("SKIP storage cleanup: real GUID path fixture metadata unavailable; ordinary scoped fixture paths used"); }
        Func<string, string> nativeFixturePath = path => nativePrefix == null ? path : nativePrefix + path.Substring(sourceRoot.Length);
        Func<string, FileSystemCheckSnapshot> read = root =>
        {
            if (root == sourceRoot) return new FileSystemCheckSnapshot { Root = root, Kind = DriveType.Fixed,
                FileSystem = "NTFS", SerialNumber = 12345, VolumeId = sourceId, CapacityBytes = 1024L * 1024 * 1024, DeviceMapping = "source" };
            if (!connected || root != currentRoot) throw new IOException("Synthetic volume unavailable.");
            return new FileSystemCheckSnapshot { Root = root, Kind = DriveType.Fixed, FileSystem = "NTFS",
                SerialNumber = mappedSerial, VolumeId = mappedId, CapacityBytes = 1024L * 1024 * 1024, DeviceMapping = "destination" };
        };
        var access = new CleanupDestinationAccess {
            Roots = () => connected ? new[] { sourceRoot, currentRoot } : new[] { sourceRoot },
            ReadVolume = read,
            DirectoryFor = mockRoot,
            NativePath = (volume, path) => nativeFixturePath(path),
            VerifyVolume = (handle, volume, path) =>
            {
                if (handle.IsInvalid || !volume.Matches(read(volume.Root)) ||
                    !path.StartsWith(mockRoot(volume.Root), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Synthetic handle volume mismatch.");
                if (nativePrefix != null)
                {
                    var actualPath = new StringBuilder(32768);
                    uint size = GetFinalPathNameByHandle(handle, actualPath, (uint)actualPath.Capacity, 1);
                    if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (size >= actualPath.Capacity || !String.Equals(actualPath.ToString(), nativeFixturePath(path), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Scoped GUID path handle mismatch.");
                }
                if (injectArchiveFailure && path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    if (closeArchiveOnFailure) handle.Dispose();
                    throw new Win32Exception(5);
                }
            },
            FreeBytes = path => path == currentRoot ? destinationFree : sourceFree
        };
        string compressed = Path.Combine(scope, "Temp", "external-compressible.bin"),
            random = Path.Combine(scope, "Temp", "external-random.bin");
        byte[] randomBytes = new byte[32768];
        new Random(481).NextBytes(randomBytes);
        File.WriteAllText(compressed, new string('c', 16384)); Age(compressed);
        File.WriteAllBytes(random, randomBytes); Age(random);
        try
        {
            int metadataCalls = 0;
            using (var cancel = new CancellationTokenSource())
            {
                access.ReadVolume = root => { metadataCalls++; return read(root); };
                cancel.Cancel();
                Check(Cancelled(() => StorageCleanup.BackupDestinations(scope, access, cancel.Token)) && metadataCalls == 0 &&
                    !Directory.Exists(mockRoot(firstRoot)), "pre-cancelled destination enumeration performs no metadata query or writes");
            }
            using (var cancel = new CancellationTokenSource())
            {
                metadataCalls = 0;
                access.ReadVolume = root =>
                {
                    var volume = read(root);
                    if (++metadataCalls == 2) cancel.Cancel();
                    return volume;
                };
                Check(Cancelled(() => StorageCleanup.BackupDestinations(scope, access, cancel.Token)) && metadataCalls == 2 &&
                    !Directory.Exists(mockRoot(firstRoot)), "mid-query destination cancellation aborts bounded metadata enumeration");
            }
            access.ReadVolume = read;
            var destination = StorageCleanup.BackupDestinations(scope, access).Single();
            Check(destination.Root == firstRoot && destination.VolumeId == destinationId && destination.SerialNumber == serial &&
                destination.BackupDirectory == mockRoot(firstRoot) && !Directory.Exists(destination.BackupDirectory),
                "separate volume discovery is metadata-only and excludes source");
            var preview = StorageCleanup.Preview(scope, CancellationToken.None, null, destination, access);
            Check(preview.Destination == destination && preview.FreeBytes == sourceFree && preview.BackupFreeBytes == destinationFree &&
                preview.BackupDirectory == destination.BackupDirectory, "separate destination is bound to preview with two volume snapshots");
            var selection = preview.Candidates.Where(c => c.Path == compressed || c.Path == random).ToArray();
            Check(selection.Length == 2, "separate-volume fixture selection");
            using (var cancel = new CancellationTokenSource())
            {
                metadataCalls = 0;
                access.ReadVolume = root =>
                {
                    var volume = read(root);
                    if (++metadataCalls == 2) cancel.Cancel();
                    return volume;
                };
                var cancelled = StorageCleanup.Apply(scope, preview, selection, cancel.Token, access.FreeBytes, access);
                Check(cancelled.IsCancelled && cancelled.Items.Length == 0 && cancelled.RemovedBytes == 0 &&
                    !Directory.Exists(destination.BackupDirectory) && File.Exists(compressed) && File.Exists(random),
                    "cancelled external apply preflight performs no destination or preparation writes");
            }
            access.ReadVolume = read;
            mappedId = Guid.NewGuid();
            try
            {
                StorageCleanup.Apply(scope, preview, selection, CancellationToken.None, access.FreeBytes, access);
                throw new InvalidOperationException("Stale destination accepted.");
            }
            catch (InvalidOperationException e) { Check(e.Message.StartsWith("Backup destination is unavailable or has changed."), "stale mapped volume refused"); }
            mappedId = destinationId;
            currentRoot = secondRoot;
            try
            {
                StorageCleanup.Apply(scope, preview, selection, CancellationToken.None, access.FreeBytes, access);
                throw new InvalidOperationException("Reassigned destination accepted.");
            }
            catch (InvalidOperationException e) { Check(e.Message.StartsWith("Backup destination is unavailable or has changed."), "selected destination letter reassignment refused"); }
            currentRoot = firstRoot;
            var noSource = StorageCleanup.Apply(scope, preview, selection, CancellationToken.None, access.FreeBytes, access);
            Check(noSource.Items.Length == 2 && noSource.Items.All(i => i.State == "Skipped") && !Directory.Exists(destination.BackupDirectory) &&
                File.Exists(compressed) && File.Exists(random), "low local journal space prevents any destination preparation");
            sourceFree = 16L * 1024 * 1024;
            destinationFree = 0;
            var noDestination = StorageCleanup.Apply(scope, preview, selection, CancellationToken.None, access.FreeBytes, access);
            Check(noDestination.Items.All(i => i.State == "Skipped") && !Directory.EnumerateFileSystemEntries(destination.BackupDirectory).Any() &&
                noDestination.Items.All(i => !File.Exists(Path.Combine(localBackup, i.ItemId + ".prepare"))) && File.Exists(compressed) && File.Exists(random),
                "destination low headroom prevents archive and preparation records");
            destinationFree = 512L * 1024 * 1024;
            injectArchiveFailure = true;
            var rejectedArchive = StorageCleanup.Apply(scope, preview, selection.Where(c => c.Path == compressed),
                CancellationToken.None, access.FreeBytes, access).Items.Single();
            Check(rejectedArchive.State == "Skipped" && rejectedArchive.Message.Contains("archive volume identity verification") &&
                rejectedArchive.Message.Contains("Win32 5") && !File.Exists(rejectedArchive.BackupPath) && File.Exists(compressed),
                "native archive verification error reports exact stage and removes only incomplete owned copy");
            closeArchiveOnFailure = true;
            var retainedArchive = StorageCleanup.Apply(scope, preview, selection.Where(c => c.Path == compressed),
                CancellationToken.None, access.FreeBytes, access).Items.Single();
            Check(retainedArchive.State == "Skipped" && retainedArchive.Message.Contains("archive volume identity verification") &&
                retainedArchive.Message.Contains("Win32 5") && retainedArchive.Message.Contains("Incomplete archive cleanup") &&
                !retainedArchive.ArchivePresent && retainedArchive.BackupBytes == 0 &&
                File.Exists(retainedArchive.BackupPath) && new FileInfo(retainedArchive.BackupPath).Length == 0 && File.Exists(compressed) &&
                File.Exists(Path.Combine(localBackup, retainedArchive.ItemId + ".prepare")) &&
                !File.Exists(Path.Combine(localBackup, retainedArchive.ItemId + ".json")),
                "closed owned handle cannot hide primary error or cause path fallback deletion");
            injectArchiveFailure = false;
            closeArchiveOnFailure = false;
            var result = StorageCleanup.Apply(scope, preview, selection, CancellationToken.None, access.FreeBytes, access);
            Check(result.UsesSeparateVolume && result.DestinationRoot == firstRoot && result.FreeBytesBefore == sourceFree &&
                result.BackupFreeBytesBefore == destinationFree && result.Items.All(i => i.State == "Removed") &&
                result.Items.Single(i => i.Path == random).BackupBytes >= randomBytes.Length &&
                !File.Exists(compressed) && !File.Exists(random), "separate destination removes compressible and incompressible selected files");
            if (nativePrefix != null)
                Check(result.Items.All(i => File.Exists(i.BackupPath)), "real native GUID creation and archive IO inside scoped fixture");
            Check(result.Items.All(i => File.Exists(i.BackupPath) && File.Exists(Path.Combine(localBackup, i.ItemId + ".prepare")) &&
                File.Exists(Path.Combine(localBackup, i.ItemId + ".json")) && i.ArchiveVolumeId == destinationId),
                "external archives and local durable preparation and ready journals retained");
            using (var cancel = new CancellationTokenSource())
            {
                access.ReadVolume = root =>
                {
                    var volume = read(root);
                    cancel.Cancel();
                    return volume;
                };
                Check(Cancelled(() => StorageCleanup.History(scope, cancel.Token, access)) &&
                    result.Items.All(i => File.Exists(i.BackupPath) && File.Exists(Path.Combine(localBackup, i.ItemId + ".json"))),
                    "history external volume enumeration cooperatively cancels without touching evidence");
            }
            access.ReadVolume = read;
            using (var identity = WindowsIdentity.GetCurrent())
            {
                Check(result.Items.All(i =>
                {
                    var security = File.GetAccessControl(i.BackupPath);
                    var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier));
                    if (!security.AreAccessRulesProtected || !identity.User.Equals(security.GetOwner(typeof(SecurityIdentifier))) ||
                        rules.Count != 1) return false;
                    var rule = (FileSystemAccessRule)rules[0];
                    return identity.User.Equals(rule.IdentityReference) && !rule.IsInherited &&
                        rule.AccessControlType == AccessControlType.Allow &&
                        (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl;
                }), "external archive files have explicit protected current-user-only ACL");
            }
            connected = false;
            var offline = StorageCleanup.History(scope, CancellationToken.None, access).Where(i => result.Items.Any(r => r.ItemId == i.ItemId)).ToArray();
            Check(offline.Length == 2 && offline.All(i => i.State == "BackupUnavailable" && i.ArchiveVolumeUnavailable &&
                i.BackupPath == null && NoRecoveryActions(i)), "disconnected destination reports unavailable without fallback");
            Check(StorageCleanup.Restore(scope, result.Items.Single(i => i.Path == random), access).State == "BackupUnavailable" &&
                !File.Exists(random), "reviewed restore refuses disconnected destination without mutation");
            var offlineVerified = StorageCleanup.VerifyBackup(scope, result.Items.Single(i => i.Path == random), access, CancellationToken.None);
            Check(offlineVerified.State == "BackupUnavailable" && offlineVerified.ArchiveVolumeUnavailable &&
                !offlineVerified.ArchiveVerified && NoRecoveryActions(offlineVerified) && !File.Exists(random),
                "offline verification never falls back to local archive or returns evidence");
            connected = true;
            mappedSerial = serial + 1;
            Check(StorageCleanup.History(scope, CancellationToken.None, access).Where(i => result.Items.Any(r => r.ItemId == i.ItemId))
                .All(i => i.ArchiveVolumeUnavailable), "matching GUID with changed volume serial refused");
            mappedSerial = serial;
            var snapshots = new[] { read(firstRoot), new FileSystemCheckSnapshot { Root = secondRoot, Kind = DriveType.Fixed,
                FileSystem = "NTFS", VolumeId = destinationId, SerialNumber = serial, CapacityBytes = 1024L * 1024 * 1024, DeviceMapping = "duplicate" } };
            Check(StorageCleanup.ResolveArchiveVolume(destinationId, serial, snapshots) == null, "ambiguous volume identity refused");
            Directory.Move(mockRoot(firstRoot), mockRoot(secondRoot));
            currentRoot = secondRoot;
            var reconnected = StorageCleanup.History(scope, CancellationToken.None, access).Where(i => result.Items.Any(r => r.ItemId == i.ItemId)).ToArray();
            Check(reconnected.Length == 2 && reconnected.All(i => i.CanRestore && !i.ArchiveVolumeUnavailable &&
                i.BackupPath.StartsWith(mockRoot(secondRoot), StringComparison.OrdinalIgnoreCase)), "same volume reconnected through changed drive letter");
            string temporarilyMissing = mockRoot(secondRoot) + "-missing";
            Directory.Move(mockRoot(secondRoot), temporarilyMissing);
            try
            {
                Check(StorageCleanup.History(scope, CancellationToken.None, access).Where(i => result.Items.Any(r => r.ItemId == i.ItemId))
                    .All(i => i.State == "BackupUnavailable" && i.ArchiveVolumeUnavailable && NoRecoveryActions(i)),
                    "missing private root on connected correct volume remains unavailable");
            }
            finally { Directory.Move(temporarilyMissing, mockRoot(secondRoot)); }
            var randomHistory = reconnected.Single(i => i.Path == random);
            var externalVerified = StorageCleanup.VerifyBackup(scope, randomHistory, access, CancellationToken.None);
            Check(externalVerified.ArchiveVerified && externalVerified.RawArchiveHashVerified && externalVerified.BackupPath == randomHistory.BackupPath &&
                !File.Exists(random), "reconnected exact external archive independently verifies at new drive mapping");
            using (var cancel = new CancellationTokenSource())
            {
                access.ReadVolume = root =>
                {
                    var volume = read(root);
                    cancel.Cancel();
                    return volume;
                };
                Check(Cancelled(() => StorageCleanup.VerifyBackup(scope, randomHistory, access, cancel.Token)) &&
                    File.Exists(randomHistory.BackupPath) && !File.Exists(random),
                    "external verification cancellation during volume discovery returns no evidence");
            }
            access.ReadVolume = read;
            var restored = StorageCleanup.Restore(scope, randomHistory, access);
            Check(restored.State == "Restored" && File.ReadAllBytes(random).SequenceEqual(randomBytes), "external incompressible original restored exactly");
            connected = false;
            var offlineRestored = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.ItemId == randomHistory.ItemId);
            Check(offlineRestored.State == "BackupUnavailable" && offlineRestored.ArchiveVolumeUnavailable && NoRecoveryActions(offlineRestored),
                "offline finalized restored backup cannot be released");
            connected = true;
            var externalReviewCandidate = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.ItemId == randomHistory.ItemId);
            using (var cancel = new CancellationTokenSource())
            {
                access.ReadVolume = root =>
                {
                    var volume = read(root);
                    cancel.Cancel();
                    return volume;
                };
                Check(Cancelled(() => StorageCleanup.ReviewRestoredBackup(scope, externalReviewCandidate, access, cancel.Token)) &&
                    File.Exists(externalReviewCandidate.BackupPath) && File.Exists(random) &&
                    !File.Exists(Path.Combine(localBackup, externalReviewCandidate.ItemId + ".release-intent")),
                    "external review cancellation during identity query leaves archive and source untouched");
            }
            access.ReadVolume = read;
            var releaseReview = StorageCleanup.ReviewRestoredBackup(scope, externalReviewCandidate, access, CancellationToken.None);
            var release = StorageCleanup.ReleaseRestoredBackup(scope, releaseReview, access);
            Check(release.State == "Released" && release.ArchiveReleasedBytes == randomHistory.BackupBytes &&
                release.BackupFreeBytesBefore == destinationFree && !File.Exists(releaseReview.BackupPath) &&
                File.ReadAllBytes(random).SequenceEqual(randomBytes), "external release verifies and deletes only redundant archive");
            connected = false;
            var offlineReleased = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.ItemId == randomHistory.ItemId);
            Check(offlineReleased.State == "Released" && offlineReleased.ArchiveVolumeUnavailable && NoRecoveryActions(offlineReleased),
                "final release evidence remains visible while destination offline");
            connected = true;
            var compressibleHistory = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.Path == compressed);
            Check(StorageCleanup.Restore(scope, compressibleHistory, access).State == "Restored" &&
                File.ReadAllText(compressed) == new string('c', 16384), "external compressible original restored exactly");
            File.WriteAllText(Path.Combine(localBackup, compressibleHistory.ItemId + ".json"), "{damaged ready journal");
            var damagedReady = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.ItemId == compressibleHistory.ItemId);
            Check(damagedReady.State == "Uncertain" && damagedReady.ArchivePresent && damagedReady.ArchiveVolumeId == destinationId &&
                damagedReady.BackupPath.StartsWith(mockRoot(secondRoot), StringComparison.OrdinalIgnoreCase) && NoRecoveryActions(damagedReady),
                "corrupt external ready journal retains safe preparation-based archive location");
            string preparationId = Guid.NewGuid().ToString("N");
            var preparation = new ExternalPreparation { ItemId = preparationId, SessionId = Guid.NewGuid().ToString("N"),
                VolumeId = destinationId, SerialNumber = serial, CreatedUtc = DateTime.UtcNow };
            File.WriteAllText(Path.Combine(localBackup, preparationId + ".prepare"), new JavaScriptSerializer().Serialize(preparation));
            File.WriteAllBytes(Path.Combine(mockRoot(secondRoot), preparationId + ".gz"), new byte[] { 1, 2, 3 });
            var pending = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.ItemId == preparationId);
            Check(pending.State == "Uncertain" && pending.ArchivePresent && pending.BackupBytes == 3 && NoRecoveryActions(pending),
                "interrupted external preparation visible without completed journal or recovery actions");
            connected = false;
            var pendingOffline = StorageCleanup.History(scope, CancellationToken.None, access).Single(i => i.ItemId == preparationId);
            Check(pendingOffline.State == "BackupUnavailable" && pendingOffline.ArchiveVolumeUnavailable && NoRecoveryActions(pendingOffline),
                "interrupted preparation remains discoverable without destination volume");
        }
        finally
        {
            foreach (string directory in new[] { mockRoot(firstRoot), mockRoot(secondRoot) })
                if (Directory.Exists(directory))
                {
                    foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                    Directory.Delete(directory);
                }
        }
    }
    internal static void Run()
    {
        TestStrictJournalShape();
        string scope = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cleanup-fixture-" + Guid.NewGuid().ToString("N"));
        string temp = Path.Combine(scope, "Temp"), shader = Path.Combine(scope, "D3DSCache");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(shader);
        string eligible = Path.Combine(temp, "eligible.bin"), sibling = Path.Combine(shader, "sibling.bin");
        string stale = Path.Combine(temp, "stale.bin"), recent = Path.Combine(temp, "recent.bin");
        string linked = Path.Combine(temp, "hardlinked.bin"), link = Path.Combine(scope, "linked-copy.bin");
        string protectedPath = Path.Combine(scope, "protected.bin");
        string randomPath = Path.Combine(temp, "random.bin"), alternate = Path.Combine(temp, "alternate.bin");
        string outside = Path.Combine(scope, "outside"), sentinel = Path.Combine(outside, "sentinel.bin");
        string fileLink = Path.Combine(temp, "file-link.bin"), directoryLink = Path.Combine(temp, "directory-link");
        bool fileLinkCreated = false, directoryLinkCreated = false;
        string thumbnails = Path.Combine(scope, "Microsoft", "Windows", "Explorer"), thumbnailNested = Path.Combine(thumbnails, "nested");
        try
        {
            string invalidApp=Directory.CreateDirectory(Path.Combine(scope,"WindowsSetupManager")).FullName;
            string invalidRoot=Path.Combine(invalidApp,"CleanupBackups");File.WriteAllText(invalidRoot,"fixture entry instead of directory");
            try{
                StorageCleanup.History(scope);
                throw new InvalidOperationException("Invalid backup directory was reported as empty history.");
            }catch(IOException error){Check(error.Message.Contains("ordinary directory"),"invalid backup root is unavailable rather than empty");}
            finally{File.Delete(invalidRoot);Directory.Delete(invalidApp);}
            foreach (string path in new[] { eligible, sibling, stale, linked, protectedPath })
            {
                File.WriteAllText(path, new string('x', 16384));
                Age(path);
            }
            File.WriteAllText(recent, "recent");
            byte[] random = new byte[32768];
            new Random(71).NextBytes(random);
            File.WriteAllBytes(randomPath, random);
            Age(randomPath);
            File.WriteAllText(alternate, new string('z', 16384));
            using (var handle = CreateFile(alternate + ":hidden", 0x40000000, 0, IntPtr.Zero, 2, 0x80, IntPtr.Zero))
            using (var stream = new FileStream(handle, FileAccess.Write)) stream.WriteByte(1);
            Age(alternate);
            Directory.CreateDirectory(outside);
            File.WriteAllText(sentinel, new string('s', 16384));
            Age(sentinel);
            fileLinkCreated = TrySymbolicLink(fileLink, sentinel, false);
            directoryLinkCreated = TrySymbolicLink(directoryLink, outside, true);
            Check(CreateHardLink(link, linked, IntPtr.Zero), "hardlink fixture");
            using(var identity=WindowsIdentity.GetCurrent())
            {
                var permissions=File.GetAccessControl(eligible);
                Check(Object.Equals(identity.Owner,permissions.GetOwner(typeof(SecurityIdentifier))),"fixture uses token default owner");
            }
            var progress = new ScanRecorder();
            var preview = StorageCleanup.Preview(scope, CancellationToken.None, progress);
            Check(preview.Candidates.Length == 4 && preview.TotalBytes == 3 * 16384 + random.Length &&
                !preview.Candidates.Any(c => c.Path == linked || c.Path == recent || c.Path == protectedPath || c.Path == alternate),
                "bounded allowlist and age, hardlink and alternate stream exclusions ("+preview.Candidates.Length+" candidates, "+preview.SkippedCount+" skipped)");
            var tempSummary = preview.CategorySummaries.Single(s => s.Category == "Temp");
            Check(tempSummary.UnsupportedCount >= 2 + (fileLinkCreated ? 1 : 0) + (directoryLinkCreated ? 1 : 0) &&
                tempSummary.ExaminedCount == tempSummary.CandidateCount + tempSummary.TraversedDirectoryCount +
                    tempSummary.SkippedCount - tempSummary.TraversalFailureCount,
                "hardlink, alternate stream and available reparse fixtures classified as unsupported entries");
            Check(!Directory.Exists(preview.BackupDirectory), "preview read only");
            Check(preview.Categories.SequenceEqual(new[] { "Temp", "Shader", "Thumbnail" }), "legacy preview defaults to all canonical categories");
            var shaderProgress = new ScanRecorder();
            var shaderOnly = StorageCleanup.Preview(scope, CancellationToken.None, shaderProgress, new[] { "Shader" });
            Check(shaderOnly.Categories.SequenceEqual(new[] { "Shader" }) && shaderOnly.Candidates.Length == 1 &&
                shaderOnly.Candidates[0].Path == sibling && shaderProgress.Reports.All(p => p.Category == "Shader") &&
                shaderOnly.ExaminedCount == 1, "explicit single-category preview scans only selected root");
            var chosenCategories = new[] { "Shader", "Temp" };
            var twoCategories = StorageCleanup.Preview(scope, CancellationToken.None, null, chosenCategories);
            chosenCategories[0] = "Thumbnail";
            var exposedCategories = twoCategories.Categories;
            exposedCategories[0] = "Thumbnail";
            Check(twoCategories.Categories.SequenceEqual(new[] { "Temp", "Shader" }) &&
                twoCategories.Candidates.All(c => c.Category == "Temp" || c.Category == "Shader"),
                "selected categories stored as immutable canonical snapshot");
            RejectCategories(() => StorageCleanup.Preview(scope, CancellationToken.None, null, (IEnumerable<string>)null),
                "null explicit categories rejected");
            RejectCategories(() => StorageCleanup.Preview(scope, CancellationToken.None, null, new string[0]), "empty categories rejected");
            RejectCategories(() => StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Temp", "Temp" }), "duplicate categories rejected");
            RejectCategories(() => StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "temp" }), "noncanonical category casing rejected");
            RejectCategories(() => StorageCleanup.Preview(scope, CancellationToken.None, null, new[] { "Other" }), "unknown category rejected");
            try
            {
                StorageCleanup.Apply(scope, shaderOnly, preview.Candidates.Where(c => c.Path == eligible), CancellationToken.None);
                throw new InvalidOperationException("Unreviewed category accepted.");
            }
            catch (InvalidOperationException error)
            {
                Check(error.Message == "Unknown preview selection." && File.Exists(eligible) && !Directory.Exists(preview.BackupDirectory),
                    "candidate outside selected preview scope refused before any backup writes");
            }
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Check(Cancelled(() => StorageCleanup.Preview(scope, cancel.Token, null, new[] { "Shader" })) &&
                    !Directory.Exists(preview.BackupDirectory), "pre-cancelled scoped preview performs no backup writes");
                var cancelledApply = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == eligible), cancel.Token);
                Check(cancelledApply.IsCancelled && cancelledApply.Items.Length == 0 && cancelledApply.RemovedBytes == 0 &&
                    !Directory.Exists(preview.BackupDirectory) && File.Exists(eligible), "pre-cancelled apply creates no journal or archive directory");
            }
            CancelWhileProcessLockHeld(token =>
            {
                var cancelled = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == eligible), token);
                return cancelled.IsCancelled && cancelled.Items.Length == 0 && cancelled.RemovedBytes == 0;
            }, "apply cancellation interrupts process-lock wait");
            Check(!Directory.Exists(preview.BackupDirectory) && File.Exists(eligible), "cancelled apply lock wait creates no backup evidence");
            using (var cancel = new CancellationTokenSource())
            using (var stream = new CancellingReadStream(new byte[131072], cancel))
            {
                Check(Cancelled(() => StorageCleanup.HashStream(stream, stream.Length, cancel.Token)) && stream.Reads == 1 &&
                    stream.Length == 131072, "mid-stream hash cancellation stops before another read");
            }
            if (fileLinkCreated || directoryLinkCreated)
            {
                Check(!preview.Candidates.Any(c => c.Path == fileLink || c.Path.StartsWith(directoryLink + "\\", StringComparison.OrdinalIgnoreCase)) &&
                    preview.ExaminedCount == 7 + (fileLinkCreated ? 1 : 0) + (directoryLinkCreated ? 1 : 0),
                    "reparse file and directory links excluded without traversing their target");
            }
            var finalProgress = progress.Reports.Last();
            Check(progress.Reports.Count <= 124 && progress.Reports.First().ExaminedCount == 0 &&
                progress.Reports.Select(p => p.Category).Distinct().SequenceEqual(new[] { "Temp", "Shader", "Thumbnail" }) &&
                progress.Reports.Zip(progress.Reports.Skip(1), (a, b) => a.ExaminedCount <= b.ExaminedCount &&
                    a.SkippedCount <= b.SkippedCount && a.CandidateCount <= b.CandidateCount && a.TotalBytes <= b.TotalBytes).All(x => x) &&
                finalProgress.IsComplete && finalProgress.ExaminedCount == preview.ExaminedCount &&
                finalProgress.SkippedCount == preview.SkippedCount && finalProgress.CandidateCount == preview.Candidates.Length &&
                finalProgress.TotalBytes == preview.TotalBytes && finalProgress.IsLimited == preview.IsLimited &&
                preview.FreeBytes >= 0, "bounded observed scan progress and free-space snapshot");
            long required = StorageCleanup.WorkspaceBytes(random.Length);
            const long maximumCandidate = 128L * 1024 * 1024;
            long maximumRequired = StorageCleanup.WorkspaceBytes(maximumCandidate);
            Check(required == random.Length + (random.Length + 99) / 100 + 33L * 1024 * 1024 &&
                StorageCleanup.EstimateWorkspaceBytes(preview.Candidates) == required &&
                StorageCleanup.EstimateWorkspaceBytes(new StorageCleanupCandidate[0]) == 0 &&
                StorageCleanup.HasWorkspace(required, random.Length) &&
                !StorageCleanup.HasWorkspace(required - 1, random.Length) && !StorageCleanup.HasWorkspace(-1, random.Length) &&
                maximumRequired == maximumCandidate + (maximumCandidate + 99) / 100 + 33L * 1024 * 1024 &&
                StorageCleanup.HasWorkspace(maximumRequired, maximumCandidate) && !StorageCleanup.HasWorkspace(maximumRequired - 1, maximumCandidate),
                "per-file headroom calculation and selection maximum");
            var insufficient = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == eligible),
                CancellationToken.None, path => 0);
            var unknownSpace = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == eligible),
                CancellationToken.None, path => -1);
            Check(insufficient.Items.Single().State == "Skipped" && unknownSpace.Items.Single().State == "Skipped" &&
                insufficient.Items.Single().Message.Contains("Required workspace") && File.Exists(eligible) &&
                !Directory.EnumerateFileSystemEntries(preview.BackupDirectory).Any(),
                "insufficient or unknown headroom skips before creating archive or journal");
            File.WriteAllText(stale, "replacement");
            var chosen = preview.Candidates.Where(c => c.Path == eligible || c.Path == stale || c.Path == randomPath).ToArray();
            var result = StorageCleanup.Apply(scope, preview, chosen, CancellationToken.None);
            Check(result.Items.Single(i => i.Path == eligible).State == "Removed",
                "verified deletion: " + result.Items.Single(i => i.Path == eligible).Message);
            Check(result.Items.Single(i => i.Path == stale).State == "Skipped" && File.Exists(stale), "stale candidate refused");
            Check(result.Items.Single(i => i.Path == randomPath).State == "Skipped" &&
                File.ReadAllBytes(randomPath).SequenceEqual(random), "incompressible file retained");
            Check(!File.Exists(eligible) && File.Exists(sibling) && File.Exists(protectedPath) &&
                File.Exists(link) && File.Exists(recent) && File.ReadAllText(sentinel) == new string('s', 16384),
                "only chosen original removed; reparse target untouched");
            Check(result.RemovedBytes == 16384 && result.BackupBytes > 0 && result.BackupBytes < 16384, "compressed backup accounted");
            var history = StorageCleanup.History(scope).Single();
            Check(history.State == "Removed" && history.CanRestore && File.Exists(history.BackupPath), "durable history");
            try
            {
                StorageCleanup.Restore(scope,new StorageCleanupHistoryItem { ItemId=history.ItemId, Path=sibling });
                throw new InvalidOperationException("Unreviewed backup accepted.");
            }
            catch(InvalidOperationException error) { Check(error.Message.Contains("reviewed cleanup backup"),"stale or substituted rollback selection refused"); }
            byte[] archive = File.ReadAllBytes(history.BackupPath), damaged = (byte[])archive.Clone();
            damaged[0] ^= 255;
            File.WriteAllBytes(history.BackupPath, damaged);
            Check(StorageCleanup.Restore(scope, history).State == "Conflict" && !File.Exists(eligible), "damaged backup refused");
            File.WriteAllBytes(history.BackupPath, archive);
            File.WriteAllText(eligible, "conflict");
            Check(StorageCleanup.Restore(scope, history).State == "Conflict" && File.ReadAllText(eligible) == "conflict", "no overwrite");
            File.Delete(eligible);
            File.WriteAllText(eligible,new string('x',16384));
            Check(StorageCleanup.Restore(scope, history).State == "Conflict" && File.Exists(eligible),"matching data with different metadata is an external conflict");
            File.Delete(eligible);
            File.Delete(Path.ChangeExtension(history.BackupPath, ".removed"));
            Check(StorageCleanup.History(scope).Single().State == "Uncertain", "interrupted marker reconciled from backup");
            var restored = StorageCleanup.Restore(scope, history);
            Check(restored.State == "Restored" && File.ReadAllText(eligible) == new string('x', 16384),
                "verified restore: " + restored.Message);
            Check(File.GetCreationTimeUtc(eligible).ToFileTimeUtc() == history.Identity.Created &&
                File.GetLastWriteTimeUtc(eligible).ToFileTimeUtc() == history.Identity.Modified &&
                (uint)File.GetAttributes(eligible) == history.Identity.Attributes, "original timestamps and attributes restored");
            Check(StorageCleanup.History(scope).Single().State == "Restored", "restoration reconciliation");
            var reviewed = StorageCleanup.History(scope).Single();
            Check(reviewed.CanReviewRelease && !reviewed.CanReleaseBackup && reviewed.ArchivePresent, "finalized backup offered for explicit review");
            reviewed = StorageCleanup.ReviewRestoredBackup(scope, reviewed);
            Check(reviewed.CanReleaseBackup && File.Exists(eligible) && File.Exists(reviewed.BackupPath) &&
                !File.Exists(Path.ChangeExtension(reviewed.BackupPath, ".release-intent")),
                "explicit read-only review verified backup and original without release intent");
            using (var locked = new FileStream(eligible, FileMode.Open, FileAccess.Read, FileShare.None))
                RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "locked restored original blocks release");
            File.WriteAllText(eligible, new string('y', 16384));
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "modified restored original blocks release");
            Check(File.Exists(history.BackupPath), "backup retained after original changed");
            File.WriteAllText(eligible, new string('x', 16384));
            File.SetCreationTimeUtc(eligible, DateTime.FromFileTimeUtc(history.Identity.Created));
            File.SetLastWriteTimeUtc(eligible, DateTime.FromFileTimeUtc(history.Identity.Modified));
            reviewed = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single());
            Check(reviewed.CanReleaseBackup, "restored source can be reviewed after revalidation");
            File.WriteAllBytes(history.BackupPath, damaged);
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "corrupt restored backup blocks release");
            var corrupt = StorageCleanup.History(scope).Single();
            Check(corrupt.CanReviewRelease && !corrupt.CanReleaseBackup && File.Exists(history.BackupPath) &&
                StorageCleanup.ReviewRestoredBackup(scope, corrupt).State == "BackupUnavailable", "explicit review detects corrupt retained archive");
            File.WriteAllBytes(history.BackupPath, archive);
            reviewed = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single());
            File.SetLastWriteTimeUtc(history.BackupPath, DateTime.UtcNow.AddMinutes(-1));
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "archive changed since review blocks release");
            reviewed = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single());
            string previousArchive = reviewed.BackupPath + ".fixture-old";
            File.Move(reviewed.BackupPath, previousArchive);
            File.WriteAllBytes(reviewed.BackupPath, archive);
            File.SetCreationTimeUtc(reviewed.BackupPath, DateTime.FromFileTimeUtc(reviewed.Review.Archive.Created));
            File.SetLastWriteTimeUtc(reviewed.BackupPath, DateTime.FromFileTimeUtc(reviewed.Review.Archive.Modified));
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "identical archive replacement has a different identity");
            File.Delete(reviewed.BackupPath);
            File.Move(previousArchive, reviewed.BackupPath);
            reviewed = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single());
            string previousOriginal = eligible + ".fixture-old";
            File.Move(eligible, previousOriginal);
            File.WriteAllText(eligible, new string('x', 16384));
            File.SetCreationTimeUtc(eligible, DateTime.FromFileTimeUtc(history.Identity.Created));
            File.SetLastWriteTimeUtc(eligible, DateTime.FromFileTimeUtc(history.Identity.Modified));
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "identical original replacement has a different identity");
            File.Delete(eligible);
            File.Move(previousOriginal, eligible);
            reviewed = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single());
            File.Delete(eligible);
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, reviewed), "missing restored original blocks release");
            Check(File.Exists(history.BackupPath), "backup retained after original missing");
            Check(!StorageCleanup.History(scope).Single().CanRestore && StorageCleanup.Restore(scope,history).State=="RestoredOriginalMissing" && !File.Exists(eligible),
                "finalized rollback explicitly reports a missing original and cannot recreate it");
            using (var locked = new FileStream(sibling, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var skipped = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == sibling), CancellationToken.None);
                Check(skipped.Items.Single().State == "Skipped", "busy file refused");
            }
            var second = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == sibling), CancellationToken.None).Items.Single();
            Check(second.State == "Removed", "second isolated backup created");
            RejectRelease(() => StorageCleanup.ReleaseRestoredBackup(scope, second), "unrestored backup cannot be released");
            var secondReview = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            var secondRestored = StorageCleanup.Restore(scope, secondReview);
            Check(secondRestored.State == "Restored", "second isolated backup restored: " + secondRestored.Message);
            string restoredMarker = Path.ChangeExtension(secondRestored.BackupPath, ".restored");
            File.Delete(restoredMarker); // simulate interruption after exact original creation, before completion marker.
            var pending = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(pending.State == "RestorePending" && pending.CanRestore && pending.CanVerifyBackup && !pending.CanReviewRelease &&
                !File.Exists(restoredMarker), "interrupted restoration exposes explicit finalization and retains archive");
            string withheldOriginal = sibling + ".withheld";
            File.Move(sibling, withheldOriginal);
            var staleFinalization = StorageCleanup.Restore(scope, pending);
            Check(staleFinalization.State == "Removed" && !File.Exists(sibling) && !File.Exists(restoredMarker),
                "stale finalize-only approval cannot recreate a now missing original");
            File.Move(withheldOriginal, sibling);
            byte[] secondBytes = File.ReadAllBytes(secondRestored.BackupPath), changedArchive = (byte[])secondBytes.Clone();
            changedArchive[4] ^= 1;
            File.WriteAllBytes(secondRestored.BackupPath, changedArchive);
            Check(StorageCleanup.Restore(scope, pending).State == "Conflict" && !File.Exists(restoredMarker) && File.Exists(sibling),
                "finalization rejects same-length archive tamper and keeps original unchanged");
            File.WriteAllBytes(secondRestored.BackupPath, secondBytes);
            File.WriteAllBytes(restoredMarker, new byte[] { 2 });
            var invalidMarker = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(invalidMarker.State == "MarkerUnavailable" && invalidMarker.CanVerifyBackup && !invalidMarker.CanRestore && !invalidMarker.CanReviewRelease &&
                StorageCleanup.Restore(scope, pending).State == "MarkerUnavailable" && File.ReadAllBytes(restoredMarker).SequenceEqual(new byte[] { 2 }),
                "wrong-byte restore marker is preserved and blocks finalization");
            File.WriteAllBytes(restoredMarker, new byte[0]);
            File.Move(sibling, withheldOriginal);
            var tornWithoutOriginal = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(tornWithoutOriginal.State == "MarkerUnavailable" && !tornWithoutOriginal.CanRestore &&
                StorageCleanup.Restore(scope, pending).State == "MarkerUnavailable" && !File.Exists(sibling),
                "empty legacy restore marker and missing original cannot authorize recreation");
            File.Move(withheldOriginal, sibling);
            pending = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(pending.State == "RestorePending" && pending.CanRestore && new FileInfo(restoredMarker).Length == 0,
                "empty ordinary private restore marker offers exact-original finalization");
            byte[] sourceBytes = File.ReadAllBytes(sibling);
            var sourceCreation = File.GetCreationTimeUtc(sibling);
            var sourceModified = File.GetLastWriteTimeUtc(sibling);
            using (var heldOriginal = new FileStream(sibling, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var finalized = StorageCleanup.Restore(scope, pending);
                Check(finalized.State == "Restored" && finalized.CanReviewRelease && File.ReadAllBytes(restoredMarker).SequenceEqual(new byte[] { 1 }) &&
                    heldOriginal.Length == sourceBytes.Length && File.ReadAllBytes(sibling).SequenceEqual(sourceBytes) &&
                    File.GetCreationTimeUtc(sibling) == sourceCreation && File.GetLastWriteTimeUtc(sibling) == sourceModified,
                    "explicit finalization writes only marker while original is held against replacement or writes");
            }
            secondReview = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single(i => i.Path == sibling));
            string intent = Path.ChangeExtension(secondReview.BackupPath, ".release-intent");
            File.WriteAllText(intent, new JavaScriptSerializer().Serialize(secondReview.Review));
            string releaseMarker = Path.ChangeExtension(secondReview.BackupPath, ".released");
            File.WriteAllBytes(releaseMarker, new byte[] { 2 });
            var blockedRelease = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(blockedRelease.State == "MarkerUnavailable" && !blockedRelease.CanReviewRelease && File.Exists(secondReview.BackupPath) &&
                File.ReadAllBytes(releaseMarker).SequenceEqual(new byte[] { 2 }), "wrong-byte release marker preserves the retained backup");
            File.WriteAllBytes(releaseMarker, new byte[0]);
            secondReview = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(secondReview.State == "ReleasePending" && secondReview.CanReviewRelease && !secondReview.CanReleaseBackup && File.Exists(secondReview.BackupPath),
                "interrupted intent retains archive and requires review");
            secondReview = StorageCleanup.ReviewRestoredBackup(scope, secondReview);
            var released = StorageCleanup.ReleaseRestoredBackup(scope, secondReview);
            Check(released.State == "Released" && released.ArchiveReleasedBytes == secondReview.BackupBytes &&
                !released.ArchivePresent && !released.CanRestore && !released.CanReleaseBackup &&
                !File.Exists(secondReview.BackupPath) && File.ReadAllText(sibling) == new string('x', 16384) && File.ReadAllBytes(releaseMarker).SequenceEqual(new byte[] { 1 }),
                "explicit release removes only the verified redundant archive: " + released.Message);
            Check(File.Exists(Path.ChangeExtension(secondReview.BackupPath, ".json")) &&
                File.Exists(Path.ChangeExtension(secondReview.BackupPath, ".restored")) &&
                File.Exists(intent), "release preserves journal and restoration evidence");
            var repeated = StorageCleanup.ReleaseRestoredBackup(scope, secondReview);
            Check(repeated.State == "Released" && repeated.ArchiveReleasedBytes == 0, "release is idempotent");
            File.Delete(Path.ChangeExtension(secondReview.BackupPath, ".released"));
            var recoveredRelease = StorageCleanup.History(scope).Single(i => i.Path == sibling);
            Check(recoveredRelease.State == "Released" && recoveredRelease.ArchiveReleasedBytes == 0,
                "release interruption reconciled without claiming freed bytes");
            Check(File.Exists(history.BackupPath), "unrelated unresolved archive retained");
            string third = Path.Combine(shader, "third.bin");
            File.WriteAllText(third, new string('z', 32768));
            Age(third);
            var thirdPreview = StorageCleanup.Preview(scope, CancellationToken.None);
            var thirdRemoved = StorageCleanup.Apply(scope, thirdPreview, thirdPreview.Candidates.Where(c => c.Path == third),
                CancellationToken.None).Items.Single();
            Check(thirdRemoved.State == "Removed", "independent release fixture removed");
            var thirdHistory = StorageCleanup.History(scope).Single(i => i.Path == third);
            var thirdRestored = StorageCleanup.Restore(scope, thirdHistory);
            Check(thirdRestored.State == "Restored", "independent release fixture restored: " + thirdRestored.Message);
            thirdHistory = StorageCleanup.ReviewRestoredBackup(scope, StorageCleanup.History(scope).Single(i => i.Path == third));
            string tornIntent = Path.ChangeExtension(thirdHistory.BackupPath, ".release-intent");
            File.WriteAllBytes(tornIntent, new byte[0]);
            thirdHistory = StorageCleanup.History(scope).Single(i => i.Path == third);
            Check(thirdHistory.State == "ReleasePending" && thirdHistory.CanReviewRelease && new FileInfo(tornIntent).Length == 0,
                "empty ordinary private release intent permits a new explicit archive and original review");
            thirdHistory = StorageCleanup.ReviewRestoredBackup(scope, thirdHistory);
            var thirdReleased = StorageCleanup.ReleaseRestoredBackup(scope, thirdHistory);
            Check(thirdReleased.State == "Released" && thirdReleased.ArchiveReleasedBytes == thirdHistory.BackupBytes &&
                thirdReleased.FreeBytesBefore >= 0 && thirdReleased.FreeBytesAfter >= 0 &&
                new FileInfo(tornIntent).Length > 0 &&
                File.Exists(Path.ChangeExtension(thirdHistory.BackupPath, ".released")), "torn private release intent safely republished with measured release bytes");
            File.WriteAllText(thirdHistory.BackupPath, "unexpected external replacement");
            Check(StorageCleanup.History(scope).Single(i => i.Path == third).State == "BackupUnavailable" &&
                File.Exists(thirdHistory.BackupPath), "new archive at a released path is not released");
            Directory.CreateDirectory(thumbnailNested);
            string thumbnail = Path.Combine(thumbnails, "thumbcache_256.db"),
                caseThumbnail = Path.Combine(thumbnails, "THUMBCACHE_96.DB"),
                nestedThumbnail = Path.Combine(thumbnailNested, "thumbcache_128.db"),
                icon = Path.Combine(thumbnails, "iconcache_256.db"),
                backupThumbnail = Path.Combine(thumbnails, "thumbcache_256.db.bak"),
                recentThumbnail = Path.Combine(thumbnails, "thumbcache_512.db"),
                systemThumbnail = Path.Combine(thumbnails, "thumbcache_system.db"),
                lockedThumbnail = Path.Combine(thumbnails, "thumbcache_locked.db");
            var thumbnailFiles = new[] { thumbnail, caseThumbnail, nestedThumbnail, icon, backupThumbnail, recentThumbnail,
                systemThumbnail, lockedThumbnail };
            foreach (string path in thumbnailFiles)
            {
                File.WriteAllText(path, new string('t', 16384));
                if (path != recentThumbnail) Age(path);
            }
            File.SetAttributes(systemThumbnail, FileAttributes.System);
            StorageCleanupPreview thumbnailPreview;
            using (var locked = new FileStream(lockedThumbnail, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                thumbnailPreview = StorageCleanup.Preview(scope, CancellationToken.None);
                var thumbRows = thumbnailPreview.Candidates.Where(c => c.Category == "Thumbnail").Select(c => c.Path).ToArray();
                Check(thumbRows.Length == 2 && thumbRows.Contains(thumbnail) && thumbRows.Contains(caseThumbnail),
                    "thumbnail allowlist is direct matching old regular unlocked databases only");
            }
            var thumbnailCleanup = StorageCleanup.Apply(scope, thumbnailPreview,
                thumbnailPreview.Candidates.Where(c => c.Category == "Thumbnail" && c.Path == thumbnail),
                CancellationToken.None).Items.Single();
            Check(thumbnailCleanup.State == "Removed" && !File.Exists(thumbnail) &&
                thumbnailFiles.Where(p => p != thumbnail).All(File.Exists), "only reviewed thumbnail database removed");
            var thumbnailHistory = StorageCleanup.History(scope).Single(i => i.Path == thumbnail);
            Check(thumbnailHistory.Category == "Thumbnail" && thumbnailHistory.CanRestore &&
                StorageCleanup.Restore(scope, thumbnailHistory).State == "Restored" &&
                File.ReadAllText(thumbnail) == new string('t', 16384) &&
                File.GetLastWriteTimeUtc(thumbnail).ToFileTimeUtc() == thumbnailHistory.Identity.Modified,
                "selected thumbnail database restored with original content and metadata");
            Check(File.ReadAllText(sentinel) == new string('s', 16384), "outside reparse target remains intact");
            string historyRoot = thumbnailPreview.BackupDirectory;
            var reviewCandidate = StorageCleanup.History(scope).Single(i => i.Path == thumbnail);
            var beforeReview = Directory.GetFiles(historyRoot).OrderBy(p => p).Select(path =>
                new { Path = path, Bytes = File.ReadAllBytes(path) }).ToArray();
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Check(Cancelled(() => StorageCleanup.ReviewRestoredBackup(scope, reviewCandidate, cancel.Token)),
                    "pre-cancelled restoration review performs no verification writes");
            }
            CancelWhileProcessLockHeld(token => Cancelled(() => StorageCleanup.ReviewRestoredBackup(scope, reviewCandidate, token)),
                "restoration review cancellation interrupts process-lock wait");
            var mutationGate = typeof(StorageCleanup).GetField("MutationLock",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            lock (mutationGate)
                CancelWhileProcessLockHeld(token => Cancelled(() => StorageCleanup.ReviewRestoredBackup(scope, reviewCandidate, token)),
                    "restoration review cancellation interrupts in-process mutation-lock wait");
            Check(Directory.GetFiles(historyRoot).OrderBy(p => p).SequenceEqual(beforeReview.Select(p => p.Path)) &&
                beforeReview.All(p => File.ReadAllBytes(p.Path).SequenceEqual(p.Bytes)) &&
                File.ReadAllText(thumbnail) == new string('t', 16384) &&
                !File.Exists(Path.ChangeExtension(reviewCandidate.BackupPath, ".release-intent")),
                "cancelled restoration reviews preserve original and every backup artifact");
            Check(StorageCleanup.ReviewRestoredBackup(scope, reviewCandidate, CancellationToken.None).CanReleaseBackup,
                "cancellable review succeeds normally and previous waits release locks");
            string withArchiveId = Guid.NewGuid().ToString("N"), withoutArchiveId = Guid.NewGuid().ToString("N"),
                lockedJournalId = Guid.NewGuid().ToString("N"), orphanId = Guid.NewGuid().ToString("N");
            string corruptJournal = Path.Combine(historyRoot, withArchiveId + ".json");
            string invalidArchive = Path.Combine(historyRoot, withArchiveId + ".gz");
            string missingArchiveJournal = Path.Combine(historyRoot, withoutArchiveId + ".json");
            string lockedJournal = Path.Combine(historyRoot, lockedJournalId + ".json");
            string orphan = Path.Combine(historyRoot, orphanId + ".gz");
            File.WriteAllText(corruptJournal, "{invalid json " + sentinel);
            File.WriteAllBytes(invalidArchive, new byte[] { 15, 25, 35 });
            // This otherwise plausible journal points outside the allowlist.
            // The unavailable record must never expose the supplied path.
            var untrusted = new StorageCleanupHistoryItem { ItemId = withoutArchiveId, SessionId = thumbnailHistory.SessionId,
                Path = sentinel, BackupPath = sentinel, Category = "Thumbnail", State = "BackupReady",
                Hash = thumbnailHistory.Hash, BackupHash = thumbnailHistory.BackupHash, SizeBytes = thumbnailHistory.SizeBytes,
                BackupBytes = thumbnailHistory.BackupBytes, Identity = thumbnailHistory.Identity, Message = sentinel };
            File.WriteAllText(missingArchiveJournal, new JavaScriptSerializer().Serialize(untrusted));
            File.WriteAllText(lockedJournal, "journal held exclusively");
            File.WriteAllBytes(orphan, new byte[] { 1, 2, 3, 4 });
            StorageCleanupHistoryItem[] damagedHistory;
            using (var locked = new FileStream(lockedJournal, FileMode.Open, FileAccess.Read, FileShare.None))
                damagedHistory = StorageCleanup.History(scope, CancellationToken.None);
            var corruptRow = damagedHistory.Single(i => i.ItemId == withArchiveId);
            Check(corruptRow.State == "Uncertain" && corruptRow.ArchivePresent && corruptRow.BackupBytes == 3 &&
                corruptRow.Path == corruptJournal && corruptRow.BackupPath == invalidArchive && NoRecoveryActions(corruptRow),
                "corrupt known journal remains visible without duplicate orphan or recovery actions");
            var missing = damagedHistory.Single(i => i.ItemId == withoutArchiveId);
            Check(missing.State == "BackupUnavailable" && !missing.ArchivePresent &&
                missing.Path == missingArchiveJournal && missing.BackupPath == Path.Combine(historyRoot, withoutArchiveId + ".gz") &&
                missing.Message.IndexOf(sentinel, StringComparison.OrdinalIgnoreCase) < 0 && NoRecoveryActions(missing),
                "invalid journal without archive exposes only private backup paths");
            var unreadable = damagedHistory.Single(i => i.ItemId == lockedJournalId);
            Check(unreadable.State == "BackupUnavailable" && !unreadable.ArchivePresent &&
                unreadable.Path == lockedJournal && NoRecoveryActions(unreadable), "unreadable locked journal remains visible and unavailable");
            var orphanRow = damagedHistory.Single(i => i.ItemId == orphanId);
            Check(orphanRow.State == "Uncertain" && orphanRow.ArchivePresent && orphanRow.Path == orphan &&
                NoRecoveryActions(orphanRow), "archive without journal remains visible without recovery actions");
            TestHistoryCancellation(scope, historyRoot);
            TestArchiveVerification(scope, historyRoot);
            TestRestoreCancellation(scope, historyRoot);
            TestBatchVerification(scope, historyRoot);
            TestMinimumAge(scope, historyRoot);
            TestCategorySummaries(scope);
            TestCrashDumps(scope);
            TestPersistentExclusions(scope);
            TestExternalDestination(scope, historyRoot);
            TestRecordPublicationAndMissingParent(scope, historyRoot);
            TestPinnedRestoreDirectory(scope);
            TestPinnedArchiveDirectory(scope);
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                try { StorageCleanup.Preview(scope, cancel.Token); throw new InvalidOperationException("Cancelled preview returned."); }
                catch (OperationCanceledException) { Check(true, "preview cancellation"); }
                var cancelled = StorageCleanup.Apply(scope, preview, preview.Candidates, cancel.Token);
                Check(cancelled.IsCancelled && cancelled.Items.Length == 0, "apply cancellation");
            }
        }
        finally
        {
            // Every location belongs to this unique fixture. Remove the reparse links
            // themselves before enumerating and deleting the ordinary fixture files.
            if (directoryLinkCreated) Directory.Delete(directoryLink, false);
            if (fileLinkCreated) File.Delete(fileLink);
            foreach (string directory in new[] { temp, shader, thumbnailNested, thumbnails, outside,
                Path.Combine(scope, "WindowsSetupManager", "CleanupBackups") })
                if (Directory.Exists(directory))
                {
                    foreach (string file in Directory.EnumerateFiles(directory))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                        File.Delete(file);
                    }
                    Directory.Delete(directory);
                }
            string windows = Path.Combine(scope, "Microsoft", "Windows");
            string microsoft = Path.Combine(scope, "Microsoft");
            if (Directory.Exists(windows)) Directory.Delete(windows);
            if (Directory.Exists(microsoft)) Directory.Delete(microsoft);
            string app = Path.Combine(scope, "WindowsSetupManager");
            if (Directory.Exists(app)) Directory.Delete(app);
            File.Delete(link);
            File.Delete(protectedPath);
            Directory.Delete(scope);
        }
    }
}
