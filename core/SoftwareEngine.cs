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
        public static string Category(string id,bool en)
        {
            switch(id) {
                case "Mozilla.Firefox": return en?"Browser":"Браузер";
                case "Valve.Steam": return en?"Games":"Игры";
                case "7zip.7zip": return en?"Archiver":"Архиватор";
                case "Git.Git": case "Microsoft.VisualStudioCode":return en?"Development":"Разработка";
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
        public static string Run(string[] ids,string operation,bool en)
        {
            if(!new[]{"install","upgrade","uninstall"}.Contains(operation)) throw new ArgumentException("Unknown operation");
            var result=new List<string>();
            foreach(string id in Validate(ids)){
                try {result.Add(SystemEngine.ManagePackage(id,operation,en));}
                catch(Exception ex) {result.Add(id+" • "+ex.GetBaseException().Message); break;}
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
