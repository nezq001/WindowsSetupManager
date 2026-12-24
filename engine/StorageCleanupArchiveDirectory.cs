using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    public static partial class StorageCleanup
    {
        internal sealed class CleanupArchiveDirectory : IDisposable
        {
            private readonly string directory;
            private readonly FileSystemCheckSnapshot volume;
            private readonly CleanupDestinationAccess access;
            private readonly DirectoryGuard ancestors;
            private readonly SafeFileHandle root;
            private readonly NativeInfo identity;

            internal CleanupArchiveDirectory(string directory, FileSystemCheckSnapshot volume = null, CleanupDestinationAccess access = null)
            {
                this.directory = directory;
                this.volume = volume;
                this.access = access;
                VerifyMapping();
                ancestors = new DirectoryGuard(directory);
                try
                {
                    root = OpenRoot();
                    identity = Info(root);
                    Verify();
                }
                catch { Dispose(); throw; }
            }

            internal SafeFileHandle Create(string path)
            {
                if (!String.Equals(Path.GetDirectoryName(path), directory, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The backup archive is outside the verified private directory.");
                Verify();
                return CreateRelativeFile(root, Path.GetFileName(path), true);
            }

            internal void Verify()
            {
                VerifyMapping();
                VerifyRoot(root);
                using (var current = OpenRoot()) VerifyRoot(current);
                VerifyMapping();
            }

            private void VerifyRoot(SafeFileHandle handle)
            {
                VerifyRecordDirectory(handle, directory, identity);
                if (volume != null) access.VerifyVolume(handle, volume, directory);
            }

            private void VerifyMapping()
            {
                if (volume != null && !volume.Matches(access.ReadVolume(volume.Root)))
                    throw new IOException("Backup volume mapping changed.");
            }

            private SafeFileHandle OpenRoot()
            {
                string path = volume == null ? directory : access.NativePath(volume, directory);
                return OpenNative(path, Attributes | 0x20 | 0x20000, ShareRead | ShareWrite, OpenExisting, OpenReparse | BackupSemantics);
            }

            public void Dispose()
            {
                if (root != null) root.Dispose();
                ancestors.Dispose();
            }
        }
    }
}
