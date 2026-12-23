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
            if(vendorBusy||busy)return;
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
            }
        }

        private async void StagePreparedVendor(VendorInspection inspection,VendorInfCandidate candidate){
            string title=T("Подготовка пакета в Driver Store","Stage package in Driver Store");
            string summary=candidate.RelativePath+"\n"+candidate.Provider+" • "+candidate.Version+"\n"+
                inspection.Device.Name+"\n"+inspection.Device.Instance+"\n"+candidate.HardwareId+"\nSHA256: "+candidate.Hash+"\n\n"+
                T("Windows запросит права администратора и повторно проверит подпись и совместимость. Пакет будет добавлен в Driver Store. Для привязки к устройству потребуется отдельное подтверждение установки.",
                  "Windows will request administrator approval and recheck the signature and compatibility. The package will be staged in Driver Store. Binding to the device requires a separate installation confirmation.");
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
                            report+="\n\n"+T("Подготовленный INF выбран в списке пакетной установки. Проверьте выбор и подтвердите установку отдельно.",
                                "The staged INF is selected in the batch list. Review the selection and confirm installation separately.");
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
            selectedTicket=DriverTicket.Key(match);
            batchSelection.Add(selectedTicket);
            return true;
        }

        private async void VendorScan(){
            if(vendorBusy)return;
            vendorBusy=true;vendorNote=null;vendorOffer=null;DiscardVendorInspection();RefreshDriverPanel();
            try{vendorDevices=await Task.Run(()=>VendorDrivers.Devices());}
            catch(Exception e){vendorNote=e.GetBaseException().Message;}
            finally{vendorBusy=false;RefreshDriverPanel();}
        }
        private async void VendorSearch(VendorDevice device){
            if(vendorBusy)return;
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
            panel.Children.Add(Txt(T("Драйверы производителей","Manufacturer drivers"),17,Fg,true));
            panel.Children.Add(Txt(T("Поиск по PCI Hardware ID и модели. NVIDIA/AMD EXE извлекаются без запуска установщика. Совместимые подписанные INF можно подготовить для отдельной установки.",
                "Search by PCI Hardware ID and model. NVIDIA/AMD EXEs are extracted without running setup. Matching signed INFs can be staged for separate installation."),13,Muted,false));
            var scan=Btn(T("Найти устройства NVIDIA / AMD / Intel / Realtek","Find NVIDIA / AMD / Intel / Realtek devices"),VendorScan,false);
            scan.IsEnabled=!vendorBusy;panel.Children.Add(scan);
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
                list.IsEnabled=!vendorBusy;
                list.SelectionChanged+=delegate{
                    var item=(ComboBoxItem)list.SelectedItem;
                    if(item!=null){var device=(VendorDevice)item.Tag;if(vendorInstance!=device.Instance){vendorOffer=null;vendorNote=null;DiscardVendorInspection();vendorInstance=device.Instance;Dispatcher.BeginInvoke(new Action(()=>RefreshDriverPanel()));}}
                };
                panel.Children.Add(list);
                var buttons=new WrapPanel();
                Func<VendorDevice> currentDevice=()=> (VendorDevice)((ComboBoxItem)list.SelectedItem).Tag;
                var search=Btn(T("Поиск официального пакета","Find official package"),()=>VendorSearch(currentDevice()),false);search.IsEnabled=!vendorBusy;buttons.Children.Add(search);
                buttons.Children.Add(Btn(T("Официальный сайт и лицензия","Official website and license"),()=>{
                    var d=currentDevice();Process.Start(new ProcessStartInfo(d.Page){UseShellExecute=true});
                },false));
                buttons.Children.Add(Btn(T("Проверить скачанный ZIP / EXE","Inspect downloaded ZIP / EXE"),()=>{
                    var d=currentDevice();var dialog=new OpenFileDialog{Filter="Driver packages (*.zip;*.exe)|*.zip;*.exe"};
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
                    if(d.Download==null)panel.Children.Add(Txt(T("Прямая загрузка не подтверждена. Откройте официальный сайт, скачайте пакет и проверьте его здесь.",
                        "Direct download not confirmed. Open the official website, download a package and inspect it here."),13,Accent,false));
                    else{
                        panel.Children.Add(Txt(d.Download,12,Muted,false));
                        panel.Children.Add(Btn(T("Скачать и проверить","Download and verify"),()=>{
                            string summary=T("Откройте официальный сайт и прочитайте лицензию. Подтвердите скачивание, если принимаете условия. Файл останется локально; EXE не запускается.",
                                "Read the license on the official website. Confirm download if you accept its terms. File stays local; EXE is never executed.")+"\n"+d.Page+"\n"+d.Download;
                            if(PreviewConfirm(T("Лицензия и загрузка","License and download"),summary,T("Принимаю условия, скачать","Accept terms and download"))){
                                bool english=en;InspectVendor(T("Загрузка драйвера","Driver download"),()=>VendorDrivers.DownloadDetailed(d,english));
                            }
                        },true));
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
                        stage.IsEnabled=DriverCenter.Installed&&!vendorBusy;
                        stage.HorizontalAlignment=HorizontalAlignment.Left;
                        panel.Children.Add(stage);
                    }
                }
            }
            body.Children.Add(Surface(panel));
        }
    }
}
