using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Reflection;
using System.Runtime.InteropServices;
using Wsm;

internal static class DriverBackupTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern bool CreateHardLinkW(string file,string existing,IntPtr reserved);
    private static void Check(bool accepted,string name)
    { if(!accepted)throw new InvalidDataException(name); }
    private static void Reject(Action action,string name)
    {
        try{action();}catch(InvalidDataException){return;}
        throw new InvalidDataException("Accepted "+name);
    }
    private static string Digest(string path){
        using(var file=File.OpenRead(path))using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
    }
    private static DriverCandidate Candidate(string path)
    {
        return new DriverCandidate{Instance=@"MONITOR\WSM_FIXTURE\INSTANCE",ClassGuid="4d36e96e-e325-11ce-bfc1-08002be10318",
            CurrentInf="oem1.inf",CurrentHash=Digest(path),CurrentVersion="1.0.0.0",CurrentProvider="Original",
            CurrentSection="Install",Inf="oem2.inf",Hash=new string('1',64),Version="2.0.0.0",
            Provider="Target",Section="Install",Signer="Fixture",Rank=0};
    }
    private static void SecureDirectory(string path)
    {
        typeof(DriverBackup).GetMethod("NewDirectory",BindingFlags.Static|BindingFlags.NonPublic)
            .Invoke(null,new object[]{path,true,false});
    }
    internal static void Run()
    {
        string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-backup-test-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            string source=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;
            string sub=Directory.CreateDirectory(Path.Combine(source,"data","de-DE")).FullName;
            string inf=Path.Combine(source,"driver.inf"),asset=Path.Combine(sub,"driver.dll");
            File.WriteAllText(inf,"INF fixture");
            File.WriteAllText(asset,"Driver file fixture");
            File.WriteAllBytes(Path.Combine(source,"empty.txt"),new byte[0]);
            var candidate=Candidate(inf);
            string item=Directory.CreateDirectory(Path.Combine(root,"snapshot")).FullName;
            string digest=DriverBackup.SnapshotPackage(inf,item,candidate,false);
            string saved=DriverBackup.VerifySnapshot(item,candidate,digest,false);
            Check(File.ReadAllText(saved)=="INF fixture","Copied INF unreadable.");
            string savedAsset=Path.Combine(item,"payload","data","de-DE","driver.dll");
            Check(Digest(savedAsset)==Digest(asset),"Nested backup file hash mismatch.");
            candidate.CurrentHash=new string('0',64);
            Reject(()=>DriverBackup.VerifySnapshot(item,candidate,digest,false),"changed original identity");
            candidate.CurrentHash=Digest(inf);
            Reject(()=>DriverBackup.VerifySnapshot(item,candidate,new string('0',64),false),"changed manifest digest");
            File.WriteAllText(savedAsset,"Driver file fixturE");
            Reject(()=>DriverBackup.VerifySnapshot(item,candidate,digest,false),"modified backup content");
            File.Copy(asset,savedAsset,true);
            string unexpected=Path.Combine(item,"payload","unexpected.bin");
            File.WriteAllText(unexpected,"Extra file");
            Reject(()=>DriverBackup.VerifySnapshot(item,candidate,digest,false),"unexpected backup file");
            File.Delete(unexpected);
            Check(DriverBackup.VerifySnapshot(item,candidate,digest,false)==saved,"Recovered fixture differs.");
            File.Delete(savedAsset);
            if(!CreateHardLinkW(savedAsset,asset,IntPtr.Zero))throw new System.ComponentModel.Win32Exception();
            Reject(()=>DriverBackup.VerifySnapshot(item,candidate,digest,false),"hard-linked backup file");
            Console.WriteLine("PASS driver backup: nested files, empty file, exact INF, package digest, stale identity, tampered, extra or linked file.");

            // This path is only exercised on a temporary disposable GitHub-hosted
            // runner. On a developer computer the unprivileged tests never invoke UAC.
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
                new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)){
                string secured=Path.Combine(root,"protected");
                SecureDirectory(secured);
                string secureDigest=DriverBackup.SnapshotPackage(inf,secured,candidate,true);
                string verified=DriverBackup.VerifySnapshot(secured,candidate,secureDigest,true);
                Check(File.Exists(verified),"Protected backup missing.");
                var acl=File.GetAccessControl(verified);
                acl.SetAccessRuleProtection(false,true);
                File.SetAccessControl(verified,acl);
                Reject(()=>DriverBackup.VerifySnapshot(secured,candidate,secureDigest,true),"unprotected backup file");
                Console.WriteLine("PASS protected backup: administrator/SYSTEM ACL, protected file creation, refusal after ACL change.");
            }
        }finally{Directory.Delete(root,true);}
    }

    internal static void RealPackage(string sourceInf)
    {
        if(!VendorSignature.InfMatches(sourceInf,"Monitor"))throw new InvalidDataException("Unsigned backup fixture.");
        string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-backup-monitor-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            var candidate=Candidate(sourceInf);
            string digest=DriverBackup.SnapshotPackage(sourceInf,root,candidate,false);
            string saved=DriverBackup.VerifySnapshot(root,candidate,digest,false);
            Check(VendorSignature.InfMatches(saved,"Monitor"),"Copied catalog verification failed.");
            Console.WriteLine("PASS real signed monitor original, backup and copied catalog verification.");
        }finally{Directory.Delete(root,true);}
    }
}
