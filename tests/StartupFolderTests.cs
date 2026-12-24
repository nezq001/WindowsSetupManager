using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Wsm;
using Microsoft.Win32.SafeHandles;

internal static class StartupFolderTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CreateSymbolicLink(string path, string target, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputLength,
        IntPtr output, uint outputLength, out uint returned, IntPtr overlapped);

    internal static int SetJunction(string path, string destination)
    {
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + destination), print = Encoding.Unicode.GetBytes(destination);
        byte[] data = new byte[16 + substitute.Length + 2 + print.Length + 2];
        Array.Copy(BitConverter.GetBytes(0xA0000003U), 0, data, 0, 4); // IO_REPARSE_TAG_MOUNT_POINT
        Array.Copy(BitConverter.GetBytes((ushort)(data.Length - 8)), 0, data, 4, 2);
        Array.Copy(BitConverter.GetBytes((ushort)substitute.Length), 0, data, 10, 2);
        Array.Copy(BitConverter.GetBytes((ushort)(substitute.Length + 2)), 0, data, 12, 2);
        Array.Copy(BitConverter.GetBytes((ushort)print.Length), 0, data, 14, 2);
        Array.Copy(substitute, 0, data, 16, substitute.Length);
        Array.Copy(print, 0, data, 16 + substitute.Length + 2, print.Length);
        using (var handle = CreateFile(path, 0x40000000, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        {
            if (handle.IsInvalid) return Marshal.GetLastWin32Error();
            uint returned;
            return DeviceIoControl(handle, 0x000900A4, data, (uint)data.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero) ? 0 : Marshal.GetLastWin32Error();
        }
    }
    internal static void ClearJunction(string path)
    {
        byte[] data = new byte[8];
        Array.Copy(BitConverter.GetBytes(0xA0000003U), 0, data, 0, 4);
        using (var handle = CreateFile(path, 0x40000000, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        {
            if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            uint returned;
            if (!DeviceIoControl(handle, 0x000900AC, data, (uint)data.Length, IntPtr.Zero, 0, out returned, IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }
    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("Startup folder: " + label);
        Console.WriteLine("PASS startup folder: " + label);
    }
    private static string CurrentAcl(string path)
    { return File.GetAccessControl(path).GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Group | AccessControlSections.Access); }
    private static void SimulateReinheritedAcl(string path)
    {
        // Older local NTFS builds preserve the original ACL on rename. Model the hosted behavior:
        // inherited privileged ACEs become explicit while the current parent contributes inherited grants.
        var acl = File.GetAccessControl(path);
        if (!acl.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any())
        {
            foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, AccessControlType.Allow));
            File.SetAccessControl(path, acl);
        }
    }
    private static void TestPinnedRestoreTarget(string parent)
    {
        string scope = Path.Combine(parent, "startup-reparse-lab"), startup = Path.Combine(scope, "Startup"), outside = Path.Combine(scope, "Outside"),
            app = Path.Combine(scope, "WindowsSetupManager"), backup = Path.Combine(app, "StartupFolderBackups");
        Directory.CreateDirectory(startup);
        Directory.CreateDirectory(outside);
        string source = Path.Combine(startup, "pinned.lnk"), sentinel = Path.Combine(outside, "sentinel.txt"), redirected = Path.Combine(outside, "pinned.lnk");
        bool junction = false;
        try
        {
            File.WriteAllText(source, "synthetic pinned shortcut");
            File.WriteAllText(sentinel, "fixture sentinel");
            Func<StartupFolderSnapshot> list = () => StorageCleanup.ListStartupFolder(scope, scope, startup, CancellationToken.None);
            var registered = list().Entries.Single();
            var disabled = StorageCleanup.ChangeStartupFolder(scope, scope, startup, registered, false, CancellationToken.None);
            int junctionError = -1;
            try
            {
                StorageCleanup.ChangeStartupFolder(scope, scope, startup, disabled, true, CancellationToken.None, () =>
                {
                    junctionError = SetJunction(startup, outside);
                    junction = junctionError == 0;
                    if (!junction) throw new IOException("Fixture cannot set junction with held handles.");
                    return startup;
                });
                throw new InvalidOperationException("In-place junction accepted after review.");
            }
            catch (IOException)
            {
                Check(junctionError != -1 && File.Exists(disabled.BackupPath) && !File.Exists(redirected) && File.ReadAllText(sentinel) == "fixture sentinel",
                    "restore callback cannot redirect quarantined shortcut outside exact Startup root");
                if (junction) Console.WriteLine("PASS startup folder: in-place junction created after review and rejected before native rename");
                else Console.WriteLine("SKIP startup folder: in-place junction creation blocked by Windows (" + junctionError + ")");
            }
            if (junction) { ClearJunction(startup); junction = false; }
            var pending = list().Entries.Single(i => i.BackupId == disabled.BackupId);
            Check(pending.State == StartupFolderState.RestorePending && pending.JournalVerified, "redirected attempt retains verified restore intent and held shortcut");
            try
            {
                StorageCleanup.ChangeStartupFolder(scope, scope, startup, pending, true, CancellationToken.None, () =>
                {
                    File.WriteAllText(source, "new conflicting file");
                    return startup;
                });
                throw new InvalidOperationException("Native rename overwrote a newly occupied target.");
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Check(File.ReadAllText(source) == "new conflicting file" && File.Exists(disabled.BackupPath), "relative native rename without replacement refuses target created after review");
            }
            File.Delete(source);
            var restored = StorageCleanup.ChangeStartupFolder(scope, scope, startup, list().Entries.Single(i => i.BackupId == disabled.BackupId), true, CancellationToken.None);
            Check(restored.State == StartupFolderState.Restored && restored.JournalVerified && File.ReadAllText(source) == "synthetic pinned shortcut" && !File.Exists(redirected),
                "exact pinned-directory relative restore succeeds after removing fixture conflict");
        }
        finally
        {
            if (junction) { Directory.Delete(startup, false); junction = false; }
            if (Directory.Exists(startup)) { File.Delete(source); Directory.Delete(startup); }
            File.Delete(sentinel);
            File.Delete(redirected);
            Directory.Delete(outside);
            if (Directory.Exists(backup))
            {
                foreach (string path in Directory.GetFiles(backup)) File.Delete(path);
                Directory.Delete(backup);
            }
            if (Directory.Exists(app)) Directory.Delete(app);
            Directory.Delete(scope);
        }
    }
    internal static void Run()
    {
        string scope = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-folder-fixture-" + Guid.NewGuid().ToString("N"));
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        using (var identity = WindowsIdentity.GetCurrent())
        {
            acl.SetOwner(identity.User);
            acl.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
        Directory.CreateDirectory(scope, acl);
        string startup = Path.Combine(scope, "Startup"), app = Path.Combine(scope, "WindowsSetupManager"),
            backup = Path.Combine(app, "StartupFolderBackups");
        Directory.CreateDirectory(startup);
        var startupAcl = Directory.GetAccessControl(startup);
        foreach (var principal in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            startupAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(principal, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Directory.SetAccessControl(startup, startupAcl);
        string link = Path.Combine(startup, "example.lnk"), url = Path.Combine(startup, "example.url"), script = Path.Combine(startup, "example.cmd");
        string hard = Path.Combine(startup, "hard.lnk"), alternate = Path.Combine(startup, "stream.url"), empty = Path.Combine(startup, "empty.lnk"),
            symlink = Path.Combine(startup, "symbolic.lnk"), nested = Path.Combine(startup, "nested"), nestedLink = Path.Combine(nested, "nested.lnk"),
            lockedPath = Path.Combine(startup, "locked.url"), explicitPath = Path.Combine(startup, "permissions.url"), movedRoot = Path.Combine(scope, "MovedStartup");
        try
        {
            File.WriteAllText(link, "synthetic link fixture, never executed");
            File.WriteAllText(url, "synthetic URL fixture, never opened");
            File.WriteAllText(script, "synthetic unsupported fixture");
            Func<StartupFolderSnapshot> list = () => StorageCleanup.ListStartupFolder(scope, scope, startup, CancellationToken.None);
            Func<StartupFolderEntry, bool, StartupFolderEntry> change = (item, restore) => StorageCleanup.ChangeStartupFolder(scope, scope, startup, item, restore, CancellationToken.None);
            var first = list();
            Check(first.IsAvailable && first.Entries.Length == 2 && first.Entries.All(i => i.CanDisable && i.State == StartupFolderState.Registered) && !Directory.Exists(app),
                "read-only direct link inventory creates no journal directory");
            var reviewed = first.Entries.Single(i => i.Path == link);
            var disabled = change(reviewed, false);
            Check(disabled.State == StartupFolderState.Disabled && disabled.CanRestore && disabled.JournalVerified && disabled.RecordedUtc.HasValue && !File.Exists(link) && File.Exists(disabled.BackupPath) &&
                File.ReadAllText(disabled.BackupPath) == "synthetic link fixture, never executed" && disabled.Identity.Index == reviewed.Identity.Index,
                "native quarantine preserves exact file identity and payload");
            var history = list().Entries.Single(i => i.BackupId == disabled.BackupId);
            Check(history.State == StartupFolderState.Disabled && history.CanRestore && history.Identity.SecurityDescriptor == reviewed.Identity.SecurityDescriptor,
                "disabled shortcut and original permissions reconcile after restart");
            string stagedRecord = Path.Combine(backup, ".wsm-record-" + Guid.NewGuid().ToString("N"));
            using (var stage = StorageCleanup.PublishPrivateBytes(stagedRecord, new byte[] { 1, 2, 3 }, true)) { }
            var stagedInventory = list();
            Check(stagedInventory.Entries.Any(i => i.Path == stagedRecord && i.State == StartupFolderState.StagedRecord && !i.JournalVerified) &&
                stagedInventory.Entries.Any(i => i.BackupId == disabled.BackupId && i.CanRestore),
                "unpublished private staging record is visible without blocking independent verified shortcut recovery");
            File.Delete(stagedRecord);
            string quarantineMarker = Path.Combine(backup, disabled.BackupId + ".quarantine");
            string beforeTransform = CurrentAcl(disabled.BackupPath);
            SimulateReinheritedAcl(disabled.BackupPath);
            if (beforeTransform != CurrentAcl(disabled.BackupPath))
            {
                Check(list().Entries.Any(i => i.BackupId == disabled.BackupId && i.State == StartupFolderState.Conflict && !i.CanRestore),
                    "previously verified held ACL change rejects stale recovery evidence");
                File.WriteAllBytes(quarantineMarker, new byte[0]); // simulate torn legacy held-ACL evidence after native rename
            }
            var transformed = list().Entries.Single(i => i.BackupId == disabled.BackupId);
            Check(transformed.State == StartupFolderState.Disabled && transformed.CanRestore && transformed.ObservedAcl != reviewed.Identity.SecurityDescriptor,
                "compatible NTFS re-inheritance with explicit converted ACEs is distinct from original ACL");
            history = transformed;
            File.WriteAllText(link, "different file");
            var conflict = list().Entries.Single(i => i.BackupId == disabled.BackupId);
            Check(conflict.State == StartupFolderState.Conflict && !conflict.CanRestore && File.ReadAllText(link) == "different file", "restore conflict preserves occupied source");
            try { change(history, true); throw new InvalidOperationException("Stale restore accepted."); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("changed") && File.ReadAllText(link) == "different file", "stale restore is rejected"); }
            File.Delete(link);
            var restored = change(list().Entries.Single(i => i.BackupId == disabled.BackupId), true);
            Check(restored.State == StartupFolderState.Restored && File.Exists(link) && !File.Exists(disabled.BackupPath) &&
                restored.Identity.Index == reviewed.Identity.Index && File.ReadAllText(link) == "synthetic link fixture, never executed",
                "no-overwrite restore publishes original exact inode");
            Check(CurrentAcl(link) == reviewed.Identity.SecurityDescriptor,
                "restoration verifies original inherited ACL exactly after compatible re-inheritance");
            var after = list();
            Check(after.Entries.Any(i => i.BackupId == disabled.BackupId && i.State == StartupFolderState.Restored) && after.Entries.Any(i => i.Path == link && i.BackupId == null && i.CanDisable),
                "historical completion and fresh registered shortcut remain independent");
            var urlReview = after.Entries.Single(i => i.Path == url);
            File.AppendAllText(url, " changed");
            try { change(urlReview, false); throw new InvalidOperationException("Stale disable accepted."); }
            catch (InvalidOperationException error) { Check(error.Message.Contains("changed") && File.Exists(url), "changed source selection refused"); }
            var urlDisabled = change(list().Entries.Single(i => i.Path == url), false);
            Check(urlDisabled.State == StartupFolderState.Disabled && !File.Exists(url), "direct .url quarantine succeeds without resolving target");
            var urlRestored = change(list().Entries.Single(i => i.BackupId == urlDisabled.BackupId), true);
            Check(urlRestored.State == StartupFolderState.Restored && File.ReadAllText(url).EndsWith(" changed"), "direct .url exact restoration");

            var retry = list().Entries.Single(i => i.Path == link && i.BackupId == null);
            try
            {
                StorageCleanup.ChangeStartupFolder(scope, scope, startup, retry, false, CancellationToken.None, () => movedRoot);
                throw new InvalidOperationException("Changed root accepted.");
            }
            catch (IOException error) { Check(error.Message.Contains("Startup folder changed") && File.Exists(link), "final known folder change stops native quarantine after durable preparation"); }
            var prepared = list().Entries.Single(i => i.Path == link && i.State == StartupFolderState.Prepared);
            Check(prepared.CanDisable && !File.Exists(prepared.BackupPath) && File.Exists(Path.Combine(backup, prepared.BackupId + ".json")),
                "interrupted preparation remains available for explicit disable retry");
            var resumed = change(prepared, false);
            Check(resumed.BackupId == prepared.BackupId && File.Exists(resumed.BackupPath) && !File.Exists(link), "disable retry reuses reviewed transaction");
            using (var exclusive = new FileStream(resumed.BackupPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(list().Entries.Any(i => i.BackupId == resumed.BackupId && i.State == StartupFolderState.Unavailable && !i.CanRestore), "locked quarantined shortcut is unavailable");
            byte[] heldBytes = File.ReadAllBytes(resumed.BackupPath);
            var changed = (byte[])heldBytes.Clone(); changed[0] ^= 1;
            File.WriteAllBytes(resumed.BackupPath, changed);
            File.SetLastWriteTimeUtc(resumed.BackupPath, resumed.LastWriteUtc);
            Check(list().Entries.Any(i => i.BackupId == resumed.BackupId && i.State == StartupFolderState.Conflict && !i.CanRestore) && !File.Exists(link),
                "tampered held shortcut fails integrity review even with original size and timestamp");
            File.WriteAllBytes(resumed.BackupPath, heldBytes);
            File.SetLastWriteTimeUtc(resumed.BackupPath, resumed.LastWriteUtc);
            try
            {
                StorageCleanup.ChangeStartupFolder(scope, scope, startup, resumed, true, CancellationToken.None, () => movedRoot);
                throw new InvalidOperationException("Changed root accepted during restore.");
            }
            catch (IOException error) { Check(error.Message.Contains("Startup folder changed") && File.Exists(resumed.BackupPath) && !File.Exists(link), "interrupted restore retains exact quarantined file"); }
            var pending = list().Entries.Single(i => i.BackupId == resumed.BackupId);
            Check(pending.State == StartupFolderState.RestorePending && pending.CanRestore, "durable restore intent enables explicit retry");
            string intentPath = Path.Combine(backup, resumed.BackupId + ".intent");
            File.WriteAllBytes(intentPath, new byte[0]);
            pending = list().Entries.Single(i => i.BackupId == resumed.BackupId);
            Check(pending.State == StartupFolderState.RestorePending && pending.CanRestore && new FileInfo(intentPath).Length == 0,
                "exact held shortcut and empty private legacy intent permit explicit recovery");
            Check(change(pending, true).State == StartupFolderState.Restored, "interrupted restore replays native rename safely");
            string completionPath = Path.Combine(backup, resumed.BackupId + ".restored");
            File.WriteAllText(completionPath, "malformed synthetic completion marker");
            Check(list().Entries.Any(i => i.BackupId == resumed.BackupId && i.State == StartupFolderState.Unavailable && !i.CanRestore) &&
                File.Exists(link), "malformed nonempty completion marker preserves source and refuses action");
            File.WriteAllBytes(completionPath, new byte[0]); // simulate torn legacy completion marker in the isolated fixture
            SimulateReinheritedAcl(link);
            var finalize = list().Entries.Single(i => i.BackupId == resumed.BackupId);
            Check(finalize.State == StartupFolderState.RestorePending && finalize.CanRestore && File.Exists(link) && !File.Exists(resumed.BackupPath) &&
                finalize.ObservedAcl != resumed.Identity.SecurityDescriptor,
                "source restored before completion marker can be explicitly finalized");
            Check(change(finalize, true).State == StartupFolderState.Restored && File.Exists(link) && new FileInfo(completionPath).Length > 0 &&
                CurrentAcl(link) == resumed.Identity.SecurityDescriptor,
                "finalization retains already restored inode and restores exact inherited ACL");

            Check(CreateHardLink(hard, link, IntPtr.Zero), "hardlink fixture created");
            File.WriteAllText(alternate, "synthetic alternate stream fixture");
            using (var handle = CreateFile(alternate + ":hidden", 0x40000000, 0, IntPtr.Zero, 2, 0x80, IntPtr.Zero))
            using (var stream = new FileStream(handle, FileAccess.Write)) stream.WriteByte(1);
            File.WriteAllBytes(empty, new byte[0]);
            Directory.CreateDirectory(nested);
            File.WriteAllText(nestedLink, "nested excluded fixture");
            bool symbolic = CreateSymbolicLink(symlink, url, 2) || CreateSymbolicLink(symlink, url, 0);
            File.WriteAllText(lockedPath, "locked fixture");
            File.WriteAllText(explicitPath, "custom ACL fixture");
            var fileAcl = File.GetAccessControl(explicitPath);
            fileAcl.SetAccessRuleProtection(true, true);
            File.SetAccessControl(explicitPath, fileAcl);
            using (var lockedFile = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var unsupported = list();
                var rejected = unsupported.Entries.Where(i => new[] { hard, alternate, empty, explicitPath }.Contains(i.Path) && i.BackupId == null).ToArray();
                Check(unsupported.IsAvailable && !unsupported.Entries.Any(i => i.Path == script || i.Path == nestedLink) &&
                    rejected.Length == 4 && rejected.All(i => !i.CanDisable && i.State == StartupFolderState.Unsupported) &&
                    (!symbolic || unsupported.Entries.Any(i => i.Path == symlink && !i.CanDisable)) &&
                    unsupported.Entries.Any(i => i.Path == lockedPath && i.State == StartupFolderState.Unavailable && !i.CanDisable),
                    "unsupported shortcut files, nested scope, ADS, hardlinks and locked files are excluded from mutation");
                Check(unsupported.Entries.Any(i => i.Path == url && i.BackupId == null && i.CanDisable), "one unavailable source does not disable unrelated eligible shortcut");
            }
            File.Delete(hard);
            if (symbolic) File.Delete(symlink);
            using (var cancel = new CancellationTokenSource())
            {
                var before = Directory.GetFiles(backup).OrderBy(p => p).ToArray();
                var fresh = list().Entries.Single(i => i.Path == url && i.BackupId == null);
                cancel.Cancel();
                try { StorageCleanup.ChangeStartupFolder(scope, scope, startup, fresh, false, cancel.Token); throw new InvalidOperationException("Canceled disable executed."); }
                catch (OperationCanceledException) { Check(Directory.GetFiles(backup).OrderBy(p => p).SequenceEqual(before) && File.Exists(url), "pre-canceled mutation writes no journal or holding file"); }
                try { StorageCleanup.ListStartupFolder(scope, scope, startup, cancel.Token); throw new InvalidOperationException("Canceled list completed."); }
                catch (OperationCanceledException) { Check(true, "pre-canceled list throws cancellation"); }
            }
            string corrupt = Path.Combine(backup, Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(corrupt, "invalid fixture metadata");
            var corruptSnapshot = list();
            Check(corruptSnapshot.Entries.Any(i => i.Path == corrupt && i.State == StartupFolderState.Unavailable && !i.CanRestore && !i.JournalVerified) &&
                corruptSnapshot.Entries.All(i => !i.CanDisable), "invalid journal is visible via private path and blocks new mutation");
            File.Delete(corrupt);
            string genuine = Path.Combine(backup, resumed.BackupId + ".json");
            byte[] genuineBytes = File.ReadAllBytes(genuine);
            string genuineJson = File.ReadAllText(genuine);
            File.WriteAllText(genuine, genuineJson.Substring(0, genuineJson.Length - 1) + ",\"Name\":\"different.url\"}");
            var malformed = list();
            Check(malformed.Entries.Any(i => i.Path == genuine && i.State == StartupFolderState.Unavailable && i.BackupId == resumed.BackupId && !i.JournalVerified) &&
                malformed.Entries.All(i => !i.CanDisable && !i.CanRestore) && File.Exists(link), "duplicate journal fields fail closed even with genuine private ACL");
            File.WriteAllBytes(genuine, genuineBytes);
            Check(list().Entries.Any(i => i.BackupId == resumed.BackupId && i.State == StartupFolderState.Restored), "exact journal fixture recovery restores historical state");
            var legacy = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize< System.Collections.Generic.Dictionary<string, object>>(genuineJson);
            legacy["Version"] = 1;
            legacy.Remove("RootSecurity");
            File.WriteAllText(genuine, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(legacy));
            Check(list().Entries.Any(i => i.Path == genuine && i.State == StartupFolderState.Unavailable && !i.JournalVerified && !i.CanRestore),
                "legacy transaction lacking original parent ACL evidence is visible and unavailable for mutation");
            File.WriteAllBytes(genuine, genuineBytes);
            Directory.Move(startup, movedRoot);
            var unavailable = list();
            Check(!unavailable.IsAvailable && unavailable.Entries.Any(i => i.BackupId == resumed.BackupId && i.State == StartupFolderState.Unavailable && !i.CanRestore && !i.JournalVerified),
                "missing Startup root preserves guarded journal evidence without path mutation");
            Directory.CreateDirectory(startup);
            var replaced = list();
            Check(replaced.Entries.Any(i => i.BackupId == resumed.BackupId && i.State == StartupFolderState.Conflict && !i.CanRestore),
                "replacement Startup directory identity cannot receive recorded shortcut");
            Directory.Delete(startup);
            Directory.Move(movedRoot, startup);
            TestPinnedRestoreTarget(scope);
            // Create a final separate fixture to exercise unsafe held ACL and changed parent without disturbing prior journals.
            var unsafeReview = list().Entries.Single(i => i.Path == url && i.BackupId == null);
            var unsafeHeld = change(unsafeReview, false);
            var parentAcl = Directory.GetAccessControl(startup);
            using (var identity = WindowsIdentity.GetCurrent())
                parentAcl.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.ReadAttributes, AccessControlType.Allow));
            Directory.SetAccessControl(startup, parentAcl);
            Check(list().Entries.Any(i => i.BackupId == unsafeHeld.BackupId && i.State == StartupFolderState.Conflict && !i.CanRestore) && File.Exists(unsafeHeld.BackupPath),
                "changed original Startup parent ACL blocks restoration of retained shortcut");
            // Restore the fixture parent exactly; no production ACL editing is involved.
            var currentParentAcl = Directory.GetAccessControl(startup);
            currentParentAcl.SetSecurityDescriptorSddlForm(unsafeHeld.RootSecurity, AccessControlSections.Access);
            Directory.SetAccessControl(startup, currentParentAcl);
            Check(list().Entries.Any(i => i.BackupId == unsafeHeld.BackupId && i.CanRestore), "original parent ACL fixture recovery re-enables verified restore");
            var hostileAcl = File.GetAccessControl(unsafeHeld.BackupPath);
            hostileAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Read, AccessControlType.Allow));
            File.SetAccessControl(unsafeHeld.BackupPath, hostileAcl);
            Check(list().Entries.Any(i => i.BackupId == unsafeHeld.BackupId && !i.CanRestore) && !File.Exists(url) && File.Exists(unsafeHeld.BackupPath),
                "unrelated held ACL principal blocks recovery and leaves the quarantined inode untouched");
        }
        finally
        {
            if (Directory.Exists(movedRoot))
            {
                if (Directory.Exists(startup)) Directory.Delete(startup);
                Directory.Move(movedRoot, startup);
            }
            foreach (string path in new[] { symlink, hard, link, url, script, alternate, empty, lockedPath, explicitPath }) File.Delete(path);
            if (Directory.Exists(nested)) File.Delete(nestedLink);
            if (Directory.Exists(nested)) Directory.Delete(nested);
            if (Directory.Exists(backup))
            {
                foreach (string path in Directory.GetFiles(backup)) File.Delete(path);
                Directory.Delete(backup);
            }
            if (Directory.Exists(app)) Directory.Delete(app);
            Directory.Delete(startup);
            Directory.Delete(scope);
        }
    }
}
