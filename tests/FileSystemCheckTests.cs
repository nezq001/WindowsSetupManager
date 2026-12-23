using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Wsm;

internal static class FileSystemCheckTests
{
    private static readonly Guid VolumeId=new Guid("12b51488-1254-4d00-9ef1-a820fde46e92");
    private const string Root=@"X:\";
    private const string Executable=@"C:\Windows\System32\chkdsk.exe";
    private static void Check(bool value,string label)
    {
        if(!value)throw new InvalidOperationException(label);
        Console.WriteLine("PASS filesystem check: "+label);
    }
    private static void Reject(Action action,string label)
    {
        try{action();}
        catch(ArgumentException){Check(true,label);return;}
        catch(InvalidOperationException){Check(true,label);return;}
        catch(UnauthorizedAccessException){Check(true,label);return;}
        catch(IOException){Check(true,label);return;}
        throw new InvalidOperationException("Accepted: "+label);
    }
    private static StorageVolumeInfo Volume(string root=Root,DriveType kind=DriveType.Fixed,string format="NTFS",long total=1000)
    {
        return StorageVolumeInventory.FromSizes(root,kind,format,total,total/2,total/2);
    }
    private static FileSystemCheckSnapshot Snapshot()
    {
        return new FileSystemCheckSnapshot{Root=Root,Kind=DriveType.Fixed,FileSystem="NTFS",SerialNumber=0x1234abcd,
            CapacityBytes=1000,VolumeId=VolumeId,DeviceMapping=@"\Device\HarddiskVolume10"};
    }
    private static FileSystemCheckResult Completed(int exit)
    {
        return new FileSystemCheckResult{Outcome=FileSystemCheckOutcome.Completed,ProcessStarted=true,ProcessExited=true,
            ExitCode=exit,OutputComplete=true,StandardOutput="fixture standard output",StandardError="fixture standard error"};
    }

    private sealed class ThrowReader : TextReader
    {
        public override int Read(char[] buffer,int index,int count){throw new IOException("fixture pipe read failed");}
    }
    private sealed class CheckProcess : IFileSystemCheckProcess
    {
        internal bool ExitOnWait=true,Exited,FailKill,InputClosed,PipesClosed,Disposed;
        internal int Kills,Code=3,WaitCalls;
        internal Action OnWait;
        internal TextReader Stdout=new StringReader("fixture output"),Stderr=new StringReader("fixture error");
        public TextReader Output {get{return Stdout;}}
        public TextReader Error {get{return Stderr;}}
        public void CloseInput(){InputClosed=true;}
        public bool WaitForExit(int milliseconds)
        {
            WaitCalls++;
            if(OnWait!=null)OnWait();
            if(ExitOnWait)Exited=true;
            return Exited;
        }
        public bool HasExited {get{return Exited;}}
        public int ExitCode {get{if(!Exited)throw new InvalidOperationException("Fixture process is running.");return Code;}}
        public void Kill()
        {
            Kills++;
            if(FailKill)throw new IOException("fixture kill failed");
            Exited=true;Code=-1;
        }
        public void CloseOutputPipes(){PipesClosed=true;}
        public void Dispose(){Disposed=true;Stdout.Dispose();Stderr.Dispose();}
    }

