using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Wsm
{
    public partial class Shell
    {
        private VendorDevice[] vendorDevices;
        private VendorDevice vendorOffer;
        private bool vendorBusy;
        private string vendorNote;
        private string vendorInstance;
        private VendorInspection vendorInspection;
        private bool vendorCleanupRegistered;

        private void DiscardVendorInspection(){
            var old=vendorInspection;
            vendorInspection=null;
            if(old!=null)Task.Run(()=>old.Dispose());
        }

        private async void InspectVendor(string title,Func<VendorInspection> inspect){
            if(vendorBusy||busy||driverSearchRunning)return;
            busy=true;IsEnabled=false;progress.Visibility=Visibility.Visible;
            try{
                var result=await Task.Run(inspect);
                DiscardVendorInspection();
                vendorInspection=result;
                vendorNote=result.Report;
            }catch(Exception error){
                DiscardVendorInspection();
                vendorNote=error.GetBaseException().Message;
            }finally{
                busy=false;IsEnabled=true;progress.Visibility=Visibility.Hidden;
                RefreshDriverPanel();
                if(current=="drivers"&&vendorDetailsTarget!=null)vendorDetailsTarget.BringIntoView();
            }
        }

        private async void StagePreparedVendor(VendorInspection inspection,VendorInfCandidate candidate){
            string title=T("Подготовка пакета в Driver Store","Stage package in Driver Store");
            string summary=candidate.RelativePath+"\n"+candidate.Provider+" • "+candidate.Version+"\n"+
                inspection.Device.Name+"\n"+inspection.Device.Instance+"\n"+candidate.HardwareId+"\nSHA256: "+candidate.Hash+"\n\n"+
                T("Windows запросит права администратора и повторно проверит подпись и совместимость. Пакет будет добавлен в Driver Store. Пакет останется в хранилище. Отката подготовки нет. Установка доступна только для проверенных конфигураций.",
                  "Windows will request administrator approval and recheck the signature and compatibility. The package will be staged in Driver Store. The package stays in the store. Staging cannot be undone here. Only tested configurations allow installation.");
            if(!PreviewConfirm(title,summary,T("Добавить в Driver Store","Stage in Driver Store")))return;
            bool english=en;
            busy=true;IsEnabled=false;progress.Visibility=Visibility.Visible;
            string report;
            try{
                report=await Task.Run(()=>{
                    string ticket=VendorPackage.Prepare(inspection,candidate);
                    try{return DriverCenter.Run("stage-vendor",ticket,english);}
                    finally{VendorPackage.RemoveRequest(ticket);}
                });
                if(report!=(english?"The operation was canceled.":"Операция отменена.")){
                    try{
                        var refreshed=await Task.Run(()=>DriverNative.List()
                            .OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase)
                            .ThenBy(x=>x.Instance,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Rank).ToArray());
                        if(SelectPreparedMatch(refreshed,inspection.Device.Instance,candidate.Hash)){
                            report+="\n\n"+T("INF выбран для сравнения. ","INF selected for comparison. ")+BindingStatus(refreshed.First(x=>DriverTicket.Key(x)==selectedTicket));
                        }else report+="\n\n"+T("Пакет не появился среди доступных вариантов установки. Проверьте ранг и доступность исходного драйвера в Windows.",
                            "The package did not appear among eligible installation alternatives. Check its rank and availability of the original Windows driver.");
                    }catch(Exception error){report+="\n"+T("Не удалось обновить Driver Store: ","Could not refresh Driver Store: ")+error.GetBaseException().Message;}
                }
            }catch(Exception error){report=error.GetBaseException().Message;}
            finally{busy=false;IsEnabled=true;progress.Visibility=Visibility.Hidden;}
            cache.Clear();Render();ReportDialog(title,report);
        }

        private bool SelectPreparedMatch(DriverCandidate[] refreshed,string instance,string hash){
            // Preserve any previous selection still valid after rescanning.
            driverRevision++;
            driverCandidates=refreshed;
            candidateError=null;loadingCandidates=false;loadingRollbacks=false;
            rollbackOptions=null;rollbackError=null;
            batchSelection.IntersectWith(refreshed.Select(DriverTicket.Key));
            var match=refreshed.FirstOrDefault(x=>String.Equals(x.Instance,instance,StringComparison.OrdinalIgnoreCase)&&
                String.Equals(x.Hash,hash,StringComparison.OrdinalIgnoreCase));
            if(match==null)return false;
            foreach(var other in refreshed.Where(x=>String.Equals(x.Instance,match.Instance,StringComparison.OrdinalIgnoreCase)))
                batchSelection.Remove(DriverTicket.Key(other));
            externalBatchSelection.RemoveWhere(x=>String.Equals(x.Instance,match.Instance,StringComparison.OrdinalIgnoreCase));
            selectedTicket=DriverTicket.Key(match);
            batchSelection.Add(selectedTicket);
            return true;
        }

        private async void VendorScan(){
            if(vendorBusy||driverSearchRunning)return;
            vendorBusy=true;vendorNote=null;vendorOffer=null;DiscardVendorInspection();RefreshDriverPanel();
            try{vendorDevices=await Task.Run(()=>VendorDrivers.Devices());}
            catch(Exception e){vendorNote=e.GetBaseException().Message;}
            finally{vendorBusy=false;RefreshDriverPanel();}
        }
        private async void VendorSearch(VendorDevice device){
            if(vendorBusy||driverSearchRunning)return;
            vendorBusy=true;vendorOffer=null;vendorNote=null;RefreshDriverPanel();
            try{vendorOffer=await Task.Run(()=>VendorDrivers.Search(device));}
            catch(Exception e){vendorNote=e.GetBaseException().Message;}
            finally{vendorBusy=false;RefreshDriverPanel();}
        }
        private void VendorPanel(){
            if(!vendorCleanupRegistered){
                vendorCleanupRegistered=true;
                Closed+=delegate{
                    if(vendorInspection!=null)vendorInspection.Dispose();
                };
            }
            var panel=new StackPanel();
            panel.Children.Add(Txt(T("Ручной выбор устройства, официальный сайт и проверка загруженного файла.","Choose a device manually, open its official website or inspect a downloaded package."),13,Muted,false));
            panel.Children.Add(Txt(T("Совместимые подписанные INF из поддерживаемых архивов можно подготовить для отдельной установки. Установщики не запускаются.",
                "Matching signed INFs from supported archives can be staged for separate installation. Setup programs are never run."),13,Muted,false));
            var scan=Btn(T("Обновить список устройств","Refresh device list"),VendorScan,false);
            scan.IsEnabled=!vendorBusy&&!driverSearchRunning;panel.Children.Add(scan);
            if(vendorBusy)panel.Children.Add(Txt(T("Проверка источника…","Checking source…"),13,Muted,false));
            if(vendorNote!=null)panel.Children.Add(Txt(vendorNote,13,Muted,false));
            if(vendorDevices!=null && vendorDevices.Length==0)panel.Children.Add(Txt(T("Подходящих PCI устройств нет.","No matching PCI devices."),13,Muted,false));
            if(vendorDevices!=null&&vendorDevices.Length>0){
                var list=new ComboBox{Margin=new Thickness(0,7,0,7)};
                int selected=0;
                foreach(var d in vendorDevices){
                    if(d.Instance==vendorInstance)selected=list.Items.Count;
                    list.Items.Add(new ComboBoxItem{Content=d.Vendor+" • "+d.Name,Tag=d});
                }
                var initial=(VendorDevice)((ComboBoxItem)list.Items[selected]).Tag;
                if(vendorInstance!=initial.Instance){vendorOffer=null;vendorNote=null;DiscardVendorInspection();vendorInstance=initial.Instance;}
                list.SelectedIndex=selected;
                list.IsEnabled=!vendorBusy&&!driverSearchRunning;
                list.SelectionChanged+=delegate{
                    var item=(ComboBoxItem)list.SelectedItem;
                    if(item!=null){var device=(VendorDevice)item.Tag;if(vendorInstance!=device.Instance){vendorOffer=null;vendorNote=null;DiscardVendorInspection();vendorInstance=device.Instance;Dispatcher.BeginInvoke(new Action(()=>RefreshDriverPanel()));}}
                };
                panel.Children.Add(list);
                if(initial.Vendor=="VirtIO")panel.Children.Add(Txt(T(
                    @"Выберите папку NetKVM\w11\amd64 из образа virtio-win 0.1.302. Один пакет можно подготовить для нескольких одинаковых адаптеров.",
                    @"Select NetKVM\w11\amd64 from the virtio-win 0.1.302 image. Stage once for matching adapters."),13,Muted,false));
                var buttons=new WrapPanel();
                Func<VendorDevice> currentDevice=()=> (VendorDevice)((ComboBoxItem)list.SelectedItem).Tag;
                var search=Btn(T("Поиск официального пакета","Find official package"),()=>VendorSearch(currentDevice()),false);search.IsEnabled=!vendorBusy&&!driverSearchRunning;buttons.Children.Add(search);
                buttons.Children.Add(Btn(T("Официальный сайт и лицензия","Official website and license"),()=>{
                    var d=currentDevice();if(vendorOffer!=null&&String.Equals(vendorOffer.Instance,d.Instance,StringComparison.OrdinalIgnoreCase))d=vendorOffer;Process.Start(new ProcessStartInfo(d.Portal??d.Page){UseShellExecute=true});
                },false));
                buttons.Children.Add(Btn(T("Проверить скачанный ZIP / CAB / EXE","Inspect downloaded ZIP / CAB / EXE"),()=>{
                    var d=currentDevice();var dialog=new OpenFileDialog{Filter="Driver packages (*.zip;*.cab;*.exe)|*.zip;*.cab;*.exe"};
                    if(dialog.ShowDialog(this)==true){bool english=en;string file=dialog.FileName;InspectVendor(T("Проверка пакета","Package verification"),()=>VendorDrivers.InspectDetailed(d,file,english));}
                },false));
                buttons.Children.Add(Btn(T("Проверить папку распакованного драйвера","Inspect extracted driver folder"),()=>{
                    var d=currentDevice();using(var dialog=new System.Windows.Forms.FolderBrowserDialog()){
                        if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK){
                            bool english=en;string directory=dialog.SelectedPath;InspectVendor(T("Проверка INF","INF verification"),()=>VendorDrivers.InspectDetailed(d,directory,english));
                        }
                    }
                },false));
                panel.Children.Add(buttons);
                if(vendorOffer!=null && vendorOffer.Instance==vendorInstance){
                    var d=vendorOffer;
                    panel.Children.Add(Txt(d.Page,12,Muted,false));
                    if(!String.IsNullOrWhiteSpace(d.PackageVersion))panel.Children.Add(Txt(T("Версия пакета: ","Package version: ")+d.PackageVersion,13,Muted,false));
                    if(!String.IsNullOrWhiteSpace(d.SearchError))panel.Children.Add(Txt(d.SearchError,13,Muted,false));
                    if(!String.IsNullOrWhiteSpace(d.PortalMessage))panel.Children.Add(Txt(d.PortalMessage,13,Muted,false));
                    if(d.Download==null)panel.Children.Add(Txt(T("Прямая загрузка не подтверждена. Откройте официальный сайт, скачайте пакет и проверьте его здесь.",
                        "Direct download not confirmed. Open the official website, download a package and inspect it here."),13,Accent,false));
                    else{
                        panel.Children.Add(Txt(d.Download,12,Muted,false));
                        panel.Children.Add(Btn(T("Скачать и проверить","Download and verify"),()=>ConfirmVendorDownload(d),true));
                    }
                }
                if(vendorInspection!=null&&vendorInspection.Candidates.Length>0){
                    var preview=vendorInspection;
                    panel.Children.Add(Txt(T("Совместимые подписанные INF","Compatible signed INF files"),15,Fg,true));
                    if(!DriverCenter.Installed)panel.Children.Add(Txt(DriverCenter.HostRequirement(en),13,Accent,false));
                    foreach(var item in preview.Candidates){
                        var selectedInf=item;
                        panel.Children.Add(Txt(item.RelativePath+"\n"+item.Provider+" • "+item.Version+"\n"+item.HardwareId+"\nSHA256: "+item.Hash,12,Muted,false));
                        var stage=Btn(T("Добавить INF в Driver Store","Stage INF in Driver Store"),()=>StagePreparedVendor(preview,selectedInf),false);
                        stage.IsEnabled=DriverCenter.Installed&&!vendorBusy&&!driverSearchRunning;
                        stage.HorizontalAlignment=HorizontalAlignment.Left;
                        panel.Children.Add(stage);
                    }
                }
            }
            var expander=new Expander{Header=Txt(T("Драйверы производителей и локальные файлы","Manufacturer packages and local files"),16,Fg,true),Content=panel,IsExpanded=vendorDetailsExpanded||vendorInspection!=null,Foreground=Fg};
            expander.Expanded+=delegate{vendorDetailsExpanded=true;};expander.Collapsed+=delegate{vendorDetailsExpanded=false;};
            vendorDetailsTarget=expander;
            body.Children.Add(Surface(expander));
        }

        private void OpenUnifiedVendor(VendorDevice device){
            if(vendorBusy||busy||driverSearchRunning)return;
            DiscardVendorInspection();
            vendorNote=null;vendorInstance=device.Instance;vendorOffer=device;
            var devices=vendorDevices??new VendorDevice[0];
            vendorDevices=devices.Where(d=>!String.Equals(d.Instance,device.Instance,StringComparison.OrdinalIgnoreCase)).Concat(new[]{device}).ToArray();
            vendorDetailsExpanded=true;
            RefreshDriverPanel();
            if(vendorDetailsTarget!=null)vendorDetailsTarget.BringIntoView();
            if(!String.IsNullOrEmpty(device.Download))ConfirmVendorDownload(device);
            else if(!String.IsNullOrEmpty(device.Portal??device.Page))
                Process.Start(new ProcessStartInfo(device.Portal??device.Page){UseShellExecute=true});
        }
        private void ConfirmVendorDownload(VendorDevice d){
            if(vendorBusy||busy||driverSearchRunning)return;
            string summary=T("Откройте официальный сайт и прочитайте лицензию. Подтвердите скачивание, если принимаете условия. Файл останется локально; EXE не запускается.",
                "Read the license on the official website. Confirm download if you accept its terms. File stays local; EXE is never executed.")+"\n"+d.Page+"\n"+d.Download;
            if(PreviewConfirm(T("Лицензия и загрузка","License and download"),summary,T("Принимаю условия, скачать","Accept terms and download"))){
                bool english=en;InspectVendor(T("Загрузка драйвера","Driver download"),()=>VendorDrivers.DownloadDetailed(d,english));
            }
        }
    }
}
