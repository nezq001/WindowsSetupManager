using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Wsm
{
    public static partial class SystemEngine
    {
        private const string SkipPath=@"Software\WindowsSetupManager\SkippedDriverUpdates";
        private static readonly object OfferLock=new object();
        private static Dictionary<string,string> LastOffers=new Dictionary<string,string>(StringComparer.Ordinal);
        private static string BackupRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","DriverBackups"); }
        }

        private static IEnumerable<string> DriverBackups()
        {
            if(!Directory.Exists(BackupRoot)) yield break;
            foreach(string directory in Directory.EnumerateDirectories(BackupRoot).OrderByDescending(p=>p))
            {
                if ((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0) continue;
                int packages=Directory.EnumerateDirectories(directory).Count(d=> !d.EndsWith(".partial",StringComparison.OrdinalIgnoreCase));
                yield return directory+"   •   INF: "+packages;
            }
        }

        private static Dictionary<string,string> PresentDeviceIds()
        {
            var ids=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var device in Query(Cim,"SELECT Name,HardwareID,CompatibleID FROM Win32_PnPEntity WHERE Present=True"))
                foreach(string property in new[]{"HardwareID","CompatibleID"})
                {
                    var values=device[property] as string[];
                    if(values==null) continue;
                    foreach(string v in values)
                    {
                        if(string.IsNullOrEmpty(v)) continue;
                        string match=property+"   •   "+Value(device["Name"]);
                        if(!ids.ContainsKey(v) || property=="HardwareID") ids[v]=match;
                    }
                }
            return ids;
        }

        private static string OfferKey(string id,int revision)
        {
            Guid update;
            if(!Guid.TryParse(id,out update) || revision<0) throw new InvalidDataException("Windows Update identity");
            return update.ToString("D")+"."+revision.ToString(CultureInfo.InvariantCulture);
        }

        internal static bool IsSkipped(string key)
        {
            object v=Registry.GetValue(@"HKEY_CURRENT_USER\"+SkipPath,key,null);
            return v is int && (int)v==1;
        }

        private static void AddDriverActions(List<SystemAction> actions,bool en)
        {
            string instructions=T(en,
                "Откроется Диспетчер устройств Windows. Для восстановления выберите устройство → Обновить драйвер → Найти драйверы на этом компьютере, затем папку полностью скопированного пакета. Для отката откройте Свойства → Драйвер → Откатить. Выбор драйвера сети или контроллера хранения может прервать подключение или загрузку системы.",
                "Device Manager will open. To restore, select the device, Update driver, Browse my computer for drivers, then a fully copied package folder. To roll back, open Properties, Driver, Roll Back Driver. Changing a network or storage driver can interrupt connectivity or system startup.");
            actions.Add(new SystemAction("restore-drivers",T(en,"Восстановление в Диспетчере устройств","Restore in Device Manager"),instructions+"\n"+BackupRoot,false));
            lock(OfferLock)
                foreach(var entry in LastOffers)
                {
                    bool skipped=IsSkipped(entry.Key);
                    actions.Add(new SystemAction((skipped?"unskip.":"skip.")+entry.Key,
                        (skipped?T(en,"Вернуть в список","Show again"):T(en,"Пропустить в Winluma","Skip in Winluma"))+" · "+entry.Value,
                        T(en,"Изменить видимость только этой редакции предложения в результатах Winluma. Политика Windows Update сохраняется.",
                            "Change this revision’s visibility in Winluma search results. Windows Update policy stays in effect.")+"\n"+entry.Value+"\n"+entry.Key,false));
                }
        }

        private static string SetSkip(string id,bool en)
        {
            bool skip=id.StartsWith("skip.",StringComparison.Ordinal);
            string key=id.Substring(skip?5:7);
            lock(OfferLock)
            {
                if(!LastOffers.ContainsKey(key)) throw new InvalidOperationException(T(en,"Повторите поиск драйверов.","Run a new driver search."));
                using(var reg=Registry.CurrentUser.CreateSubKey(SkipPath))
                {
                    if(skip) reg.SetValue(key,1,RegistryValueKind.DWord);
                    else reg.DeleteValue(key,false);
                }
            }
            return T(en,"Сохранено. Изменение действует при следующем поиске в Winluma.","Saved. This applies to the next driver search in Winluma.");
        }

        private static string OpenDriverManager(bool en)
        {
            var start=new ProcessStartInfo(SystemFile("mmc.exe"),"\""+SystemFile("devmgmt.msc")+"\"")
                { WorkingDirectory=Environment.SystemDirectory, UseShellExecute=false };
            using(var p=Process.Start(start)) {}
            return T(en,"Открыт Диспетчер устройств. Папка резервных копий: ","Device Manager opened. Driver backup folder: ")+BackupRoot;
        }

        private static List<string> DriverHistory(bool en)
        {
            const string driverClassification="ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0";
            dynamic session=null, search=null, history=null;
            var lines=new List<string>();
            try
            {
                session=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session",true));
                search=session.CreateUpdateSearcher();
                int count=Math.Min(250,(int)search.GetTotalHistoryCount());
                if(count==0) return lines;
                history=search.QueryHistory(0,count);
                for(int i=0;i<count;i++)
                {
                    dynamic entry=null, categories=null;
                    try
                    {
                        entry=history.Item(i);
                        categories=entry.Categories;
                        bool driver=false;
                        for(int j=0;j<(int)categories.Count;j++)
                        {
                            dynamic category=null;
                            try
                            {
                                category=categories.Item(j);
                                if(string.Equals((string)category.CategoryID,driverClassification,StringComparison.OrdinalIgnoreCase)) { driver=true; break; }
                            }
                            finally { Release((object)category); }
                        }
                        if(!driver) continue;
                        lines.Add(((DateTime)entry.Date).ToString("g")+"   •   "+Value((object)entry.Title)+"   •   "+
                            T(en,"Код результата: ","Result code: ")+(int)entry.ResultCode+" (0x"+((int)entry.HResult).ToString("X8")+")");
                    }
                    finally { Release((object)categories); Release((object)entry); }
                }
            }
            finally { Release((object)history); Release((object)search); Release((object)session); }
            return lines;
        }
    }
}
