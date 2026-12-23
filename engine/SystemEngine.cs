using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Wsm
{
    public static partial class SystemEngine
    {
        private static string T(bool en, string ru, string english) { return en ? english : ru; }

        private static string Value(object value)
        {
            if (value == null) return "—";
            var sequence = value as Array;
            if (sequence != null) return string.Join(", ", sequence.Cast<object>().Select(Value));
            string s = Convert.ToString(value, CultureInfo.CurrentCulture).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return s.Length == 0 ? "—" : s;
        }

        private static IEnumerable<ManagementObject> Query(string scope, string wql)
        {
            var options = new EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(20) };
            using (var search = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), options))
            using (var rows = search.Get())
            {
                foreach (ManagementObject row in rows) using (row) yield return row;
            }
        }

        private const string Cim = @"root\cimv2";

        private sealed class Report
        {
            public readonly bool En;
            private readonly StringBuilder output = new StringBuilder();
            private readonly CancellationToken cancellation;
            private readonly bool showSources;
            public Report(bool en,CancellationToken token,bool sources) { En=en; cancellation=token; showSources=sources; }
            public void Group(string title, Func<IEnumerable<string>> collect)
            {
                cancellation.ThrowIfCancellationRequested();
                if (output.Length > 0) output.AppendLine();
                output.AppendLine(title);
                try
                {
                    bool any = false;
                    foreach (var item in collect()) { cancellation.ThrowIfCancellationRequested(); if (string.IsNullOrWhiteSpace(item)) continue; output.AppendLine(item); any = true; }
                    if (!any) output.AppendLine(T(En, "Записей нет.", "No records."));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    output.AppendLine(T(En, "Недоступно", "Unavailable") + " (" + Value(ex.GetBaseException().Message) + ")");
                }
            }
            public void Rows(string title, string scope, string query, Func<ManagementObject, string> format)
            {
                if(showSources)
                {
                    string wmiClass=query.Substring(query.IndexOf(" FROM ",StringComparison.OrdinalIgnoreCase)+6).Split(' ')[0];
                    title += "   ·   "+DateTimeOffset.Now.ToString("T")+"   ·   "+wmiClass;
                }
                Group(title, () => Query(scope,query).Select(format));
            }
            public override string ToString() { return output.ToString().TrimEnd(); }
        }

        public static string Read(string section, bool en)
        {
            return Read(section,en,CancellationToken.None);
        }

        public static string Read(string section,bool en,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var r = new Report(en,cancellation,section=="diagnostics" || section=="storage");
            switch (section)
            {
                case "home":
                    Hardware(r);
                    AddDriverJournal(r);
                    Volumes(r);
                    Problems(r);
                    Protection(r);
                    UpdateServices(r);
                    r.Group(T(en,"Обновления в локальном кэше Windows Update","Updates in Windows Update local cache"), () => UpdateList(false,false,en,true));
                    r.Rows(T(en,"Автозагрузка • записи WMI","Startup • WMI entries"),Cim,"SELECT Name,Location FROM Win32_StartupCommand",x=>Line(x,"Name","Location"));
                    Events(r, "System", false);
                    break;
                case "drivers":
                    AddDriverJournal(r);
                    r.Group(T(en,"Сохранённые копии драйверов","Driver backups"), DriverBackups);
                    r.Group(T(en,"Драйверы в последних 250 операциях Windows Update","Driver entries among the latest 250 Windows Update operations"), () => DriverHistory(en));
                    Problems(r);
                    r.Rows(T(en,"Устройства и идентификаторы","Devices and identifiers"),Cim,
                        "SELECT Name,PNPClass,DeviceID,HardwareID,CompatibleID,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present=True",
                        x => Line(x,"Name","PNPClass","DeviceID") + "\n   Hardware ID: " + Value(x["HardwareID"]) + "\n   Compatible ID: " + Value(x["CompatibleID"]));
                    r.Rows(T(en,"Установленные INF • версия, поставщик и подписант","Installed INF • version, provider and signer"),Cim,
                        "SELECT DeviceName,DeviceID,DriverVersion,DriverProviderName,InfName,IsSigned,Signer FROM Win32_PnPSignedDriver",
                        x => Line(x,"DeviceName","DriverVersion","InfName","DriverProviderName") + "\n   " + Line(x,"DeviceID","Signer") + "   •   " + T(en,"Подпись по WMI: ","Signed (WMI): ") + Value(x["IsSigned"]));
                    break;
                case "storage":
                    Volumes(r);
                    r.Rows(T(en,"Физические накопители","Physical disks"),@"root\Microsoft\Windows\Storage",
                        "SELECT FriendlyName,BusType,HealthStatus,OperationalStatus,Size FROM MSFT_PhysicalDisk",
                        x => Line(x,"FriendlyName") + "   •   " + GiB(x["Size"]) + "   •   " + T(en,"Состояние: ","Health: ") + DiskHealth(x["HealthStatus"],en));
                    r.Rows(T(en,"Показания надёжности накопителей","Drive reliability counters"),@"root\Microsoft\Windows\Storage",
                        "SELECT DeviceId,Temperature,Wear,PowerOnHours,ReadErrorsUncorrected,WriteErrorsUncorrected FROM MSFT_StorageReliabilityCounter",
                        x=>Value(x["DeviceId"])+"   •   "+Value(x["Temperature"])+" °C   •   "+T(en,"Износ: ","Wear: ")+Value(x["Wear"])+" %\n   "+
                           T(en,"Часы работы: ","Power-on hours: ")+Value(x["PowerOnHours"])+"   •   "+T(en,"Неисправленные ошибки чтения / записи: ","Uncorrected reads / writes: ")+Line(x,"ReadErrorsUncorrected","WriteErrorsUncorrected"));
                    r.Rows(T(en,"Тома • признак необходимости проверки","Volumes • dirty bit"),Cim,
                        "SELECT DriveLetter,FileSystem,DirtyBitSet FROM Win32_Volume WHERE DriveType=3",x=>Line(x,"DriveLetter","FileSystem","DirtyBitSet"));
                    Events(r, "System", true); break;
                case "services":
                    r.Rows(T(en,"Службы • состояние и тип запуска","Services • state and start mode"),Cim,
                        "SELECT Name,DisplayName,State,StartMode,Description FROM Win32_Service",x =>
                            Line(x,"DisplayName","Name","State","StartMode") + "\n   " + Value(x["Description"]) + "\n   " + T(en,"Зависимости: ","Dependencies: ") +
                            Value(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + x["Name"],"DependOnService",null)));
                    break;
                case "startup":
                    r.Rows(T(en,"Команды автозагрузки","Startup commands"),Cim,"SELECT Name,Command,Location FROM Win32_StartupCommand",x=>Line(x,"Name","Location","Command"));
                    foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                        foreach (var key in new[] {"Run","RunOnce"})
                        {
                            string path = @"Software\Microsoft\Windows\CurrentVersion\" + key;
                            r.Group(hive.Name + "\\" + path, () => RegistryValues(hive,path));
                        }
                    foreach (var folder in new[]{Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup})
                        r.Group(Environment.GetFolderPath(folder), () => Directory.EnumerateFiles(Environment.GetFolderPath(folder)).Select(Path.GetFileName));
                    r.Rows(T(en,"Службы с автоматическим запуском","Automatic services"),Cim,"SELECT DisplayName,Name,State FROM Win32_Service WHERE StartMode='Auto'",x=>Line(x,"DisplayName","Name","State"));
                    r.Rows(T(en,"Задачи с триггером загрузки или входа","Tasks triggered at boot or logon"),@"root\Microsoft\Windows\TaskScheduler","SELECT TaskName,TaskPath,Triggers FROM MSFT_ScheduledTask",
                        x => HasStartupTrigger(x) ? Line(x,"TaskPath","TaskName") : "");
                    break;
                case "network":
                    r.Group(T(en,"Сетевые интерфейсы","Network interfaces"), () => Adapters(en));
                    r.Rows(T(en,"Маршруты IPv4","IPv4 routes"),Cim,"SELECT Destination,Mask,NextHop,Metric1,InterfaceIndex FROM Win32_IP4RouteTable",x=>Line(x,"Destination","Mask","NextHop","Metric1","InterfaceIndex"));
                    r.Group(T(en,"Прокси текущего пользователя","Current user proxy"),() => new[]{ "ProxyEnable   •   " + Value(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Internet Settings","ProxyEnable",null)) + "\nProxyServer   •   " + Value(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Internet Settings","ProxyServer",null)) });
                    break;
                case "apps": case "software":
                    r.Group(T(en,"Установленные приложения рабочего стола","Installed desktop applications"), () => DesktopApps().Distinct().OrderBy(x => x,StringComparer.CurrentCultureIgnoreCase));
                    r.Group(T(en,"Пакеты текущего пользователя • версия, зависимости, возможность удаления","Current user packages • version, dependencies, removability"),() => new[]{Packages(en)});
                    break;
                case "security": Protection(r); break;
                case "privacy":
                    foreach (var item in new[]{"AdvertisingInfo|Enabled","ContentDeliveryManager|SubscribedContent-338393Enabled"})
                    {
                        string[] p = item.Split('|');
                        r.Group(p[0], () => new[]{p[1] + "   •   " + Value(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\"+p[0],p[1],null))});
                    }
                    break;
                case "repair": UpdateServices(r); Events(r,"System",false); Events(r,"Application",false); break;
                case "diagnostics":
                    Hardware(r);
                    Performance(r);
                    r.Group(T(en,"Активная схема электропитания","Active power plan")+"   ·   "+DateTimeOffset.Now.ToString("T")+"   ·   powercfg",()=>new[] {Capture(SystemFile("powercfg.exe"),"/getactivescheme",15000,Encoding.GetEncoding((int)GetOEMCP()))});
                    r.Rows(T(en,"Процессор • счётчики производительности","Processor • performance counters"),Cim,
                        "SELECT Name,ProcessorFrequency,PercentPerformanceLimit,PerformanceLimitFlags FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'",
                        x=>Value(x["ProcessorFrequency"])+" MHz   •   "+T(en,"Предел производительности: ","Performance limit: ")+Value(x["PercentPerformanceLimit"])+" %   •   Flags: "+Value(x["PerformanceLimitFlags"]));
                    r.Rows(T(en,"Активные движки GPU • счётчики загрузки","Active GPU engines • utilization counters"),Cim,
                        "SELECT Name,UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine WHERE UtilizationPercentage>0",x=>Line(x,"Name")+"   •   "+Value(x["UtilizationPercentage"])+" %");
                    r.Rows(T(en,"Модули памяти • объём и частота","Memory modules • capacity and speed"),Cim,"SELECT DeviceLocator,Capacity,ConfiguredClockSpeed FROM Win32_PhysicalMemory",x => Value(x["DeviceLocator"]) + "   •   " + GiB(x["Capacity"]) + "   •   " + Value(x["ConfiguredClockSpeed"]) + " MHz");
                    r.Rows(T(en,"Температура зон ACPI (по датчикам прошивки)","ACPI thermal zones (firmware sensors)"),@"root\wmi","SELECT InstanceName,CurrentTemperature FROM MSAcpi_ThermalZoneTemperature",x=>Value(x["InstanceName"])+"   •   "+((Convert.ToDouble(x["CurrentTemperature"])/10)-273.15).ToString("N1")+" °C");
                    Problems(r); Events(r,"System",false); Events(r,"Application",false); break;
                case "updates": r.Group(T(en,"Предложения Windows Update","Windows Update offers"), () => UpdateList(true,false,en,false)); break;
                default: throw new ArgumentException("Unknown section","section");
            }
            cancellation.ThrowIfCancellationRequested();
            return r.ToString();
        }

        private static string Line(ManagementObject row, params string[] fields)
        { return string.Join("   •   ", fields.Select(k => Value(row[k]))); }

        private static bool HasStartupTrigger(ManagementObject row)
        {
            var triggers = row["Triggers"] as ManagementBaseObject[];
            return triggers != null && triggers.Any(t => t.ClassPath.ClassName=="MSFT_TaskBootTrigger" || t.ClassPath.ClassName=="MSFT_TaskLogonTrigger");
        }

        private static string DiskHealth(object value,bool en)
        {
            switch(Convert.ToString(value,CultureInfo.InvariantCulture))
            {
                case "0": return T(en,"Исправен","Healthy");
                case "1": return T(en,"Предупреждение","Warning");
                case "2": return T(en,"Неисправен","Unhealthy");
                default: return T(en,"Неизвестно","Unknown");
            }
        }

        private static string GiB(object bytes)
        {
            if (bytes==null) return "—";
            return (Convert.ToDouble(bytes,CultureInfo.InvariantCulture)/1073741824d).ToString("N1") + " GiB";
        }

        private static void Hardware(Report r)
        {
            bool en = r.En;
            r.Rows("Windows",Cim,"SELECT Caption,Version,BuildNumber,OSArchitecture FROM Win32_OperatingSystem",x=>Line(x,"Caption","Version","BuildNumber","OSArchitecture"));
            r.Rows(T(en,"Процессор","Processor"),Cim,"SELECT Name,NumberOfCores,NumberOfLogicalProcessors,LoadPercentage,CurrentClockSpeed FROM Win32_Processor",x=>
                Value(x["Name"])+"   •   "+Value(x["NumberOfCores"])+" / "+Value(x["NumberOfLogicalProcessors"])+"   •   "+Value(x["CurrentClockSpeed"])+" MHz   •   "+Value(x["LoadPercentage"])+" %");
            r.Rows(T(en,"Графика • версия драйвера и частота","Graphics • driver version and refresh rate"),Cim,"SELECT Name,DriverVersion,CurrentRefreshRate,CurrentHorizontalResolution,CurrentVerticalResolution FROM Win32_VideoController",x=>Line(x,"Name","DriverVersion")+"   •   "+Value(x["CurrentHorizontalResolution"])+" × "+Value(x["CurrentVerticalResolution"])+"   •   "+((Convert.ToUInt32(x["CurrentRefreshRate"])>1)? Value(x["CurrentRefreshRate"])+" Hz":"—"));
            r.Rows(T(en,"Компьютер и доступная системе физическая память","Computer and OS-visible physical memory"),Cim,"SELECT Manufacturer,Model,TotalPhysicalMemory FROM Win32_ComputerSystem",x=>Line(x,"Manufacturer","Model")+"   •   "+GiB(x["TotalPhysicalMemory"]));
            r.Rows(T(en,"Материнская плата","Motherboard"),Cim,"SELECT Manufacturer,Product FROM Win32_BaseBoard",x=>Line(x,"Manufacturer","Product"));
            r.Rows("BIOS / UEFI",Cim,"SELECT Manufacturer,SMBIOSBIOSVersion,ReleaseDate FROM Win32_BIOS",x=>
                Line(x,"Manufacturer","SMBIOSBIOSVersion")+"   •   "+(x["ReleaseDate"]==null?"—":ManagementDateTimeConverter.ToDateTime((string)x["ReleaseDate"]).ToShortDateString()));
        }

        private static void Volumes(Report r)
        {
            r.Group(T(r.En,"Локальные диски","Local drives"),() => DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed && d.IsReady).Select(d=>d.Name + "   •   " + d.DriveFormat + "   •   " + GiB(d.AvailableFreeSpace) + T(r.En," свободно из "," free of ") + GiB(d.TotalSize)));
        }

        private static void Problems(Report r)
        {
            r.Rows(T(r.En,"Устройства с ошибкой PnP • код диспетчера конфигурации","Devices with PnP errors • configuration manager code"),Cim,
                "SELECT Name,DeviceID,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present=True AND ConfigManagerErrorCode<>0",x=> Line(x,"Name","DeviceID","ConfigManagerErrorCode"));
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("wscapi.dll", ExactSpelling=true)]
        private static extern int WscGetSecurityProviderHealth(uint providers, out int health);

        private static string Health(uint provider,bool en)
        {
            int status;
            int hr = WscGetSecurityProviderHealth(provider,out status);
            if(hr!=0) return T(en,"Недоступно","Unavailable")+" (0x"+hr.ToString("X8")+")";
            switch(status)
            {
                case 0:return T(en,"Исправно","Good");
                case 1:return T(en,"Не отслеживается","Not monitored");
                case 2:return T(en,"Требуется внимание","Poor");
                case 3:return T(en,"Отложено","Snoozed");
                default:return T(en,"Недоступно","Unavailable");
            }
        }

        private static void Protection(Report r)
        {
            r.Group("Windows Security",() => new[]{T(r.En,"Антивирус","Antivirus")+"   •   "+Health(4,r.En),T(r.En,"Брандмауэр","Firewall")+"   •   "+Health(1,r.En)});
            r.Rows("Microsoft Defender", @"root\Microsoft\Windows\Defender",
                "SELECT AntivirusEnabled,RealTimeProtectionEnabled,AntivirusSignatureVersion FROM MSFT_MpComputerStatus",
                x=>T(r.En,"Антивирус • ","Antivirus • ")+Value(x["AntivirusEnabled"])+"\n"+T(r.En,"Защита в реальном времени • ","Real-time protection • ")+Value(x["RealTimeProtectionEnabled"])+"\n"+T(r.En,"Базы • ","Definitions • ")+Value(x["AntivirusSignatureVersion"]));
        }

        private static void UpdateServices(Report r)
        {
            r.Rows("Windows Update / BITS",Cim,"SELECT Name,State,StartMode FROM Win32_Service WHERE Name='wuauserv' OR Name='BITS'",x=>Line(x,"Name","State","StartMode"));
        }

        private static void Events(Report r,string log,bool disk)
        {
            string title = disk ? T(r.En,"Последние ошибки накопителей","Recent storage errors") : T(r.En,"Последние критические события и ошибки","Recent critical events and errors");
            r.Group(title+"   •   "+log, () => ReadEvents(log,disk));
        }

        private static IEnumerable<string> ReadEvents(string log,bool disk)
        {
            string filter = disk ? " and (Provider[@Name='disk'] or Provider[@Name='Ntfs'] or Provider[@Name='storahci'] or Provider[@Name='stornvme'])":"";
            var query = new EventLogQuery(log,PathType.LogName,"*[System[(Level=1 or Level=2)"+filter+"]]") { ReverseDirection=true };
            using(var reader=new EventLogReader(query))
                for(int i=0;i<10;i++)
                    using(var e=reader.ReadEvent())
                    {
                        if(e==null) yield break;
                        string message;
                        try { message=Value(e.FormatDescription()); } catch(EventLogException) { message="—"; }
                        yield return Value(e.TimeCreated)+"   •   "+e.ProviderName+"   •   ID "+e.Id+"\n   "+message;
                    }
        }

        private static IEnumerable<string> Adapters(bool en)
        {
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.NetworkInterfaceType!=NetworkInterfaceType.Loopback))
            {
                var ip=nic.GetIPProperties();
                yield return nic.Name+"   •   "+nic.Description+"   •   "+nic.OperationalStatus+
                    "\n   IP   "+string.Join(", ",ip.UnicastAddresses.Select(a=>a.Address.ToString()))+
                    "\n   DNS   "+string.Join(", ",ip.DnsAddresses.Select(a=>a.ToString()))+
                    "\n   "+T(en,"Шлюз","Gateway")+"   "+string.Join(", ",ip.GatewayAddresses.Select(a=>a.Address.ToString()));
            }
        }

        private static IEnumerable<string> RegistryValues(RegistryKey hive,string path)
        {
            using(var key=hive.OpenSubKey(path))
                if(key!=null) foreach(string n in key.GetValueNames()) yield return n+"   •   "+Value(key.GetValue(n,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
        }

        private static IEnumerable<string> DesktopApps()
        {
            foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
                foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
                    using(var root=RegistryKey.OpenBaseKey(hive,view))
                    using(var list=root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        if(list!=null) foreach(string id in list.GetSubKeyNames())
                            using(var entry=list.OpenSubKey(id))
                            {
                                if(entry==null || entry.GetValue("DisplayName")==null || Convert.ToString(entry.GetValue("SystemComponent"))=="1") continue;
                                yield return Value(entry.GetValue("DisplayName"))+"   •   "+Value(entry.GetValue("DisplayVersion"))+"   •   "+Value(entry.GetValue("Publisher"));
                            }
        }
    }
}
