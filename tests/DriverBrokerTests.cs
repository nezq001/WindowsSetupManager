using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Wsm;

internal static class DriverBrokerTests
{
    private static bool DisposableAdmin()
    {
        return Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
            new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string HashInf(string path)
    {
        using(var stream=File.OpenRead(path))using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
    }

    private static void AssertNoMatchingDevice(string inf)
    {
        using(var query=new ManagementObjectSearcher(@"root\cimv2","SELECT DeviceID,HardwareID,CompatibleID FROM Win32_PnPEntity WHERE Present=True"))
        using(var rows=query.Get())foreach(ManagementObject row in rows)using(row){
            string[] ids=(row["HardwareID"] as string[]??new string[0]).Concat(row["CompatibleID"] as string[]??new string[0]).ToArray();
            if(InfModels.MatchingId(inf,ids)!=null)throw new InvalidOperationException("A matching reference monitor is present; stage-only fixture refused.");
        }
    }

    private static void PublishReferenceMonitor(string original)
    {
        if(!DisposableAdmin())return;
        AssertNoMatchingDevice(original);
        string root=DriverStage.WorkspaceRoot();
        string work=Path.Combine(root,"fixture-"+Guid.NewGuid().ToString("N"));
        DriverBackup.NewDirectory(work,true);
        try{
            foreach(string path in Directory.GetFiles(Path.GetDirectoryName(original))){
                string target=Path.Combine(work,Path.GetFileName(path));
                using(var input=DriverBackup.OpenRegular(path,true))using(var output=DriverBackup.NewFile(target,true))input.CopyTo(output);
            }
            string verified=DriverStage.VerifyPackage(work,"Monitor",@"MONITOR\DELD0DA");
            AssertNoMatchingDevice(verified);
            string hash=HashInf(verified);
            RegistryDriverJournal.RecordPublication("fixture|Monitor test|"+hash+"|?",false);
            if(!RegistryDriverJournal.PublicationReport(true).Contains("Publication unconfirmed"))
                throw new InvalidDataException("Unfinished publication reported as verified.");
            PreparedDriver published=DriverStage.PublishVerifiedInf(verified,"Monitor test");
            string audit=RegistryDriverJournal.PublicationReport(true);
            if(!audit.Contains(hash)||!audit.Contains("Verified in Driver Store • "+published.Inf))
                throw new InvalidDataException("Missing publication audit.");
            string systemInf=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF",published.Inf);
            if(!String.Equals(published.Hash,hash,StringComparison.Ordinal)||!String.Equals(HashInf(systemInf),hash,StringComparison.Ordinal))
                throw new InvalidDataException("Published signed monitor INF differs from the verified source.");
            AssertNoMatchingDevice(verified);
            Console.WriteLine("PASS disposable Windows stage-only signed monitor: exact published INF "+published.Inf+", source/INF/DriverStore SHA256 "+published.Hash+"; no matching device, no device binding.");
        }finally{
            DriverBackup.CheckCleanupTree(work);
            Directory.Delete(work,true);
        }
    }

    private static void VerifyDelayedObservation()
    {
        var row=new DriverJournalRecord {Id=Guid.NewGuid(),Phase="InstallAccepted",Status="Unavailable"};
        int waits=0;
        if(DriverHost.VerifyChange(row.Id,false,id=>row,ms=>{ waits++; row.Status="Installed"; })!=0 || waits!=1)
            throw new Exception("Delayed installation observation failed.");
        row.Phase="RollbackAccepted";
        row.Status="RollbackNotApplied";
        waits=0;
        if(DriverHost.VerifyChange(row.Id,true,id=>row,ms=>waits++)!=1 || waits!=5)
            throw new Exception("Unverified rollback did not stop within the retry limit.");
        Action<int> unexpected=ms=>{throw new Exception("Unexpected verification retry.");};
        row.Status="Drift";
        if(DriverHost.VerifyChange(row.Id,true,id=>row,unexpected)!=1)
            throw new Exception("Conflicting binding accepted.");
        row.NeedReboot=true;
        if(DriverHost.VerifyChange(row.Id,true,id=>row,unexpected)!=3010)
            throw new Exception("Lost restart request.");
        Console.WriteLine("PASS bounded driver observation, conflict and reboot handling.");
    }

    private static void VerifyBindingPolicy()
    {
        var c=new DriverCandidate {
            ClassGuid=DriverTicket.ClassId("Net"),Instance=@"PCI\VEN_1AF4&DEV_1041&SUBSYS_11001AF4&REV_01\3&11583659&0&18",
            CurrentProvider="Red Hat, Inc.",Provider="Red Hat, Inc.",CurrentSection="kvmnet6.ndi",Section="kvmnet6.ndi",
            CurrentVersion="100.101.104.28500",Version="100.103.104.30200",
            CurrentHash="1F3D96F255FD38EFD0EC6C0474F1D14A82D3DED8A326D5D2383E97E26CCFC3E7",
            Hash="60F7C0FF6815B6EDC7A8ACF2B46B83C4605DDFBACBCD74B15C9D9653159A3A45"
        };
        if(!DriverTicket.BindingPlatform(1,0,0x8664) || DriverTicket.BindingPlatform(3,0,0x8664) ||
            DriverTicket.BindingPlatform(2,0,0x8664) || DriverTicket.BindingPlatform(0,0,0x8664) ||
            DriverTicket.BindingPlatform(1,0x8664,0xaa64) || DriverTicket.BindingPlatform(1,0,0xaa64) ||
            DriverTicket.BindingPlatform(1,0x14c,0x8664) || DriverTicket.BindingPlatform(1,0,0))
            throw new Exception("Driver binding requires native AMD64 Windows client.");
        if(!DriverTicket.ValidatedBinding(c,26100)||DriverTicket.ValidatedBinding(c,26200))
            throw new Exception("NetKVM reference build policy failed.");
        foreach(Action<DriverCandidate> change in new Action<DriverCandidate>[] {
            x=>x.ClassGuid=DriverTicket.ClassId("Display"),x=>x.Instance=x.Instance.Replace("REV_01","REV_02"),
            x=>x.Instance=x.Instance.Replace("1041","10410"),x=>x.Provider="Other",x=>x.CurrentProvider=null,
            x=>x.Section="other",x=>x.CurrentSection=null,x=>x.Version="0",x=>x.CurrentVersion=null,
            x=>x.Hash=x.CurrentHash,x=>x.CurrentHash=x.Hash,x=>x.ProblemCode=28
        }){
            var altered=c.WithOriginalInf("oem3.inf");
            change(altered);
            if(DriverTicket.ValidatedBinding(altered,26100))throw new Exception("Unverified transition accepted.");
        }
        var local=new MixedDriverEntry{Kind="local"};
        DriverHost.RequireLocalPlan(new[]{local});
        foreach(string source in new[]{"wua","vendor","unknown"}){
            try{DriverHost.RequireLocalPlan(new[]{local,new MixedDriverEntry{Kind=source}});}
            catch(InvalidOperationException){continue;}
            throw new Exception("Mixed batch reached staging.");
        }
        Console.WriteLine("PASS exact NetKVM binding scope and mixed request rejection.");
    }

    public static void Main(string[] args)
    {
        VerifyBindingPolicy();
        VerifyDelayedObservation();
        VendorStageTests.Run();
        DriverBackupTests.Run();
        string dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-cab-test-"+Guid.NewGuid().ToString("N"))).FullName;
        try {
            if(args.Length==1) {
                Cabinet.Extract(args[0],dir);
                string original=DriverStage.VerifyPackage(dir,"Monitor",@"MONITOR\DELD0DA");
                DriverBackupTests.RealPackage(original);
                bool refused=false;
                try { DriverStage.VerifyPackage(dir,"Monitor",@"MONITOR\WSM_FAKE"); } catch(InvalidDataException){refused=true;}
                if(!refused) throw new InvalidDataException("Unmatched Hardware ID accepted");
                Console.WriteLine("PASS real OEM monitor package: catalog, current-platform models, positive and negative Hardware ID.");
                PublishReferenceMonitor(original);
            }
            foreach(string name in new[]{"..\\outside","C:\\escape.inf","dir/escape","NUL.txt","nested\\part:stream","foo.\\file","x\\..\\y"})
            {
                bool rejected=false;
                try {Cabinet.Destination(dir,name);} catch(InvalidDataException){rejected=true;}
                if(!rejected) throw new Exception("Unsafe archive entry accepted: "+name);
            }
            string payload=Path.Combine(dir,"probe.txt"), cab=Path.Combine(dir,"probe.cab");
            File.WriteAllText(payload,"WSM cabinet fixture");
            using(var proc=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"makecab.exe"),
                "\""+payload+"\" \""+cab+"\""){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true}))
            {proc.WaitForExit();if(proc.ExitCode!=0)throw new IOException("makecab failed");}
            string target=Directory.CreateDirectory(Path.Combine(dir,"out")).FullName;
            Cabinet.Extract(cab,target);
            if(File.ReadAllText(Path.Combine(target,"probe.txt"))!="WSM cabinet fixture") throw new InvalidDataException("CAB readback mismatch");
            if(!DriverStage.ValidOffer("11111111-1111-1111-1111-111111111111.3") ||
                new[]{null,"","bad","00000000-0000-0000-0000-000000000000.3","11111111-1111-1111-1111-111111111111.03","11111111-1111-1111-1111-111111111111.3 /install"}.Any(DriverStage.ValidOffer))
                throw new InvalidDataException("Offer parser");
            string wanted=@"PCI\VEN_10EC&DEV_8168\INSTANCE_A",other=@"PCI\VEN_10EC&DEV_8168\INSTANCE_B",hardware=@"PCI\VEN_10EC&DEV_8168";
            if(!DriverStage.TargetMatches(wanted,hardware,"Net",wanted,"Net",new[]{hardware},null) ||
                !DriverStage.TargetMatches(wanted,hardware,"Net",wanted.ToLowerInvariant(),"net",null,new[]{hardware}) ||
                DriverStage.TargetMatches(wanted,hardware,"Net",other,"Net",new[]{hardware},null) ||
                DriverStage.TargetMatches(wanted,hardware,"Net",wanted,"Display",new[]{hardware},null) ||
                DriverStage.TargetMatches(wanted,hardware,"Net",wanted,"Net",new[]{hardware+"7"},null) ||
                DriverStage.TargetMatches(wanted,hardware,"System",wanted,"System",new[]{hardware},new[]{@"PCI\CC_0604"}) ||
                !DriverStage.TargetMatches(wanted,hardware,"System",wanted,"System",new[]{hardware},new[]{@"PCI\CC_078000"}))
                throw new InvalidDataException("WUA target instance, class or hardware match");
            foreach(string badInf in new[]{"relative.inf",Path.Combine(dir,"outside.inf")}){
                bool rejected=false;
                try{DriverStage.PublishVerifiedInf(badInf,"Negative test");}catch(InvalidDataException){rejected=true;}
                if(!rejected)throw new InvalidDataException("INF outside the protected workspace accepted.");
            }
            Console.WriteLine("PASS Windows Update selection: exact instance, class, hardware/compatible ID, canonical revision and protected INF path.");
            if(DisposableAdmin()){
                string stage=Path.Combine(dir,"wua-cache");
                DriverBackup.NewDirectory(stage,true);
                string child=Directory.CreateDirectory(Path.Combine(stage,"content")).FullName;
                string copied=Path.Combine(child,"fixture.inf");
                File.WriteAllText(copied,"read-only check");
                if(DriverStage.VerifyTree(stage).Single()!=copied)throw new InvalidDataException("Protected cache tree missing file.");
                var acl=File.GetAccessControl(copied);
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid,null),FileSystemRights.Write,AccessControlType.Allow));
                File.SetAccessControl(copied,acl);
                bool rejected=false;
                try{DriverStage.VerifyTree(stage);}catch(InvalidDataException){rejected=true;}
                if(!rejected)throw new InvalidDataException("Unprotected WUA cache file accepted.");
                Console.WriteLine("PASS WUA-like inherited ACL tree and modified permissions refusal on disposable Windows runner.");
            }
            Console.WriteLine("PASS driver broker: Windows CAB roundtrip, entry boundaries, canonical update revision");
        } finally {Directory.Delete(dir,true);}
    }
}
