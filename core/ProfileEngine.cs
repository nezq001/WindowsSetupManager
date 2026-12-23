using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Wsm
{
    public static class ProfileEngine
    {
        private sealed class Setting
        {
            public string Id, Path, Name, Ru, En, InfoRu, InfoEn;
            public int Value;
            public Setting(string id, string path, string name, int value, string ru, string en, string infoRu, string infoEn)
            {
                Id=id; Path=path; Name=name; Value=value; Ru=ru; En=en; InfoRu=infoRu; InfoEn=infoEn;
            }
        }
        private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private static readonly Setting[] Catalog = {
            new Setting("extensions",Explorer,"HideFileExt",0,"Показывать расширения файлов","Show file extensions","Проводник показывает тип файла в имени.","Explorer displays the file type in its name."),
            new Setting("hidden",Explorer,"Hidden",1,"Показывать скрытые файлы","Show hidden files","Показывает скрытые файлы и каталоги пользователя.","Shows hidden files and folders."),
            new Setting("this-pc",Explorer,"LaunchTo",1,"Открывать «Этот компьютер»","Open This PC","Новые окна Проводника открываются на странице дисков.","New Explorer windows open on the drives page."),
            new Setting("full-path",@"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState","FullPath",1,"Полный путь в заголовке","Full path in title bar","Показывает полный путь текущего каталога.","Displays the current directory path."),
            new Setting("capture",@"Software\Microsoft\Windows\CurrentVersion\GameDVR","AppCaptureEnabled",0,"Отключить запись игровых клипов","Disable game clip capture","Отключает захват игр для текущего пользователя.","Turns off game capture for this user."),
            new Setting("advertising",@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo","Enabled",0,"Отключить рекламный идентификатор","Disable advertising ID","Приложения теряют доступ к рекламному идентификатору Windows.","Apps lose access to the Windows advertising identifier."),
            new Setting("file-checks",Explorer,"AutoCheckSelect",1,"Флажки выбора файлов","File selection checkboxes","Проводник добавляет флажки для множественного выбора.","Explorer shows checkboxes for selecting multiple files.")
        };
        internal static string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","history");
        internal static string TestPrefix = "";
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength=32768, RecursionLimit=8 };
        public sealed class Entry { public string Id {get;set;} public int? Before {get;set;} public bool Restored {get;set;} }
        public sealed class Batch { public string CreatedUtc {get;set;} public int Version {get;set;} public string State {get;set;} public Entry[] Changes {get;set;} }
        public static string[] Keys { get { return Catalog.Select(x=>x.Id).ToArray(); } }
        private static Setting Get(string id) { return Catalog.Single(x=>x.Id==id); }
        public static string Label(string key,bool en) { var s=Get(key); return en?s.En:s.Ru; }
        public static string Detail(string key,bool en) { var s=Get(key); return (en?s.InfoEn:s.InfoRu)+(en?" Low risk. Reversible. May require signing in again.":" Низкий риск. Возможен откат. Может потребоваться повторный вход."); }
        public static string[] Preset(string name)
        {
            switch(name) {
                case "Gaming": return new[]{"capture","extensions"};
                case "Work": return new[]{"extensions","this-pc","file-checks"};
                case "Developer": return new[]{"extensions","hidden","full-path","this-pc"};
                case "Balanced": return new[]{"extensions","advertising"};
                default: throw new InvalidDataException("Unknown preset.");
            }
        }
        private static int? Read(Setting s)
        {
            using(var k=Registry.CurrentUser.OpenSubKey(TestPrefix+s.Path)) {
                if(k==null || !k.GetValueNames().Contains(s.Name,StringComparer.OrdinalIgnoreCase)) return null;
                if(k.GetValueKind(s.Name)!=RegistryValueKind.DWord) throw new InvalidDataException(s.Name+" — несовместимый тип / incompatible registry type");
                return (int)k.GetValue(s.Name);
            }
        }
        private static void Write(Setting s,int? value)
        {
            using(var k=Registry.CurrentUser.CreateSubKey(TestPrefix+s.Path)) {
                if(value.HasValue) k.SetValue(s.Name,value.Value,RegistryValueKind.DWord);
                else k.DeleteValue(s.Name,false);
                k.Flush();
            }
        }
        private static string Format(int? value,bool en) { return value.HasValue?value.Value.ToString():(en?"Windows default":"по умолчанию"); }
        public static string Target(string key,bool en) { return Format(Get(key).Value,en); }
        public static string Current(string key,bool en) { return Format(Read(Get(key)),en); }
        private static string[] Validate(string[] keys)
        {
            if(keys==null || keys.Length>Catalog.Length || keys.Distinct().Count()!=keys.Length || keys.Except(Keys).Any()) throw new InvalidDataException("Некорректный профиль / invalid profile.");
            return keys;
        }
        private static Entry[] Snapshot(string[] keys)
        { return Validate(keys).Select(k=>new Entry {Id=k,Before=Read(Get(k))}).ToArray(); }
        private static readonly object Gate=new object();
        private static Entry[] reviewed;
        public static string Preview(string[] keys,bool en)
        {
            lock(Gate) {
                reviewed=Snapshot(keys);
                return String.Join(Environment.NewLine,reviewed.Select(e=>Label(e.Id,en)+"   "+Format(e.Before,en)+" → "+Get(e.Id).Value+
                    (e.Before==Get(e.Id).Value?(en?"   (already set)":"   (уже задано)"):"")));
            }
        }
        private static FileStream Acquire()
        {
            Directory.CreateDirectory(Data);
            return new FileStream(Path.Combine(Data,"operations.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        private static void Save(string file,Batch batch)
        {
            string tmp=Path.Combine(Data,Guid.NewGuid().ToString("N")+".tmp");
            try {
                byte[] bytes=Encoding.UTF8.GetBytes(Json.Serialize(batch));
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { stream.Write(bytes,0,bytes.Length); stream.Flush(true); }
                if(File.Exists(file)) File.Replace(tmp,file,null); else File.Move(tmp,file);
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
        private static string ReadBounded(string file)
        {
            using(var f=File.OpenRead(file)) {
                if(f.Length>32768) throw new InvalidDataException("File too large.");
                using(var r=new StreamReader(f,new UTF8Encoding(false,true))) return r.ReadToEnd();
            }
        }
        private static Batch Load(string path)
        {
            var b=Json.Deserialize<Batch>(ReadBounded(path));
            if(b==null || b.Version!=1 || b.Changes==null || !new[]{"pending","applied","undoing","undone"}.Contains(b.State)) throw new InvalidDataException("Invalid journal");
            Validate(b.Changes.Select(e=>e.Id).ToArray());
            return b;
        }
        private static IEnumerable<string> Logs()
        { return Directory.GetFiles(Data,"*.json").OrderByDescending(p=>p,StringComparer.Ordinal); }
        public static string Apply(string[] keys,bool en)
        {
            lock(Gate) using(Acquire()) {
                if(Logs().Select(Load).Any(b=>b.State=="pending"||b.State=="undoing")) throw new InvalidOperationException(en?"Recover the interrupted transaction first.":"Сначала выполните откат прерванной операции.");
                var current=Snapshot(keys);
                if(reviewed==null || !current.Select(e=>e.Id).SequenceEqual(reviewed.Select(e=>e.Id)) || !current.Select(e=>e.Before).SequenceEqual(reviewed.Select(e=>e.Before))) throw new InvalidOperationException(en?"Review the updated plan first.":"Повторите предпросмотр: состояние изменилось.");
                reviewed=null;
                var batch=new Batch {CreatedUtc=DateTime.UtcNow.ToString("u"),Version=1,State="pending",Changes=current.Where(e=>e.Before!=Get(e.Id).Value).ToArray()};
                if(batch.Changes.Length==0) return en?"Already configured.":"Изменения не требуются.";
                string previous=Logs().FirstOrDefault();
                long sequence=previous==null?1:checked(Int64.Parse(Path.GetFileNameWithoutExtension(previous),System.Globalization.CultureInfo.InvariantCulture)+1);
                string file=Path.Combine(Data,sequence.ToString("D18",System.Globalization.CultureInfo.InvariantCulture)+".json");
                Save(file,batch);
                foreach(var e in batch.Changes) {
                    var s=Get(e.Id);
                    if(Read(s)!=e.Before) throw new IOException(en?"External change detected. Review recovery.":"Обнаружено внешнее изменение. Проверьте восстановление.");
                    Write(s,s.Value);
                }
                batch.State="applied"; Save(file,batch);
                return (en?"Applied settings: ":"Применено настроек: ")+batch.Changes.Length;
            }
        }
        public static string[] UndoableKeys()
        {
            lock(Gate) using(Acquire()) {
                var b=Logs().Select(Load).FirstOrDefault(x=>x.State!="undone");
                return b==null?new string[0]:b.Changes.Where(e=>!e.Restored).Select(e=>e.Id).ToArray();
            }
        }
        public static string UndoOne(string key,bool en)
        { Get(key); return Restore(key,en); }
        public static string Undo(bool en)
        { return Restore(null,en); }
        private static string Restore(string key,bool en)
        {
            lock(Gate) using(Acquire()) {
                foreach(var file in Logs()) {
                    var b=Load(file);
                    if(b.State=="undone") continue;
                    var selected=b.Changes.Where(e=>!e.Restored && (key==null||key==e.Id)).ToArray();
                    if(selected.Length==0) throw new InvalidOperationException(en?"Refresh the recovery list.":"Обновите список изменений.");
                    foreach(var e in selected) {
                        var s=Get(e.Id); var v=Read(s);
                        if(v!=e.Before && v!=s.Value) throw new IOException(Label(e.Id,en)+(en?" changed outside WSM. Undo stopped.":" изменено вне WSM. Откат остановлен."));
                    }
                    bool interrupted=b.State!="applied";
                    b.State="undoing"; Save(file,b);
                    foreach(var e in selected.Reverse()) {
                        var s=Get(e.Id); var v=Read(s);
                        if(v==s.Value) Write(s,e.Before);
                        else if(v!=e.Before) throw new IOException("External change / внешнее изменение.");
                        e.Restored=true;
                    }
                    b.State=b.Changes.All(e=>e.Restored)?"undone":interrupted?"pending":"applied";
                    Save(file,b);
                    return en?"Original values restored.":"Исходные значения восстановлены.";
                }
                return en?"Nothing to undo.":"Нет изменений для отката.";
            }
        }
        public static string History(bool en)
        {
            lock(Gate) using(Acquire()) {
                var lines=Logs().Select(file=>{
                    var b=Load(file);
                    string state=b.State;
                    if(!en) state=b.State=="undone"?"отменено":b.State=="applied"?"применено":"требуется восстановление";
                    return b.CreatedUtc+"   "+state+Environment.NewLine+String.Join(", ",b.Changes.Select(e=>Label(e.Id,en)+(e.Restored?(en?" (restored)":" (восстановлено)"):"")));
                }).ToArray();
                return lines.Length==0?(en?"No changes recorded.":"Журнал изменений пуст."):String.Join(Environment.NewLine+Environment.NewLine,lines);
            }
        }
        public static void Export(string file,string[] keys)
        { File.WriteAllText(file,Json.Serialize(new {version=1,settings=Validate(keys)}),new UTF8Encoding(false)); }
        public static string[] Import(string file)
        {
            var d=Json.Deserialize<Dictionary<string,object>>(ReadBounded(file));
            if(d==null || d.Count!=2 || !d.ContainsKey("version") || !Object.Equals(d["version"],1) || !d.ContainsKey("settings")) throw new InvalidDataException("Unsupported profile / неподдерживаемый профиль");
            var items=d["settings"] as System.Collections.IList;
            if(items==null) throw new InvalidDataException("Invalid settings / некорректные настройки");
            return Validate(items.Cast<object>().Select(i=>i as string).ToArray());
        }
    }
}
