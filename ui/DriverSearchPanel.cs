using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private UnifiedDriverResult driverSearchResult;
        private bool driverSearchRunning;
        private System.Threading.CancellationTokenSource driverScanCancel;
        private int driverScanStage;
        private void CancelDriverSearch(){
            if(driverScanCancel!=null)driverScanCancel.Cancel();
        }
        private string driverSearchError;
        private DateTime driverSearchTime;
        private int driverSearchRevision;
        private bool vendorDetailsExpanded,driverToolsExpanded;
        private FrameworkElement vendorDetailsTarget;
        private readonly HashSet<string> preparedWua=new HashSet<string>(StringComparer.Ordinal);

        private void ResetDriverSearch()
        {
            CancelDriverSearch();
            driverSearchRevision++;
            driverSearchResult=null;
            driverSearchError=null;
            preparedWua.Clear();
            externalBatchSelection.Clear();
        }

        private async void SearchDrivers()
        {
            if(driverSearchRunning||loadingCandidates||vendorBusy||busy)return;
            int token=++driverSearchRevision;
            driverRevision++;
            rollbackOptions=null;rollbackError=null;loadingRollbacks=false;
            driverCandidates=null;candidateError=null;selectedTicket=null;
            batchSelection.Clear();
            externalBatchSelection.Clear();
            preparedWua.Clear();
            driverSearchRunning=true;driverSearchError=null;driverSearchResult=null;
            vendorOffer=null;vendorNote=null;DiscardVendorInspection();
            bool english=en;
            var cancel=new System.Threading.CancellationTokenSource();
            driverScanCancel=cancel;
            driverScanStage=0;
            var stage=new Progress<int>(value=>{
                if(closed||driverScanCancel!=cancel||token!=driverSearchRevision||cancel.IsCancellationRequested)return;
                driverScanStage=value;
                RefreshDriverPanel();
            });
            RefreshDriverPanel();
            try
            {
                var result=await Task.Run(()=>UnifiedDriverScan.Scan(english,cancel.Token,stage));
                cancel.Token.ThrowIfCancellationRequested();
                if(token!=driverSearchRevision||closed)return;
                driverSearchResult=result;
                driverCandidates=result.Local??new DriverCandidate[0];
                vendorDevices=result.Vendors??new VendorDevice[0];
                vendorInstance=null;
                driverSearchTime=DateTime.Now;
            }
            catch(OperationCanceledException){
                if(token==driverSearchRevision)driverSearchError=T("Поиск отменён. Пакеты не добавлялись.","Search cancelled. No packages were staged.");
            }
            catch(Exception error){if(token==driverSearchRevision)driverSearchError=error.GetBaseException().Message;}
            finally {
                driverSearchRunning=false;driverScanCancel=null;cancel.Dispose();
                RefreshDriverPanel();
                if(!closed&&!busy&&current=="home"&&String.IsNullOrWhiteSpace(search.Text))Render();
            }
        }

        private DriverCandidate[] ConfirmedDriverUpdates()
        {
            return (driverCandidates??new DriverCandidate[0]).Where(UnifiedDriverScan.Newer)
                .GroupBy(c=>c.Instance,StringComparer.OrdinalIgnoreCase)
                .Select(g=>g.OrderByDescending(c=>Version.Parse(c.Version)).ThenBy(c=>c.Rank).ThenBy(DriverTicket.Key,StringComparer.Ordinal).First())
                .OrderBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(c=>c.Instance,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        private string InstallableDriverSummary()
        {
            if(!DriverCenter.Installed)return T("Режим просмотра • для установки нужен Setup","Review only • Setup is required for installation");
            if(loadingCandidates)return T("Проверка локальных пакетов…","Checking local packages…");
            if(candidateError!=null)return T("Доступность установки неизвестна","Installation eligibility unknown");
            int count=(driverCandidates??new DriverCandidate[0]).Where(c=>DriverTicket.ValidatedBinding(c))
                .Select(c=>c.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            return T("Устройств с проверенной установкой — ","Devices eligible for installation — ")+count;
        }

        private string DriverStatus(string status)
        {
            switch(status)
            {
                case "update": return T("Более новая локальная версия","Newer local version");
                case "alternate": return T("Совместимая альтернатива","Compatible alternative");
                case "missing": return T("Драйвер отсутствует","Missing driver");
                case "problem": return T("Требуется диагностика","Device problem");
                case "wua": return T("Предложение Windows Update","Windows Update offer");
                case "vendor": return T("Требуется проверка INF","INF verification required");
                case "portal": return T("Требуется подтверждение на сайте","Website verification required");
                default:return T("Проверка недоступна","Verification unavailable");
            }
        }
        private UnifiedDriverOffer[] SearchOffers()
        {
            return driverSearchResult==null?new UnifiedDriverOffer[0]:driverSearchResult.Offers??new UnifiedDriverOffer[0];
        }

        private bool CanSelectBatchOffer(UnifiedDriverOffer o)
        {
            return o.BatchEligible&&!String.IsNullOrWhiteSpace(o.Instance)&&DriverMixedBatch.ValidTicket(o.OriginalKey)&&
                ((o.Status=="wua"&&DriverMixedBatch.ValidWua(o.WuaKey)&&!preparedWua.Contains(o.WuaKey))||
                (o.Status=="vendor"&&o.Vendor!=null&&!String.IsNullOrWhiteSpace(o.Vendor.Download)));
        }

        private UnifiedDriverOffer[] EligibleBatchOffers()
        {
            return SearchOffers().Where(CanSelectBatchOffer).ToArray();
        }

        private void DriverSearchHeader()
        {
            var head=new StackPanel();
            var lead=Txt(T("Найдите драйверы для этого компьютера","Find drivers for this computer"),22,Fg,true);
            head.Children.Add(lead);
            var detail=Txt(T("Driver Store, Windows Update и официальные источники производителей. Поиск не устанавливает и не добавляет пакеты.",
                "Driver Store, Windows Update and official manufacturer sources. Search does not stage or install packages."),13,Muted,false);
            detail.Margin=new Thickness(0,6,0,12);head.Children.Add(detail);
            var scan=Btn(driverSearchRunning?T("Идёт поиск…","Searching…"):T("Поиск","Search"),SearchDrivers,true);
            scan.IsEnabled=!driverSearchRunning&&!vendorBusy&&!loadingCandidates;scan.Width=200;scan.MinHeight=45;scan.FontSize=16;
            scan.HorizontalAlignment=HorizontalAlignment.Left;
            var actions=new WrapPanel();actions.Children.Add(scan);
            var local=Btn(T("Поиск без интернета","Search offline"),ScanDriverStore,false);
            local.IsEnabled=scan.IsEnabled;local.MinHeight=45;actions.Children.Add(local);
            head.Children.Add(actions);
            if(driverSearchResult!=null)head.Children.Add(Txt(T("Поиск без интернета обновляет только локальные версии. Сетевые предложения сохраняются.","Offline search refreshes only local versions. Existing online offers are retained."),12,Muted,false));
            if(loadingCandidates)head.Children.Add(Txt(T("Проверяем локальное хранилище драйверов…","Checking the local Driver Store…"),13,Muted,false));
            if(driverSearchRunning){
                bool stopping=driverScanCancel!=null&&driverScanCancel.IsCancellationRequested;
                string step=driverScanStage==0?T("Устройства, Driver Store, Windows Update и производители","Devices, Driver Store, Windows Update and manufacturers"):
                    driverScanStage==1?T("Проверка источников и каталога Microsoft","Checking sources and Microsoft Update Catalog"):
                    T("Сопоставление версий и проверка оригиналов для отката","Matching versions and verifying originals for rollback");
                head.Children.Add(Txt(stopping?T("Отмена запрошена. Ждём завершения текущих запросов.","Cancellation requested. Waiting for pending requests."):step,13,Muted,false));
                var stop=Btn(T("Отменить поиск","Cancel search"),delegate{CancelDriverSearch();RefreshDriverPanel();},false);
                stop.IsEnabled=!stopping&&driverScanCancel!=null;stop.HorizontalAlignment=HorizontalAlignment.Left;
                head.Children.Add(stop);
                head.Children.Add(new ProgressBar{Height=3,IsIndeterminate=true,Foreground=Accent,Margin=new Thickness(0,7,0,0)});
            }
            if(driverSearchError!=null)head.Children.Add(Txt(driverSearchError,13,Muted,false));
            if(driverSearchResult!=null){
                var offers=SearchOffers();
                var available=driverCandidates??new DriverCandidate[0];
                int updates=ConfirmedDriverUpdates().Length;
                int wua=offers.Count(o=>o.Candidate==null&&o.Status=="wua");
                int vendor=offers.Where(o=>o.Candidate==null&&(o.Status=="vendor"||o.Status=="portal")).Select(o=>o.Instance??o.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                int pending=wua+vendor;
                int issues=offers.Where(o=>o.Status=="missing"||o.Status=="problem").Select(o=>o.Instance??o.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                var counters=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=5,Margin=new Thickness(0,9,0,8)};
                counters.Children.Add(DriverCounter(driverSearchResult.DeviceCount,T("Устройств","Devices")));
                counters.Children.Add(DriverCounter(updates,T("Новых локальных версий","Newer local versions")));
                counters.Children.Add(DriverCounter(wua,T("Windows Update","Windows Update")));
                counters.Children.Add(DriverCounter(vendor,T("От производителей","Manufacturer offers")));
                counters.Children.Add(DriverCounter(issues,T("Проблемные устройства","Device problems")));
                head.Children.Add(counters);
                head.Children.Add(Txt(InstallableDriverSummary(),14,Fg,true));
                head.Children.Add(Txt(T("Проверено: ","Checked: ")+driverSearchTime.ToString("g"),12,Muted,false));
                foreach(string error in driverSearchResult.Errors??new string[0]){
                    var message=Txt(error,13,Muted,false);message.Margin=new Thickness(0,5,0,0);head.Children.Add(message);
                }
                if(updates==0){
                    string localStatus=T("Новых локальных версий пока нет.","No newer local versions yet.");
                    if(EligibleBatchOffers().Length>0)localStatus+=" "+T("Внешние пакеты можно проверить отдельно.","External packages can be reviewed separately.");
                    head.Children.Add(Txt(localStatus,13,Muted,false));
                }
                if(available.Length==0&&pending==0&&issues==0)
                    head.Children.Add(Txt((driverSearchResult.Errors??new string[0]).Length==0?
                        T("В проверенных источниках нет доступных предложений.","No eligible offers were found in the checked sources."):
                        T("В полученных результатах предложений нет. Часть источников недоступна.","No offers in the received results. Some sources are unavailable."),13,Muted,false));
            }
            body.Children.Add(Surface(head));
        }

        private UIElement DriverCounter(int number,string label)
        {
            var tile=new StackPanel{Margin=new Thickness(0,0,5,0)};
            tile.Children.Add(Txt(number.ToString(),25,Accent,true));
            tile.Children.Add(Txt(label,12,Muted,false));
            return new Border{Child=tile,Padding=Pad(8,7),CornerRadius=new CornerRadius(5),Background=Bg,Margin=new Thickness(0,0,5,0)};
        }

        private void ExternalDriverOffers(bool canChange)
        {
            if(driverSearchResult==null)return;
            var rows=SearchOffers().Where(o=>o.Candidate==null).ToArray();
            if(rows.Length==0)return;
            // Problems first, then installable source offers, then portal-only manufacturer results.
            foreach(var group in new[]{
                rows.Where(o=>o.Status=="missing"||o.Status=="problem").ToArray(),
                rows.Where(o=>o.Status=="wua"||(o.Status!="missing"&&o.Status!="problem"&&o.Source=="Windows Update")).ToArray(),
                rows.Where(o=>o.Status!="missing"&&o.Status!="problem"&&o.Status!="wua"&&o.Source!="Windows Update").ToArray()})
            {
                if(group.Length==0)continue;
                var panel=new StackPanel();
                bool problems=group[0].Status=="missing"||group[0].Status=="problem";
                panel.Children.Add(Txt(problems?T("Проблемные устройства","Devices requiring attention"):
                    group[0].Source=="Windows Update"||group[0].Status=="wua"?T("Windows Update","Windows Update"):T("Официальные источники","Official sources"),17,Fg,true));
                foreach(var offer in group)AddDriverOffer(panel,offer,canChange);
                body.Children.Add(Surface(panel));
            }
        }
        private void AddDriverOffer(Panel panel,UnifiedDriverOffer offer,bool canChange)
        {
            var item=new StackPanel();
            var name=String.IsNullOrWhiteSpace(offer.Device)?offer.Title:offer.Device;
            var summary=Txt(name+"  •  "+(offer.Source??"Windows")+"  •  "+DriverStatus(offer.Status),13,Fg,true);
            if(!String.IsNullOrWhiteSpace(offer.Instance))item.Children.Add(Txt(offer.Instance,12,Muted,false));
            if(!String.IsNullOrWhiteSpace(offer.Device)&&!String.IsNullOrWhiteSpace(offer.Title)&&offer.Device!=offer.Title)
                item.Children.Add(Txt(offer.Title,13,Fg,false));
            if(!String.IsNullOrWhiteSpace(offer.CurrentVersion)||!String.IsNullOrWhiteSpace(offer.CurrentInf))
                item.Children.Add(Txt(T("Текущий пакет: ","Current package: ")+
                    String.Join("  •  ",new[]{offer.CurrentVersion,offer.CurrentInf}.Where(x=>!String.IsNullOrWhiteSpace(x))),13,Muted,false));
            if(!String.IsNullOrWhiteSpace(offer.Detail)){
                var note=Txt(offer.Detail,13,Muted,false);note.Margin=new Thickness(0,4,0,5);item.Children.Add(note);
            }
            if(CanSelectBatchOffer(offer))
                item.Children.Add(Txt(T("Установка не проверена. Подготовка пакета не создаёт запись для отката.",
                    "Installation unverified. Staging creates no rollback record."),12,Muted,false));
            var actions=new WrapPanel();
            if(!String.IsNullOrEmpty(offer.WuaKey)&&offer.Status=="wua"){
                string key=offer.WuaKey;
                bool already=preparedWua.Contains(key);
                var stage=Btn(already?T("Пакет подготовлен","Package staged"):T("Подготовить пакет","Stage package"),
                    ()=>StageWuaDriver(offer),true);
                stage.IsEnabled=canChange&&!already;
                actions.Children.Add(stage);
            }
            if(offer.Vendor!=null){
                var device=offer.Vendor;
                actions.Children.Add(Btn(String.IsNullOrEmpty(device.Download)?T("Официальный источник","Official source"):
                    T("Скачать и проверить","Download and verify"),()=>OpenUnifiedVendor(device),true));
            }
            if(offer.Status=="missing"||offer.Status=="problem"||(offer.Source=="Windows Update"&&String.IsNullOrEmpty(offer.WuaKey))){
                if(offer.Status=="missing"||offer.Status=="problem")
                    actions.Children.Add(Btn(T("Диспетчер устройств","Device Manager"),()=>System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,"mmc.exe"),"\""+System.IO.Path.Combine(Environment.SystemDirectory,"devmgmt.msc")+"\""){UseShellExecute=false}),false));
                actions.Children.Add(Btn(T("Открыть параметры Windows","Open Windows settings"),()=>System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("ms-settings:windowsupdate-optionalupdates"){UseShellExecute=true}),false));
            }
            item.Children.Add(actions);
            panel.Children.Add(new Expander{Header=summary,Content=item,Foreground=Fg,Margin=new Thickness(0,5,0,3),
                IsExpanded=offer.Status=="missing"||offer.Status=="problem"});
        }

        private async void StageWuaDriver(UnifiedDriverOffer offer)
        {
            string title=T("Подготовить предложение Windows Update","Stage Windows Update offer");
            if(!Confirm(title,offer.Title+"\n"+offer.Detail+"\n\n"+
                T("Windows повторно проверит предложение и добавит подписанный пакет в Driver Store. Пакет останется в хранилище. Запись для отката не создаётся.",
                  "Windows will recheck the offer and stage the signed package in Driver Store. It stays in the store. Staging creates no rollback record.")))return;
            bool english=en;
            busy=true;IsEnabled=false;progress.Visibility=Visibility.Visible;
            string report;
            try{
                report=await Task.Run(()=>SystemEngine.Run("stage."+offer.WuaKey,english));
                if(report!=(english?"The operation was canceled.":"Операция отменена.")){
                    preparedWua.Add(offer.WuaKey);
                    externalBatchSelection.RemoveWhere(x=>String.Equals(x.WuaKey,offer.WuaKey,StringComparison.Ordinal));
                    try{
                        var refreshed=await Task.Run(()=>DriverNative.List().OrderBy(c=>c.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(c=>c.Rank).ToArray());
                        driverCandidates=refreshed;
                        batchSelection.IntersectWith(refreshed.Select(DriverTicket.Key));
                        report+="\n\n"+T("Список Driver Store обновлён. Проверьте статус установки.","Driver Store refreshed. Check installation eligibility.");
                    }catch(Exception error){report+="\n"+T("Не удалось обновить Driver Store: ","Could not refresh Driver Store: ")+error.GetBaseException().Message;}
                }
            }catch(Exception error){report=error.GetBaseException().Message;}
            finally{busy=false;IsEnabled=true;progress.Visibility=Visibility.Hidden;}
            cache.Clear();Render();ReportDialog(title,report);
        }

        private void DriverTools()
        {
            var tools=new StackPanel();
            tools.Children.Add(Txt(T("Дополнительная диагностика, сохранение драйверов и управление скрытыми предложениями Windows Update.",
                "Additional diagnostics, driver backup and management of hidden Windows Update offers."),13,Muted,false));
            var bar=new WrapPanel{Margin=new Thickness(0,8,0,0)};tools.Children.Add(bar);
            string title=T("Инвентаризация и история","Inventory and history");
            bar.Children.Add(Btn(title,()=>{bool english=en;RunRead("driver-details",title,()=>SystemEngine.Read("drivers",english));},false));
            AddSettingsLink(bar);
            string logTitle=T("Журнал подготовки INF","INF publication history");
            bar.Children.Add(Btn(logTitle,()=>ReportDialog(logTitle,
                T("Последние 32 операции. Время UTC. Наличие пакета в Driver Store не означает, что устройство его использует.",
                  "Last 32 operations in UTC. A staged package may not be active on any device.")+
                Environment.NewLine+Environment.NewLine+RegistryDriverJournal.PublicationReport(en)),false));
            LoadDriverTools(bar,revision);
            var expander=new Expander{Header=Txt(T("Инструменты и диагностика","Tools and diagnostics"),16,Fg,true),Content=tools,IsExpanded=driverToolsExpanded,Foreground=Fg};
            expander.Expanded+=delegate{driverToolsExpanded=true;};expander.Collapsed+=delegate{driverToolsExpanded=false;};
            body.Children.Add(Surface(expander));
        }
        private async void LoadDriverTools(Panel bar,int token)
        {
            bool english=en;
            try{
                var actions=await Task.Run(()=>SystemEngine.Actions("drivers",english));
                if(token!=revision||closed)return;
                foreach(var action in actions.Where(a=>a.Id!="scan-drivers"&&!a.Id.StartsWith("stage.",StringComparison.Ordinal))){
                    var captured=action;
                    var button=Btn(captured.Title,()=>ConfirmAction(captured),false);button.IsEnabled=!driverSearchRunning;bar.Children.Add(button);
                }
            }catch(Exception error){if(token==revision&&!closed)bar.Children.Add(Txt(error.GetBaseException().Message,13,Muted,false));}
        }
    }
}
