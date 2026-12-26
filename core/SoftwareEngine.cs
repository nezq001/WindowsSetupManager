using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Wsm
{
    public static class SoftwareEngine
    {
        public static string[] Ids {get{return (string[])SystemEngine.PackageIds.Clone();}}
        public static string[] DeveloperPreset() {
            return new[]{"Microsoft.WindowsTerminal","Microsoft.PowerShell","Git.Git","Microsoft.VisualStudioCode"};
        }
        public static string Label(string id,bool en)
        {
            switch(id) {
                case "Mozilla.Firefox": return "Mozilla Firefox";
                case "Valve.Steam": return "Steam";
                case "7zip.7zip": return "7-Zip";
                case "Git.Git": return "Git for Windows";
                case "Microsoft.VisualStudioCode": return "Visual Studio Code";
                case "VideoLAN.VLC": return "VLC media player";
                case "TheDocumentFoundation.LibreOffice": return "LibreOffice";
                case "Microsoft.PowerToys": return "PowerToys";
                case "WiresharkFoundation.Wireshark": return "Wireshark";
                case "KeePassXCTeam.KeePassXC": return "KeePassXC";
                case "Microsoft.WindowsTerminal": return "Windows Terminal";
                case "Microsoft.PowerShell": return "PowerShell 7";
                case "Python.Python.3.14": return "Python 3.14";
                case "OpenJS.NodeJS.LTS": return "Node.js LTS";
                case "Rustlang.Rustup": return "Rustup";
                case "Microsoft.VisualStudio.2022.BuildTools": return "Visual Studio Build Tools 2022";
                default:return id;
            }
        }
        public static string Detail(string id,bool en)
        {
            switch(id) {
                case "Git.Git":return en?"Distributed version control.":"Распределённая система контроля версий.";
                case "Microsoft.WindowsTerminal":return en?"Tabbed terminal for Windows shells and WSL.":"Терминал с вкладками для оболочек Windows и WSL.";
                case "Microsoft.PowerShell":return en?"Modern PowerShell, installed alongside the built-in Windows PowerShell.":"Современный PowerShell, устанавливается вместе со встроенным Windows PowerShell.";
                case "Microsoft.VisualStudioCode":return en?"Code editor; extensions are selected separately.":"Редактор кода, расширения выбираются отдельно.";
                case "Python.Python.3.14":return en?"Python 3.14 runtime for scripts and projects.":"Среда Python 3.14 для скриптов и проектов.";
                case "OpenJS.NodeJS.LTS":return en?"JavaScript runtime with npm, LTS channel.":"Среда JavaScript с npm, канал LTS.";
                case "Rustlang.Rustup":return en?"Rust toolchain manager. The Windows MSVC toolchain needs the C++ Build Tools workload.":"Менеджер цепочки инструментов Rust. Для MSVC нужны C++ Build Tools.";
                case "Microsoft.VisualStudio.2022.BuildTools":return en?"Build tools including optional C++ and Windows SDK workloads. Select workloads in the Visual Studio installer; publisher license terms apply.":"Инструменты сборки, включая дополнительные компоненты C++ и Windows SDK. Выберите рабочие нагрузки в установщике Visual Studio; действуют условия лицензии издателя.";
                default:return "";
            }
        }
        public static string Category(string id,bool en)
        {
            switch(id) {
                case "Mozilla.Firefox": return en?"Browser":"Браузер";
                case "Valve.Steam": return en?"Games":"Игры";
                case "7zip.7zip": return en?"Archiver":"Архиватор";
                case "Git.Git": case "Microsoft.VisualStudioCode":case "Microsoft.WindowsTerminal":case "Microsoft.PowerShell":
                    return en?"Development essentials":"Основы разработки";
                case "Python.Python.3.14":case "OpenJS.NodeJS.LTS":case "Rustlang.Rustup":case "Microsoft.VisualStudio.2022.BuildTools":
                    return en?"Languages and build tools (optional)":"Языки и инструменты сборки (по выбору)";
                case "VideoLAN.VLC":return en?"Media":"Мультимедиа";
                case "TheDocumentFoundation.LibreOffice":return en?"Office":"Офис";
                case "WiresharkFoundation.Wireshark":return en?"Network":"Сеть";
                case "KeePassXCTeam.KeePassXC":return en?"Security":"Безопасность";
                default:return en?"System tools":"Системные инструменты";
            }
        }
        private static string[] Validate(string[] ids)
        {
            if(ids==null || ids.Length>Ids.Length || ids.Distinct().Count()!=ids.Length || ids.Except(Ids).Any()) throw new InvalidDataException("Invalid package set / некорректный набор программ.");
            return ids;
        }
        internal static string HistoryDirectory {get{return Path.Combine(ProfileEngine.Data,"software");}}
        public static string History(bool en){return PackageHistory.Report(HistoryDirectory,en);}

        internal static string ManagePackage(string id,string op,bool en,string directory,Func<string,string,bool,int> execute)
        {
            int? code=null;
            Exception failure=null;
            try {code=execute(id,op,en);}
            catch(Exception error){failure=error;}
            bool saved=PackageHistory.Record(directory,op,id,code);
            string result=id+"   •   "+(code.HasValue?
                (en?"WinGet exit code: ":"Код завершения WinGet: ")+"0x"+code.Value.ToString("X8"):
                failure.GetBaseException().Message);
            if(!saved)result+=en?" (history not saved)":" (история не сохранена)";
            if(code!=0)throw new InvalidOperationException(result);
            return result;
        }

        public static string Run(string[] ids,string operation,bool en)
        {
            return RunPackages(ids,operation,en,HistoryDirectory,SystemEngine.ExecutePackage);
        }
        internal static string RunPackages(string[] ids,string operation,bool en,string directory,Func<string,string,bool,int> execute,
            System.Threading.CancellationToken stop=default(System.Threading.CancellationToken),Action<int,string> starting=null)
        {
            if(!new[]{"install","upgrade","uninstall"}.Contains(operation)) throw new ArgumentException("Unknown operation");
            var result=new List<string>();
            string[] selected=Validate(ids).ToArray();
            for(int i=0;i<selected.Length;i++){
                if(stop.IsCancellationRequested) {
                    result.Add((en?"Stopped. Not attempted: ":"Остановлено. Не запускались: ")+String.Join(", ",selected.Skip(i)));
                    break;
                }
                if(starting!=null)starting(i,selected[i]);
                try {result.Add(ManagePackage(selected[i],operation,en,directory,execute));}
                catch(Exception ex) {
                    result.Add(ex.GetBaseException().Message);
                    if(i+1<selected.Length) result.Add((en?"Not attempted: ":"Не запускались: ")+String.Join(", ",selected.Skip(i+1)));
                    break;
                }
            }
            return String.Join(Environment.NewLine,result);
        }
        public static void Export(string path,string[] ids)
        {
            File.WriteAllText(path,new JavaScriptSerializer().Serialize(new {version=1,packages=Validate(ids)}),new UTF8Encoding(false));
        }
        public static string[] Import(string path)
        {
            using(var stream=File.OpenRead(path)){
                if(stream.Length>8192) throw new InvalidDataException("File too large.");
                using(var reader=new StreamReader(stream,new UTF8Encoding(false,true))){
                    var data=new JavaScriptSerializer{RecursionLimit=5}.Deserialize<Dictionary<string,object>>(reader.ReadToEnd());
                    if(data==null || data.Count!=2 || !data.ContainsKey("version") || !Object.Equals(data["version"],1) || !data.ContainsKey("packages") || !(data["packages"] is System.Collections.IList)) throw new InvalidDataException("Invalid package set.");
                    return Validate(((System.Collections.IList)data["packages"]).Cast<object>().Select(x=>x as string).ToArray());
                }
            }
        }
    }
}
