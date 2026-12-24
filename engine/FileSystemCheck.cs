using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Wsm
{
    public sealed class FileSystemCheckSnapshot
    {
        public string Root {get;internal set;}
        public DriveType Kind {get;internal set;}
        public string FileSystem {get;internal set;}
        public uint SerialNumber {get;internal set;}
        public long CapacityBytes {get;internal set;}
        public Guid VolumeId {get;internal set;}
        internal string DeviceMapping {get;set;}

        internal bool Matches(FileSystemCheckSnapshot other)
        {
            return other!=null && Root==other.Root && Kind==other.Kind &&
                String.Equals(FileSystem,other.FileSystem,StringComparison.OrdinalIgnoreCase) &&
                SerialNumber==other.SerialNumber && CapacityBytes==other.CapacityBytes && VolumeId==other.VolumeId &&
                String.Equals(DeviceMapping,other.DeviceMapping,StringComparison.OrdinalIgnoreCase);
        }
    }

    public enum FileSystemCheckOutcome { LaunchFailed, Completed, Cancelled, TimedOut, CaptureFailed }

    public sealed class FileSystemCheckResult
    {
        public FileSystemCheckOutcome Outcome {get;internal set;}
        public bool ProcessStarted {get;internal set;}
        public bool ProcessExited {get;internal set;}
        public int? ExitCode {get;internal set;}
        public bool OutputComplete {get;internal set;}
        public bool StandardOutputTruncated {get;internal set;}
        public bool StandardErrorTruncated {get;internal set;}
        public bool VolumeVerifiedAfterExit {get;internal set;}
        public TimeSpan Elapsed {get;internal set;}
        public string StandardOutput {get;internal set;}
        public string StandardError {get;internal set;}
        public string Error {get;internal set;}

        internal FileSystemCheckResult()
        {
            StandardOutput="";StandardError="";Error="";
        }
    }

    public static class FileSystemCheck
    {
        internal static readonly TimeSpan CheckTimeout=TimeSpan.FromMinutes(5);
        internal const int StandardOutputLimit=256*1024, StandardErrorLimit=64*1024;

        public static bool Administrator
        {
            get{
                using(var identity=WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }
        internal static bool LocalKind(DriveType kind){return kind==DriveType.Fixed||kind==DriveType.Removable;}
        internal static bool SupportedFormat(string format)
        {
            return String.Equals(format,"NTFS",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(format,"FAT",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(format,"FAT32",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(format,"exFAT",StringComparison.OrdinalIgnoreCase);
        }
        internal static string CanonicalRoot(string root)
        {
            if(String.IsNullOrEmpty(root)||root.Length!=3||root[1]!=':'||root[2]!='\\'||
                !((root[0]>='A'&&root[0]<='Z')||(root[0]>='a'&&root[0]<='z')))
                throw new ArgumentException("A local drive-letter root is required.");
            return Char.ToUpperInvariant(root[0])+":\\";
        }
        public static bool Eligible(StorageVolumeInfo volume)
        {
            if(volume==null||!LocalKind(volume.Kind)||!SupportedFormat(volume.Format)||
                !volume.TotalBytes.HasValue||volume.TotalBytes.Value<=0||volume.Error!=null)return false;
            try{CanonicalRoot(volume.Name);return true;}
            catch(ArgumentException){return false;}
        }
        private static bool ValidSnapshot(FileSystemCheckSnapshot snapshot)
        {
            return snapshot!=null&&snapshot.Root==CanonicalRoot(snapshot.Root)&&LocalKind(snapshot.Kind)&&
                SupportedFormat(snapshot.FileSystem)&&snapshot.CapacityBytes>0&&snapshot.VolumeId!=Guid.Empty&&
                LocalDeviceMapping(snapshot.DeviceMapping);
        }

        public static FileSystemCheckSnapshot Prepare(StorageVolumeInfo selected)
        {
            if(!Administrator)throw new UnauthorizedAccessException("Read-only CHKDSK requires an elevated administrator session.");
            return PrepareCore(selected,ReadVolumeIdentity);
        }
        internal static FileSystemCheckSnapshot PrepareCore(StorageVolumeInfo selected,Func<string,FileSystemCheckSnapshot> read)
        {
            if(!Eligible(selected))throw new InvalidOperationException("A ready local fixed or removable volume with a supported file system is required.");
            string root=CanonicalRoot(selected.Name);
            var snapshot=read(root);
            if(!ValidSnapshot(snapshot)||snapshot.Root!=root||snapshot.Kind!=selected.Kind||
                !String.Equals(snapshot.FileSystem,selected.Format,StringComparison.OrdinalIgnoreCase)||
                snapshot.CapacityBytes!=selected.TotalBytes.Value)
                throw new InvalidOperationException("Volume inventory changed or volume identity is unavailable. Refresh volumes.");
            return snapshot;
        }

        public static FileSystemCheckResult Run(FileSystemCheckSnapshot preview,CancellationToken cancellation)
        {
            return RunCore(preview,()=>Administrator,ReadVolumeIdentity,SystemCheckExecutable,
                (start,token,timeout)=>FileSystemProcessCapture.Run(start,token,timeout,StandardOutputLimit,StandardErrorLimit,
                    specification=>new OwnedFileSystemCheckProcess(specification)),cancellation,CheckTimeout);
        }
        internal static FileSystemCheckResult RunCore(FileSystemCheckSnapshot preview,Func<bool> administrator,
            Func<string,FileSystemCheckSnapshot> read,Func<string> executable,
            Func<ProcessStartInfo,CancellationToken,TimeSpan,FileSystemCheckResult> run,CancellationToken cancellation,TimeSpan timeout)
        {
            if(cancellation.IsCancellationRequested)return CancelledBeforeStart();
            if(!administrator())throw new UnauthorizedAccessException("Read-only CHKDSK requires an elevated administrator session.");
            if(!ValidSnapshot(preview))throw new ArgumentException("Invalid volume check preview.");
            var start=StartInfo(executable(),preview.Root);
            if(cancellation.IsCancellationRequested)return CancelledBeforeStart();
            var current=read(preview.Root);
            if(!ValidSnapshot(current)||!preview.Matches(current))
                throw new InvalidOperationException("Volume identity changed. Refresh and approve a new preview.");
            if(cancellation.IsCancellationRequested)return CancelledBeforeStart();
            var result=run(start,cancellation,timeout);
            if(result==null)throw new IOException("Filesystem check returned no process result.");
            if(result.Outcome==FileSystemCheckOutcome.Completed&&result.ProcessExited){
                try{result.VolumeVerifiedAfterExit=preview.Matches(read(preview.Root));}
                catch(Exception){result.VolumeVerifiedAfterExit=false;}
            }
            return result;
        }

        internal static FileSystemCheckResult CancelledBeforeStart()
        {
            return new FileSystemCheckResult{Outcome=FileSystemCheckOutcome.Cancelled};
        }
        private static string SystemCheckExecutable()
        {
            // The process is x64. Resolve the OS system directory independently
            // of the process environment and accept only Windows\System32.
            string system=Environment.SystemDirectory;
            string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32");
            if(!String.Equals(system,expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The Windows System32 directory could not be verified.");
            string path=Path.Combine(system,"chkdsk.exe");
            if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new FileNotFoundException("The Windows CHKDSK executable is unavailable.");
            return path;
        }
        internal static ProcessStartInfo StartInfo(string executable,string root)
        {
            string canonical=CanonicalRoot(root);
            if(!Path.IsPathRooted(executable)||!String.Equals(Path.GetFileName(executable),"chkdsk.exe",StringComparison.OrdinalIgnoreCase)||
                !String.Equals(Path.GetFileName(Path.GetDirectoryName(executable)),"System32",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid Windows filesystem check executable.");
            var encoding=Encoding.GetEncoding(CultureInfo.InstalledUICulture.TextInfo.OEMCodePage);
            var start=new ProcessStartInfo(executable,canonical.Substring(0,2)){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(executable),
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
                StandardOutputEncoding=encoding,StandardErrorEncoding=encoding
            };
            start.EnvironmentVariables["PATH"]=Path.GetDirectoryName(executable);
            return start;
        }

        // Require both the mount manager volume GUID and the corresponding
        // current DOS-device mapping. A SUBST letter maps to a different target
        // and does not qualify as a direct local volume.
        internal static FileSystemCheckSnapshot ReadVolumeIdentity(string root)
        { return ReadMountedVolumeIdentity(root,true); }

        internal static FileSystemCheckSnapshot ReadMountedVolumeIdentity(string root,bool requireCheckFormat)
        {
            root=CanonicalRoot(root);
            uint previous;
            if(!SetThreadErrorMode(GetThreadErrorMode()|1u|0x8000u,out previous))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try{
                var drive=new DriveInfo(root);
                DriveType kind=drive.DriveType;
                if(!LocalKind(kind)||!drive.IsReady)
                    throw new InvalidOperationException("Volume is not a ready local fixed or removable drive.");
                string volumePath=VolumePath(root);
                Guid volumeId=ParseVolumePath(volumePath);
                string mapping=DirectMapping(root,volumePath);
                uint serial,maxComponent,flags;
                var format=new StringBuilder(261);
                if(!GetVolumeInformation(volumePath,null,0,out serial,out maxComponent,out flags,format,(uint)format.Capacity))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                ulong available,total,free;
                if(!GetDiskFreeSpaceEx(volumePath,out available,out total,out free))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if(total==0||total>Int64.MaxValue||String.IsNullOrWhiteSpace(format.ToString())||
                    (requireCheckFormat&&!SupportedFormat(format.ToString())))
                    throw new InvalidOperationException("Volume filesystem or capacity is unsupported.");
                string checkedPath=VolumePath(root);
                if(!String.Equals(volumePath,checkedPath,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(mapping,DirectMapping(root,checkedPath),StringComparison.OrdinalIgnoreCase)||
                    drive.DriveType!=kind||!drive.IsReady)
                    throw new InvalidOperationException("Drive identity changed during verification.");
                return new FileSystemCheckSnapshot{Root=root,Kind=kind,FileSystem=format.ToString(),SerialNumber=serial,
                    CapacityBytes=(long)total,VolumeId=volumeId,DeviceMapping=mapping};
            }finally{uint ignored;SetThreadErrorMode(previous,out ignored);}
        }
        private static string VolumePath(string root)
        {
            var path=new StringBuilder(64);
            if(!GetVolumeNameForVolumeMountPoint(root,path,(uint)path.Capacity))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return path.ToString();
        }
        internal static Guid ParseVolumePath(string path)
        {
            const string prefix=@"\\?\Volume{";
            Guid id;
            if(path==null||path.Length!=prefix.Length+38||!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
                !path.EndsWith(@"}\",StringComparison.Ordinal)||!Guid.TryParseExact(path.Substring(prefix.Length,36),"D",out id)||id==Guid.Empty)
                throw new InvalidOperationException("The drive letter has no valid mounted volume GUID.");
            return id;
        }
        private static string DirectMapping(string root,string volumePath)
        {
            ParseVolumePath(volumePath);
            string driveMapping=DosMapping(root.Substring(0,2));
            string volumeMapping=DosMapping(volumePath.Substring(4,volumePath.Length-5));
            if(!DirectMappingMatches(driveMapping,volumeMapping))
                throw new InvalidOperationException("The drive letter is an alias or is not a direct local volume.");
            return driveMapping;
        }
        internal static bool DirectMappingMatches(string driveMapping,string volumeMapping)
        {
            return LocalDeviceMapping(driveMapping)&&
                String.Equals(driveMapping,volumeMapping,StringComparison.OrdinalIgnoreCase);
        }
        private static bool LocalDeviceMapping(string mapping)
        {
            return !String.IsNullOrWhiteSpace(mapping)&&mapping.StartsWith(@"\Device\",StringComparison.OrdinalIgnoreCase)&&
                !mapping.StartsWith(@"\Device\Mup",StringComparison.OrdinalIgnoreCase)&&
                !mapping.StartsWith(@"\Device\LanmanRedirector",StringComparison.OrdinalIgnoreCase)&&
                !mapping.StartsWith(@"\Device\WebDavRedirector",StringComparison.OrdinalIgnoreCase)&&
                !mapping.StartsWith(@"\Device\RdpDr",StringComparison.OrdinalIgnoreCase)&&
                mapping.IndexOf('\0')<0;
        }
        private static string DosMapping(string name)
        {
            var buffer=new char[32768];
            uint length=QueryDosDevice(name,buffer,(uint)buffer.Length);
            if(length==0)throw new Win32Exception(Marshal.GetLastWin32Error());
            if(length>buffer.Length)throw new InvalidDataException("Invalid DOS device mapping size.");
            int end=Array.IndexOf(buffer,'\0',0,(int)length);
            if(end<=0)throw new InvalidDataException("Invalid DOS device mapping.");
            return new string(buffer,0,end);
        }

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true,EntryPoint="GetVolumeInformationW")]
        private static extern bool GetVolumeInformation(string root,StringBuilder name,uint nameSize,out uint serial,
            out uint maxComponent,out uint flags,StringBuilder filesystem,uint filesystemSize);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true,EntryPoint="GetVolumeNameForVolumeMountPointW")]
        private static extern bool GetVolumeNameForVolumeMountPoint(string root,StringBuilder name,uint size);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true,EntryPoint="GetDiskFreeSpaceExW")]
        private static extern bool GetDiskFreeSpaceEx(string root,out ulong available,out ulong total,out ulong free);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true,EntryPoint="QueryDosDeviceW")]
        private static extern uint QueryDosDevice(string name,[Out] char[] target,uint capacity);
        [DllImport("kernel32.dll")]
        private static extern uint GetThreadErrorMode();
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool SetThreadErrorMode(uint mode,out uint oldMode);

        public static string Interpretation(FileSystemCheckResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            if(result.Outcome!=FileSystemCheckOutcome.Completed||!result.ProcessExited||!result.ExitCode.HasValue||!result.OutputComplete)
                return en?"The check did not complete normally. Review the captured output and termination status.":
                    "Проверка не завершилась штатно. Просмотрите полученный вывод и сведения о завершении.";
            if(!result.VolumeVerifiedAfterExit)
                return en?"Volume identity could not be reverified after the check. Treat the result as uncertain.":
                    "После проверки не удалось подтвердить идентификатор тома. Результат требует проверки.";
            switch(result.ExitCode.Value){
                case 0:return en?"CHKDSK reported code 0, with no errors detected in this pass. Active-volume checks may be affected by concurrent filesystem activity.":
                    "CHKDSK вернул код 0: в этой проверке ошибки не обнаружены. На активном томе результат может зависеть от параллельных операций.";
                case 1:return en?"CHKDSK returned code 1, which Microsoft normally associates with repairs. This is unexpected for a read-only request. Review the raw output before drawing a conclusion.":
                    "CHKDSK вернул код 1, который Microsoft обычно связывает с исправлениями. Для чтения это неожиданный результат. Просмотрите исходный вывод.";
                case 2:return en?"CHKDSK returned code 2, which can indicate that cleanup was skipped without a repair request. Review the raw output.":
                    "CHKDSK вернул код 2, который может означать пропуск очистки без запроса исправлений. Просмотрите исходный вывод.";
                case 3:return en?"CHKDSK returned code 3. The check may have failed or reported errors requiring review. Inspect the raw output.":
                    "CHKDSK вернул код 3. Проверка могла завершиться ошибкой или обнаружить проблемы. Просмотрите исходный вывод.";
                default:return en?"CHKDSK returned an unrecognized status code. Review the raw output.":
                    "CHKDSK вернул неизвестный код состояния. Просмотрите исходный вывод.";
            }
        }

        public static string Report(FileSystemCheckSnapshot preview,FileSystemCheckResult result,bool en)
        {
            if(preview==null||result==null)throw new ArgumentNullException();
            var report=new StringBuilder();
            report.AppendLine(en?"Read-only filesystem status check":"Проверка файловой системы без исправления");
            report.AppendLine(preview.Root+"  ·  "+preview.FileSystem+"  ·  "+(en?"Serial ":"Серийный номер ")+preview.SerialNumber.ToString("X8"));
            report.AppendLine((en?"Capacity: ":"Ёмкость: ")+preview.CapacityBytes.ToString("N0")+(en?" bytes":" байт"));
            report.AppendLine((en?"Elapsed: ":"Время: ")+result.Elapsed.ToString(@"hh\:mm\:ss",CultureInfo.InvariantCulture));
            string status;
            switch(result.Outcome){
                case FileSystemCheckOutcome.Completed:status=en?"Process completed":"Процесс завершён";break;
                case FileSystemCheckOutcome.Cancelled:status=en?"Canceled":"Отменено";break;
                case FileSystemCheckOutcome.TimedOut:status=en?"Time limit reached":"Достигнут предел времени";break;
                case FileSystemCheckOutcome.CaptureFailed:status=en?"Process or output capture incomplete":"Не удалось полностью получить результат";break;
                default:status=en?"Launch failed":"Запуск не выполнен";break;
            }
            report.AppendLine(status);
            report.AppendLine((en?"Raw exit code: ":"Исходный код завершения: ")+(result.ExitCode.HasValue
                ?result.ExitCode.Value.ToString(CultureInfo.InvariantCulture)+" (0x"+result.ExitCode.Value.ToString("X8")+")"
                :(en?"Unavailable":"Недоступен")));
            if(result.ProcessStarted&&!result.ProcessExited)
                report.AppendLine(en?"The owned process exit could not be confirmed.":"Завершение запущенного процесса не удалось подтвердить.");
            if(result.Outcome==FileSystemCheckOutcome.Completed)
                report.AppendLine(result.VolumeVerifiedAfterExit?(en?"Volume identity reverified after exit.":"Идентификатор тома подтверждён после завершения."):
                    (en?"Volume identity unavailable or changed after exit.":"Идентификатор тома изменился или недоступен после завершения."));
            if(!result.OutputComplete)report.AppendLine(en?"Output capture is incomplete.":"Вывод получен не полностью.");
            if(result.StandardOutputTruncated)report.AppendLine(en?"Standard output retention limit reached.":"Достигнут предел сохранённого стандартного вывода.");
            if(result.StandardErrorTruncated)report.AppendLine(en?"Standard error retention limit reached.":"Достигнут предел сохранённого вывода ошибок.");
            report.AppendLine();
            report.AppendLine(Interpretation(result,en));
            if(!String.IsNullOrEmpty(result.Error)){
                report.AppendLine();
                report.AppendLine(result.Error);
            }
            report.AppendLine();
            report.AppendLine(en?"CHKDSK standard output":"Стандартный вывод CHKDSK");
            report.AppendLine(result.StandardOutput);
            if(!String.IsNullOrEmpty(result.StandardError)){
                report.AppendLine();
                report.AppendLine(en?"CHKDSK standard error":"Вывод ошибок CHKDSK");
                report.AppendLine(result.StandardError);
            }
            return report.ToString();
        }
    }
}

namespace Wsm
{
    internal interface IFileSystemCheckProcess : IDisposable
    {
        TextReader Output {get;}
        TextReader Error {get;}
        void CloseInput();
        bool WaitForExit(int milliseconds);
        bool HasExited {get;}
        int ExitCode {get;}
        void Kill();
        void CloseOutputPipes();
    }
    internal sealed class OwnedFileSystemCheckProcess : IFileSystemCheckProcess
    {
        private readonly Process process;
        internal OwnedFileSystemCheckProcess(ProcessStartInfo start)
        {
            process=Process.Start(start);
            if(process==null)throw new IOException("Could not start the Windows diagnostic process.");
        }
        public TextReader Output {get{return process.StandardOutput;}}
        public TextReader Error {get{return process.StandardError;}}
        public void CloseInput(){process.StandardInput.Close();}
        public bool WaitForExit(int milliseconds){return process.WaitForExit(milliseconds);}
        public bool HasExited {get{return process.HasExited;}}
        public int ExitCode {get{return process.ExitCode;}}
        public void Kill(){process.Kill();}
        public void CloseOutputPipes()
        {
            try{process.StandardOutput.BaseStream.Close();}
            finally{process.StandardError.BaseStream.Close();}
        }
        public void Dispose(){process.Dispose();}
    }

    internal sealed class CheckOutputBuffer
    {
        private readonly int limit;
        private readonly StringBuilder text=new StringBuilder();
        private readonly object gate=new object();
        private bool truncated;
        internal CheckOutputBuffer(int limit)
        {
            if(limit<=0)throw new ArgumentOutOfRangeException("limit");
            this.limit=limit;
        }
        internal void Drain(TextReader reader)
        {
            var buffer=new char[4096];
            int count;
            while((count=reader.Read(buffer,0,buffer.Length))>0){
                lock(gate){
                    int retained=Math.Min(count,limit-text.Length);
                    if(retained>0)text.Append(buffer,0,retained);
                    if(retained<count)truncated=true;
                }
                // Continue draining when the retention limit is reached so
                // the child process never blocks on a full redirected pipe.
            }
        }
        internal string Snapshot(){lock(gate)return text.ToString();}
        internal bool Truncated {get{lock(gate)return truncated;}}
    }

    internal static class FileSystemProcessCapture
    {
        private const int StopWaitMilliseconds=3000, DrainWaitMilliseconds=3000;

        internal static FileSystemCheckResult Run(ProcessStartInfo start,CancellationToken cancellation,TimeSpan timeout,
            int outputLimit,int errorLimit,Func<ProcessStartInfo,IFileSystemCheckProcess> factory)
        {
            if(cancellation.IsCancellationRequested)return FileSystemCheck.CancelledBeforeStart();
            var output=new CheckOutputBuffer(outputLimit);
            var errorOutput=new CheckOutputBuffer(errorLimit);
            var result=new FileSystemCheckResult{Outcome=FileSystemCheckOutcome.LaunchFailed};
            var clock=Stopwatch.StartNew();
            IFileSystemCheckProcess process=null;
            Task stdout=null,stderr=null;
            try{
                process=factory(start);
                if(process==null)throw new IOException("Could not start the Windows diagnostic process.");
                result.ProcessStarted=true;
                process.CloseInput();
                stdout=StartDrain(output,process.Output);
                stderr=StartDrain(errorOutput,process.Error);
                while(true){
                    if(process.WaitForExit(100)){
                        result.Outcome=FileSystemCheckOutcome.Completed;break;
                    }
                    if(cancellation.IsCancellationRequested){
                        result.Outcome=FileSystemCheckOutcome.Cancelled;break;
                    }
                    if(clock.Elapsed>=timeout){
                        result.Outcome=FileSystemCheckOutcome.TimedOut;break;
                    }
                    if(stdout.IsFaulted||stderr.IsFaulted){
                        result.Outcome=FileSystemCheckOutcome.CaptureFailed;break;
                    }
                }
            }catch(Exception error){
                result.Outcome=result.ProcessStarted?FileSystemCheckOutcome.CaptureFailed:FileSystemCheckOutcome.LaunchFailed;
                AddError(result,error.GetBaseException().Message);
            }finally{
                if(process!=null){
                    StopAndObserve(process,result);
                    FinishReaders(process,stdout,stderr,result);
                    try{process.Dispose();}
                    catch(Exception error){AddError(result,error.GetBaseException().Message);}
                }
                result.Elapsed=clock.Elapsed;
                result.StandardOutput=output.Snapshot();
                result.StandardError=errorOutput.Snapshot();
                result.StandardOutputTruncated=output.Truncated;
                result.StandardErrorTruncated=errorOutput.Truncated;
                if(result.Outcome==FileSystemCheckOutcome.Completed&&(!result.ProcessExited||!result.ExitCode.HasValue||!result.OutputComplete))
                    result.Outcome=FileSystemCheckOutcome.CaptureFailed;
            }
            return result;
        }

        private static Task StartDrain(CheckOutputBuffer buffer,TextReader reader)
        {
            return Task.Factory.StartNew(()=>buffer.Drain(reader),CancellationToken.None,
                TaskCreationOptions.LongRunning,TaskScheduler.Default);
        }
        private static void StopAndObserve(IFileSystemCheckProcess process,FileSystemCheckResult result)
        {
            // This is exclusively the process object returned by our own launch.
            // No PID lookup, unrelated process enumeration or tree termination.
            try{
                if(!process.HasExited){
                    try{process.Kill();}
                    catch(InvalidOperationException){if(!process.HasExited)throw;}
                    if(!process.WaitForExit(StopWaitMilliseconds))
                        AddError(result,"The owned check process did not confirm exit within the stop limit.");
                }
            }catch(Exception error){AddError(result,error.GetBaseException().Message);}
            try{
                result.ProcessExited=process.HasExited;
                if(result.ProcessExited)result.ExitCode=process.ExitCode;
                else AddError(result,"The check process exit could not be confirmed.");
            }catch(Exception error){AddError(result,error.GetBaseException().Message);}
        }
        private static void FinishReaders(IFileSystemCheckProcess process,Task stdout,
            Task stderr,FileSystemCheckResult result)
        {
            var readers=new List<Task>();
            if(stdout!=null)readers.Add(stdout);
            if(stderr!=null)readers.Add(stderr);
            if(readers.Count>0)WaitReaders(readers.ToArray(),DrainWaitMilliseconds,result);
            result.OutputComplete=stdout!=null&&stderr!=null&&
                stdout.Status==TaskStatus.RanToCompletion&&stderr.Status==TaskStatus.RanToCompletion;
            if(!result.OutputComplete){
                AddError(result,"All redirected output could not be collected.");
                try{process.CloseOutputPipes();}
                catch(Exception error){AddError(result,error.GetBaseException().Message);}
                if(readers.Count>0)WaitReaders(readers.ToArray(),500,result);
                foreach(var reader in readers){
                    if(!reader.IsCompleted)
                        reader.ContinueWith(task=>{var ignored=task.Exception;},TaskContinuationOptions.OnlyOnFaulted|
                            TaskContinuationOptions.ExecuteSynchronously);
                }
            }
        }
        private static void WaitReaders(Task[] readers,int milliseconds,FileSystemCheckResult result)
        {
            try{Task.WaitAll(readers,milliseconds);}
            catch(AggregateException error){AddError(result,error.GetBaseException().Message);}
        }
        private static void AddError(FileSystemCheckResult result,string error)
        {
            if(String.IsNullOrWhiteSpace(error))return;
            if(result.Error.Length>=4096)return;
            if(result.Error.Length>0){
                if(4096-result.Error.Length<=Environment.NewLine.Length)return;
                result.Error+=Environment.NewLine;
            }
            result.Error+=error.Substring(0,Math.Min(error.Length,4096-result.Error.Length));
        }
    }
}
