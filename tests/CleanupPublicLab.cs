using System;
using System.IO;
using System.Linq;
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

    public static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--assert-elevated-guard")return ElevatedGuard();
        Guid id;
        if(args.Length!=2||!args[0].StartsWith("wsmci",StringComparison.Ordinal)||
            !String.Equals(Environment.UserName,args[0],StringComparison.OrdinalIgnoreCase)||!Guid.TryParseExact(args[1],"N",out id)||id==Guid.Empty)
            return 2;
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(!StorageCleanup.CanMutate||String.IsNullOrEmpty(profile)||String.IsNullOrEmpty(local)||
            !Path.GetFileName(profile).StartsWith(args[0],StringComparison.OrdinalIgnoreCase)||
            !Path.GetFullPath(local).StartsWith(Path.GetFullPath(profile).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)||
            Directory.Exists(StorageCleanup.BackupDirectory))
            throw new InvalidOperationException("A fresh, isolated standard-user profile is required.");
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
            var history=StorageCleanup.History().Single(i=>i.ItemId==removed.ItemId);
            var restored=StorageCleanup.Restore(history);
            Check(restored.State=="Restored"&&File.ReadAllBytes(file).SequenceEqual(expected),"public restoration returned original file content");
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
        StartupFixture(id);
        Console.WriteLine("PASS hosted standard-user cleanup: disposable file fixture finalized");
        return 0;
    }
}
