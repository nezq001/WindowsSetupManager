using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Wsm
{
    // This inventory never runs a compiler, shell, shim or installer found on PATH.
    public static class DeveloperEnvironment
    {
        private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private static readonly string[] Commands = {
            "winget.exe", "wt.exe", "pwsh.exe", "git.exe", "code.cmd", "python.exe", "py.exe", "node.exe", "npm.cmd",
            "rustup.exe", "rustc.exe", "cargo.exe", "cl.exe", "msbuild.exe", "ssh.exe", "wsl.exe"
        };

        internal enum PathCommandState { Missing, Found, AliasOrLink, Incomplete }
        private sealed class Tool
        {
            internal string Name, Pattern;
            internal string[] Publishers;
            internal Tool(string name,string pattern,params string[] publishers) { Name=name;Pattern=pattern;Publishers=publishers; }
        }

        private static readonly Tool[] DesktopTools = {
            new Tool("PowerShell", @"^PowerShell [0-9].*$", "Microsoft Corporation"),
            new Tool("Git", @"^Git(?: version [0-9].*)?$", "The Git Development Community", "Git Development Community"),
            new Tool("Visual Studio Code", @"^Microsoft Visual Studio Code(?: \(User\))?$", "Microsoft Corporation"),
            new Tool("Python", @"^Python [0-9]+\.[0-9]+(?:\.[0-9]+)?(?: \((?:32|64)-bit\)| \(ARM64\))?$", "Python Software Foundation"),
            new Tool("Node.js", @"^Node\.js(?: [0-9].*)?$", "Node.js Foundation", "OpenJS Foundation", "Node.js"),
            new Tool("rustup", @"^Rustup(?:\: the Rust toolchain installer)?$", "The Rust Project Developers", "Rust Project Developers"),
            new Tool("Visual Studio / Build Tools", @"^(?:Microsoft )?Visual Studio (?:Build Tools|Community|Professional|Enterprise) 20[0-9]{2}$", "Microsoft Corporation")
        };

        private static string T(bool en,string ru,string english) { return en?english:ru; }
        private static string Unknown(bool en) { return T(en,"Недоступно","Unavailable"); }
        private static string State(bool? value,bool en) { return !value.HasValue?Unknown(en):value.Value?T(en,"Да","Yes"):T(en,"Нет","No"); }

        internal static string FeatureState(uint? value,bool en)
        {
            switch(value) {
                case 1: return T(en,"Включён","Enabled");
                case 2: return T(en,"Отключён","Disabled");
                case 3: return T(en,"Отсутствует","Absent");
                default: return Unknown(en);
            }
        }

        internal static bool HomeSku(uint? value) { return value==2 || value==3 || value==5 || value==26 || value==98 || value==99 || value==100 || value==101; }

        // Excluding an unsafe entry is recorded, so a missing command never becomes a claim
        // that the product is absent. A rooted path is required even for drive-relative forms.
        internal static string[] LocalPathEntries(string path,out bool incomplete)
        {
            incomplete=false;
            var entries=new List<string>();
            if(string.IsNullOrEmpty(path))return entries.ToArray();
            var raw=path.Split(';');
            if(raw.Length>256)incomplete=true;
            foreach(string value in raw.Take(256)) {
                var item=value.Trim().Trim('"');
                if(item.Length==0)continue;
                try {
                    string expanded=Environment.ExpandEnvironmentVariables(item);
                    if(expanded.Length>1024 || !Regex.IsMatch(expanded,@"^[A-Za-z]:\\") || expanded.IndexOf(':',2)>=0) { incomplete=true;continue; }
                    string full=Path.GetFullPath(expanded);
                    if(full.Length>1024) { incomplete=true;continue; }
                    string root=Path.GetPathRoot(full);
                    if(!Regex.IsMatch(root,@"^[A-Za-z]:\\$")) { incomplete=true;continue; }
                    if(full.Length>root.Length)full=full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                    entries.Add(full);
                }
                catch(ArgumentException) { incomplete=true; }
                catch(NotSupportedException) { incomplete=true; }
                catch(IOException) { incomplete=true; }
                catch(System.Security.SecurityException) { incomplete=true; }
            }
            return entries.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static bool IsOrdinaryDirectory(string directory)
        {
            string root=Path.GetPathRoot(directory);
            if(new DriveInfo(root).DriveType!=DriveType.Fixed)return false;
            string current=root;
            foreach(string part in directory.Substring(root.Length).Split(new[]{Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar},StringSplitOptions.RemoveEmptyEntries)) {
                current=Path.Combine(current,part);
                FileAttributes flags=File.GetAttributes(current);
                if((flags&FileAttributes.Directory)==0 || (flags&FileAttributes.ReparsePoint)!=0)return false;
            }
            return true;
        }

        private static Dictionary<string,PathCommandState> ScanPath()
        {
            bool incomplete;
            var entries=LocalPathEntries(Environment.GetEnvironmentVariable("PATH"),out incomplete);
            var result=Commands.ToDictionary(name=>name,name=>PathCommandState.Missing,StringComparer.OrdinalIgnoreCase);
            foreach(string directory in entries) {
                try {
                    if(!IsOrdinaryDirectory(directory)) { incomplete=true;continue; }
                }
                catch(FileNotFoundException) { continue; }
                catch(DirectoryNotFoundException) { continue; }
                catch(Exception) { incomplete=true;continue; }
                foreach(string command in Commands) {
                    // Record the first inspected matching name, including aliases and links.
                    if(result[command]!=PathCommandState.Missing)continue;
                    try {
                        var flags=File.GetAttributes(Path.Combine(directory,command));
                        if((flags&FileAttributes.Directory)==0)
                            result[command]=(flags&FileAttributes.ReparsePoint)==0?PathCommandState.Found:PathCommandState.AliasOrLink;
                    }
                    catch(FileNotFoundException) { }
                    catch(DirectoryNotFoundException) { }
                    catch(Exception) { incomplete=true; }
                }
            }
            if(incomplete)foreach(string command in Commands)if(result[command]==PathCommandState.Missing)result[command]=PathCommandState.Incomplete;
            return result;
        }

        internal static string PathState(PathCommandState state,bool en)
        {
            switch(state) {
                case PathCommandState.Found:return T(en,"Имя файла найдено","File name found");
                case PathCommandState.AliasOrLink:return T(en,"Найден псевдоним или ссылка","Alias or link found");
                case PathCommandState.Incomplete:return T(en,"Не найдено в проверенных каталогах","Not found in inspected directories");
                default:return T(en,"Не найдено в PATH","Not found in PATH");
            }
        }

        private static IEnumerable<string> PathLines(bool en)
        {
            var commands=ScanPath();
            foreach(string command in Commands)yield return command+"   •   "+PathState(commands[command],en);
            yield return T(en,"Проверены локальные абсолютные каталоги PATH текущего процесса. Имена файлов и псевдонимы не подтверждают подлинность или работоспособность инструментов.",
                "Checked absolute local directories in the current process PATH. File names and aliases do not verify tool authenticity or functionality.");
        }

        private static string SafeVersion(object value)
        {
            var text=value as string;
            return text!=null&&Regex.IsMatch(text,@"\A[0-9][A-Za-z0-9.+\- ]{0,63}\z")?text:null;
        }

        private static IEnumerable<string> InstalledDesktopTools(bool en)
        {
            var found=DesktopTools.ToDictionary(tool=>tool.Name,tool=>new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            bool incomplete=false;
            foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
                foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}) {
                    try {
                        using(var root=RegistryKey.OpenBaseKey(hive,view))
                        using(var uninstall=root.OpenSubKey(Uninstall,false)) {
                            if(uninstall==null)continue;
                            foreach(string id in uninstall.GetSubKeyNames()) {
                                try {
                                    using(var key=uninstall.OpenSubKey(id,false)) {
                                        if(key==null)continue;
                                        string name=key.GetValue("DisplayName",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                                        string publisher=key.GetValue("Publisher",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                                        if(string.IsNullOrWhiteSpace(name)||string.IsNullOrWhiteSpace(publisher))continue;
                                        string version=SafeVersion(key.GetValue("DisplayVersion",null,RegistryValueOptions.DoNotExpandEnvironmentNames))??"—";
                                        foreach(var tool in DesktopTools) {
                                            if(tool.Publishers.Contains(publisher,StringComparer.OrdinalIgnoreCase)&&Regex.IsMatch(name,tool.Pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                                                found[tool.Name].Add(version);
                                        }
                                    }
                                }
                                catch(Exception) { incomplete=true; }
                            }
                        }
                    }
                    catch(Exception) { incomplete=true; }
                }
            foreach(var tool in DesktopTools) {
                var versions=found[tool.Name];
                string status=versions.Count>0?T(en,"Регистрация найдена","Registration found")+"   •   "+String.Join(", ",versions.OrderBy(v=>v,StringComparer.Ordinal)):
                    incomplete?T(en,"Нет записей в доступной части реестра","No record in accessible registry entries"):T(en,"Регистрация отсутствует","No installation registration found");
                yield return tool.Name+"   •   "+status;
            }
            yield return T(en,"Записи установки не подтверждают наличие рабочих нагрузок Visual Studio или компиляторов, а переносимые инструменты могут не иметь регистрационной записи.",
                "Installation records do not establish which Visual Studio workloads or compilers are available, and portable tools may have no registration.");
        }

        private static string DeveloperFlag(string path,bool en)
        {
            using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using(var key=root.OpenSubKey(path,false)) {
                if(key==null||!key.GetValueNames().Contains("AllowDevelopmentWithoutDevLicense",StringComparer.OrdinalIgnoreCase))return T(en,"Явное значение не задано","No explicit value");
                if(key.GetValueKind("AllowDevelopmentWithoutDevLicense")!=RegistryValueKind.DWord)return Unknown(en);
                object value=key.GetValue("AllowDevelopmentWithoutDevLicense");
                return Object.Equals(value,1)?T(en,"Включено","Enabled"):Object.Equals(value,0)?T(en,"Отключено","Disabled"):Unknown(en);
            }
        }

        private static string ReadFlag(string path,bool en)
        {
            try { return DeveloperFlag(path,en); }
            catch(Exception) { return Unknown(en); }
        }

        private static string StandardExecutable(string relative,bool en)
        {
            try {
                string file=Path.Combine(Environment.SystemDirectory,relative);
                var flags=File.GetAttributes(file);
                return (flags&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0?T(en,"Найден системный файл","System file found"):Unknown(en);
            }
            catch(FileNotFoundException) { return T(en,"Файл отсутствует","File absent"); }
            catch(DirectoryNotFoundException) { return T(en,"Файл отсутствует","File absent"); }
            catch(Exception) { return Unknown(en); }
        }

        private static void Group(List<string> output,string title,Func<IEnumerable<string>> collect,bool en)
        {
            output.Add("");output.Add(title);
            try { output.AddRange(collect()); }
            catch(Exception) { output.Add(Unknown(en)); }
        }

        public static string Report(bool en)
        {
            var lines=new List<string>{T(en,"Среда разработки • проверка текущего состояния","Developer environment • current state")};
            Group(lines,T(en,"Пакеты текущего пользователя","Current user packages"),()=>SystemEngine.DeveloperAppPackages(en),en);
            Group(lines,T(en,"Регистрация настольных инструментов","Desktop tool registration"),()=>InstalledDesktopTools(en),en);
            Group(lines,T(en,"Подсистема Linux и виртуализация","Linux subsystem and virtualization"),()=>SystemEngine.DeveloperFeatureLines(en),en);
            Group(lines,T(en,"Возможности виртуализации","Virtualization capabilities"),()=>SystemEngine.DeveloperHostLines(en),en);
            Group(lines,T(en,"Режим разработчика","Developer Mode"),()=>new[]{
                T(en,"Системное значение","Registry preference")+"   •   "+ReadFlag(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock",en),
                T(en,"Политика Appx","Appx policy")+"   •   "+ReadFlag(@"SOFTWARE\Policies\Microsoft\Windows\Appx",en)},en);
            Group(lines,T(en,"OpenSSH и Windows PowerShell","OpenSSH and Windows PowerShell"),()=>new[]{
                "OpenSSH Client (System32)   •   "+StandardExecutable(@"OpenSSH\ssh.exe",en),
                "Windows PowerShell (System32)   •   "+StandardExecutable(@"WindowsPowerShell\v1.0\powershell.exe",en)},en);
            Group(lines,"OpenSSH Server",()=>SystemEngine.DeveloperSshServer(en),en);
            Group(lines,"PATH",()=>PathLines(en),en);
            lines.Add("");
            lines.Add(T(en,"Для Rust с цепочкой MSVC установите C++ Build Tools и выберите рабочую нагрузку разработки классических приложений C++. Применяются условия лицензии Visual Studio.",
                "For Rust with the MSVC toolchain, install C++ Build Tools and select the Desktop development with C++ workload. Visual Studio license terms apply."));
            return String.Join(Environment.NewLine,lines);
        }

        internal static string ReportFlag(bool? value,bool en) { return State(value,en); }
    }

    // Reuse the existing fixed System32 PowerShell/Appx and WMI access routes.
    public static partial class SystemEngine
    {
        internal static IEnumerable<string> DeveloperAppPackages(bool en)
        {
            var known=new Dictionary<string,string>(StringComparer.Ordinal){
                {"Microsoft.DesktopAppInstaller_8wekyb3d8bbwe","App Installer / WinGet"},
                {"Microsoft.WindowsTerminal_8wekyb3d8bbwe","Windows Terminal"},
                {"Microsoft.PowerShell_8wekyb3d8bbwe","PowerShell 7 (MSIX)"},
                {"MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe","WSL (MSIX)"}
            };
            string output=PowerShellAppx("$families=@('Microsoft.DesktopAppInstaller_8wekyb3d8bbwe','Microsoft.WindowsTerminal_8wekyb3d8bbwe','Microsoft.PowerShell_8wekyb3d8bbwe','MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe');"+
                "foreach($p in @(Appx\\Get-AppxPackage -ErrorAction Stop)){if($p.PackageFamilyName -cin $families -and !$p.IsFramework -and !$p.IsResourcePackage){"+
                "$exe='-';if($p.PackageFamilyName -ceq 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe'){$exe=if($p.InstallLocation -and (Test-Path -LiteralPath (Join-Path $p.InstallLocation 'winget.exe') -PathType Leaf -ErrorAction SilentlyContinue)){'Y'}else{'N'}};"+
                "$state=if($p.Status -eq 'Ok'){'Y'}else{'N'};($p.PackageFamilyName+'|'+$p.Version+'|'+$state+'|'+$exe)}}");
            var result=new Dictionary<string,List<string>>(StringComparer.Ordinal);
            foreach(string item in output.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)) {
                var fields=item.Trim().Split('|'); Version detected;
                if(fields.Length!=4||!known.ContainsKey(fields[0])||!Version.TryParse(fields[1],out detected)||
                    (fields[2]!="Y"&&fields[2]!="N")||(fields[3]!="Y"&&fields[3]!="N"&&fields[3]!="-"))
                    throw new InvalidDataException("Unexpected package inventory output.");
                List<string> values;
                if(!result.TryGetValue(fields[0],out values))result.Add(fields[0],values=new List<string>());
                string state=fields[2]=="Y"?T(en,"Зарегистрирован","Registered"):T(en,"Статус пакета требует проверки","Package status requires review");
                if(fields[3]!="-")state+="   •   "+(fields[3]=="Y"?T(en,"winget.exe найден","winget.exe found"):T(en,"winget.exe не подтверждён","winget.exe not confirmed"));
                values.Add(detected.ToString()+"   •   "+state);
            }
            foreach(var package in known) {
                List<string> values;
                yield return package.Value+"   •   "+(result.TryGetValue(package.Key,out values)?String.Join(" / ",values.Distinct()):T(en,"Не зарегистрирован для текущего пользователя","Not registered for current user"));
            }
        }

        internal static IEnumerable<string> DeveloperFeatureLines(bool en)
        {
            var features=new Dictionary<string,uint?>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in Query(Cim,"SELECT Name,InstallState FROM Win32_OptionalFeature WHERE Name='Microsoft-Windows-Subsystem-Linux' OR Name='VirtualMachinePlatform' OR Name='Microsoft-Hyper-V-All' OR Name='HypervisorPlatform'"))
                features.Add(Value(row["Name"]),row["InstallState"]==null?(uint?)null:Convert.ToUInt32(row["InstallState"],CultureInfo.InvariantCulture));
            uint? sku=null;
            try {
                var values=Query(Cim,"SELECT OperatingSystemSKU FROM Win32_OperatingSystem").Select(r=>r["OperatingSystemSKU"]==null?(uint?)null:Convert.ToUInt32(r["OperatingSystemSKU"],CultureInfo.InvariantCulture)).ToArray();
                if(values.Length==1)sku=values[0];
            }catch(ManagementException) { }
            catch(UnauthorizedAccessException) { }
            foreach(var entry in new[]{new[]{"Microsoft-Windows-Subsystem-Linux","Windows Subsystem for Linux (WSL 1)"},new[]{"VirtualMachinePlatform","Virtual Machine Platform (WSL 2)"},new[]{"Microsoft-Hyper-V-All","Hyper-V"},new[]{"HypervisorPlatform","Windows Hypervisor Platform"}}) {
                uint? state;
                string feature=features.TryGetValue(entry[0],out state)?DeveloperEnvironment.FeatureState(state,en):T(en,"Компонент не перечислен Windows","Feature not listed by Windows");
                if(entry[0]=="Microsoft-Hyper-V-All"&&DeveloperEnvironment.HomeSku(sku))feature+="   •   "+T(en,"Роль Hyper-V недоступна в Home","Hyper-V role unavailable in Home");
                yield return entry[1]+"   •   "+feature;
            }
            yield return T(en,"Наличие платформы WSL 2 не подтверждает, что установлен дистрибутив Linux и он запущен.","Presence of the WSL 2 platform does not establish that a Linux distribution is installed or running.");
        }

        internal static IEnumerable<string> DeveloperHostLines(bool en)
        {
            bool? hypervisor=null;
            try {
                var values=Query(Cim,"SELECT HypervisorPresent FROM Win32_ComputerSystem").Select(r=>r["HypervisorPresent"] as bool?).ToArray();
                if(values.Length==1)hypervisor=values[0];
            }catch(ManagementException) { }
            catch(UnauthorizedAccessException) { }
            yield return T(en,"Обнаружен гипервизор","Hypervisor present")+"   •   "+DeveloperEnvironment.ReportFlag(hypervisor,en);
            if(hypervisor==true) {
                yield return T(en,"Отдельная проверка расширений процессора недоступна при активном гипервизоре.","Individual processor-extension requirements are unavailable with a hypervisor present.");
            } else {
                var processors=Query(Cim,"SELECT VirtualizationFirmwareEnabled,SecondLevelAddressTranslationExtensions,VMMonitorModeExtensions FROM Win32_Processor")
                    .Select(r=>new[]{r["VirtualizationFirmwareEnabled"] as bool?,r["SecondLevelAddressTranslationExtensions"] as bool?,r["VMMonitorModeExtensions"] as bool?}).ToArray();
                var labels=new[]{T(en,"Виртуализация в UEFI","Virtualization in firmware"),"SLAT",T(en,"Расширения VM Monitor","VM monitor extensions")};
                for(int i=0;i<labels.Length;i++) {
                    bool? flag=processors.Length==0?null:processors.Any(p=>p[i]==false)?(bool?)false:processors.All(p=>p[i]==true)?(bool?)true:null;
                    yield return labels[i]+"   •   "+DeveloperEnvironment.ReportFlag(flag,en);
                }
            }
            var dep=Query(Cim,"SELECT DataExecutionPrevention_Available FROM Win32_OperatingSystem").Select(r=>r["DataExecutionPrevention_Available"] as bool?).ToArray();
            yield return T(en,"Аппаратный DEP","Hardware DEP")+"   •   "+DeveloperEnvironment.ReportFlag(dep.Length==1?dep[0]:null,en);
        }

        internal static IEnumerable<string> DeveloperSshServer(bool en)
        {
            var rows=Query(Cim,"SELECT State,StartMode FROM Win32_Service WHERE Name='sshd'").Select(r=>new[]{Value(r["State"]),Value(r["StartMode"])}).ToArray();
            if(rows.Length==0)yield return T(en,"Служба sshd не зарегистрирована","sshd service not registered");
            else foreach(var service in rows) {
                string status=service[0]=="Running"?T(en,"Работает","Running"):service[0]=="Stopped"?T(en,"Остановлена","Stopped"):T(en,"Переходное или неизвестное состояние","Transitional or unknown state");
                string mode=service[1]=="Auto"?T(en,"Автоматически","Automatic"):service[1]=="Manual"?T(en,"Вручную","Manual"):service[1]=="Disabled"?T(en,"Отключена","Disabled"):T(en,"Неизвестно","Unknown");
                yield return "sshd   •   "+status+"   •   "+mode;
            }
        }
    }
}
