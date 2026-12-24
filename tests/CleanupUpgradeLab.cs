using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Principal;
using Wsm;

internal static class CleanupUpgradeLab
{
    private static void Require(bool ok,string detail)
    {
        if(!ok)throw new InvalidOperationException(detail);
    }

    public static int Main(string[] args)
    {
        Guid id;
        if(args.Length!=3 || (args[2]!="11" && args[2]!="15") || !Guid.TryParseExact(args[1],"N",out id) || id==Guid.Empty ||
            args[0]!="wsmci"+args[1].Substring(0,12) ||
            !String.Equals(Environment.UserName,args[0],StringComparison.OrdinalIgnoreCase))return 2;
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using(var identity=WindowsIdentity.GetCurrent()){
            Require(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
                String.Equals(Path.GetFileName(profile),args[0],StringComparison.OrdinalIgnoreCase) &&
                String.Equals(local,Path.Combine(profile,"AppData","Local"),StringComparison.OrdinalIgnoreCase),
                "Isolated local standard user required.");
        }
        string folder=Path.Combine(local,"Temp","winquora-upgrade-"+args[1]);
        string file=Path.Combine(folder,"legacy.tmp");
        var bytes=Enumerable.Range(0,65536).Select(i=>(byte)(id.ToByteArray()[i%16]^(i%251))).ToArray();
        var created=new DateTime(2020,1,1,12,34,56,DateTimeKind.Utc);
        var modified=created.AddDays(2);
#if LEGACY
        Require(!Directory.Exists(folder) && !Directory.Exists(StorageCleanup.BackupDirectory),"Fresh fixture required.");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(file,bytes);
        File.SetCreationTimeUtc(file,created);
        File.SetLastWriteTimeUtc(file,modified);
        var plan=StorageCleanup.Preview(CancellationToken.None);
        var choice=plan.Candidates.Single(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
        var item=StorageCleanup.Apply(plan,new[]{choice},CancellationToken.None).Items.Single();
        Require(item.State=="Removed" && File.Exists(item.BackupPath) && !File.Exists(file),"Legacy archive creation failed.");
        Console.WriteLine("PASS alpha."+args[2]+" created its own cleanup journal and archive.");
#else
        var item=StorageCleanup.History().Single(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
        Require(item.CanRestore && !File.Exists(file),"Legacy history could not be reopened.");
        var verified=StorageCleanup.VerifyBackup(item,CancellationToken.None);
        bool expectRawHash=args[2]=="15";
        Require(verified.ArchiveVerified && verified.RawArchiveHashVerified==expectRawHash && (item.BackupHash!=null)==expectRawHash,
            "Legacy content verification or raw-hash compatibility failed.");
        Require(StorageCleanup.Restore(item).State=="Restored" && File.ReadAllBytes(file).SequenceEqual(bytes) &&
            File.GetCreationTimeUtc(file)==created && File.GetLastWriteTimeUtc(file)==modified &&
            StorageCleanup.History().Single(c=>c.ItemId==item.ItemId).State=="Restored","Legacy restoration mismatch.");
        Console.WriteLine("PASS alpha."+args[2]+" backup restored with exact bytes and timestamps. Raw archive hash "+
            (expectRawHash?"verified.":"unavailable in legacy journal."));
#endif
        return 0;
    }
}
