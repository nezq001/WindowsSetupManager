using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Wsm
{
    public static class ProfileEngine
    {
        private enum SettingKind { Registry, Visual, Power, Sticky }
        private sealed class Setting
        {
            public string Id, Path, Name, Ru, En, InfoRu, InfoEn, Group;
            public int Value;
            public SettingKind Kind;
            public VisualSetting Visual;
            public Guid Scheme;
            public bool Legacy;
            public Setting(string id, string group, string path, string name, int value, string ru, string en, string infoRu, string infoEn,bool legacy=false)
            {
                Id=id; Group=group; Path=path; Name=name; Value=value; Ru=ru; En=en; InfoRu=infoRu; InfoEn=infoEn; Kind=SettingKind.Registry;Legacy=legacy;
            }
            public Setting(string id, VisualSetting visual, int value, string ru, string en, string infoRu, string infoEn)
            {
                Id=id; Group="visual"; Visual=visual; Value=value; Ru=ru; En=en; InfoRu=infoRu; InfoEn=infoEn; Kind=SettingKind.Visual;
            }
            public Setting(string id, string ru, string en, string infoRu, string infoEn)
            {
                Id=id; Group="keyboard"; Ru=ru; En=en; InfoRu=infoRu; InfoEn=infoEn; Kind=SettingKind.Sticky;
            }
            public Setting(string id, Guid scheme, string ru, string en, string infoRu, string infoEn)
            {
                Id=id; Group="power"; Scheme=scheme; Ru=ru; En=en; InfoRu=infoRu; InfoEn=infoEn; Kind=SettingKind.Power;
            }
        }
        private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        private const string GameBar = @"Software\Microsoft\GameBar";
        private static readonly Setting[] Catalog = {
            new Setting("extensions","explorer",Explorer,"HideFileExt",0,"Показывать расширения файлов","Show file extensions","Проводник показывает тип файла в имени.","Explorer displays the file type in its name.",true),
            new Setting("hidden","explorer",Explorer,"Hidden",1,"Показывать скрытые файлы","Show hidden files","Показывает скрытые файлы и каталоги пользователя.","Shows hidden files and folders.",true),
            new Setting("this-pc","explorer",Explorer,"LaunchTo",1,"Открывать «Этот компьютер»","Open This PC","Новые окна Проводника открываются на странице дисков.","New Explorer windows open on the drives page.",true),
            new Setting("full-path","explorer",@"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState","FullPath",1,"Полный путь в заголовке","Full path in title bar","Показывает полный путь текущего каталога.","Displays the current directory path.",true),
            new Setting("capture","gaming",@"Software\Microsoft\Windows\CurrentVersion\GameDVR","AppCaptureEnabled",0,"Отключить запись игровых клипов","Disable game clip capture","Отключает захват игр для текущего пользователя.","Turns off game capture for this user.",true),
            new Setting("advertising","privacy",@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo","Enabled",0,"Отключить рекламный идентификатор","Disable advertising ID","Приложения теряют доступ к рекламному идентификатору Windows. При повторном включении Windows может создать новый идентификатор; откат восстанавливает параметр, а не прежний идентификатор.","Apps lose access to the Windows advertising identifier. Windows may create a new ID when re-enabled; undo restores the preference only.",true),
            new Setting("file-checks","explorer",Explorer,"AutoCheckSelect",1,"Флажки выбора файлов","File selection checkboxes","Проводник добавляет флажки для множественного выбора.","Explorer shows checkboxes for selecting multiple files.",true),
            new Setting("game-mode","gaming",GameBar,"AutoGameModeEnabled",1,"Включить игровой режим","Enable Game Mode","Выбирает игровой режим Windows для текущего пользователя. Режим применяется Windows с учётом поддержки игры и системных политик.","Selects Windows Game Mode for the current user. Windows applies it according to game support and system policies."),
            new Setting("gamebar-controller-off","gaming",GameBar,"UseNexusForGameBarEnabled",0,"Отключить вызов Game Bar контроллером","Disable controller Game Bar shortcut","Нажатие кнопки контроллера больше не открывает Game Bar. Запуск клавиатурой остаётся доступным.","Stops the controller shortcut opening Game Bar. Keyboard access remains available."),
            new Setting("start-tips-off","personalization",Explorer,"Start_IrisRecommendations",0,"Отключить советы в меню «Пуск»","Disable Start tips and recommendations","Убирает предложения советов, ярлыков и новых приложений в меню «Пуск».","Disables suggested tips, shortcuts and new apps in Start."),
            new Setting("language-list-off","privacy",@"Control Panel\International\User Profile","HttpAcceptLanguageOptOut",1,"Ограничить доступ сайтов к списку языков","Limit website access to language list","Windows не передаёт сайтам список предпочтительных языков этой настройкой. Сайты могут предлагать выбор языка вручную.","Windows opts out of providing the preferred language list through this preference. Sites may ask you to choose a language manually."),
            new Setting("app-launch-tracking-off","privacy",Explorer,"Start_TrackProgs",0,"Отключить отслеживание запуска приложений","Disable app launch tracking","Windows не использует отслеживание запусков для персонализации результатов поиска и меню «Пуск».","Windows disables app launch tracking used to personalize Start and search results."),
            new Setting("animations-off",VisualSetting.ClientAnimation,0,"Отключить анимации интерфейса","Disable interface animations","Убирает анимации клиентской области приложений Windows, учитывающих эту настройку.","Disables client-area animation in applications that honor the Windows setting."),
            new Setting("menu-animation-off",VisualSetting.MenuAnimation,0,"Отключить анимацию меню","Disable menu animation","Отключает анимацию открытия стандартных меню Windows.","Disables animation in standard Windows menus."),
            new Setting("minimize-animation-off",VisualSetting.WindowAnimation,0,"Отключить анимацию сворачивания окон","Disable window minimize animation","Отключает анимацию сворачивания и разворачивания стандартных окон.","Turns off minimize and restore animation for standard windows."),
            new Setting("drag-outline",VisualSetting.FullWindowDrag,0,"Перемещать окна за контур","Drag window outline","При перемещении окна Windows показывает его контур. Содержимое окна перемещается после отпускания.","Windows displays the window outline while dragging. The contents move on release."),
            new Setting("keyboard-cues",VisualSetting.KeyboardCues,1,"Всегда показывать клавиши доступа в меню","Always show menu access keys","Подчёркивает клавиатурные сочетания в стандартных меню Windows.","Underlines keyboard access keys in standard Windows menus."),
            new Setting("sticky-keys-shortcut-off","Отключить вызов залипания клавиш пятью нажатиями Shift","Disable the five-Shift Sticky Keys shortcut",
                "Меняется только сочетание клавиш. Само залипание клавиш сохраняет текущее состояние. Если вы используете этот способ включения, оставьте флажок пустым. Доступен откат.",
                "Only the shortcut changes. Sticky Keys stays in its current state. Leave this unchecked if you rely on the shortcut. Undo restores the shortcut."),
            new Setting("power-balanced",WindowsProfilePlatform.Balanced,"План «Сбалансированный»","Balanced power plan","Выбирает существующий сбалансированный план Windows. Содержимое плана не меняется.","Activates the existing Balanced power plan without changing its settings."),
            new Setting("power-performance",WindowsProfilePlatform.HighPerformance,"План «Высокая производительность»","High performance power plan","Выбирает существующий план высокой производительности. Расход энергии и температура могут вырасти, особенно на ноутбуке.","Activates the existing High performance plan. Energy use and temperature may increase, especially on laptops."),
            new Setting("power-saver",WindowsProfilePlatform.PowerSaver,"План «Экономия энергии»","Power saver power plan","Выбирает существующий энергосберегающий план. Производительность может снизиться.","Activates the existing Power saver plan. Performance may decrease.")
        };
        internal static string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","history");
        internal static string TestPrefix = "";
        internal static IProfilePlatform PlatformOverride = null;
        private static readonly IProfilePlatform WindowsPlatform = new WindowsProfilePlatform();
        private static IProfilePlatform Platform {
            get {
                if(PlatformOverride!=null)return PlatformOverride;
                if(TestPrefix.Length!=0)throw new InvalidOperationException("An isolated platform backend is required for this setting.");
                return WindowsPlatform;
            }
        }
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength=32768, RecursionLimit=8 };
        public sealed class Entry { public string Id {get;set;} public int? Before {get;set;} public string BeforeScheme {get;set;} public bool Restored {get;set;} }
        public sealed class Batch { public string CreatedUtc {get;set;} public int Version {get;set;} public string State {get;set;} public Entry[] Changes {get;set;} }
        public static string[] Keys { get { return Catalog.Select(x=>x.Id).ToArray(); } }
        private static Setting Get(string id) { return Catalog.Single(x=>x.Id==id); }
        public static string Label(string key,bool en) { var s=Get(key); return en?s.En:s.Ru; }
        public static string Category(string key,bool en)
        {
            switch(Get(key).Group) {
                case "explorer":return en?"Explorer":"Проводник";
                case "gaming":return en?"Gaming":"Игры";
                case "privacy":return en?"Privacy":"Конфиденциальность";
                case "personalization":return en?"Personalization":"Персонализация";
                case "visual":return en?"Visual effects":"Визуальные эффекты";
                case "keyboard":return en?"Keyboard":"Клавиатура";
                case "power":return en?"Power":"Электропитание";
                default:throw new InvalidDataException("Unknown setting category.");
            }
        }
        public static string ConflictGroup(string key) { return Get(key).Kind==SettingKind.Power?"power-plan":null; }
        public static string Detail(string key,bool en)
        {
            var s=Get(key);string info=en?s.InfoEn:s.InfoRu;
            if(s.Kind==SettingKind.Sticky)return info;
            if(s.Kind==SettingKind.Power)return info+(en?" Medium risk. Changes the active system plan immediately. Undo restores the original available plan. Existing plan settings and administrator policies remain in effect.":" Средний риск. Активный системный план изменяется сразу. Откат возвращает исходный доступный план. Его настройки и политики администратора действуют в штатном порядке.");
            if(s.Kind==SettingKind.Visual)return info+(en?" Low risk. Reversible. Changes apply to applications that honor Windows user preferences.":" Низкий риск. Возможен откат. Изменение учитывают приложения, использующие настройки пользователя Windows.");
            return info+(en?" Low risk. Reversible preference. May require signing in again. Managed policies take precedence.":" Низкий риск. Параметр обратим. Может потребоваться повторный вход. Политики администратора имеют приоритет.");
        }
        public static string[] Preset(string name)
        {
            switch(name) {
                case "Gaming": return new[]{"capture","extensions","game-mode","gamebar-controller-off","power-performance"};
                case "Work": return new[]{"extensions","this-pc","file-checks","start-tips-off","keyboard-cues","power-balanced"};
                case "Developer": return new[]{"extensions","hidden","full-path","this-pc","keyboard-cues","minimize-animation-off","power-balanced"};
                case "Balanced": return new[]{"extensions","advertising","start-tips-off","language-list-off","app-launch-tracking-off","animations-off","power-balanced"};
                default: throw new InvalidDataException("Unknown preset.");
            }
        }
        private static int? ReadRegistry(Setting s)
        {
            using(var k=Registry.CurrentUser.OpenSubKey(TestPrefix+s.Path)) {
                if(k==null || !k.GetValueNames().Contains(s.Name,StringComparer.OrdinalIgnoreCase)) return null;
                if(k.GetValueKind(s.Name)!=RegistryValueKind.DWord) throw new InvalidDataException(s.Name+" — несовместимый тип / incompatible registry type");
                int value=(int)k.GetValue(s.Name);
                if(!s.Legacy&&value!=0&&value!=1)throw new InvalidDataException(s.Name+" — неподдерживаемое значение / unsupported preference value");
                return value;
            }
        }
        private static void WriteRegistry(Setting s,int? value)
        {
            using(var k=Registry.CurrentUser.CreateSubKey(TestPrefix+s.Path)) {
                if(value.HasValue) k.SetValue(s.Name,value.Value,RegistryValueKind.DWord);
                else k.DeleteValue(s.Name,false);
                k.Flush();
            }
        }
        // User preferences never modify policy keys. Refuse known managed settings
        // rather than claiming that the user preference will override the policy.
        private static bool PolicyValuePresent(string path,string name)
        {
            if(TestPrefix.Length!=0) {
                using(var test=Registry.CurrentUser.OpenSubKey(TestPrefix+path))
                    return test!=null&&test.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase);
            }
            foreach(var root in new[]{Registry.LocalMachine,Registry.CurrentUser})
                using(var k=root.OpenSubKey(path))
                    if(k!=null&&k.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase))return true;
            return false;
        }
        private static void RequireRegistryPreference(Setting s)
        {
            if((s.Id=="advertising"&&PolicyValuePresent(@"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo","DisabledByGroupPolicy"))||
               (s.Id=="capture"&&PolicyValuePresent(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR","AllowGameDVR")))
                throw new InvalidOperationException("Managed by policy / Управляется политикой Windows.");
        }
        private static Entry Read(Setting s,bool checkApplicable)
        {
            var state=new Entry{Id=s.Id};
            if(s.Kind==SettingKind.Power) {
                Guid active=Platform.ActivePowerPlan();
                if(checkApplicable){Platform.RequirePowerPlan(s.Scheme);if(active!=s.Scheme)Platform.RequirePowerPlan(active);}
                state.BeforeScheme=active.ToString("D");
            } else if(s.Kind==SettingKind.Sticky)state.Before=Platform.ReadStickyKeys();
            else if(s.Kind==SettingKind.Visual)state.Before=Platform.ReadVisual(s.Visual)?1:0;
            else {
                if(checkApplicable)RequireRegistryPreference(s);
                state.Before=ReadRegistry(s);
            }
            return state;
        }
        private static Entry Goal(Setting s,Entry original=null)
        {
            if(s.Kind==SettingKind.Sticky && original!=null)
                return new Entry{Id=s.Id,Before=original.Before.Value & ~WindowsProfilePlatform.ShortcutActive};
            return s.Kind==SettingKind.Power?new Entry{Id=s.Id,BeforeScheme=s.Scheme.ToString("D")}:new Entry{Id=s.Id,Before=s.Value};
        }
        private static bool Same(Entry a,Entry b)
        {
            return a.Id==b.Id&&a.Before==b.Before&&String.Equals(a.BeforeScheme,b.BeforeScheme,StringComparison.OrdinalIgnoreCase);
        }
        private static void RequireWritable(Setting s,Entry state)
        {
            if(s.Kind==SettingKind.Power)Platform.RequirePowerPlan(Guid.Parse(state.BeforeScheme));
            else if(s.Kind==SettingKind.Registry)RequireRegistryPreference(s);
        }
        private static void Write(Setting s,Entry state)
        {
            RequireWritable(s,state);
            if(s.Kind==SettingKind.Power)Platform.SetPowerPlan(Guid.Parse(state.BeforeScheme));
            else if(s.Kind==SettingKind.Sticky)Platform.WriteStickyKeys(state.Before.Value);
            else if(s.Kind==SettingKind.Visual)Platform.WriteVisual(s.Visual,state.Before.Value!=0);
            else WriteRegistry(s,state.Before);
            if(!Same(Read(s,false),state))throw new IOException("Windows did not confirm the requested setting / Windows не подтвердила настройку.");
        }
        private static string Format(Setting s,Entry state,bool en)
        {
            if(s.Kind==SettingKind.Power){
                Guid id=Guid.Parse(state.BeforeScheme);
                string name=Platform.PowerPlanName(id);
                return String.Equals(name,id.ToString("D"),StringComparison.OrdinalIgnoreCase)?name:name+" ("+id.ToString("D")+")";
            }
            if(s.Kind==SettingKind.Sticky)return (state.Before.Value&WindowsProfilePlatform.ShortcutActive)!=0?
                (en?"Shortcut on":"Вызов включён"):(en?"Shortcut off":"Вызов выключен");
            if(!state.Before.HasValue)return en?"Windows default":"по умолчанию";
            if(!s.Legacy&&(state.Before==0||state.Before==1))
                return state.Before==1?(en?"On (1)":"Вкл. (1)"):(en?"Off (0)":"Выкл. (0)");
            return state.Before.Value.ToString(CultureInfo.InvariantCulture);
        }
        public static string Target(string key,bool en) { var s=Get(key);return Format(s,Goal(s),en); }
        public static string Current(string key,bool en) { var s=Get(key);return Format(s,Read(s,true),en); }
        internal static string[] ValidateSelection(string[] keys)
        {
            if(keys==null || keys.Length>Catalog.Length || keys.Distinct().Count()!=keys.Length || keys.Except(Keys).Any()) throw new InvalidDataException("Некорректный профиль / invalid profile.");
            if(keys.Count(k=>ConflictGroup(k)=="power-plan")>1)throw new InvalidDataException("Профиль должен содержать не более одного плана питания / Select only one power plan.");
            return keys;
        }
        private static Entry[] Snapshot(string[] keys)
        { return ValidateSelection(keys).Select(k=>Read(Get(k),true)).ToArray(); }
        private static readonly object Gate=new object();
        private static Entry[] reviewed;
        public static string Preview(string[] keys,bool en)
        {
            lock(Gate) {
                reviewed=null;
                var snapshot=Snapshot(keys);
                string plan=String.Join(Environment.NewLine,snapshot.Select(e=>{
                    var s=Get(e.Id);var goal=Goal(s,e);
                    return Label(e.Id,en)+"   "+Format(s,e,en)+" → "+Format(s,goal,en)+
                        (Same(e,goal)?(en?"   (already set)":"   (уже задано)"):" "+Environment.NewLine+Detail(e.Id,en));
                }));
                reviewed=snapshot;
                return plan;
            }
        }
        private static FileStream Acquire()
        {
            Directory.CreateDirectory(Data);
            return new FileStream(Path.Combine(Data,"operations.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }
        private static FileStream AcquireExisting()
        {
            // A read-only overview must not initialize the journal. Legacy records
            // without a lock are read as an observational snapshot; writes still
            // take the existing exclusive lock and revalidate state.
            try{
                if((File.GetAttributes(Data)&FileAttributes.Directory)==0)throw new IOException("Profile history directory is unavailable.");
                return new FileStream(Path.Combine(Data,"operations.lock"),FileMode.Open,FileAccess.Read,FileShare.None);
            }
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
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
            if(b==null || (b.Version!=1&&b.Version!=2) || b.Changes==null || b.Changes.Length==0||b.Changes.Any(e=>e==null)||
                !new[]{"pending","applied","undoing","undone"}.Contains(b.State))throw new InvalidDataException("Invalid journal");
            if(b.State=="undone"&&b.Changes.Any(e=>!e.Restored))throw new InvalidDataException("Incomplete restored journal.");
            ValidateSelection(b.Changes.Select(e=>e.Id).ToArray());
            foreach(var e in b.Changes) {
                var s=Get(e.Id);
                if(b.Version==1&&(!s.Legacy||s.Kind!=SettingKind.Registry))throw new InvalidDataException("Unexpected setting in legacy journal.");
                if(s.Kind==SettingKind.Power){
                    Guid id;
                    if(e.Before.HasValue||!Guid.TryParseExact(e.BeforeScheme,"D",out id)||id==Guid.Empty||e.BeforeScheme!=id.ToString("D"))
                        throw new InvalidDataException("Invalid original power plan.");
                } else if(e.BeforeScheme!=null||
                    (s.Kind==SettingKind.Sticky&&(!e.Before.HasValue||(e.Before.Value&6)!=6))||
                    (s.Kind==SettingKind.Visual&&(!e.Before.HasValue||(e.Before!=0&&e.Before!=1)))||
                    (s.Kind==SettingKind.Registry&&!s.Legacy&&e.Before.HasValue&&e.Before!=0&&e.Before!=1))
                    throw new InvalidDataException("Invalid original setting.");
            }
            return b;
        }
        private static IEnumerable<string> Logs()
        {
            try{return Directory.GetFiles(Data,"*.json").OrderByDescending(p=>p,StringComparer.Ordinal);}
            catch(DirectoryNotFoundException){return Enumerable.Empty<string>();}
        }
        public static string Apply(string[] keys,bool en)
        {
            lock(Gate) using(Acquire()) {
                if(Logs().Select(Load).Any(b=>b.State=="pending"||b.State=="undoing")) throw new InvalidOperationException(en?"Recover the interrupted transaction first.":"Сначала выполните откат прерванной операции.");
                var preview=reviewed;reviewed=null;
                var current=Snapshot(keys);
                if(preview==null || current.Length!=preview.Length || !current.Zip(preview,Same).All(s=>s)) {
                    throw new InvalidOperationException(en?"Review the updated plan first.":"Повторите предпросмотр: состояние изменилось.");
                }
                var batch=new Batch {CreatedUtc=DateTime.UtcNow.ToString("u"),Version=2,State="pending",Changes=current.Where(e=>!Same(e,Goal(Get(e.Id),e))).ToArray()};
                if(batch.Changes.Length==0) return en?"Already configured.":"Изменения не требуются.";
                string previous=Logs().FirstOrDefault();
                long sequence=previous==null?1:checked(Int64.Parse(Path.GetFileNameWithoutExtension(previous),System.Globalization.CultureInfo.InvariantCulture)+1);
                string file=Path.Combine(Data,sequence.ToString("D18",System.Globalization.CultureInfo.InvariantCulture)+".json");
                Save(file,batch);
                foreach(var e in batch.Changes) {
                    var s=Get(e.Id);
                    if(!Same(Read(s,true),e))throw new IOException(en?"External change detected. Review recovery.":"Обнаружено внешнее изменение. Проверьте восстановление.");
                    Write(s,Goal(s,e));
                }
                batch.State="applied"; Save(file,batch);
                return (en?"Applied settings: ":"Применено настроек: ")+batch.Changes.Length;
            }
        }
        public static string[] UndoableKeys()
        {
            lock(Gate) using(AcquireExisting()) {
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
                        var s=Get(e.Id);var v=Read(s,false);
                        if(!Same(v,e)&&!Same(v,Goal(s,e)))throw new IOException(Label(e.Id,en)+(en?" changed outside Winluma. Undo stopped.":" изменено вне Winluma. Откат остановлен."));
                        if(!Same(v,e))RequireWritable(s,e);
                    }
                    bool interrupted=b.State!="applied";
                    b.State="undoing"; Save(file,b);
                    foreach(var e in selected.Reverse()) {
                        var s=Get(e.Id);var v=Read(s,false);
                        if(Same(v,Goal(s,e))&&!Same(v,e))Write(s,e);
                        else if(!Same(v,e))throw new IOException("External change / внешнее изменение.");
                        e.Restored=true;Save(file,b);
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
            lock(Gate) using(AcquireExisting()) {
                var lines=Logs().Select(file=>{
                    var b=Load(file);
                    string state=b.State;
                    if(!en) state=b.State=="undone"?"отменено":b.State=="applied"?"применено":"требуется восстановление";
                    return b.CreatedUtc+"   "+state+Environment.NewLine+String.Join(Environment.NewLine,b.Changes.Select(e=>{
                        var s=Get(e.Id);
                        return Label(e.Id,en)+"   "+Format(s,e,en)+" → "+Format(s,Goal(s,e),en)+(e.Restored?(en?" (restored)":" (восстановлено)"):"");
                    }));
                }).ToArray();
                return lines.Length==0?(en?"No changes recorded.":"Журнал изменений пуст."):String.Join(Environment.NewLine+Environment.NewLine,lines);
            }
        }
        public static void Export(string file,string[] keys)
        { File.WriteAllText(file,Json.Serialize(new {version=1,settings=ValidateSelection(keys)}),new UTF8Encoding(false)); }
        public static string[] Import(string file)
        {
            var d=Json.Deserialize<Dictionary<string,object>>(ReadBounded(file));
            if(d==null || d.Count!=2 || !d.ContainsKey("version") || !Object.Equals(d["version"],1) || !d.ContainsKey("settings")) throw new InvalidDataException("Unsupported profile / неподдерживаемый профиль");
            var items=d["settings"] as System.Collections.IList;
            if(items==null) throw new InvalidDataException("Invalid settings / некорректные настройки");
            return ValidateSelection(items.Cast<object>().Select(i=>i as string).ToArray());
        }
    }
}
