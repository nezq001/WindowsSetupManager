using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public sealed class StorageCleanupExclusion
    {
        public string Id { get; internal set; }
        public string Category { get; internal set; }
        public string Path { get; internal set; }
        public string RecordPath { get; internal set; }
        public string State { get; internal set; }
        public string Message { get; internal set; }
        public DateTime AddedUtc { get; internal set; }
        public bool CanRemove { get; internal set; }
        internal CleanupFileIdentity RecordIdentity;
        internal string RecordHash;
    }

    public sealed class StorageCleanupExclusionSnapshot
    {
        private StorageCleanupExclusion[] records = new StorageCleanupExclusion[0];
        public StorageCleanupExclusion[] Records
        {
            get { return (StorageCleanupExclusion[])records.Clone(); }
            internal set { records = value == null ? new StorageCleanupExclusion[0] : (StorageCleanupExclusion[])value.Clone(); }
        }
        public bool IsAvailable { get; internal set; }
        public string Message { get; internal set; }
        public string Revision { get; internal set; }
    }

    internal sealed class StorageCleanupExclusionRecord
    {
        public string Id { get; set; }
        public string Category { get; set; }
        public string RelativePath { get; set; }
        public DateTime AddedUtc { get; set; }
    }

    public static partial class StorageCleanup
    {
        private const int MaxExclusionRecords = 2000, MaxExclusionBytes = 16 * 1024, MaxExclusionPath = 1024;
        internal static readonly string EmptyExclusionRevision = ExclusionHash(new byte[0]);

        public static StorageCleanupExclusionSnapshot Exclusions()
        { return Exclusions(CancellationToken.None); }

        public static StorageCleanupExclusionSnapshot Exclusions(CancellationToken cancel)
        { return Exclusions(LocalDirectory, cancel); }

        public static StorageCleanupExclusion Exclude(StorageCleanupPreview preview, StorageCleanupCandidate reviewed)
        { RequireNormalUser(); return Exclude(LocalDirectory, preview, reviewed); }

        public static void RemoveExclusion(StorageCleanupExclusion reviewed)
        { RequireNormalUser(); RemoveExclusion(LocalDirectory, reviewed); }

        internal static StorageCleanupExclusionSnapshot Exclusions(string scope, CancellationToken cancel,
            int limit = MaxExclusionRecords)
        {
            if (limit <= 0 || limit > MaxExclusionRecords) throw new ArgumentOutOfRangeException("limit");
            cancel.ThrowIfCancellationRequested();
            try
            {
                using (var mutation = new MutationGuard(cancel))
                using (var process = new ProcessGuard(cancel))
                {
                    cancel.ThrowIfCancellationRequested();
                    return ReadExclusions(scope, cancel, limit);
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                cancel.ThrowIfCancellationRequested();
                return new StorageCleanupExclusionSnapshot { IsAvailable = false,
                    Message = "Cleanup exclusions are temporarily unavailable." };
            }
        }

        private static bool ExclusionDirectoryExists(string scope)
        {
            using (var local = new DirectoryGuard(scope))
            {
                string app = Path.Combine(scope, "WindowsSetupManager");
                if (!OrdinaryDirectoryExists(app)) return false;
                using (var parent = new DirectoryGuard(app))
                    return OrdinaryDirectoryExists(BackupRoot(scope));
            }
        }

        private static bool OrdinaryDirectoryExists(string path)
        {
            try
            {
                var flags = File.GetAttributes(path);
                if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("Exclusion directory is redirected or invalid.");
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static StorageCleanupExclusionSnapshot ReadExclusions(string scope, CancellationToken cancel,
            int limit = MaxExclusionRecords)
        {
            var rows = new List<StorageCleanupExclusion>();
            string problem = null;
            try
            {
                cancel.ThrowIfCancellationRequested();
                if (!ExclusionDirectoryExists(scope))
                {
                    cancel.ThrowIfCancellationRequested();
                    return new StorageCleanupExclusionSnapshot { IsAvailable = true, Revision = EmptyExclusionRevision };
                }
                string root = BackupRoot(scope);
                using (var guard = new DirectoryGuard(root))
                {
                    VerifyPrivateBackup(scope);
                    cancel.ThrowIfCancellationRequested();
                    foreach (string path in Directory.EnumerateFileSystemEntries(root, "*.exclude"))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (!String.Equals(Path.GetExtension(path), ".exclude", StringComparison.OrdinalIgnoreCase)) continue;
                        if (rows.Count >= limit)
                        {
                            problem = "Exclusion record limit exceeded. Remove reviewed records before cleanup.";
                            break;
                        }
                        rows.Add(ReadExclusion(scope, path, cancel));
                    }
                }
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                problem = "The private exclusion directory could not be verified or read.";
            }
            cancel.ThrowIfCancellationRequested();

            // Case-insensitive exact path matching is deliberately conservative:
            // case-only aliases in a case-sensitive directory may be protected together.
            var duplicatePaths = rows.Where(r => r.State == "Active").GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).SelectMany(g => g).ToArray();
            foreach (var row in duplicatePaths) MarkExclusionUnavailable(row, "Duplicate exact-path exclusion record.");
            var duplicateIds = rows.Where(r => ValidId(r.Id)).GroupBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).SelectMany(g => g).ToArray();
            foreach (var row in duplicateIds) MarkExclusionUnavailable(row, "Duplicate exclusion record identifier.");
            if (rows.Any(r => r.State != "Active") && problem == null)
                problem = "One or more exclusion records could not be verified. Cleanup is unavailable until they are resolved.";
            cancel.ThrowIfCancellationRequested();
            string revision = problem == null ? ExclusionRevision(rows) : null;
            cancel.ThrowIfCancellationRequested();
            return new StorageCleanupExclusionSnapshot { Records = rows.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
                IsAvailable = problem == null, Message = problem, Revision = revision };
        }

        private static StorageCleanupExclusion ReadExclusion(string scope, string path, CancellationToken cancel)
        {
            string id = Path.GetFileNameWithoutExtension(path);
            var row = new StorageCleanupExclusion { Id = ValidId(id) ? id : null, RecordPath = path };
            MarkExclusionUnavailable(row, "Exclusion record name is invalid.");
            if (!ValidId(id)) return row;
            try
            {
                cancel.ThrowIfCancellationRequested();
                using (var handle = OpenOrdinary(path, Read, ShareRead))
                using (var stream = new FileStream(handle, FileAccess.Read))
                    return ObserveExclusion(scope, path, handle, stream, cancel);
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                cancel.ThrowIfCancellationRequested();
                MarkExclusionUnavailable(row, ExclusionDiagnostic("Exclusion record could not be opened", e));
                return row;
            }
        }

        private static StorageCleanupExclusion ObserveExclusion(string scope, string path, SafeFileHandle handle,
            FileStream stream, CancellationToken cancel)
        {
            var row = new StorageCleanupExclusion { Id = Path.GetFileNameWithoutExtension(path), RecordPath = path };
            string stage = "Exclusion record identity could not be verified";
            try
            {
                cancel.ThrowIfCancellationRequested();
                var identity = Inspect(handle, path);
                stage = "Exclusion record permissions are not private";
                identity.SecurityDescriptor = ExplicitPrivateFileSecurity(stream);
                if (identity.Size < 0 || identity.Size > MaxExclusionBytes)
                {
                    MarkExclusionUnavailable(row, "Exclusion record exceeds the verification size limit.");
                    return row;
                }
                stage = "Exclusion record could not be read";
                byte[] bytes = ReadExclusionBytes(stream, (int)identity.Size, cancel);
                stage = "Exclusion record changed during verification";
                if (!identity.Matches(Inspect(handle, path)) || ExplicitPrivateFileSecurity(stream) != identity.SecurityDescriptor)
                    throw new IOException("Exclusion record changed.");
                row.RecordIdentity = identity;
                row.RecordHash = ExclusionHash(bytes);
                row.AddedUtc = DateTime.FromFileTimeUtc(identity.Created);
                // A malformed but bounded, ordinary owned record can be
                // explicitly removed after the exact bytes are reviewed again.
                row.CanRemove = true;
                try
                {
                    var record = new JavaScriptSerializer().Deserialize<StorageCleanupExclusionRecord>(new UTF8Encoding(false, true).GetString(bytes));
                    if (record == null || !ValidId(record.Id) || !String.Equals(record.Id, row.Id, StringComparison.OrdinalIgnoreCase) ||
                        record.AddedUtc.Kind != DateTimeKind.Utc || record.AddedUtc < DateTime.FromFileTimeUtc(0))
                        throw new IOException("Invalid exclusion record.");
                    // Existing records are emitted by the same canonical writer.
                    // Exact bytes reject duplicate/unknown properties and
                    // silently coerced types instead of accepting last-value wins.
                    byte[] canonical = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(record));
                    if (!bytes.SequenceEqual(canonical))
                        throw new IOException("Exclusion record does not match its canonical stored format.");
                    row.Path = ResolveExclusionPath(scope, record.Category, record.RelativePath);
                    row.Category = record.Category;
                    row.AddedUtc = record.AddedUtc;
                    row.State = "Active";
                }
                catch (Exception e)
                {
                    if (!JournalReadFailure(e)) throw;
                    MarkExclusionUnavailable(row, "Exclusion record content is malformed or outside the exact-file allowlist.");
                }
                cancel.ThrowIfCancellationRequested();
                return row;
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                cancel.ThrowIfCancellationRequested();
                row.CanRemove = false;
                row.RecordIdentity = null;
                row.RecordHash = null;
                MarkExclusionUnavailable(row, ExclusionDiagnostic(stage, e));
                return row;
            }
        }

        private static byte[] ReadExclusionBytes(FileStream stream, int length, CancellationToken cancel)
        {
            var bytes = new byte[length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                cancel.ThrowIfCancellationRequested();
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0) throw new IOException("Exclusion record ended early.");
                offset += count;
            }
            cancel.ThrowIfCancellationRequested();
            if (stream.ReadByte() != -1) throw new IOException("Exclusion record size changed.");
            cancel.ThrowIfCancellationRequested();
            return bytes;
        }

        private static string ResolveExclusionPath(string scope, string category, string relativePath)
        {
            if (String.IsNullOrEmpty(relativePath) || relativePath.Length > MaxExclusionPath ||
                Path.IsPathRooted(relativePath) || relativePath.IndexOf('/') >= 0 ||
                relativePath.IndexOf(':') >= 0)
                throw new IOException("Invalid exclusion relative path.");
            foreach (string part in relativePath.Split('\\'))
                if (String.IsNullOrWhiteSpace(part) || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new IOException("Invalid exclusion path component.");
            string path = Path.Combine(CategoryRoot(scope, category), relativePath);
            EnsureAllowed(scope, path, category);
            return path;
        }

        private static string ExclusionDiagnostic(string stage, Exception error)
        {
            var native = error as Win32Exception;
            return stage + (native == null ? "." : " (Win32 " + native.NativeErrorCode + ").");
        }

        private static void MarkExclusionUnavailable(StorageCleanupExclusion row, string reason)
        {
            row.Category = "Unknown";
            row.Path = row.RecordPath;
            row.State = "Unavailable";
            row.Message = reason;
        }

        private static string ExclusionHash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static string ExclusionRevision(IEnumerable<StorageCleanupExclusion> rows)
        {
            var text = new StringBuilder();
            foreach (var row in rows.OrderBy(r => r.Id, StringComparer.Ordinal))
            {
                var identity = row.RecordIdentity;
                text.Append(row.Id).Append('|').Append(row.RecordHash).Append('|')
                    .Append(identity.Volume.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(identity.Index.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(identity.Created.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(identity.Modified.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(identity.Attributes.ToString(CultureInfo.InvariantCulture)).Append('|')
                    .Append(identity.SecurityDescriptor).Append('\n');
            }
            return ExclusionHash(Encoding.UTF8.GetBytes(text.ToString()));
        }

        private static HashSet<string> ExcludedPaths(StorageCleanupExclusionSnapshot snapshot)
        {
            return new HashSet<string>(snapshot.Records.Where(r => r.State == "Active").Select(r => r.Path), StringComparer.OrdinalIgnoreCase);
        }

        private static void RequireAvailableExclusions(StorageCleanupExclusionSnapshot snapshot)
        {
            if (!snapshot.IsAvailable || !ValidHash(snapshot.Revision))
                throw new InvalidOperationException(snapshot.Message ?? "Cleanup exclusions could not be verified.");
        }

        internal static StorageCleanupExclusion Exclude(string scope, StorageCleanupPreview preview, StorageCleanupCandidate reviewed)
        {
            if (preview == null || reviewed == null || preview.Scope != scope || !preview.Candidates.Contains(reviewed) ||
                !preview.Categories.Contains(reviewed.Category, StringComparer.Ordinal) || reviewed.Identity == null || !ValidHash(reviewed.Hash))
                throw new InvalidOperationException("The reviewed cleanup candidate is unavailable. Refresh the preview.");
            EnsureAllowed(scope, reviewed.Path, reviewed.Category);
            string categoryRoot = CategoryRoot(scope, reviewed.Category) + Path.DirectorySeparatorChar;
            string relativePath = reviewed.Path.Substring(categoryRoot.Length);
            string path = ResolveExclusionPath(scope, reviewed.Category, relativePath);
            using (var mutation = new MutationGuard(CancellationToken.None))
            using (var process = new ProcessGuard())
            {
                var current = ReadExclusions(scope, CancellationToken.None);
                RequireAvailableExclusions(current);
                if (!String.Equals(preview.ExclusionRevision, current.Revision, StringComparison.Ordinal))
                    throw new InvalidOperationException("Cleanup exclusions changed. Refresh the preview.");
                var existing = current.Records.SingleOrDefault(r => String.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
                if (existing != null) return existing;
                if (current.Records.Length >= MaxExclusionRecords) throw new InvalidOperationException("Exclusion record limit reached.");
                EnsureBackupRoot(scope);
                using (var guard = new DirectoryGuard(BackupRoot(scope)))
                {
                    VerifyPrivateBackup(scope);
                    var fresh = ReadExclusions(scope, CancellationToken.None);
                    RequireAvailableExclusions(fresh);
                    if (!String.Equals(current.Revision, fresh.Revision, StringComparison.Ordinal))
                        throw new InvalidOperationException("Cleanup exclusions changed. Refresh the preview.");
                    var record = new StorageCleanupExclusionRecord { Id = Guid.NewGuid().ToString("N"),
                        Category = reviewed.Category, RelativePath = relativePath, AddedUtc = DateTime.UtcNow };
                    string recordPath = Path.Combine(BackupRoot(scope), record.Id + ".exclude");
                    using (var file = WritePrivateRecord(recordPath, record, true)) { }
                    var added = ReadExclusion(scope, recordPath, CancellationToken.None);
                    if (added.State != "Active") throw new IOException("New exclusion record could not be verified.");
                    return added;
                }
            }
        }

        internal static void RemoveExclusion(string scope, StorageCleanupExclusion reviewed)
        {
            if (reviewed == null || !reviewed.CanRemove || !ValidId(reviewed.Id) || reviewed.RecordIdentity == null ||
                !ValidHash(reviewed.RecordHash) || String.IsNullOrEmpty(reviewed.RecordPath))
                throw new InvalidOperationException("The reviewed exclusion record is unavailable.");
            string root = BackupRoot(scope);
            string path = reviewed.RecordPath;
            if (!String.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetExtension(path), ".exclude", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileNameWithoutExtension(path), reviewed.Id, StringComparison.Ordinal))
                throw new InvalidOperationException("Invalid reviewed exclusion record path.");
            using (var mutation = new MutationGuard(CancellationToken.None))
            using (var process = new ProcessGuard())
            using (var guard = new DirectoryGuard(root))
            {
                VerifyPrivateBackup(scope);
                using (var handle = OpenOrdinary(path, Read | Delete, 0))
                using (var stream = new FileStream(handle, FileAccess.Read))
                {
                    var current = ObserveExclusion(scope, path, handle, stream, CancellationToken.None);
                    if (!current.CanRemove || !reviewed.RecordIdentity.Matches(current.RecordIdentity) ||
                        reviewed.RecordIdentity.SecurityDescriptor != current.RecordIdentity.SecurityDescriptor ||
                        reviewed.RecordHash != current.RecordHash)
                        throw new InvalidOperationException("The reviewed exclusion record changed. Refresh exclusions.");
                    MarkDelete(handle);
                }
                if (PathPresent(path)) throw new IOException("Exclusion record removal could not be confirmed.");
            }
        }
    }
}
