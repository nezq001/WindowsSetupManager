using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Text;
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

#if LEGACY_STARTUP_FOLDER || !LEGACY
    private static void StartupFolderUpgrade(string profile,string suffix,string release)
    {
        string root=Environment.GetFolderPath(Environment.SpecialFolder.Startup,Environment.SpecialFolderOption.Create);
        Require(!String.IsNullOrEmpty(root)&&Path.GetFullPath(root).StartsWith(Path.GetFullPath(profile).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase),
            "Isolated Startup folder required.");
        string first=Path.Combine(root,"winquora-upgrade-first-"+suffix+".url"),
            second=Path.Combine(root,"winquora-upgrade-second-"+suffix+".url"),
            sibling=Path.Combine(root,"winquora-upgrade-sibling-"+suffix+".lnk");
        byte[] bytes=Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=about:blank\r\n");
        var created=new DateTime(2021,1,2,3,4,5,DateTimeKind.Utc);var modified=created.AddDays(1);
        Func<string,string> acl=path=>File.GetAccessControl(path,AccessControlSections.Access|AccessControlSections.Owner).GetSecurityDescriptorSddlForm(AccessControlSections.Access|AccessControlSections.Owner);
#if LEGACY
        Require(!new[]{first,second,sibling}.Any(File.Exists)&&!Directory.Exists(StartupFolderManager.List().BackupDirectory),"Fresh Startup folder fixture required.");
        foreach(string path in new[]{first,second,sibling}){
            File.WriteAllBytes(path,bytes);File.SetCreationTimeUtc(path,created);File.SetLastWriteTimeUtc(path,modified);
        }
        Require(acl(first)==acl(sibling)&&acl(second)==acl(sibling),"Fixture original ACL mismatch.");
        var one=StartupFolderManager.Disable(StartupFolderManager.List().Entries.Single(e=>e.Path==first));
        Require(one.State==StartupFolderState.Disabled&&File.Exists(one.BackupPath)&&!File.Exists(first),"Legacy Startup folder disable failed.");
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(one.BackupPath),one.BackupId+".quarantine"),new byte[0]);
        var two=StartupFolderManager.Disable(StartupFolderManager.List().Entries.Single(e=>e.Path==second));
        Require(StartupFolderManager.Restore(StartupFolderManager.List().Entries.Single(e=>e.BackupId==two.BackupId)).State==StartupFolderState.Restored,
            "Legacy Startup folder restoration failed.");
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(two.BackupPath),two.BackupId+".restored"),new byte[0]);
        Require(File.Exists(second)&&!File.Exists(two.BackupPath)&&File.Exists(sibling),"Legacy torn Startup marker fixture failed.");
        Console.WriteLine("PASS alpha."+release+" created native Startup folder backups with legacy empty markers.");
#else
        var one=StartupFolderManager.List().Entries.Single(e=>e.Path==first&&e.BackupId!=null);
        Require(one.State==StartupFolderState.Disabled&&one.CanRestore&&File.Exists(one.BackupPath)&&!File.Exists(first),"Legacy quarantine could not be reviewed.");
        Require(StartupFolderManager.Restore(one).State==StartupFolderState.Restored&&File.Exists(first)&&!File.Exists(one.BackupPath),"Legacy quarantine restoration failed.");
        var two=StartupFolderManager.List().Entries.Single(e=>e.Path==second&&e.BackupId!=null);
        Require(two.State==StartupFolderState.RestorePending&&two.CanRestore&&File.Exists(second)&&!File.Exists(two.BackupPath),"Legacy completion marker could not be reviewed.");
        Require(StartupFolderManager.Restore(two).State==StartupFolderState.Restored,"Legacy completion finalization failed.");
        foreach(string path in new[]{first,second})Require(File.ReadAllBytes(path).SequenceEqual(bytes)&&File.GetCreationTimeUtc(path)==created&&
            File.GetLastWriteTimeUtc(path)==modified&&acl(path)==acl(sibling),"Legacy restored file evidence mismatch.");
        foreach(string path in new[]{first,second,sibling})File.Delete(path);
        Console.WriteLine("PASS alpha."+release+" published Startup Folder records recovered with exact bytes, times and ACL.");
