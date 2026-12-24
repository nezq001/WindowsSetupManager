using System;
using System.Collections.Generic;
using System.Threading;

namespace Wsm
{
    public enum StorageCleanupBatchVerificationState
    {
        Unavailable,
        Failed,
        Cancelled,
        RawAndPayloadVerified,
        PayloadOnlyVerified
    }

    public sealed class StorageCleanupBatchVerificationItem
    {
        public string ItemId { get; internal set; }
        public string Path { get; internal set; }
        public StorageCleanupBatchVerificationState State { get; internal set; }
        public string Message { get; internal set; }
        public DateTime? VerifiedUtc { get; internal set; }
        public StorageCleanupHistoryItem HistoryItem { get; internal set; }
    }

    public sealed class StorageCleanupBatchVerificationProgress
    {
        public int SelectedCount { get; internal set; }
        public int CompletedCount { get; internal set; }
        public StorageCleanupBatchVerificationItem Item { get; internal set; }
    }

    public sealed class StorageCleanupBatchVerificationResult
    {
        private StorageCleanupBatchVerificationItem[] items = new StorageCleanupBatchVerificationItem[0];
        public string SessionId { get; internal set; }
        public StorageCleanupBatchVerificationItem[] Items
        {
            get { return (StorageCleanupBatchVerificationItem[])items.Clone(); }
            internal set { items = (StorageCleanupBatchVerificationItem[])value.Clone(); }
        }
        public int SelectedCount { get; internal set; }
        public int CompletedCount { get; internal set; }
        public bool IsCancelled { get; internal set; }
        public bool ProgressUnavailable { get; internal set; }
    }

    public static partial class StorageCleanup
    {
        private const int MaxBatchVerificationItems = 2000;

        public static StorageCleanupBatchVerificationResult VerifyBackupBatch(IEnumerable<StorageCleanupHistoryItem> reviewed,
            CancellationToken cancel)
        { return VerifyBackupBatch(reviewed, cancel, null); }

        public static StorageCleanupBatchVerificationResult VerifyBackupBatch(IEnumerable<StorageCleanupHistoryItem> reviewed,
            CancellationToken cancel, IProgress<StorageCleanupBatchVerificationProgress> progress)
        { return VerifyBackupBatch(LocalDirectory, reviewed, cancel, progress); }

        internal static StorageCleanupBatchVerificationResult VerifyBackupBatch(string scope,
            IEnumerable<StorageCleanupHistoryItem> reviewed, CancellationToken cancel,
            IProgress<StorageCleanupBatchVerificationProgress> progress)
        {
            var selection = FreezeBatchSelection(reviewed);
            var result = new StorageCleanupBatchVerificationResult { SessionId = selection[0].SessionId,
                SelectedCount = selection.Count };
            var outcomes = new List<StorageCleanupBatchVerificationItem>(selection.Count);
            bool observerCancelled = false;
            foreach (var expected in selection)
            {
                if (cancel.IsCancellationRequested || observerCancelled) break;
                StorageCleanupBatchVerificationItem outcome;
                try
                {
                    // VerifyBackup resolves the journal and archive independently;
                    // the frozen DTO is reviewed identity, never a path to open.
                    var fresh = VerifyBackup(scope, expected, cancel);
                    outcome = ClassifyBatchVerification(expected, fresh);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception error)
                {
                    if (cancel.IsCancellationRequested) break;
                    outcome = new StorageCleanupBatchVerificationItem { ItemId = expected.ItemId, Path = expected.Path,
                        State = StorageCleanupBatchVerificationState.Failed, Message = OperationError(error) };
                }
                outcomes.Add(outcome);
                if (progress != null)
                {
                    try
                    {
                        progress.Report(new StorageCleanupBatchVerificationProgress { SelectedCount = selection.Count,
                            CompletedCount = outcomes.Count, Item = outcome });
                    }
                    catch (OperationCanceledException)
                    {
                        observerCancelled = true;
                    }
                    catch (Exception)
                    {
                        // The progress observer must not discard completed
                        // integrity evidence or prevent the requested checks.
                        result.ProgressUnavailable = true;
                        progress = null;
                    }
                }
            }
            result.CompletedCount = outcomes.Count;
            result.IsCancelled = result.CompletedCount != selection.Count;
            // Cancellation produces only placeholders, never further journal or
            // archive reads, preserving the original review order and all results.
            for (int i = outcomes.Count; i < selection.Count; i++)
            {
                var expected = selection[i];
                outcomes.Add(new StorageCleanupBatchVerificationItem { ItemId = expected.ItemId, Path = expected.Path,
                    State = StorageCleanupBatchVerificationState.Cancelled, Message = "Verification was cancelled before completion." });
            }
            result.Items = outcomes.ToArray();
            return result;
        }

