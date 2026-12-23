using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class CleanupPublicLab
{
    private static void Check(bool value,string message)
    {
        if(!value)throw new InvalidOperationException(message);
        Console.WriteLine("PASS hosted standard-user cleanup: "+message);
    }

    public static int Main(string[] args)
    {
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
        Console.WriteLine("PASS hosted standard-user cleanup: disposable file fixture finalized");
        return 0;
    }
}
