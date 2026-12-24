using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Wsm;

internal static class CleanupPublicLab
{
    private static void Check(bool value,string message)
    {
        if(!value)throw new InvalidOperationException(message);
        Console.WriteLine("PASS hosted standard-user cleanup: "+message);
    }

    private static void CheckElevatedGuard(Action operation,string name)
    {
        try{operation();}
        catch(InvalidOperationException error){Check(error.Message.Contains("non-elevated"),name);return;}
        throw new InvalidOperationException("Elevated mutation unexpectedly accepted: "+name);
    }

    private static int ElevatedGuard()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||StorageCleanup.CanMutate)return 2;
        CheckElevatedGuard(()=>StorageCleanup.Apply(null,null,CancellationToken.None),"elevated apply refused before accessing files");
        CheckElevatedGuard(()=>StorageCleanup.Restore(null),"elevated restore refused");
        CheckElevatedGuard(()=>StorageCleanup.ReviewRestoredBackup(null),"elevated backup review refused");
        CheckElevatedGuard(()=>StorageCleanup.ReleaseRestoredBackup(null),"elevated archive release refused");
        return 0;
    }

    private sealed class ScanProgress : IProgress<StorageCleanupScanProgress>
    {
        public StorageCleanupScanProgress Last;
        public void Report(StorageCleanupScanProgress value){Last=value;}
    }

    private sealed class BatchVerificationProgress : IProgress<StorageCleanupBatchVerificationProgress>
    {
        internal int Last;
        internal CancellationTokenSource CancelAfterFirst;
        public void Report(StorageCleanupBatchVerificationProgress value)
        {
            Last=value.CompletedCount;
            if(Last==1&&CancelAfterFirst!=null)CancelAfterFirst.Cancel();
        }
    }

    private static void ThumbnailFixture(string local,Guid id,byte[] expected)
    {
        string explorer=Path.Combine(local,"Microsoft","Windows","Explorer");
        Directory.CreateDirectory(explorer);
        string suffix=id.ToString("N"), file=Path.Combine(explorer,"thumbcache_winquora_"+suffix+".db");
        string other=Path.Combine(explorer,"winquora-not-cache-"+suffix+".db");
        string nested=Directory.CreateDirectory(Path.Combine(explorer,"winquora-nested-"+suffix)).FullName;
        string nestedFile=Path.Combine(nested,"thumbcache_winquora.db");
        try{
            foreach(var path in new[]{file,other,nestedFile}){
                File.WriteAllBytes(path,expected);File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-30));File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-30));
            }
            var progress=new ScanProgress();var preview=StorageCleanup.Preview(CancellationToken.None,progress);
            var candidate=preview.Candidates.SingleOrDefault(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
            Check(candidate!=null&&candidate.Category=="Thumbnail"&&!preview.Candidates.Any(c=>c.Path==other||c.Path==nestedFile),"direct thumbnail cache selected while unrelated and nested files are excluded");
            Check(progress.Last!=null&&progress.Last.IsComplete&&progress.Last.CandidateCount==preview.Candidates.Length&&progress.Last.TotalBytes==preview.TotalBytes,"actual scan progress matches final preview");
            Check(StorageCleanup.EstimateWorkspaceBytes(new[]{candidate})>candidate.SizeBytes,"temporary backup headroom includes reserve");
            var cleaned=StorageCleanup.Apply(preview,new[]{candidate},CancellationToken.None).Items.Single();
            Check(cleaned.State=="Removed"&&!File.Exists(file)&&File.Exists(other)&&File.Exists(nestedFile),"thumbnail cleanup removes only reviewed direct file");
            var history=StorageCleanup.History().Single(i=>i.ItemId==cleaned.ItemId);
            Check(StorageCleanup.Restore(history).State=="Restored"&&File.ReadAllBytes(file).SequenceEqual(expected),"thumbnail file restored exactly");
        }finally{
            foreach(var path in new[]{file,other,nestedFile})if(File.Exists(path))File.Delete(path);
            Directory.Delete(nested);
        }
    }

    private static void CrashDumpFixture(string local,Guid id)
    {
        // Main verifies the hosted launcher marker and disposable standard-user profile.
        // The alternate-credential environment intentionally contains that profile's variables.
        string root=Path.Combine(local,"CrashDumps"),suffix=id.ToString("N");
        bool createdRoot=!Directory.Exists(root);
        Directory.CreateDirectory(root);
        string file=Path.Combine(root,"winquora-crash-"+suffix+".dmp"), malformed=Path.Combine(root,"winquora-invalid-"+suffix+".dmp"),
            sibling=Path.Combine(root,"winquora-sibling-"+suffix+".DMP"),nested=Path.Combine(root,"winquora-nested-"+suffix),nestedFile=Path.Combine(nested,"nested.dmp");
        if(new[]{file,malformed,sibling}.Any(File.Exists)||Directory.Exists(nested))throw new InvalidOperationException("Crash dump fixture name collision.");
        Directory.CreateDirectory(nested);
        // Recognizable synthetic metadata, not a crash or real process-memory dump.
        byte[] expected=new byte[65536];
        foreach(var field in new[]{new{Offset=0,Value=0x504D444DU},new{Offset=4,Value=0xA793U},new{Offset=8,Value=1U},new{Offset=12,Value=32U},
            new{Offset=32,Value=7U},new{Offset=36,Value=16U},new{Offset=40,Value=44U}})
            Array.Copy(BitConverter.GetBytes(field.Value),0,expected,field.Offset,4);
        try{
            foreach(var path in new[]{file,malformed,sibling,nestedFile}){
                File.WriteAllBytes(path,path==malformed?new byte[expected.Length]:expected);
                File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-30));File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-30));
            }
            var normal=StorageCleanup.Preview(CancellationToken.None);
            Check(normal.Categories.SequenceEqual(new[]{"Temp","Shader","Thumbnail"})&&!normal.Candidates.Any(c=>c.Path==file||c.Path==sibling),"default public preview does not scan disposable CrashDumps");
            var preview=StorageCleanup.Preview(CancellationToken.None,null,null,new[]{"CrashDump"},14);
            var candidate=preview.Candidates.Single(c=>c.Path==file);
            Check(candidate.Category=="CrashDump"&&preview.Categories.SequenceEqual(new[]{"CrashDump"})&&preview.Candidates.Any(c=>c.Path==sibling)&&
                !preview.Candidates.Any(c=>c.Path==malformed||c.Path==nestedFile),"opt-in public crash dump preview selects only recognizable direct files");
            var removed=StorageCleanup.Apply(preview,new[]{candidate},CancellationToken.None).Items.Single();
            Check(removed.State=="Removed"&&!File.Exists(file)&&File.Exists(removed.BackupPath)&&File.Exists(sibling)&&File.Exists(malformed)&&File.Exists(nestedFile),
                "public crash dump cleanup removes only selected file after verified backup");
            var history=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            Check(history.Category=="CrashDump"&&StorageCleanup.VerifyBackup(history).ArchiveVerified&&StorageCleanup.Restore(history).State=="Restored"&&
                File.ReadAllBytes(file).SequenceEqual(expected),"public crash dump backup verifies and restores original synthetic data");
        }finally{
            foreach(var path in new[]{file,malformed,sibling,nestedFile})if(File.Exists(path))File.Delete(path);
            Directory.Delete(nested);
            if(createdRoot&&!Directory.EnumerateFileSystemEntries(root).Any())Directory.Delete(root);
        }
    }

    private static void StartupFixture(Guid id)
    {
        const string run=@"Software\Microsoft\Windows\CurrentVersion\Run";
        string name="Winquora CI fixture "+id.ToString("N");
        const string value=@"%SystemRoot%\System32\cmd.exe /c exit 0";
        using(var key=Registry.CurrentUser.CreateSubKey(run)){
            if(key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames)!=null)throw new InvalidOperationException("Unexpected startup fixture collision.");
            key.SetValue(name,value,RegistryValueKind.ExpandString);
        }
        try{
            var entry=StartupManager.List().Single(e=>e.Name==name);
            Check(entry.Command==value&&entry.Kind=="ExpandString","isolated current-user Run inventory preserves unexpanded command");
            StartupManager.Disable(entry,true);
            var disabled=StartupManager.List().Single(e=>e.Name==name);
            Check(disabled.State=="Disabled"&&disabled.BackupId.HasValue,"public startup operation records original before disabling registration");
            StartupManager.Restore(disabled,true);
            using(var key=Registry.CurrentUser.OpenSubKey(run)){
                Check(key.GetValueKind(name)==RegistryValueKind.ExpandString&&Object.Equals(key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames),value),"public startup rollback restores exact registry type and string");
            }
        }finally{
            using(var key=Registry.CurrentUser.OpenSubKey(run,true))if(key!=null)key.DeleteValue(name,false);
        }
    }

    private static int StartupFolderCrossProcessFixture(string profile,Guid id,string phase)
    {
        // Called only after the public lab's disposable standard-user identity/profile guard.
        string root=Environment.GetFolderPath(Environment.SpecialFolder.Startup,Environment.SpecialFolderOption.Create);
        if(String.IsNullOrEmpty(root)||!Path.GetFullPath(root).StartsWith(Path.GetFullPath(profile).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Isolated current-user Startup folder required.");
        string suffix=id.ToString("N"),name="winquora-startup-"+suffix+".url",source=Path.Combine(root,name),
            sibling=Path.Combine(root,"winquora-startup-sibling-"+suffix+".lnk"),unsupported=Path.Combine(root,"winquora-startup-unsupported-"+suffix+".txt");
        byte[] original=Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=about:blank\r\n");
        byte[] other=Encoding.UTF8.GetBytes("inert disposable sibling fixture");
        var created=new DateTime(2025,1,2,3,4,5,DateTimeKind.Utc);var modified=created.AddDays(1);
        Func<string,string> acl=path=>File.GetAccessControl(path,AccessControlSections.Access|AccessControlSections.Owner).GetSecurityDescriptorSddlForm(AccessControlSections.Access|AccessControlSections.Owner);
        if(phase=="startup-folder-prepare"){
            if(new[]{source,sibling,unsupported}.Any(File.Exists))throw new InvalidOperationException("Startup folder fixture name collision.");
            var empty=StartupFolderManager.List();
            Check(empty.IsAvailable&&StartupFolderManager.CanMutate&&String.Equals(empty.Root,root,StringComparison.OrdinalIgnoreCase)&&!Directory.Exists(empty.BackupDirectory),
                "read-only Startup folder inventory leaves absent private journal untouched");
            File.WriteAllBytes(source,original);File.WriteAllBytes(sibling,other);File.WriteAllText(unsupported,"inert unsupported fixture");
            File.SetCreationTimeUtc(source,created);File.SetLastWriteTimeUtc(source,modified);
            Check(acl(source)==acl(sibling),"disposable source and sibling have matching inherited original security");
            var inventory=StartupFolderManager.List();
            var item=inventory.Entries.Single(row=>row.Path==source&&row.State==StartupFolderState.Registered);
            Check(item.CanDisable&&inventory.Entries.Any(row=>row.Path==sibling&&row.CanDisable)&&!inventory.Entries.Any(row=>row.Path==unsupported&&row.CanDisable),
                "only direct supported ordinary startup shortcuts are eligible");
            var disabled=StartupFolderManager.Disable(item);
            Check(disabled.State==StartupFolderState.Disabled&&disabled.JournalVerified&&!File.Exists(source)&&File.Exists(disabled.BackupPath)&&
                File.ReadAllBytes(disabled.BackupPath).SequenceEqual(original)&&File.ReadAllBytes(sibling).SequenceEqual(other)&&File.Exists(unsupported),
                "exact selected shortcut moved to inert protected journal backup while sibling remains present");
            string quarantine=Path.Combine(Path.GetDirectoryName(disabled.BackupPath),disabled.BackupId+".quarantine");
            File.WriteAllBytes(quarantine,new byte[0]);
            var pending=StartupFolderManager.List().Entries.Single(row=>row.BackupId==disabled.BackupId);
            Check(pending.State==StartupFolderState.Disabled&&pending.CanRestore&&new FileInfo(quarantine).Length==0,
                "empty private legacy quarantine evidence retains exact held shortcut recovery for the next process");
            Console.WriteLine("PASS hosted standard-user cleanup: Startup folder durable backup prepared for next process");
            return 0;
        }
        if(phase!="startup-folder-restore")return 2;
        try{
            var fresh=StartupFolderManager.List();
            var disabled=fresh.Entries.Single(row=>row.Path==source&&row.State==StartupFolderState.Disabled);
            Check(disabled.CanRestore&&disabled.JournalVerified&&disabled.BackupId!=null&&File.Exists(disabled.BackupPath)&&!File.Exists(source)&&
                File.ReadAllBytes(disabled.BackupPath).SequenceEqual(original),"fresh process reopens exact durable disabled startup shortcut");
            byte[] conflicting=Encoding.UTF8.GetBytes("inert collision fixture");File.WriteAllBytes(source,conflicting);
            bool refused=false;
            try{refused=StartupFolderManager.Restore(disabled).State==StartupFolderState.Conflict;}
            catch(InvalidOperationException){refused=true;}
            catch(IOException){refused=true;}
            Check(refused&&File.ReadAllBytes(source).SequenceEqual(conflicting)&&File.ReadAllBytes(disabled.BackupPath).SequenceEqual(original),
                "startup shortcut restoration refuses same-name external conflict without replacing its bytes");
            File.Delete(source);
            disabled=StartupFolderManager.List().Entries.Single(row=>row.Path==source&&row.State==StartupFolderState.Disabled);
            string held=disabled.BackupPath;
            var restored=StartupFolderManager.Restore(disabled);
            Check(restored.State==StartupFolderState.Restored&&restored.JournalVerified&&File.ReadAllBytes(source).SequenceEqual(original)&&!File.Exists(held)&&
                File.GetCreationTimeUtc(source)==created&&File.GetLastWriteTimeUtc(source)==modified&&acl(source)==acl(sibling),
                "fresh process restored original shortcut bytes, timestamps and security exactly without overwrite");
            string completion=Path.Combine(Path.GetDirectoryName(held),disabled.BackupId+".restored");
            File.WriteAllBytes(completion,new byte[0]);
            var pending=StartupFolderManager.List().Entries.Single(row=>row.BackupId==disabled.BackupId);
            Check(pending.State==StartupFolderState.RestorePending&&pending.CanRestore&&!File.Exists(held),"empty private Startup completion marker exposes explicit finalization");
            Check(StartupFolderManager.Restore(pending).State==StartupFolderState.Restored&&new FileInfo(completion).Length>0&&
                File.ReadAllBytes(source).SequenceEqual(original)&&acl(source)==acl(sibling),"actual Startup marker finalization preserves original bytes and inherited ACL");
            var final=StartupFolderManager.List();
            Check(final.Entries.Any(row=>row.BackupId==disabled.BackupId&&row.State==StartupFolderState.Restored)&&
                final.Entries.Any(row=>row.Path==source&&row.State==StartupFolderState.Registered&&row.CanDisable)&&File.ReadAllBytes(sibling).SequenceEqual(other),
                "restored startup journal finalized and original reusable; sibling retained");
        }finally{
            foreach(var path in new[]{source,sibling,unsupported})if(File.Exists(path))File.Delete(path);
        }
        Console.WriteLine("PASS hosted standard-user cleanup: Startup folder cross-process restoration finalized");
        return 0;
    }

    private static void VerifyRetainedFixture(StorageCleanupHistoryItem history,string originalPath)
    {
        string journal=Path.Combine(StorageCleanup.BackupDirectory,history.ItemId+".json");
        byte[] archiveBytes=File.ReadAllBytes(history.BackupPath),journalBytes=File.ReadAllBytes(journal);
        var records=Directory.GetFiles(StorageCleanup.BackupDirectory,history.ItemId+".*").Select(Path.GetFileName).OrderBy(name=>name).ToArray();
        var verified=StorageCleanup.VerifyBackup(history,CancellationToken.None);
        Check(verified.ArchiveVerified&&verified.RawArchiveHashVerified&&verified.VerifiedUtc.HasValue&&
            verified.VerifiedUtc.Value.Kind==DateTimeKind.Utc&&!File.Exists(originalPath)&&
            File.ReadAllBytes(history.BackupPath).SequenceEqual(archiveBytes)&&File.ReadAllBytes(journal).SequenceEqual(journalBytes)&&
            Directory.GetFiles(StorageCleanup.BackupDirectory,history.ItemId+".*").Select(Path.GetFileName).OrderBy(name=>name).SequenceEqual(records),
            "explicit retained archive verification confirms both hashes and leaves source, archive and journal unchanged");
    }

    private static void VerifyPrivateArchivePermissions(string path)
    {
        using(var identity=WindowsIdentity.GetCurrent()){
            var security=File.GetAccessControl(path);
            var entries=security.GetAccessRules(true,true,typeof(SecurityIdentifier));
            var rule=entries.Count==1?entries[0] as FileSystemAccessRule:null;
            Check(security.AreAccessRulesProtected&&identity.User.Equals(security.GetOwner(typeof(SecurityIdentifier)))&&
                rule!=null&&identity.User.Equals(rule.IdentityReference)&&!rule.IsInherited&&
                rule.AccessControlType==AccessControlType.Allow&&(rule.FileSystemRights&FileSystemRights.FullControl)==FileSystemRights.FullControl,
                "new archive has protected explicit access for the isolated standard user only");
        }
    }

    private static void ExclusionFixture(string local,Guid id,byte[] original)
    {
        string folder=Path.Combine(local,"Temp","winquora-exclusion-fixture-"+id.ToString("N"));
        Directory.CreateDirectory(folder);
        string protectedPath=Path.Combine(folder,"protected.tmp"), sibling=Path.Combine(folder,"sibling.tmp");
        Action<string,byte[]> writeOld=(path,bytes)=>{
            File.WriteAllBytes(path,bytes);
            File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-100));
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-100));
        };
        Func<StorageCleanupPreview> scan=()=>StorageCleanup.Preview(CancellationToken.None,null,null,new[]{"Temp"},90);
        try{
            writeOld(protectedPath,original);writeOld(sibling,original);
            var empty=StorageCleanup.Exclusions();
            Check(empty.IsAvailable&&empty.Records.Length==0,"isolated exclusion store initially empty");
            var before=scan();
            var choice=before.Candidates.Single(c=>c.Path==protectedPath);
            Check(before.Candidates.Any(c=>c.Path==sibling),"strict-age preview includes both old synthetic files");
            var saved=StorageCleanup.Exclude(before,choice);
            var observed=StorageCleanup.Exclusions();
            Check(saved.Path==protectedPath&&saved.CanRemove&&observed.IsAvailable&&observed.Records.Single().Id==saved.Id&&
                observed.Revision!=before.ExclusionRevision&&File.ReadAllBytes(protectedPath).SequenceEqual(original),"explicit exact-path exclusion persists in a private verified record without changing source bytes");
            bool staleRejected=false;
            try{StorageCleanup.Apply(before,new[]{choice},CancellationToken.None);}catch(InvalidOperationException){staleRejected=true;}
            Check(staleRejected&&File.Exists(protectedPath)&&File.Exists(sibling),"stale preview cannot remove the newly protected file");
            var filtered=scan();
            Check(filtered.ExcludedCount>=1&&!filtered.Candidates.Any(c=>c.Path==protectedPath)&&filtered.Candidates.Any(c=>c.Path==sibling),"fresh preview excludes only exact protected path and retains sibling");
            File.Delete(protectedPath);
            byte[] replacement=(byte[])original.Clone();replacement[0]^=0x55;
            writeOld(protectedPath,replacement);
            Check(!scan().Candidates.Any(c=>c.Path==protectedPath)&&File.ReadAllBytes(protectedPath).SequenceEqual(replacement),"regenerated file at exact protected path stays excluded");
            var reviewed=StorageCleanup.Exclusions().Records.Single();
            StorageCleanup.RemoveExclusion(reviewed);
            Check(StorageCleanup.Exclusions().IsAvailable&&StorageCleanup.Exclusions().Records.Length==0&&File.Exists(protectedPath),"explicit exclusion removal deletes only private metadata");
            bool changedRejected=false;
            try{StorageCleanup.Apply(filtered,new[]{filtered.Candidates.Single(c=>c.Path==sibling)},CancellationToken.None);}catch(InvalidOperationException){changedRejected=true;}
            Check(changedRejected&&File.Exists(sibling),"metadata removal also invalidates reviewed cleanup revision");
            var fresh=scan();var again=fresh.Candidates.Single(c=>c.Path==protectedPath);
            var removed=StorageCleanup.Apply(fresh,new[]{again},CancellationToken.None).Items.Single();
            Check(removed.State=="Removed"&&!File.Exists(protectedPath)&&File.Exists(sibling),"fresh reviewed cleanup becomes available after explicit exclusion removal");
            var item=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            Check(StorageCleanup.Restore(item).State=="Restored"&&File.ReadAllBytes(protectedPath).SequenceEqual(replacement),"restoration stays available and returns regenerated bytes exactly");

            var corruptPreview=scan();var corrupt=StorageCleanup.Exclude(corruptPreview,corruptPreview.Candidates.Single(c=>c.Path==protectedPath));
            File.WriteAllText(corrupt.RecordPath,"{fixture malformed exclusion");
            var unavailable=StorageCleanup.Exclusions();
            Check(!unavailable.IsAvailable&&unavailable.Records.Single().State=="Unavailable"&&unavailable.Records.Single().CanRemove,
                "malformed ordinary private exclusion blocks cleanup while exposing exact reviewed metadata removal");
            bool scanRejected=false;
            try{scan();}catch(InvalidOperationException){scanRejected=true;}
            Check(scanRejected&&File.ReadAllBytes(protectedPath).SequenceEqual(replacement),"malformed exclusion never widens cleanup scope");
            bool staleRecordRejected=false;
            try{StorageCleanup.RemoveExclusion(corrupt);}catch(InvalidOperationException){staleRecordRejected=true;}
            Check(staleRecordRejected&&File.Exists(corrupt.RecordPath),"obsolete metadata approval cannot remove changed exclusion bytes");
            StorageCleanup.RemoveExclusion(unavailable.Records.Single());
            Check(StorageCleanup.Exclusions().IsAvailable&&StorageCleanup.Exclusions().Records.Length==0&&File.Exists(protectedPath)&&File.Exists(sibling),
                "explicit re-reviewed malformed metadata removal resolves cleanup availability without changing protected or sibling file");
        }finally{
            foreach(var path in new[]{protectedPath,sibling})if(File.Exists(path))File.Delete(path);
            Directory.Delete(folder);
        }
    }

    private static void BatchIntegrityFixture(string local,Guid id,byte[] original)
    {
        string folder=Path.Combine(local,"Temp","winquora-batch-integrity-"+id.ToString("N"));
        Directory.CreateDirectory(folder);
        string[] paths=Enumerable.Range(0,3).Select(index=>Path.Combine(folder,"archive-"+index+".tmp")).ToArray();
        try{
            foreach(string path in paths){
                File.WriteAllBytes(path,original);
                File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-100));
                File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-100));
            }
            var preview=StorageCleanup.Preview(CancellationToken.None);
            var selection=paths.Select(path=>preview.Candidates.Single(c=>c.Path==path)).ToArray();
            var removed=StorageCleanup.Apply(preview,selection,CancellationToken.None).Items;
            Check(removed.Length==3&&removed.All(item=>item.State=="Removed")&&removed.Select(item=>item.SessionId).Distinct().Count()==1,
                "three synthetic sources archived in one reviewed cleanup session");
            var history=paths.Select(path=>StorageCleanup.History().Single(item=>item.Path==path)).ToArray();
            var journals=history.Select(item=>Path.Combine(StorageCleanup.BackupDirectory,item.ItemId+".json")).ToArray();
            var journalBytes=journals.Select(File.ReadAllBytes).ToArray();
            var archives=history.Select(item=>File.ReadAllBytes(item.BackupPath)).ToArray();
            byte[] changed=(byte[])archives[1].Clone();changed[4]^=1;
            string held=history[2].BackupPath+".held-"+id.ToString("N");
            File.WriteAllBytes(history[1].BackupPath,changed);
            File.Move(history[2].BackupPath,held);
            try{
                var progress=new BatchVerificationProgress();
                var batch=StorageCleanup.VerifyBackupBatch(history,CancellationToken.None,progress);
                Check(!batch.IsCancelled&&batch.CompletedCount==3&&progress.Last==3&&batch.Items.Length==3&&
                    batch.Items[0].State==StorageCleanupBatchVerificationState.RawAndPayloadVerified&&
                    batch.Items[1].State==StorageCleanupBatchVerificationState.Failed&&batch.Items[2].State==StorageCleanupBatchVerificationState.Unavailable,
                    "native session verification reports valid, same-length raw hash tamper and missing archive independently");
                Check(paths.All(path=>!File.Exists(path))&&File.ReadAllBytes(history[0].BackupPath).SequenceEqual(archives[0])&&
                    File.ReadAllBytes(history[1].BackupPath).SequenceEqual(changed)&&File.Exists(held)&&
                    journals.Select((path,index)=>File.ReadAllBytes(path).SequenceEqual(journalBytes[index])).All(same=>same),
                    "session integrity verification leaves sources, journals, present archives and withheld archive unchanged");
                using(var cancellation=new CancellationTokenSource()){
                    var cancelled=StorageCleanup.VerifyBackupBatch(history,cancellation.Token,new BatchVerificationProgress{CancelAfterFirst=cancellation});
                    Check(cancelled.IsCancelled&&cancelled.CompletedCount==1&&cancelled.Items[0].State==StorageCleanupBatchVerificationState.RawAndPayloadVerified&&
                        cancelled.Items.Skip(1).All(item=>item.State==StorageCleanupBatchVerificationState.Cancelled),
                        "session verification cancellation preserves first completed evidence and stops remaining native reads");
                }
            }finally{
                File.WriteAllBytes(history[1].BackupPath,archives[1]);
                File.Move(held,history[2].BackupPath);
            }
            var fresh=paths.Select(path=>StorageCleanup.History().Single(item=>item.Path==path)).ToArray();
            Check(fresh.All(item=>StorageCleanup.Restore(item).State=="Restored")&&paths.All(path=>File.ReadAllBytes(path).SequenceEqual(original)),
                "all disposable session sources restored exactly after original archives are returned");
        }finally{
            foreach(string path in paths)if(File.Exists(path))File.Delete(path);
            Directory.Delete(folder);
        }
    }

    private static void RawHashFixture(StorageCleanupHistoryItem history,string originalPath,byte[] expected)
    {
        byte[] exactArchive=File.ReadAllBytes(history.BackupPath);
        byte[] changed=(byte[])exactArchive.Clone();
        // A gzip MTIME header change leaves the original payload and compressed length intact.
        if(changed.Length<10||changed[0]!=0x1f||changed[1]!=0x8b)throw new InvalidOperationException("Unexpected synthetic gzip header.");
        changed[4]^=1;
        try{
            File.WriteAllBytes(history.BackupPath,changed);
            using(var archive=new FileStream(history.BackupPath,FileMode.Open,FileAccess.Read))
            using(var gzip=new GZipStream(archive,CompressionMode.Decompress))
            using(var data=new MemoryStream()){
                gzip.CopyTo(data);
                Check(data.ToArray().SequenceEqual(expected),"altered compressed fixture still has an exact original payload");
            }
            var checkedArchive=StorageCleanup.VerifyBackup(history,CancellationToken.None);
            var attemptedRestore=StorageCleanup.Restore(history);
            Check(!checkedArchive.ArchiveVerified&&attemptedRestore.State!="Restored"&&!File.Exists(originalPath)&&
                File.ReadAllBytes(history.BackupPath).SequenceEqual(changed),
                "stored raw hash blocks verification and restoration of same-length altered gzip header");
        }finally{File.WriteAllBytes(history.BackupPath,exactArchive);}
    }

    private static int SeparateVolumeFixture(string local,Guid id,string phase,string expectedRoot)
    {
        string folder=Path.Combine(local,"Temp","winquora-external-fixture-"+id.ToString("N"));
        string file=Path.Combine(folder,"old-incompressible.tmp");
        string decoyTemplate=Path.Combine(folder,"hosted-decoy-template.gz");
        var expected=new byte[65536];new Random(8675309).NextBytes(expected);
        if(phase=="prepare"){
            if(Directory.Exists(folder)||Directory.Exists(StorageCleanup.BackupDirectory))
                throw new InvalidOperationException("Fresh separate-volume fixture profile required.");
            // Verify that the disposable NTFS volume is writable by the fixture account itself.
            string rootProbeFolder=Path.Combine(expectedRoot,"hosted-root-write-"+id.ToString("N"));
            CreatePrivateFixtureDirectory(rootProbeFolder);
            string rootProbe=Path.Combine(rootProbeFolder,"owned-file.tmp");
            using(var stream=new FileStream(rootProbe,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                stream.WriteByte(42);stream.Flush(true);
            }
            File.Delete(rootProbe);
            Check(!File.Exists(rootProbe),"disposable VHD root is writable by the standard-user fixture");
            Directory.Delete(rootProbeFolder);
            var destination=StorageCleanup.BackupDestinations().Single(d=>String.Equals(d.Root,expectedRoot,StringComparison.OrdinalIgnoreCase));
            Check(!Directory.Exists(destination.BackupDirectory),"separate-volume discovery is read-only");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(file,expected);
            File.SetCreationTimeUtc(file,DateTime.UtcNow.AddDays(-30));
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-30));
            var preview=StorageCleanup.Preview(CancellationToken.None,null,destination);
            var choice=preview.Candidates.Single(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
            Check(preview.Destination.VolumeId==destination.VolumeId&&preview.BackupDirectory==destination.BackupDirectory&&
                preview.BackupFreeBytes>0&&preview.FreeBytes>0&&!Directory.Exists(destination.BackupDirectory)&&
                !Directory.Exists(StorageCleanup.BackupDirectory),"separate-volume preview binds exact volume and remains read-only");
            var result=StorageCleanup.Apply(preview,new[]{choice},CancellationToken.None);
            var removed=result.Items.Single();
            Console.WriteLine("Separate-volume result: selected volume={0}; matching root={1}; removed bytes={2}; archive bytes={3}; state={4}; source present={5}; archive present={6}",
                result.UsesSeparateVolume,result.DestinationRoot==destination.Root,result.RemovedBytes,result.BackupBytes,removed.State,
                File.Exists(file),File.Exists(removed.BackupPath));
            if(!String.IsNullOrEmpty(removed.Message))Console.WriteLine("Separate-volume operation detail: "+removed.Message);
            if(removed.State!="Removed"){
                string probe=Path.Combine(destination.BackupDirectory,"hosted-write-probe-"+Guid.NewGuid().ToString("N")+".tmp");
                bool created=false;
                try{
                    using(var stream=new FileStream(probe,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                        created=true;
                        stream.WriteByte(42);stream.Flush(true);
                    }
                    Console.WriteLine("Fixture-private DOS-path create/read-write: success.");
                }catch(Exception error){Console.WriteLine("Fixture-private DOS-path creation: HRESULT 0x"+unchecked((uint)error.HResult).ToString("X8"));}
                if(created){
                    try{File.Delete(probe);Console.WriteLine("Fixture-private DOS-path owned file deletion: "+(!File.Exists(probe)));}
                    catch(Exception error){Console.WriteLine("Fixture-private DOS-path deletion: HRESULT 0x"+unchecked((uint)error.HResult).ToString("X8"));}
                }
            }
            Check(result.UsesSeparateVolume&&result.DestinationRoot==destination.Root&&result.RemovedBytes==expected.Length&&
                result.BackupBytes>=expected.Length&&removed.State=="Removed"&&!File.Exists(file)&&File.Exists(removed.BackupPath),
                "incompressible selected file removed only after archive on separate volume");
            VerifyPrivateArchivePermissions(removed.BackupPath);
            var history=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            Check(history.ArchiveVolumeId==destination.VolumeId&&history.ArchiveVolumeSerial==destination.SerialNumber&&
                history.SourceVolumeId.HasValue&&history.SourceVolumeId.Value!=destination.VolumeId&&
                !history.ArchiveVolumeUnavailable&&history.CanRestore&&history.BackupPath.StartsWith(destination.BackupDirectory+"\\",StringComparison.OrdinalIgnoreCase),
                "separate-volume journal binds distinct original and archive native volume identities");
            VerifyRetainedFixture(history,file);
            // Retain exact synthetic backup bytes for a decoy on the unrelated replacement volume.
            File.Copy(history.BackupPath,decoyTemplate,false);
            return 0;
        }
        var recorded=StorageCleanup.History().Single(i=>String.Equals(i.Path,file,StringComparison.OrdinalIgnoreCase));
        if(!recorded.ArchiveVolumeId.HasValue||!recorded.ArchiveVolumeSerial.HasValue)throw new InvalidOperationException("Separate archive identity missing.");
        if(phase=="offline"){
            Check(recorded.ArchiveVolumeUnavailable&&recorded.State=="BackupUnavailable"&&recorded.BackupPath==null&&
                !recorded.CanRestore&&!recorded.CanReviewRelease&&!recorded.CanReleaseBackup&&!File.Exists(file),
                "detached separate volume retains unavailable journal and blocks mutations");
            Check(StorageCleanup.Restore(recorded).State=="BackupUnavailable"&&!File.Exists(file),
                "public restoration does not fall back to another archive location");
            var unavailableVerify=StorageCleanup.VerifyBackup(recorded,CancellationToken.None);
            Check(!unavailableVerify.ArchiveVerified&&unavailableVerify.ArchiveVolumeUnavailable&&!File.Exists(file),
                "read-only verification refuses a detached archive volume");
            return 0;
        }
        if(phase=="replaced"){
            string sid;
            using(var identity=WindowsIdentity.GetCurrent())sid=identity.User.Value;
            string decoyFolder=Path.Combine(expectedRoot,"Winquora-Cleanup-"+sid);
            CreatePrivateFixtureDirectory(decoyFolder);
            string decoy=Path.Combine(decoyFolder,recorded.ItemId+".gz");
            try{
                File.Copy(decoyTemplate,decoy,false);
                byte[] exactArchive=File.ReadAllBytes(decoy);
                using(var sha=System.Security.Cryptography.SHA256.Create())
                    Check(BitConverter.ToString(sha.ComputeHash(exactArchive)).Replace("-","")==recorded.BackupHash,
                        "replacement volume contains a byte-identical owned decoy archive");
                var unavailable=StorageCleanup.History().Single(i=>i.ItemId==recorded.ItemId);
                Check(unavailable.ArchiveVolumeUnavailable&&unavailable.State=="BackupUnavailable"&&!unavailable.CanRestore&&
                    unavailable.BackupPath==null&&StorageCleanup.Restore(unavailable).State=="BackupUnavailable"&&
                    !StorageCleanup.VerifyBackup(unavailable,CancellationToken.None).ArchiveVerified&&
                    !File.Exists(file)&&File.ReadAllBytes(decoy).SequenceEqual(exactArchive),
                    "lookalike archive on a different volume at the original drive letter ignored");
            }finally{
                if(File.Exists(decoy))File.Delete(decoy);
                Directory.Delete(decoyFolder);
            }
            File.Delete(decoyTemplate);
            return 0;
        }
        if(phase!="restore")return 2;
        Check(!recorded.ArchiveVolumeUnavailable&&recorded.CanRestore&&recorded.BackupPath.StartsWith(expectedRoot,StringComparison.OrdinalIgnoreCase)&&
            File.Exists(recorded.BackupPath),"reattached volume resolves verified archive at changed drive letter");
        VerifyRetainedFixture(recorded,file);
        Check(StorageCleanup.Restore(recorded).State=="Restored"&&File.ReadAllBytes(file).SequenceEqual(expected),
            "separate-volume native restoration returns exact original bytes");
        var candidate=StorageCleanup.History().Single(i=>i.ItemId==recorded.ItemId);
        var review=StorageCleanup.ReviewRestoredBackup(candidate);
        Check(review.CanReleaseBackup&&File.Exists(review.BackupPath),"restored external archive verified for release");
        var released=StorageCleanup.ReleaseRestoredBackup(review);
        Check(released.State=="Released"&&!File.Exists(review.BackupPath)&&File.ReadAllBytes(file).SequenceEqual(expected),
            "redundant external archive released while preserving restored source");
        Check(StorageCleanup.History().Single(i=>i.ItemId==recorded.ItemId).State=="Released","external release recorded durably");
        File.Delete(file);Directory.Delete(folder);
        Console.WriteLine("PASS hosted standard-user cleanup: separate-volume fixture finalized");
        return 0;
    }

    private static void CreatePrivateFixtureDirectory(string path)
    {
        if(Directory.Exists(path)||File.Exists(path))throw new InvalidOperationException("Unexpected fixture directory entry.");
        var security=new DirectorySecurity();
        using(var identity=WindowsIdentity.GetCurrent()){
            security.SetOwner(identity.User);
            security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        }
        Directory.CreateDirectory(path,security);
    }

    public static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--assert-elevated-guard")return ElevatedGuard();
        Guid id;
        bool startupPhase=args.Length==3&&(args[2]=="startup-folder-prepare"||args[2]=="startup-folder-restore");
        if((args.Length!=2&&!startupPhase&&(args.Length!=5||args[4]!="--hosted-vhd-fixture"))||!args[0].StartsWith("wsmci",StringComparison.Ordinal)||
            !String.Equals(Environment.UserName,args[0],StringComparison.OrdinalIgnoreCase)||!Guid.TryParseExact(args[1],"N",out id)||id==Guid.Empty)
            return 2;
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!StorageCleanup.CanMutate||String.IsNullOrEmpty(profile)||String.IsNullOrEmpty(local)||
            !Path.GetFileName(profile).StartsWith(args[0],StringComparison.OrdinalIgnoreCase)||
            !Path.GetFullPath(local).StartsWith(Path.GetFullPath(profile).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A fresh, isolated standard-user profile is required.");
        string labFolder=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string marker=Path.Combine(labFolder,"hosted-fixture.id");
        using(var identity=WindowsIdentity.GetCurrent()){
            if(!String.Equals(Path.GetFileName(labFolder),"winquora-cleanup-lab-"+id.ToString("N"),StringComparison.OrdinalIgnoreCase)||
                !File.Exists(marker)||(File.GetAttributes(marker)&FileAttributes.ReparsePoint)!=0||new FileInfo(marker).Length>256||
                !String.Equals(File.ReadAllText(marker),id.ToString("N")+"|"+identity.User.Value,StringComparison.Ordinal))
                throw new InvalidOperationException("Hosted disposable fixture launcher evidence required.");
        }
        if(args.Length==5)return SeparateVolumeFixture(local,id,args[2],args[3]);
        if(startupPhase)return StartupFolderCrossProcessFixture(profile,id,args[2]);
        if(Directory.Exists(StorageCleanup.BackupDirectory))throw new InvalidOperationException("Fresh fixture profile required.");
        Check(true,"normal-token permission gate and isolated profile");
        string fixture=Path.Combine(local,"Temp","winquora-cleanup-fixture-"+id.ToString("N"));
        Directory.CreateDirectory(fixture);
        string file=Path.Combine(fixture,"old-example.tmp");
        byte[] expected=Enumerable.Repeat((byte)0x41,65536).ToArray();
        try{
            File.WriteAllBytes(file,expected);
            File.SetCreationTimeUtc(file,DateTime.UtcNow.AddDays(-30));
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-30));
            var preview=StorageCleanup.Preview(CancellationToken.None);
            var choice=preview.Candidates.SingleOrDefault(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
            Check(choice!=null&&!Directory.Exists(StorageCleanup.BackupDirectory),"public preview identifies exact file without creating backup data");
            var result=StorageCleanup.Apply(preview,new[]{choice},CancellationToken.None);
            var removed=result.Items.Single();
            Check(removed.State=="Removed"&&!File.Exists(file)&&File.Exists(removed.BackupPath),"selected file removed only with a retained verified archive");
            VerifyPrivateArchivePermissions(removed.BackupPath);
            var history=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            VerifyRetainedFixture(history,file);
            RawHashFixture(history,file,expected);
            VerifyRetainedFixture(StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId),file);
            Directory.Delete(fixture);
            var missingParent=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            Check(missingParent.State=="ParentUnavailable"&&!missingParent.CanRestore&&StorageCleanup.VerifyBackup(missingParent).ArchiveVerified&&
                StorageCleanup.Restore(missingParent).State=="ParentUnavailable"&&!Directory.Exists(fixture),
                "disposable absent original parent preserves verified backup and is not automatically recreated");
            Directory.CreateDirectory(fixture);
            history=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            using(var beforePublication=new CancellationTokenSource()){
                bool cancelled=false;
                try{
                    StorageCleanup.Restore(history,beforePublication.Token,phase=>{
                        if(phase==StorageCleanupRestorePhase.PublishFile) beforePublication.Cancel();
                    });
                }catch(OperationCanceledException){cancelled=true;}
                Check(cancelled&&!File.Exists(file)&&!Directory.GetFileSystemEntries(fixture).Any()&&
                    StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId).CanRestore,
                    "public restore cancellation before native publication discards only staging and preserves rollback");
                VerifyRetainedFixture(history,file);
            }
            StorageCleanupHistoryItem restored;
            using(var afterPublication=new CancellationTokenSource()){
                restored=StorageCleanup.Restore(history,afterPublication.Token,phase=>{
                    if(phase==StorageCleanupRestorePhase.RecordCompletion) afterPublication.Cancel();
                });
                Check(afterPublication.IsCancellationRequested&&restored.State=="Restored"&&
                    File.ReadAllBytes(Path.ChangeExtension(restored.BackupPath,".restored")).SequenceEqual(new byte[]{1}),
                    "public restore cancellation after native publication allows durable verified completion");
            }
            Check(restored.State=="Restored"&&File.ReadAllBytes(file).SequenceEqual(expected),"public restoration returned original file content");
            string restoredMarker=Path.ChangeExtension(restored.BackupPath,".restored");
            File.WriteAllBytes(restoredMarker,new byte[0]);
            var pending=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            Check(pending.State=="RestorePending"&&pending.CanRestore&&!pending.CanReviewRelease,"legacy empty private marker exposes explicit completion review");
            using(var observedOriginal=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Check(StorageCleanup.Restore(pending).State=="Restored"&&File.ReadAllBytes(restoredMarker).SequenceEqual(new byte[]{1})&&
                    observedOriginal.Length==expected.Length&&File.ReadAllBytes(file).SequenceEqual(expected),
                    "legacy empty restore marker completes under actual standard token while original is held against replacement");
            }
            var large=LargeFileAnalyzer.Analyze(fixture,1,CancellationToken.None);
            Check(large.ExaminedFiles==1&&large.ExaminedBytes==expected.Length&&large.AllocationObservedFiles==1&&
                large.LargestFiles.Single().AllocationBytes.HasValue&&!large.IsPartial,
                "native standard-user allocation scan observes synthetic original without reading contents");
            var candidate=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            Check(candidate.CanReviewRelease&&!candidate.CanReleaseBackup,"history offers review without assuming archive verification");
            var review=StorageCleanup.ReviewRestoredBackup(candidate);
            Check(review.CanReleaseBackup&&File.Exists(review.BackupPath),"selected archive and original verified without release");
            var released=StorageCleanup.ReleaseRestoredBackup(review);
            Check(released.State=="Released"&&released.ArchiveReleasedBytes>0&&!File.Exists(review.BackupPath)&&File.ReadAllBytes(file).SequenceEqual(expected),"redundant archive released while keeping restored file");
            Check(StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId).State=="Released","release journal reconciles after fresh history read");
        }finally{
            if(File.Exists(file))File.Delete(file);
            if(Directory.Exists(fixture))Directory.Delete(fixture);
        }
        ThumbnailFixture(local,id,expected);
        CrashDumpFixture(local,id);
        ExclusionFixture(local,id,expected);
        BatchIntegrityFixture(local,id,expected);
        StartupFixture(id);
        Console.WriteLine("PASS hosted standard-user cleanup: disposable file fixture finalized");
        return 0;
    }
}