        private static List<StorageCleanupHistoryItem> FreezeBatchSelection(IEnumerable<StorageCleanupHistoryItem> reviewed)
        {
            if (reviewed == null) throw new ArgumentNullException("reviewed");
            var selection = new List<StorageCleanupHistoryItem>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string session = null;
            foreach (var item in reviewed)
            {
                if (selection.Count >= MaxBatchVerificationItems)
                    throw new ArgumentException("A verification batch can contain at most 2,000 reviewed archives.", "reviewed");
                if (item == null)
                    throw new ArgumentException("Each reviewed backup must have a valid journal item and session identifier.", "reviewed");
                var expected = CopyBatchReviewedIdentity(item);
                if (!ValidId(expected.ItemId) || !ValidId(expected.SessionId))
                    throw new ArgumentException("Each reviewed backup must have a valid journal item and session identifier.", "reviewed");
                if (session == null) session = expected.SessionId;
                if (!String.Equals(session, expected.SessionId, StringComparison.OrdinalIgnoreCase) || !ids.Add(expected.ItemId))
                    throw new ArgumentException("Select unique backups from the same journal session.", "reviewed");
                selection.Add(expected);
            }
            if (selection.Count == 0) throw new ArgumentException("Select at least one reviewed backup.", "reviewed");
            return selection;
        }

        private static StorageCleanupHistoryItem CopyBatchReviewedIdentity(StorageCleanupHistoryItem item)
        {
            // Only the immutable values used by ReviewedJournalIdentityMatches
            // are copied. No prior success flags, native paths, release evidence
            // or provider handles are accepted from the review objects.
            var original = item.Identity;
            return new StorageCleanupHistoryItem { SessionId = item.SessionId, ItemId = item.ItemId,
                Path = item.Path, Category = item.Category, BackupPath = item.BackupPath,
                ArchiveVolumeId = item.ArchiveVolumeId, ArchiveVolumeSerial = item.ArchiveVolumeSerial,
                SourceVolumeId = item.SourceVolumeId,
                Hash = item.Hash, BackupHash = item.BackupHash, SizeBytes = item.SizeBytes, BackupBytes = item.BackupBytes,
                Identity = original == null ? null : new CleanupFileIdentity {
                    Volume = original.Volume, Index = original.Index, Size = original.Size, Created = original.Created,
                    Modified = original.Modified, Attributes = original.Attributes, SecurityDescriptor = original.SecurityDescriptor
                } };
        }

        private static StorageCleanupBatchVerificationItem ClassifyBatchVerification(StorageCleanupHistoryItem reviewed,
            StorageCleanupHistoryItem fresh)
        {
            var outcome = new StorageCleanupBatchVerificationItem { ItemId = reviewed.ItemId, Path = reviewed.Path, HistoryItem = fresh };
            if (fresh.ArchiveVerified)
            {
                outcome.State = fresh.RawArchiveHashVerified ? StorageCleanupBatchVerificationState.RawAndPayloadVerified :
                    StorageCleanupBatchVerificationState.PayloadOnlyVerified;
                outcome.VerifiedUtc = fresh.VerifiedUtc;
                outcome.Message = fresh.RawArchiveHashVerified ? "Compressed and decompressed hashes verified." :
                    "Decompressed payload verified. No stored compressed hash.";
            }
            else
            {
                bool unavailable = fresh.ArchiveVolumeUnavailable || !fresh.ArchivePresent || fresh.Identity == null ||
                    fresh.State == "Released";
                outcome.State = unavailable ? StorageCleanupBatchVerificationState.Unavailable : StorageCleanupBatchVerificationState.Failed;
                outcome.Message = unavailable ? "The reviewed archive or journal is unavailable." :
                    "The retained archive could not be verified.";
            }
            if (!String.IsNullOrEmpty(fresh.Message)) outcome.Message += " " + fresh.Message;
            return outcome;
        }
    }
}
