using System;
using System.Diagnostics;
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
        private async void VendorScan(){
            if(vendorBusy)return;
            vendorBusy=true;vendorNote=null;vendorOffer=null;RefreshDriverPanel();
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
            var panel=new StackPanel();
            panel.Children.Add(Txt(T("Драйверы производителей","Manufacturer drivers"),17,Fg,true));
            panel.Children.Add(Txt(T("Поиск по PCI Hardware ID и модели. Загрузка только после подтверждения лицензии. Пакеты сохраняются без запуска.",
                "Search by PCI Hardware ID and model. Download after license confirmation. Packages are saved without execution."),13,Muted,false));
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
                list.SelectionChanged+=delegate{
                    var item=(ComboBoxItem)list.SelectedItem;
                    if(item!=null){var device=(VendorDevice)item.Tag;if(vendorInstance!=device.Instance){vendorOffer=null;vendorInstance=device.Instance;Dispatcher.BeginInvoke(new Action(()=>RefreshDriverPanel()));}}
                };
                list.SelectedIndex=selected;panel.Children.Add(list);
                var buttons=new WrapPanel();
                Func<VendorDevice> currentDevice=()=> (VendorDevice)((ComboBoxItem)list.SelectedItem).Tag;
                var search=Btn(T("Поиск официального пакета","Find official package"),()=>VendorSearch(currentDevice()),false);search.IsEnabled=!vendorBusy;buttons.Children.Add(search);
                buttons.Children.Add(Btn(T("Официальный сайт и лицензия","Official website and license"),()=>{
                    var d=currentDevice();Process.Start(new ProcessStartInfo(d.Page){UseShellExecute=true});
                },false));
                buttons.Children.Add(Btn(T("Проверить скачанный ZIP / EXE","Inspect downloaded ZIP / EXE"),()=>{
                    var d=currentDevice();var dialog=new OpenFileDialog{Filter="Driver packages (*.zip;*.exe)|*.zip;*.exe"};
                    if(dialog.ShowDialog(this)==true){bool english=en;string file=dialog.FileName;RunAction(T("Проверка пакета","Package verification"),()=>VendorDrivers.Inspect(d,file,english));}
                },false));
                buttons.Children.Add(Btn(T("Проверить папку распакованного драйвера","Inspect extracted driver folder"),()=>{
                    var d=currentDevice();using(var dialog=new System.Windows.Forms.FolderBrowserDialog()){
                        if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK){
                            bool english=en;string directory=dialog.SelectedPath;RunAction(T("Проверка INF","INF verification"),()=>VendorDrivers.Inspect(d,directory,english));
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
                                bool english=en;RunAction(T("Загрузка драйвера","Driver download"),()=>VendorDrivers.Download(d,english));
                            }
                        },true));
                    }
                }
            }
            body.Children.Add(Surface(panel));
        }
    }
}
