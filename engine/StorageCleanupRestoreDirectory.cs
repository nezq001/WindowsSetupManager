using System;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public static partial class StorageCleanup
    {
        private static FileSystemCheckSnapshot ReadCleanupSourceVolume(string path)
        {
            var volume = FileSystemCheck.ReadMountedVolumeIdentity(Path.GetPathRoot(path), false);
            if (volume.Kind != DriveType.Fixed) throw new IOException("Cleanup requires a directly mounted fixed source volume.");
            return volume;
        }

        private static FileSystemCheckSnapshot RequireJournalSourceVolume(StorageCleanupHistoryItem item)
        {
            var volume = ReadCleanupSourceVolume(item.Path);
            if (volume.SerialNumber != item.Identity.Volume || (item.SourceVolumeId.HasValue && volume.VolumeId != item.SourceVolumeId.Value))
                throw new IOException("The current volume does not match the original cleanup volume.");
            return volume;
        }

        private static bool ObserveJournalSourceVolume(StorageCleanupHistoryItem item)
        {
            try { RequireJournalSourceVolume(item); return true; }
            catch (Exception error)
            {
                if (!Expected(error)) throw;
                item.State = "SourceVolumeUnavailable";
                item.Message = "The verified original volume is unavailable. The private archive is retained.";
                return false;
            }
        }

        internal sealed class CleanupRestoreDirectory : IDisposable
        {
            private readonly string path;
            private readonly DirectoryGuard ancestors;
            private readonly SafeFileHandle directory;
            private readonly NativeInfo identity;
            private readonly FileSystemCheckSnapshot volume;

            internal CleanupRestoreDirectory(string path, FileSystemCheckSnapshot approvedVolume = null)
            {
                this.path = path;
                ancestors = new DirectoryGuard(path);
                try
                {
                    volume = approvedVolume ?? ReadCleanupSourceVolume(path);
                    directory = OpenDirectory(path);
                    identity = Info(directory);
                    Verify();
                }
                catch { Dispose(); throw; }
            }

            internal SafeFileHandle CreateTemporary(string temporary)
            {
                RequireDirectChild(temporary);
                Verify();
                return CreateRelativeFile(directory, Path.GetFileName(temporary), false);
            }

            internal void Publish(SafeFileHandle source, string temporary, string original, CancellationToken cancel = default(CancellationToken))
            {
                VerifyFile(source, temporary);
                RequireDirectChild(original);
                cancel.ThrowIfCancellationRequested();
                RenameRelativeNoReplace(source, directory, Path.GetFileName(original));
                VerifyFile(source, original);
            }

            internal void VerifyFile(SafeFileHandle file, string filePath)
            {
                RequireDirectChild(filePath);
                Verify();
                VerifyPath(file, filePath);
                VerifyVolumeHandle(file, volume, filePath);
            }

            private void RequireDirectChild(string filePath)
            {
                if (!String.Equals(Path.GetDirectoryName(filePath), path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The recovery path is outside the verified original directory.");
            }

            private void Verify()
            {
                VerifyDirectory(directory);
                using (var live = OpenDirectory(path)) VerifyDirectory(live);
                if (!volume.Matches(FileSystemCheck.ReadMountedVolumeIdentity(volume.Root, false)))
                    throw new IOException("The original volume mapping changed during recovery.");
            }

            private void VerifyDirectory(SafeFileHandle handle)
            {
                var current = Info(handle);
                if ((current.Attributes & (DirectoryAttribute | ReparseAttribute)) != DirectoryAttribute ||
                    current.Volume != identity.Volume || current.IndexHigh != identity.IndexHigh || current.IndexLow != identity.IndexLow)
                    throw new IOException("The original directory identity changed during recovery.");
                VerifyPath(handle, path);
                VerifyVolumeHandle(handle, volume, path);
            }

            private static SafeFileHandle OpenDirectory(string path)
            {
                return OpenNative(path, Attributes | 0x20, ShareRead | ShareWrite, OpenExisting, OpenReparse | BackupSemantics);
            }

            public void Dispose()
            {
                if (directory != null) directory.Dispose();
                ancestors.Dispose();
            }
        }
    }
}