    internal static void Run()
    {
        Check(FileSystemCheck.CanonicalRoot(@"x:\")==Root,"canonical drive letter and root");
        foreach(string invalid in new[]{null,"","X:",@"X:/",@"X:\folder",@"\\server\share\",@"\\?\X:\",@"X:\/f",@" X:\","X:\\\n",@"1:\",@"Ｘ:\"})
            Reject(()=>FileSystemCheck.CanonicalRoot(invalid),"non-root or non-ASCII drive argument refused");
        Check(FileSystemCheck.Eligible(Volume())&&FileSystemCheck.Eligible(Volume(Root,DriveType.Removable,"exFAT"))&&
            FileSystemCheck.Eligible(Volume(Root,DriveType.Fixed,"FAT32"))&&FileSystemCheck.Eligible(Volume(Root,DriveType.Fixed,"FAT")),
            "supported ready local fixed/removable filesystems");
        Check(!FileSystemCheck.Eligible(Volume(Root,DriveType.Network,"NTFS"))&&!FileSystemCheck.Eligible(Volume(Root,DriveType.CDRom,"NTFS"))&&
            !FileSystemCheck.Eligible(Volume(Root,DriveType.Fixed,"ReFS"))&&!FileSystemCheck.Eligible(Volume(Root,DriveType.Fixed,"RAW")),
            "remote or unsupported filesystem volumes are refused");
        Check(!FileSystemCheck.Eligible(new StorageVolumeInfo{Name=Root,Kind=DriveType.Removable,Error="fixture volume not ready"}),
            "not-ready volume cannot be checked");

        Check(FileSystemCheck.ParseVolumePath(@"\\?\Volume{"+VolumeId.ToString("D")+@"}\")==VolumeId,"volume GUID parsed strictly");
        Reject(()=>FileSystemCheck.ParseVolumePath(@"\\?\Volume{not-a-guid}\"),"malformed volume GUID refused");
        Reject(()=>FileSystemCheck.ParseVolumePath(@"\\?\X:\"),"drive alias cannot masquerade as volume GUID");
        Check(FileSystemCheck.DirectMappingMatches(@"\Device\HarddiskVolume10",@"\device\harddiskvolume10"),
            "drive and volume direct mappings match");
        Check(!FileSystemCheck.DirectMappingMatches(@"\??\C:\folder",@"\Device\HarddiskVolume10")&&
            !FileSystemCheck.DirectMappingMatches(@"\Device\HarddiskVolume10",@"\Device\HarddiskVolume11")&&
            !FileSystemCheck.DirectMappingMatches(@"\Device\Mup\server\share",@"\Device\Mup\server\share"),
            "SUBST, changed and network mappings refused");

        var preview=FileSystemCheck.PrepareCore(Volume(),root=>Snapshot());
        Check(preview.Root==Root&&preview.FileSystem=="NTFS"&&preview.SerialNumber==0x1234abcd&&
            preview.CapacityBytes==1000&&preview.VolumeId==VolumeId,"preview captures actual filesystem, serial, capacity and volume GUID");
        var different=Snapshot();different.CapacityBytes=2000;
        Reject(()=>FileSystemCheck.PrepareCore(Volume(),root=>different),"changed inventory capacity requires a fresh preview");
        different=Snapshot();different.FileSystem="exFAT";
        Reject(()=>FileSystemCheck.PrepareCore(Volume(),root=>different),"changed inventory filesystem requires a refresh");
        different=Snapshot();different.Kind=DriveType.Removable;
        Reject(()=>FileSystemCheck.PrepareCore(Volume(),root=>different),"changed drive type requires a refresh");

        var command=FileSystemCheck.StartInfo(Executable,Root);
        Check(command.FileName==Executable&&command.Arguments=="X:"&&command.WorkingDirectory==@"C:\Windows\System32"&&
            !command.UseShellExecute&&command.CreateNoWindow&&command.RedirectStandardInput&&command.RedirectStandardOutput&&
            command.RedirectStandardError&&command.EnvironmentVariables["PATH"]==@"C:\Windows\System32",
            "exact executable, single drive argument, no shell, redirected closed-input design");
        Reject(()=>FileSystemCheck.StartInfo(@"C:\Temp\chkdsk.exe",Root),"arbitrary executable directory refused");
        Reject(()=>FileSystemCheck.StartInfo(@"C:\Windows\System32\cmd.exe",Root),"arbitrary system executable refused");
        Reject(()=>FileSystemCheck.StartInfo(Executable,@"X:\ /f"),"injected repair switch refused");
        Reject(()=>FileSystemCheck.StartInfo(Executable,@"X:\ /scan"),"injected online scan switch refused");

        int calls=0,reads=0;
        Func<ProcessStartInfo,CancellationToken,TimeSpan,FileSystemCheckResult> fakeRun=(start,token,limit)=>{
            calls++;
            Check(start.FileName==Executable&&start.Arguments=="X:"&&!start.UseShellExecute,
                "fake launcher receives exact read-only check plan");
            return Completed(0);
        };
        Reject(()=>FileSystemCheck.RunCore(preview,()=>false,root=>Snapshot(),()=>Executable,fakeRun,CancellationToken.None,TimeSpan.Zero),
            "non-elevated execution refused");
        foreach(Action<FileSystemCheckSnapshot> change in new Action<FileSystemCheckSnapshot>[]{
            item=>item.SerialNumber++,item=>item.CapacityBytes++,item=>item.FileSystem="exFAT",item=>item.Kind=DriveType.Removable,
            item=>item.VolumeId=Guid.NewGuid(),item=>item.DeviceMapping=@"\Device\HarddiskVolume11",item=>item.Root=@"Y:\"}){
            var swapped=Snapshot();change(swapped);
            Reject(()=>FileSystemCheck.RunCore(preview,()=>true,root=>swapped,()=>Executable,fakeRun,CancellationToken.None,TimeSpan.Zero),
                "stale volume identity refused immediately before launch");
        }
        Check(calls==0,"stale and unauthorized previews cause no process launch");
        var canceled=FileSystemCheck.RunCore(preview,()=>true,root=>{reads++;return Snapshot();},()=>Executable,fakeRun,
            new CancellationToken(true),TimeSpan.Zero);
        Check(canceled.Outcome==FileSystemCheckOutcome.Cancelled&&!canceled.ProcessStarted&&reads==0&&calls==0,
            "pre-cancellation prevents identity read and launch");
        using(var cancellation=new CancellationTokenSource()){
            canceled=FileSystemCheck.RunCore(preview,()=>true,root=>{cancellation.Cancel();return Snapshot();},()=>Executable,
                fakeRun,cancellation.Token,TimeSpan.Zero);
            Check(canceled.Outcome==FileSystemCheckOutcome.Cancelled&&calls==0,"cancellation after identity recheck prevents launch");
        }
        var result=FileSystemCheck.RunCore(preview,()=>true,root=>{reads++;return Snapshot();},()=>Executable,fakeRun,CancellationToken.None,TimeSpan.Zero);
        Check(calls==1&&reads==2&&result.Outcome==FileSystemCheckOutcome.Completed&&result.VolumeVerifiedAfterExit&&result.ExitCode==0,
            "execution rechecks exact volume before launch and after natural exit");
        reads=0;
        result=FileSystemCheck.RunCore(preview,()=>true,root=>{
            var identity=Snapshot();if(++reads==2)identity.SerialNumber++;
            return identity;
        },()=>Executable,fakeRun,CancellationToken.None,TimeSpan.Zero);
        Check(!result.VolumeVerifiedAfterExit&&FileSystemCheck.Interpretation(result,true).Contains("uncertain"),
            "changed post-exit identity makes attribution uncertain");

        var process=new CheckProcess{Stdout=new StringReader(new string('a',80)),Stderr=new StringReader(new string('b',40)),Code=3};
        result=FileSystemProcessCapture.Run(command,CancellationToken.None,TimeSpan.FromSeconds(1),16,8,start=>process);
        Check(result.Outcome==FileSystemCheckOutcome.Completed&&result.ProcessStarted&&result.ProcessExited&&result.OutputComplete&&
            process.InputClosed&&process.Kills==0&&process.Disposed&&result.ExitCode==3&&
            result.StandardOutput.Length==16&&result.StandardError.Length==8&&result.StandardOutputTruncated&&result.StandardErrorTruncated,
            "both pipes drain with bounded retention and natural raw exit, no kill");
        result.VolumeVerifiedAfterExit=true;
        string report=FileSystemCheck.Report(preview,result,true);
        Check(report.Contains("Raw exit code: 3")&&report.Contains("0x00000003")&&
            report.Contains("retention limit reached")&&report.Contains(new string('a',16))&&report.Contains(new string('b',8)),
            "report preserves raw exit code, truncated capture and both output streams");

        using(var cancellation=new CancellationTokenSource()){
            process=new CheckProcess{ExitOnWait=false,OnWait=()=>cancellation.Cancel()};
            result=FileSystemProcessCapture.Run(command,cancellation.Token,TimeSpan.FromSeconds(1),64,64,start=>process);
            Check(result.Outcome==FileSystemCheckOutcome.Cancelled&&process.Kills==1&&result.ProcessExited&&result.ExitCode==-1&&
                result.StandardOutput=="fixture output"&&process.InputClosed,"cancellation stops only the owned check and preserves partial output");
            Check(FileSystemCheck.Interpretation(result,true).Contains("did not complete normally"),"killed exit code is not treated as natural completion");
        }
        process=new CheckProcess{ExitOnWait=false};
        result=FileSystemProcessCapture.Run(command,CancellationToken.None,TimeSpan.Zero,64,64,start=>process);
        Check(result.Outcome==FileSystemCheckOutcome.TimedOut&&process.Kills==1&&result.ProcessExited&&result.ExitCode==-1,
            "bounded timeout stops the owned check and reports timeout");

        process=new CheckProcess{ExitOnWait=false,FailKill=true};
        result=FileSystemProcessCapture.Run(command,CancellationToken.None,TimeSpan.Zero,64,64,start=>process);
        Check(result.Outcome==FileSystemCheckOutcome.TimedOut&&!result.ProcessExited&&!result.ExitCode.HasValue&&process.Kills==1&&
            result.Error.Contains("exit could not be confirmed"),"failed termination reports unconfirmed process exit");
        result=FileSystemProcessCapture.Run(command,CancellationToken.None,TimeSpan.Zero,64,64,
            start=>{throw new IOException("fixture launch failure");});
        Check(result.Outcome==FileSystemCheckOutcome.LaunchFailed&&!result.ProcessStarted&&!result.ExitCode.HasValue&&
            result.Error.Contains("fixture launch failure"),"process launch failure retains no fictitious exit code");
        process=new CheckProcess{Stdout=new ThrowReader(),Code=2};
        result=FileSystemProcessCapture.Run(command,CancellationToken.None,TimeSpan.FromSeconds(1),64,64,start=>process);
        Check(result.Outcome==FileSystemCheckOutcome.CaptureFailed&&result.ProcessExited&&result.ExitCode==2&&!result.OutputComplete&&
            process.Kills==0&&process.PipesClosed&&result.Error.Contains("fixture pipe read failed"),
            "failed output reader yields incomplete capture with raw native exit");
        int factories=0;
        result=FileSystemProcessCapture.Run(command,new CancellationToken(true),TimeSpan.Zero,64,64,start=>{factories++;return new CheckProcess();});
        Check(factories==0&&result.Outcome==FileSystemCheckOutcome.Cancelled&&!result.ProcessStarted,
            "pre-cancelled capture creates no process");

        result=Completed(0);result.VolumeVerifiedAfterExit=true;
        Check(FileSystemCheck.Interpretation(result,true).Contains("no errors detected in this pass"),"code zero is reported as a limited check observation");
        result.ExitCode=1;
        Check(FileSystemCheck.Interpretation(result,true).Contains("unexpected"),"code one is not claimed as a repair by this read-only invocation");
        result.ExitCode=2;Check(FileSystemCheck.Interpretation(result,true).Contains("skipped"),"code two receives read-only context");
        result.ExitCode=3;Check(FileSystemCheck.Interpretation(result,true).Contains("may have failed"),"code three retains ambiguous failure interpretation");
        result.ExitCode=99;Check(FileSystemCheck.Interpretation(result,true).Contains("unrecognized"),"unknown exit codes preserved");
    }
}
