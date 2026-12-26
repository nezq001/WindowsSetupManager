using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Wsm
{
    public sealed class SystemAction
    {
        public readonly string Id, Title, Detail;
        public readonly bool Elevated;
        internal SystemAction(string id,string title,string detail,bool elevated)
        { Id=id; Title=title; Detail=detail; Elevated=elevated; }
    }

    public static partial class SystemEngine
    {
        internal static readonly string[] PackageIds =
        {
            "Mozilla.Firefox","Valve.Steam","7zip.7zip","Git.Git","Microsoft.VisualStudioCode",
            "VideoLAN.VLC","TheDocumentFoundation.LibreOffice","Microsoft.PowerToys","WiresharkFoundation.Wireshark","KeePassXCTeam.KeePassXC",
            "Microsoft.WindowsTerminal","Microsoft.PowerShell","Python.Python.3.14","OpenJS.NodeJS.LTS",
            "Rustlang.Rustup","Microsoft.VisualStudio.2022.BuildTools"
        };

        public static SystemAction[] Actions(string section,bool en)
        {
            var actions=new List<SystemAction>();
            if(section=="drivers")
            {
                AddDriverActions(actions,en);
                AddStagingActions(actions,en);
                actions.Add(new SystemAction("driver-ranks",T(en,"Совместимые драйверы и ранги","Matching drivers and ranks"),
                    T(en,"PnPUtil покажет совместимые пакеты Driver Store для подключённых устройств и ранг каждого пакета.","PnPUtil lists matching Driver Store packages and their ranks for connected devices."),false));
            }
            if(section=="drivers" || section=="repair")
                actions.Add(new SystemAction("scan-drivers", T(en,"Найти обновления драйверов","Find driver updates"),
                    T(en,"Windows Update проверит предложения для этого компьютера. Поиск может занять несколько минут. Для поддерживаемых предложений появится команда добавления в Driver Store.",
                        "Windows Update will search for applicable drivers. This may take several minutes. Supported offers can be staged in the Driver Store."),false));
            if(section=="drivers")
                actions.Add(new SystemAction("backup-drivers",T(en,"Сохранить OEM-драйверы","Back up OEM drivers"),
                    T(en,"Скопировать доступные пакеты OEM из Driver Store в новую папку резервных копий в локальных данных пользователя. Потребуется место на диске.",
                        "Copy readable OEM packages from Driver Store into a new backup folder under local app data. This uses disk space."),false));
            if(section=="home" || section=="repair")
                actions.Add(new SystemAction("scan-updates",T(en,"Проверить Windows Update","Check Windows Update"),
                    T(en,"Запросить применимые обновления у службы обновлений Windows. Установка выполняется отдельно.",
                        "Ask the configured Windows Update service for applicable updates. Installation is a separate step."),false));
            if(section=="diagnostics" || section=="repair")
            {
                actions.Add(new SystemAction("scan-health","DISM /ScanHealth",T(en,"Проверить хранилище компонентов Windows на повреждения. Требуются права администратора. Дождитесь завершения DISM.",
                    "Scan the Windows component store for corruption. Administrator approval is required. Wait for DISM to finish."),true));
                actions.Add(new SystemAction("verify-files","SFC /VerifyOnly",T(en,"Проверить целостность защищённых системных файлов. Требуются права администратора.",
                    "Verify protected system files. Administrator approval is required."),true));
            }
            if(section=="repair")
            {
                actions.Add(new SystemAction("restore-health","DISM /RestoreHealth",T(en,"Восстановить повреждённые компоненты. DISM может обратиться к настроенному источнику Windows Update. Автоматического отката нет. Может потребоваться перезагрузка.",
                    "Repair damaged components. DISM may contact the configured Windows Update source. Automatic rollback is unavailable. A restart may be required."),true));
                actions.Add(new SystemAction("repair-files","SFC /ScanNow",T(en,"Проверить и восстановить защищённые системные файлы. Автоматического отката нет. Может потребоваться перезагрузка.",
                    "Check and repair protected system files. Automatic rollback is unavailable. A restart may be required."),true));
            }
            if(section=="network")
                actions.Add(new SystemAction("gateway-test",T(en,"Проверить локальный шлюз","Test local gateway"),
                    T(en,"Отправить по четыре ICMP-запроса шлюзам активных сетевых интерфейсов. Windows может сообщить об отсутствии ответа, если ICMP блокируется.",
                        "Send four ICMP echo requests to gateways of active adapters. A timeout may indicate that the gateway blocks ICMP."),false));
            if(section=="storage")
                actions.Add(new SystemAction("trim-status",T(en,"Проверить уведомления TRIM","Check TRIM notifications"),
                    T(en,"Запросить настройку отправки уведомлений об удалении через fsutil. Результат относится к файловой системе.",
                        "Query file-system delete notification policy with fsutil. The result describes file-system policy."),false));
            if(section=="software")
            {
                foreach(string id in PackageIds)
                    actions.Add(new SystemAction("install."+id,T(en,"Установить ","Install ")+id,T(en,
                        "WinGet запросит пакет у источника winget, проверит хеш установщика и откроет установку. Ознакомьтесь с лицензией издателя. Для удаления используйте установленные приложения Windows.",
                        "WinGet retrieves the package from the winget source, checks the installer hash and launches setup. Review the publisher license. Use Windows Installed apps to uninstall.")+"\n"+id,false));
            }
            actions.AddRange(MaintenanceActions(section,en));
            return actions.ToArray();
        }

        public static string Run(string id,bool en)
        {
            if((id=="scan-health"||id=="restore-health"||id=="verify-files"||id=="repair-files")&&!SystemFileVerification.CanStart)
                throw new InvalidOperationException(T(en,"Дождитесь подтверждения завершения предыдущей проверки Windows.","Wait for confirmed completion of the previous Windows verification."));
            if(id!=null && id.StartsWith("maint.",StringComparison.Ordinal)) return Maintain(id,en);
            if(id!=null && id.StartsWith("stage.",StringComparison.Ordinal)) return StageOffer(id.Substring(6),en);
            switch(id)
            {
                case "scan-drivers": return string.Join(Environment.NewLine, UpdateList(true,true,en,false));
                case "restore-drivers": return OpenDriverManager(en);
                case "scan-updates": return Read("updates",en);
                case "driver-ranks": return Capture(SystemFile("pnputil.exe"),"/enum-devices /connected /drivers",90000,Encoding.Default);
                case "backup-drivers": return BackupDrivers(en);
                case "scan-health":return Elevated("Dism.exe","/Online /Cleanup-Image /ScanHealth /NoRestart",en);
                case "restore-health":return Elevated("Dism.exe","/Online /Cleanup-Image /RestoreHealth /NoRestart",en);
                case "verify-files":return Elevated("sfc.exe","/verifyonly",en);
                case "repair-files":return Elevated("sfc.exe","/scannow",en);
                case "gateway-test": return TestGateways(en);
                case "trim-status":return Capture(SystemFile("fsutil.exe"),"behavior query DisableDeleteNotify",30000,Encoding.GetEncoding((int)GetOEMCP()));
            }
            if(id!=null && (id.StartsWith("skip.",StringComparison.Ordinal) || id.StartsWith("unskip.",StringComparison.Ordinal))) return SetSkip(id,en);
            foreach(string pkg in PackageIds)
                if(string.Equals(id,"install."+pkg,StringComparison.Ordinal)) return SoftwareEngine.ManagePackage(pkg,"install",en,SoftwareEngine.HistoryDirectory,ExecutePackage);
            throw new ArgumentException("Unknown operation","id");
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32.dll",ExactSpelling=true)]
        private static extern uint GetOEMCP();

        private static string SystemFile(string name) { return Path.Combine(Environment.SystemDirectory,name); }

        private static void Release(object obj)
        {
            if(obj!=null && Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj);
        }

        private static List<string> UpdateList(bool online,bool drivers,bool en,bool countOnly,List<DriverUpdateOffer> typed=null)
        {
            var lines=new List<string>();
            dynamic session=null, search=null, result=null, updates=null;
            try
            {
                session=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session",true));
                session.ClientApplicationID="Winluma";
                search=session.CreateUpdateSearcher();
                search.Online=online;
                result=search.Search(drivers ? "IsInstalled=0 and IsHidden=0 and Type='Driver'" : "IsInstalled=0 and IsHidden=0");
                if((int)result.ResultCode!=2) throw new InvalidOperationException("Windows Update • "+((int)result.ResultCode));
                updates=result.Updates;
                var offers=new Dictionary<string,string>(StringComparer.Ordinal);
                var stageable=new Dictionary<string,string>(StringComparer.Ordinal);
                var present=drivers ? PresentDeviceIds() : null;
                int count=(int)updates.Count;
                lines.Add(T(en,"Доступно: ","Available: ")+count);
                if(!countOnly)
                    for(int i=0;i<count;i++)
                    {
                        dynamic u=null;
                        try
                        {
                            u=updates.Item(i);
                            string s=Value((object)u.Title);
                            if(drivers)
                            {
                                string deviceClass=Value((object)u.DriverClass);
                                string hardwareId=Value((object)u.DriverHardwareID);
                                s+="   •   "+Value((object)u.DriverManufacturer)+"   •   "+deviceClass;
                                s+="\n   Hardware ID: "+hardwareId;
                                string match;
                                s+="\n   "+(present.TryGetValue(hardwareId,out match)?match:T(en,"Локальное совпадение ID не подтверждено.","No locally confirmed ID match."));
                                if(new[]{"Net","SCSIAdapter","HDC","Storage","StorageVolume"}.Contains(deviceClass,StringComparer.OrdinalIgnoreCase))
                                    s+="\n   "+T(en,"Внимание: изменение может прервать подключение или загрузку Windows.","Caution: changing this driver may interrupt connectivity or Windows startup.");
                                if(deviceClass.Equals("Firmware",StringComparison.OrdinalIgnoreCase))
                                    s+="\n   "+T(en,"Установка прошивок через Winluma недоступна.","Firmware installation through Winluma is unavailable.");
                                dynamic identity=null;
                                try {
                                    identity=u.Identity;
                                    string key=OfferKey((string)identity.UpdateID,(int)identity.RevisionNumber);
                                    offers[key]=Value((object)u.Title);
                                    if(IsSkipped(key)) continue;
                                    bool stageAllowed=match!=null && DriverTicket.CanStageClass(deviceClass) && (int)u.BundledUpdates.Count==0;
                                    if(stageAllowed) stageable[key]=s;
                                    if(typed!=null) typed.Add(new DriverUpdateOffer{Key=key,Title=Value((object)u.Title),Class=deviceClass,HardwareId=hardwareId,Manufacturer=Value((object)u.DriverManufacturer),StageAllowed=stageAllowed});
                                } finally { Release((object)identity); }
                            }
                            lines.Add(s);
                        }
                        finally { Release((object)u); }
                    }
                if(drivers) lock(OfferLock) { LastOffers=offers; StageableOffers=stageable; }
            }
            finally { Release((object)updates); Release((object)result); Release((object)search); Release((object)session); }
            return lines;
        }

        private static string Elevated(string file,string args,bool en)
        {
            var start=new ProcessStartInfo(SystemFile(file),args) { UseShellExecute=true, Verb="runas", WorkingDirectory=Environment.SystemDirectory };
            using(var process=Process.Start(start))
            {
                process.WaitForExit();
                return file+"   •   "+T(en,"Код завершения: ","Exit code: ")+process.ExitCode+
                    "\n"+T(en,"Подробности проверки доступны в системном журнале: ","Review the Windows servicing log: ")+
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),file=="sfc.exe"?@"Logs\CBS\CBS.log":@"Logs\DISM\dism.log");
            }
        }

        // Input is internally defined; callers cannot pass command lines, paths or scripts into this method.
        private static string PowerShellAppx(string expression,int timeout=90000)
        {
            string script="$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;"+
                "Import-Module (Join-Path $PSHOME 'Modules\\Appx\\Appx.psd1') -ErrorAction Stop;"+expression;
            string encoded=Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return Capture(SystemFile(@"WindowsPowerShell\v1.0\powershell.exe"),"-NoLogo -NoProfile -NonInteractive -EncodedCommand "+encoded,timeout,new UTF8Encoding(false));
        }

        private static string Packages(bool en)
        {
            string removable=T(en,"Удаление зависит от политики","Removal subject to policy");
            string protectedText=T(en,"Управляется Windows","Managed by Windows");
            return PowerShellAppx("Appx\\Get-AppxPackage | Sort-Object Name | ForEach-Object { $p=$_; $state=if ($p.NonRemovable -or $p.IsFramework -or $p.IsResourcePackage) {'"+protectedText+"'}else{'"+removable+"'}; $p.Name+'   •   '+$p.Version+'   •   '+$state; if ($p.Dependencies) {'   ↳ '+(($p.Dependencies | ForEach-Object {$_.Name}) -join ', ')} }");
        }

        internal static int ExecutePackage(string pkg,string op,bool en)
        {
            if(!PackageIds.Contains(pkg,StringComparer.Ordinal) || (op!="install" && op!="upgrade" && op!="uninstall")) throw new ArgumentException("Unknown package operation");
            string exe=VerifiedWinGet(en);
            var start=new ProcessStartInfo(exe,op+" --id "+pkg+" --exact --source winget --interactive")
            { UseShellExecute=false, WorkingDirectory=Environment.SystemDirectory };
            using(var process=Process.Start(start))
            {
                process.WaitForExit();
                return process.ExitCode;
            }
        }

        private static string VerifiedWinGet(bool en)
        {
            string location=PowerShellAppx("(Appx\\Get-AppxPackage -Name Microsoft.DesktopAppInstaller | Where-Object {$_.PublisherId -eq '8wekyb3d8bbwe'} | Select-Object -First 1).InstallLocation").Trim();
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps")+"\\";
            if(string.IsNullOrEmpty(location) || !Path.GetFullPath(location).StartsWith(root+"Microsoft.DesktopAppInstaller_",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(T(en,"Официальный Microsoft App Installer недоступен.","Microsoft App Installer is unavailable."));
            string exe=Path.Combine(location,"winget.exe");
            string exported=Capture(exe,"source export winget",30000,Encoding.UTF8);
            var json=new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength=65536, RecursionLimit=6 };
            var source=json.Deserialize<Dictionary<string,object>>(exported);
            if(!SourceIsOfficial(source)) throw new InvalidOperationException(T(en,"Источник winget не соответствует официальному каталогу Microsoft.","The winget source does not match the Microsoft catalog."));
            return exe;
        }

        internal static string CheckWinGet(bool en)
        {
            try {
                string version=Capture(VerifiedWinGet(en),"--version",15000,Encoding.UTF8);
                return "WinGet "+version+Environment.NewLine+
                    T(en,"Источник соответствует каталогу Microsoft. Доступность отдельных пакетов проверяется при запуске операции.",
                        "The source matches the Microsoft catalog. Individual packages are checked when an operation starts.");
            } catch(Exception e) {
                return T(en,"Не удалось проверить WinGet. Проверьте установщик приложений Microsoft и источник winget. Настройки не изменены.",
                    "Could not verify WinGet. Check Microsoft App Installer and the winget source. No settings were changed.")+
                    Environment.NewLine+e.GetBaseException().Message;
            }
        }

        private static bool SourceIsOfficial(Dictionary<string,object> source)
        {
            if(source==null) return false;
            foreach(var pair in new Dictionary<string,string> {{"Arg","https://cdn.winget.microsoft.com/cache"},{"Name","winget"},{"Identifier","Microsoft.Winget.Source_8wekyb3d8bbwe"},{"Type","Microsoft.PreIndexed.Package"}})
            {
                object v;
                if(!source.TryGetValue(pair.Key,out v) || !string.Equals(v as string,pair.Value,StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private static string Capture(string file,string args,int timeout,Encoding encoding)
        {
            var start=new ProcessStartInfo(file,args) { WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,
                CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=encoding,StandardErrorEncoding=encoding };
            using(var p=Process.Start(start))
            {
                Task<string> output=p.StandardOutput.ReadToEndAsync(), error=p.StandardError.ReadToEndAsync();
                if(!p.WaitForExit(timeout)) { p.Kill(); throw new TimeoutException(Path.GetFileName(file)); }
                Task.WaitAll(output,error);
                if(p.ExitCode!=0) throw new InvalidOperationException(Path.GetFileName(file)+" • 0x"+p.ExitCode.ToString("X8")+" "+(error.Result.Length>0?error.Result:output.Result).Trim());
                return output.Result.Trim();
            }
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        private static extern bool SetupGetInfDriverStoreLocationW(string filename,IntPtr platform,string locale,StringBuilder destination,uint chars,out uint needed);

        private static string BackupDrivers(bool en)
        {
            string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string repository=SystemFile(@"DriverStore\FileRepository")+"\\";
            string backup=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","DriverBackups",
                DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(backup);
            string temporary=Path.Combine(Path.GetDirectoryName(BackupRoot),"DriverStaging",Path.GetFileName(backup));
            Directory.CreateDirectory(temporary);
            var messages=new List<string>();
            var copied=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string inf in Directory.EnumerateFiles(Path.Combine(windows,"INF"),"oem*.inf"))
            {
                try
                {
                    uint size;
                    var path=new StringBuilder(32768);
                    if(!SetupGetInfDriverStoreLocationW(inf,IntPtr.Zero,null,path,(uint)path.Capacity,out size))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    string dir=Path.GetDirectoryName(Path.GetFullPath(path.ToString()));
                    if(!string.Equals(Path.GetDirectoryName(dir)+"\\",repository,StringComparison.OrdinalIgnoreCase)) throw new IOException("DriverStore path");
                    if(copied.Contains(dir)) continue;
                    string dest=Path.Combine(backup,Path.GetFileName(dir));
                    string staging=Path.Combine(temporary,Path.GetFileName(dir));
                    CopyPackage(dir,staging);
                    Directory.Move(staging,dest);
                    copied.Add(dir);
                }
                catch(Exception ex) { messages.Add(Path.GetFileName(inf)+" • "+Value(ex.Message)); }
            }
            int errorCount=messages.Count;
            if(!Directory.EnumerateFileSystemEntries(temporary).Any()) Directory.Delete(temporary);
            else messages.Add(T(en,"Незавершённые копии: ","Incomplete copies: ")+temporary);
            messages.Insert(0,backup+"\n"+T(en,"Полностью скопировано пакетов: ","Fully copied packages: ")+copied.Count+"\n"+T(en,"Ошибки копирования: ","Copy errors: ")+errorCount);
            return string.Join(Environment.NewLine,messages);
        }

        private static void CopyPackage(string source,string dest)
        {
            if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0) throw new IOException("Reparse point: "+source);
            Directory.CreateDirectory(dest);
            foreach(string entry in Directory.EnumerateFileSystemEntries(source))
            {
                var attributes=File.GetAttributes(entry);
                if((attributes&FileAttributes.ReparsePoint)!=0) throw new IOException("Reparse point: "+entry);
                string target=Path.Combine(dest,Path.GetFileName(entry));
                if((attributes&FileAttributes.Directory)!=0) CopyPackage(entry,target);
                else File.Copy(entry,target,false);
            }
        }
    }
}
