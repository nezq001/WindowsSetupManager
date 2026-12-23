using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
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
    {
        File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    internal static void Run()
    {
        string scope = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cleanup-fixture-" + Guid.NewGuid().ToString("N"));
        string temp = Path.Combine(scope, "Temp"), shader = Path.Combine(scope, "D3DSCache");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(shader);
        string eligible = Path.Combine(temp, "eligible.bin"), sibling = Path.Combine(shader, "sibling.bin");
        string stale = Path.Combine(temp, "stale.bin"), recent = Path.Combine(temp, "recent.bin");
        string linked = Path.Combine(temp, "hardlinked.bin"), link = Path.Combine(scope, "linked-copy.bin");
        string protectedPath = Path.Combine(scope, "protected.bin");
        string randomPath = Path.Combine(temp, "random.bin"), alternate = Path.Combine(temp, "alternate.bin");
        try
        {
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
            Check(CreateHardLink(link, linked, IntPtr.Zero), "hardlink fixture");
            using(var identity=WindowsIdentity.GetCurrent())
            {
                var permissions=File.GetAccessControl(eligible);
                Check(Object.Equals(identity.Owner,permissions.GetOwner(typeof(SecurityIdentifier))),"fixture uses token default owner");
            }
            var preview = StorageCleanup.Preview(scope, CancellationToken.None);
            Check(preview.Candidates.Length == 4 && preview.TotalBytes == 3 * 16384 + random.Length &&
                !preview.Candidates.Any(c => c.Path == linked || c.Path == recent || c.Path == protectedPath || c.Path == alternate),
                "bounded allowlist and age, hardlink and alternate stream exclusions ("+preview.Candidates.Length+" candidates, "+preview.SkippedCount+" skipped)");
            Check(!Directory.Exists(preview.BackupDirectory), "preview read only");
            File.WriteAllText(stale, "replacement");
            var chosen = preview.Candidates.Where(c => c.Path == eligible || c.Path == stale || c.Path == randomPath).ToArray();
            var result = StorageCleanup.Apply(scope, preview, chosen, CancellationToken.None);
            Check(result.Items.Single(i => i.Path == eligible).State == "Removed",
                "verified deletion: " + result.Items.Single(i => i.Path == eligible).Message);
            Check(result.Items.Single(i => i.Path == stale).State == "Skipped" && File.Exists(stale), "stale candidate refused");
            Check(result.Items.Single(i => i.Path == randomPath).State == "Skipped" &&
                File.ReadAllBytes(randomPath).SequenceEqual(random), "incompressible file retained");
            Check(!File.Exists(eligible) && File.Exists(sibling) && File.Exists(protectedPath) &&
                File.Exists(link) && File.Exists(recent), "only chosen original removed");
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
            File.Delete(eligible);
            Check(!StorageCleanup.History(scope).Single().CanRestore && StorageCleanup.Restore(scope,history).State=="Restored" && !File.Exists(eligible),"finalized rollback cannot recreate an externally deleted file");
            using (var locked = new FileStream(sibling, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var skipped = StorageCleanup.Apply(scope, preview, preview.Candidates.Where(c => c.Path == sibling), CancellationToken.None);
                Check(skipped.Items.Single().State == "Skipped", "busy file refused");
            }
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
            // Every location belongs to this unique fixture, with no links to directories.
            foreach (string directory in new[] { temp, shader, Path.Combine(scope, "WindowsSetupManager", "CleanupBackups") })
                if (Directory.Exists(directory))
                {
                    foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                    Directory.Delete(directory);
                }
            string app = Path.Combine(scope, "WindowsSetupManager");
            if (Directory.Exists(app)) Directory.Delete(app);
            File.Delete(link);
            File.Delete(protectedPath);
            Directory.Delete(scope);
        }
    }
}
