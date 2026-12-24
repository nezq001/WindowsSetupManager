using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Principal;
using Microsoft.Win32;
using Wsm;

internal static class CleanupUpgradeLab
{
    private static void Require(bool ok,string detail)
    {
        if(!ok)throw new InvalidOperationException(detail);
    }

    private const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunCommand=@"%SystemRoot%\System32\cmd.exe /c exit 0";

    public static int Main(string[] args)
    {
        Guid id;
        if(args.Length!=3 || (args[2]!="11" && args[2]!="15" && args[2]!="20") || !Guid.TryParseExact(args[1],"N",out id) || id==Guid.Empty ||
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
        string excludedFile=Path.Combine(folder,"excluded.tmp");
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
        string registryName="Winquora CI legacy startup "+args[1];
        using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
            Require(key.GetValue(registryName,null,RegistryValueOptions.DoNotExpandEnvironmentNames)==null,"Legacy registry fixture collision.");
            key.SetValue(registryName,RunCommand,RegistryValueKind.ExpandString);
        }
        var run=StartupManager.List().Single(entry=>entry.Name==registryName);
        StartupManager.Disable(run,true);
        Require(StartupManager.List().Single(entry=>entry.Name==registryName).BackupId.HasValue,"Legacy registry journal missing after disable.");
#if LEGACY20
        File.WriteAllBytes(excludedFile,bytes);
        File.SetCreationTimeUtc(excludedFile,created);
        File.SetLastWriteTimeUtc(excludedFile,modified);
        var excludedPreview=StorageCleanup.Preview(CancellationToken.None);
        var excluded=StorageCleanup.Exclude(excludedPreview,excludedPreview.Candidates.Single(c=>c.Path==excludedFile));
        Require(excluded.Path==excludedFile&&StorageCleanup.Exclusions().IsAvailable&&
            !StorageCleanup.Preview(CancellationToken.None).Candidates.Any(c=>c.Path==excludedFile),"Published alpha.20 exclusion fixture failed.");
#endif
        Console.WriteLine("PASS alpha."+args[2]+" created its own cleanup journal and archive.");
#else
        var item=StorageCleanup.History().Single(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
        Require(item.CanRestore && !File.Exists(file),"Legacy history could not be reopened.");
        var verified=StorageCleanup.VerifyBackup(item,CancellationToken.None);
        bool expectRawHash=args[2]!="11";
        Require(verified.ArchiveVerified && verified.RawArchiveHashVerified==expectRawHash && (item.BackupHash!=null)==expectRawHash,
            "Legacy content verification or raw-hash compatibility failed.");
        Require(StorageCleanup.Restore(item).State=="Restored" && File.ReadAllBytes(file).SequenceEqual(bytes) &&
            File.GetCreationTimeUtc(file)==created && File.GetLastWriteTimeUtc(file)==modified &&
            StorageCleanup.History().Single(c=>c.ItemId==item.ItemId).State=="Restored","Legacy restoration mismatch.");
        var exclusions=StorageCleanup.Exclusions();
        if(args[2]=="20"){
            Require(exclusions.IsAvailable&&exclusions.Records.Length==1&&exclusions.Records[0].Path==excludedFile&&
                File.ReadAllBytes(excludedFile).SequenceEqual(bytes)&&
                !StorageCleanup.Preview(CancellationToken.None).Candidates.Any(c=>c.Path==excludedFile),"Published alpha.20 exclusion no longer protects its exact path.");
            StorageCleanup.RemoveExclusion(exclusions.Records[0]);
            exclusions=StorageCleanup.Exclusions();
            Require(exclusions.IsAvailable&&exclusions.Records.Length==0&&
                StorageCleanup.Preview(CancellationToken.None).Candidates.Any(c=>c.Path==excludedFile)&&File.ReadAllBytes(excludedFile).SequenceEqual(bytes),"Published exclusion removal changed protected source or failed.");
            Console.WriteLine("PASS alpha.20 published exclusion record reopened and removed by the candidate.");
        }
        Require(exclusions.IsAvailable&&exclusions.Records.Length==0,"Legacy private backup root did not reopen for exclusions.");
        var fresh=StorageCleanup.Preview(CancellationToken.None);
        var choice=fresh.Candidates.Single(c=>String.Equals(c.Path,file,StringComparison.OrdinalIgnoreCase));
        var exclusion=StorageCleanup.Exclude(fresh,choice);
        Require(StorageCleanup.Exclusions().Records.Single().Id==exclusion.Id&&
            !StorageCleanup.Preview(CancellationToken.None).Candidates.Any(c=>c.Path==file),"Exact-path exclusion failed in upgraded backup root.");
        StorageCleanup.RemoveExclusion(StorageCleanup.Exclusions().Records.Single());
        Require(StorageCleanup.Exclusions().IsAvailable&&StorageCleanup.Exclusions().Records.Length==0&&
            StorageCleanup.Preview(CancellationToken.None).Candidates.Any(c=>c.Path==file)&&File.ReadAllBytes(file).SequenceEqual(bytes)&&
            StorageCleanup.History().Single(c=>c.ItemId==item.ItemId).State=="Restored","Legacy history or restored file changed during new exclusion management.");
        Console.WriteLine("PASS alpha."+args[2]+" original private backup root supports candidate exclusion creation and removal.");
        string registryName="Winquora CI legacy startup "+args[1];
        var run=StartupManager.List().Single(entry=>entry.Name==registryName);
        Require(run.BackupId.HasValue&&run.State=="Disabled"&&run.Kind=="ExpandString"&&run.Command==RunCommand,"Published Run journal could not be reopened exactly.");
        StartupManager.Restore(run,true);
        using(var key=Registry.CurrentUser.OpenSubKey(RunKey,true)){
            Require(key.GetValueKind(registryName)==RegistryValueKind.ExpandString&&Object.Equals(key.GetValue(registryName,null,RegistryValueOptions.DoNotExpandEnvironmentNames),RunCommand)&&
                !StartupManager.List().Single(entry=>entry.Name==registryName).BackupId.HasValue,"Published Run registration not restored exactly.");
            key.DeleteValue(registryName,true);
        }
        Console.WriteLine("PASS alpha."+args[2]+" legacy Run registry journal restored exact unexpanded value and type.");
        Console.WriteLine("PASS alpha."+args[2]+" backup restored with exact bytes and timestamps. Raw archive hash "+
            (expectRawHash?"verified.":"unavailable in legacy journal."));
#endif
        return 0;
    }
}