#endif
    }
#endif

    public static int Main(string[] args)
    {
        Guid id;
        if(args.Length!=3 || !new[]{"11","15","20","23","24","26","28"}.Contains(args[2]) || !Guid.TryParseExact(args[1],"N",out id) || id==Guid.Empty ||
            args[0]!="wsmci"+args[1].Substring(0,12) ||
            !String.Equals(Environment.UserName,args[0],StringComparison.OrdinalIgnoreCase))return 2;
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using(var identity=WindowsIdentity.GetCurrent()){
            Require(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
                String.Equals(Path.GetFileName(profile),args[0],StringComparison.OrdinalIgnoreCase) &&
                String.Equals(local,Path.Combine(profile,"AppData","Local"),StringComparison.OrdinalIgnoreCase),
                "Isolated local standard user required.");
            string lab=Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'));
            string marker=Path.Combine(lab,"hosted-fixture.id");
            Require(String.Equals(Path.GetFileName(lab),"cleanup-upgrade-"+args[1],StringComparison.OrdinalIgnoreCase)&&
                File.Exists(marker)&&(File.GetAttributes(marker)&FileAttributes.ReparsePoint)==0&&new FileInfo(marker).Length<=256&&
                File.ReadAllText(marker)==args[1]+"|"+identity.User.Value,"Hosted upgrade launcher evidence required.");
        }
        string folder=Path.Combine(local,"Temp","winquora-upgrade-"+args[1]);
        string file=Path.Combine(folder,"legacy.tmp");
        string excludedFile=Path.Combine(folder,"excluded.tmp");
        string tornFile=Path.Combine(folder,"legacy-restored.tmp");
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
#if LEGACY_STARTUP_FOLDER
        File.WriteAllBytes(tornFile,bytes);File.SetCreationTimeUtc(tornFile,created);File.SetLastWriteTimeUtc(tornFile,modified);
        var tornPreview=StorageCleanup.Preview(CancellationToken.None);
        var torn=StorageCleanup.Apply(tornPreview,new[]{tornPreview.Candidates.Single(c=>c.Path==tornFile)},CancellationToken.None).Items.Single();
        Require(torn.State=="Removed"&&StorageCleanup.Restore(StorageCleanup.History().Single(i=>i.ItemId==torn.ItemId)).State=="Restored",
            "Published restored-marker fixture creation failed.");
        File.WriteAllBytes(Path.ChangeExtension(torn.BackupPath,".restored"),new byte[0]);
        StartupFolderUpgrade(profile,args[1],args[2]);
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
        bool startupFolderJournal=new[]{"23","24","26","28"}.Contains(args[2]);
        if(startupFolderJournal){
            var torn=StorageCleanup.History().Single(i=>i.Path==tornFile);
            Require(torn.State=="RestorePending"&&torn.CanRestore&&File.Exists(tornFile),"Published torn cleanup marker could not be reviewed.");
            Require(StorageCleanup.Restore(torn).State=="Restored"&&File.ReadAllBytes(tornFile).SequenceEqual(bytes)&&
                File.GetCreationTimeUtc(tornFile)==created&&File.GetLastWriteTimeUtc(tornFile)==modified&&
                File.ReadAllBytes(Path.ChangeExtension(torn.BackupPath,".restored")).SequenceEqual(new byte[]{1}),
                "Published torn cleanup marker finalization failed.");
            Console.WriteLine("PASS alpha."+args[2]+" published torn cleanup marker finalized without replacing original.");
        }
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
        if(startupFolderJournal)StartupFolderUpgrade(profile,args[1],args[2]);
        Console.WriteLine("PASS alpha."+args[2]+" backup restored with exact bytes and timestamps. Raw archive hash "+
            (expectRawHash?"verified.":"unavailable in legacy journal."));
#endif
        return 0;
    }
}
