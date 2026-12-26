using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Wsm
{
    public sealed class OptionalAppInfo
    {
        public string Name,Family,FullName,Version,State,Reason,Label;
    }

    public static partial class SystemEngine
    {
        private sealed class OptionalApp {
            internal string Name,Family,Label,ProductId;
            internal OptionalApp(string name,string label,string productId,string publisher="8wekyb3d8bbwe") {Name=name;Label=label;ProductId=productId;Family=name+"_"+publisher;}
        }
        // This narrow catalog excludes Store, App Installer, shell/security components
        // and Xbox identity/services. Every action rechecks Windows package metadata.
        private static readonly OptionalApp[] OptionalApps = {
            new OptionalApp("Microsoft.BingWeather","MSN Weather","9WZDNCRFJ3Q2"),new OptionalApp("Microsoft.BingNews","Microsoft News","9WZDNCRFHVFW"),
            new OptionalApp("Microsoft.MicrosoftSolitaireCollection","Microsoft Solitaire Collection","9WZDNCRFHWD2"),new OptionalApp("Microsoft.WindowsFeedbackHub","Feedback Hub","9NBLGGH4R32N"),
            new OptionalApp("Microsoft.WindowsMaps","Windows Maps",null),new OptionalApp("Microsoft.GamingApp","Xbox","9MV0B5HZVK9Z"),new OptionalApp("Microsoft.XboxApp","Xbox Console Companion",null),
            new OptionalApp("Microsoft.XboxGamingOverlay","Xbox Game Bar","9NZKPSTSNW4P"),new OptionalApp("Microsoft.XboxGameOverlay","Xbox Game Overlay",null),
            new OptionalApp("Microsoft.YourPhone","Phone Link","9NMPJ99VJBWV"),new OptionalApp("Clipchamp.Clipchamp","Microsoft Clipchamp","9P1J8S7CCWWT","yxz26nhyzhsrt"),
            new OptionalApp("Microsoft.Todos","Microsoft To Do","9NBLGGH5R558"),new OptionalApp("Microsoft.Windows.Photos","Microsoft Photos","9WZDNCRFJBH4"),
            new OptionalApp("Microsoft.WindowsCamera","Windows Camera","9WZDNCRFJBBG"),new OptionalApp("Microsoft.WindowsSoundRecorder","Windows Sound Recorder","9WZDNCRFHWKN"),
            new OptionalApp("Microsoft.ZuneMusic","Windows Media Player","9WZDNCRFJ3PT"),new OptionalApp("MicrosoftCorporationII.QuickAssist","Quick Assist","9P7BP5VNWKX5")
        };
        private static OptionalApp App(string name){var app=OptionalApps.SingleOrDefault(x=>x.Name==name);if(app==null)throw new ArgumentException("Unknown optional app.");return app;}
        private const string AppPackageQuery="Appx\\Get-AppxPackage -PackageTypeFilter Main,Framework,Resource,Bundle,Optional -ErrorAction Stop";
        private const string AppInventoryScript=
            "$all=@("+AppPackageQuery+");"+
            "function Assess([string]$name,[string]$family){"+
            "$same=@($all | Where-Object {$_.PackageFamilyName -ceq $family});"+
            "$main=@($same | Where-Object {-not $_.IsBundle -and -not $_.IsResourcePackage});"+
            "$bundles=@($same | Where-Object {$_.IsBundle});"+
            "$row=[ordered]@{Name=$name;Family=$family;FullName='';Version='';State='Absent';Reason='Absent'};"+
            "if($main.Count -eq 0){if($same.Count -ne 0){$row.State='Blocked';$row.Reason='Ambiguous'};return [pscustomobject]$row};"+
            "$row.Version=[string]$main[0].Version;$row.State='Blocked';$row.Reason='Ambiguous';"+
            "if($main.Count -ne 1 -or $bundles.Count -gt 1){return [pscustomobject]$row};"+
            "$p=if($bundles.Count -eq 1){$bundles[0]}else{$main[0]};$row.FullName=[string]$p.PackageFullName;"+
            "foreach($member in $same){"+
            "if($member.NonRemovable -ne $false -or $member.IsFramework -ne $false){$row.Reason='Protected';return [pscustomobject]$row};"+
            "if($member.IsDevelopmentMode -ne $false -or [string]$member.SignatureKind -cne 'Store' -or [string]$member.Status -cne 'Ok'){$row.Reason='Unverified';return [pscustomobject]$row}};"+
            "foreach($other in $all){if($other.PackageFamilyName -ne $family -and ($other.Dependencies | Where-Object {$_.PackageFamilyName -eq $family})){$row.Reason='Dependencies';return [pscustomobject]$row}};"+
            "$row.State='Removable';$row.Reason='Eligible';return [pscustomobject]$row};";
        public static OptionalAppInfo[] OptionalAppInventory(){
            string rows=String.Join(";",OptionalApps.Select(a=>"$rows+=@(Assess '"+a.Name+"' '"+a.Family+"')"));
            string json=PowerShellAppx(AppInventoryScript+"$rows=@();"+rows+";ConvertTo-Json -InputObject @($rows) -Compress");
            var result=new JavaScriptSerializer{MaxJsonLength=128*1024,RecursionLimit=5}.Deserialize<OptionalAppInfo[]>(json);
            if(result==null||result.Length!=OptionalApps.Length||result.Select(r=>r.Name).Distinct(StringComparer.Ordinal).Count()!=OptionalApps.Length)throw new InvalidDataException("Optional app inventory is incomplete.");
            foreach(var row in result){
                var app=App(row.Name);
                if(row.Family!=app.Family||!new[]{"Absent","Blocked","Removable"}.Contains(row.State)||!new[]{"Absent","Ambiguous","Protected","Unverified","Dependencies","Eligible"}.Contains(row.Reason)||
                    (row.State=="Removable"&&String.IsNullOrEmpty(row.FullName)))throw new InvalidDataException("Unexpected optional app metadata.");
                row.Label=app.Label;
            }
            return result;
        }
        public static string OptionalAppStoreUri(string name){
            var app=App(name);
            return app.ProductId==null?null:"ms-windows-store://pdp/?ProductId="+app.ProductId;
        }
        public static string OptionalAppPurpose(string name,bool en){
            switch(name){
                case "Microsoft.BingWeather":return T(en,"Прогноз погоды и избранные города","Weather forecasts and saved cities");
                case "Microsoft.BingNews":return T(en,"Новостная лента и подписки","News feed and subscriptions");
                case "Microsoft.MicrosoftSolitaireCollection":return T(en,"Коллекция пасьянсов и игровой прогресс","Solitaire games and progress");
                case "Microsoft.WindowsFeedbackHub":return T(en,"Отправка отзывов и сообщений об ошибках Windows","Windows feedback and bug reports");
                case "Microsoft.WindowsMaps":return T(en,"Карты и маршруты","Maps and directions");
                case "Microsoft.GamingApp":return T(en,"Библиотека игр Xbox и Game Pass","Xbox and Game Pass library");
                case "Microsoft.XboxApp":return T(en,"Связь с консолью Xbox","Xbox console connection");
                case "Microsoft.XboxGamingOverlay":return T(en,"Игровая панель и запись клипов","Game Bar and clip recording");
                case "Microsoft.XboxGameOverlay":return T(en,"Игровой оверлей Xbox","Xbox game overlay");
                case "Microsoft.YourPhone":return T(en,"Связь с телефоном и уведомления","Phone connection and notifications");
                case "Clipchamp.Clipchamp":return T(en,"Монтаж видео. Экспортируйте проекты перед удалением.","Video editing. Export projects before removal.");
                case "Microsoft.Todos":return T(en,"Задачи и списки. Проверьте синхронизацию.","Tasks and lists. Check sync before removal.");
                case "Microsoft.Windows.Photos":return T(en,"Просмотр и редактирование фотографий","Photo viewing and editing");
                case "Microsoft.WindowsCamera":return T(en,"Съёмка фото и видео","Photo and video capture");
                case "Microsoft.WindowsSoundRecorder":return T(en,"Запись звука. Сохраните важные записи.","Audio recording. Back up important recordings.");
                case "Microsoft.ZuneMusic":return T(en,"Воспроизведение музыки и видео","Music and video playback");
                case "MicrosoftCorporationII.QuickAssist":return T(en,"Удалённая помощь с согласия пользователя","Remote assistance with user consent");
                default:throw new ArgumentException("Unknown optional app.");
            }
        }
        public static string OptionalAppReason(OptionalAppInfo app,bool en){
            switch(app.Reason){
                case "Absent":return T(en,"У текущего пользователя не зарегистрировано.","Not registered for the current user.");
                case "Protected":return T(en,"Windows защищает пакет или его компонент.","Windows protects the package or one of its components.");
                case "Unverified":return T(en,"Не подтверждены подпись, тип или состояние пакета.","Package signature, type or state could not be verified.");
                case "Dependencies":return T(en,"Другое приложение зависит от этого пакета.","Another app depends on this package.");
                case "Ambiguous":return T(en,"Не удалось однозначно определить зарегистрированный пакет.","The registered package is ambiguous.");
                case "Eligible":return T(en,"Проверки пройдены. Удаление зависит также от решения Windows.","Checks passed. Removal remains subject to Windows' decision.");
                default:return T(en,"Недоступно","Unavailable");
            }
        }
        public static string RemoveOptionalApp(OptionalAppInfo reviewed,bool en){
            Version version;
            if(reviewed==null||reviewed.State!="Removable"||String.IsNullOrEmpty(reviewed.FullName)||reviewed.FullName.Length>512||!Version.TryParse(reviewed.Version,out version))throw new ArgumentException("Invalid app selection.");
            var app=App(reviewed.Name);if(reviewed.Family!=app.Family)throw new ArgumentException("Unexpected package family.");
            // Expected identity is data, not interpolated script syntax.
            string expected=Convert.ToBase64String(Encoding.UTF8.GetBytes(reviewed.FullName));
            string outcome=PowerShellAppx(AppInventoryScript+
                "$expected=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+expected+"'));"+
                "$row=Assess '"+app.Name+"' '"+app.Family+"';"+
                "if($row.State -ne 'Removable' -or $row.FullName -cne $expected -or $row.Version -cne '"+version.ToString()+"'){'CHANGED';exit 0};"+
                "Appx\\Remove-AppxPackage -Package $row.FullName -ErrorAction Stop;"+
                "$remaining=@("+AppPackageQuery+" | Where-Object {$_.PackageFamilyName -ceq '"+app.Family+"'});"+
                "if($remaining.Count -eq 0){'REMOVED'}else{'PRESENT'}",-1);
            return OptionalAppRemovalResult(outcome,en);
        }
        internal static string OptionalAppRemovalResult(string outcome,bool en){
            outcome=(outcome??"").Trim();
            if(outcome=="PRESENT")throw new InvalidOperationException(T(en,"Пакет всё ещё зарегистрирован. Обновите список и проверьте параметры Windows.","The package is still registered. Refresh the list and check Windows app settings."));
            if(outcome=="CHANGED")throw new InvalidOperationException(T(en,"Пакет или его состояние изменились. Обновите список.","The package or its state changed. Refresh the list."));
            if(outcome!="REMOVED")throw new InvalidOperationException(T(en,"Не удалось подтвердить удаление.","Removal could not be verified."));
            return T(en,"Удаление для текущего пользователя подтверждено.","Removal verified for the current user.");
        }

        public static SystemAction[] MaintenanceActions(string section, bool en)
        {
            var list = new List<SystemAction>();
            if (section == "apps")
                foreach(var app in OptionalApps)
                    list.Add(new SystemAction("maint.remove." + app.Name, T(en,"Удалить ","Remove ") + app.Label,
                        T(en,"Удаление для текущего пользователя. Локальные данные приложения могут быть потеряны. Автоматического отката нет. Повторная установка возможна при доступности приложения в Microsoft Store.",
                        "Remove for the current user. Local app data may be lost. Automatic undo is unavailable. Reinstallation depends on availability in Microsoft Store."), false));
            if (section == "recovery" || section == "repair")
                list.Add(new SystemAction("maint.protection", T(en,"Создать точку в защите системы","Create point in System Protection"),
                    T(en,"Откроется защита системы Windows. Для защищённого диска нажмите «Создать» и укажите описание.",
                    "Open Windows System Protection. For a protected drive, select Create and enter a description."), false));
            if (section == "services")
                list.Add(new SystemAction("maint.services", T(en,"Открыть управление службами","Open Services console"),
                    T(en,"Системная консоль показывает зависимости и доступные для вашей учётной записи действия. Изменения вступают в силу через Windows и не сохраняются в журнале отката Winluma.",
                    "The system console shows dependencies and actions available to your account. Changes made there are outside Winluma undo history."), false));
            return list.ToArray();
        }

        public static string Maintain(string id, bool en)
        {
            if (id == "maint.protection" || id == "maint.services" || id == "maint.tasks")
            {
                bool managementConsole = id == "maint.services" || id == "maint.tasks";
                string exe = SystemFile(managementConsole ? "mmc.exe" : "SystemPropertiesProtection.exe");
                if (!File.Exists(exe)) throw new FileNotFoundException(exe);
                string snapIn=managementConsole?SystemFile(id=="maint.services"?"services.msc":"taskschd.msc"):null;
                if(snapIn!=null&&!File.Exists(snapIn))throw new FileNotFoundException(snapIn);
                var start = new ProcessStartInfo(exe, managementConsole ? "\"" + snapIn + "\"" : "")
                { WorkingDirectory = Environment.SystemDirectory, UseShellExecute = true };
                using (Process.Start(start)) {}
                return T(en, "Запрошено открытие системного окна Windows.", "Requested the Windows management window.");
            }

            foreach(var app in OptionalApps)
                if (id == "maint.remove." + app.Name)
                {
                    var row=OptionalAppInventory().Single(r=>r.Name==app.Name);
                    if(row.State!="Removable")return OptionalAppReason(row,en);
                    return RemoveOptionalApp(row,en);
                }
            throw new ArgumentException("Unknown maintenance operation","id");
        }
    }
}
