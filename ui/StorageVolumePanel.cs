using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private Task<StorageVolumeInfo[]> storageVolumeRead;
        private bool storageVolumesExpanded=true;

        private async void RenderStorageVolumeOverview()
        {
            var card=new StackPanel();var title=new DockPanel();card.Children.Add(title);
            var buttons=new WrapPanel();DockPanel.SetDock(buttons,Dock.Right);title.Children.Add(buttons);
            var refresh=Btn(T("Обновить","Refresh volumes"),Render,false);buttons.Children.Add(refresh);
            var rows=new WrapPanel{Margin=new Thickness(0,4,0,0)};
            var list=new ScrollViewer{Content=rows,MaxHeight=250,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Visibility=storageVolumesExpanded?Visibility.Visible:Visibility.Collapsed};
            Button toggle=null;
            toggle=Btn(storageVolumesExpanded?T("Свернуть","Hide volumes"):T("Развернуть","Show volumes"),delegate{
                storageVolumesExpanded=!storageVolumesExpanded;list.Visibility=storageVolumesExpanded?Visibility.Visible:Visibility.Collapsed;
                toggle.Content=storageVolumesExpanded?T("Свернуть","Hide volumes"):T("Развернуть","Show volumes");
                AutomationProperties.SetName(toggle,(string)toggle.Content);
            },false);buttons.Children.Add(toggle);
            title.Children.Add(Txt(T("Локальные тома","Local volumes"),18,Fg,true));
            card.Children.Add(list);
            rows.Children.Add(Txt(T("Чтение размеров томов…","Reading volume sizes…"),13,Muted,false));body.Children.Add(Surface(card));
            int token=revision;
            if(storageVolumeRead==null||storageVolumeRead.IsCompleted)storageVolumeRead=Task.Run(()=>StorageVolumeInventory.Read(CancellationToken.None));
            var read=storageVolumeRead;
            UpdateStatus();
            try{
                var volumes=await read;
                if(closed||token!=revision)return;
                rows.Children.Clear();
                if(volumes.Length==0)rows.Children.Add(Txt(T("Локальные тома не обнаружены.","No local volumes detected."),13,Muted,false));
                foreach(var volume in volumes){
                    var row=new StackPanel();
                    var heading=new DockPanel();row.Children.Add(heading);
                    string kind=volume.Kind==DriveType.Removable?T("Съёмный","Removable"):T("Локальный","Fixed");
                    string detail=kind+(String.IsNullOrEmpty(volume.Format)?"":" · "+volume.Format);
                    var kindText=Txt(detail,12,Muted,false);DockPanel.SetDock(kindText,Dock.Right);heading.Children.Add(kindText);
                    heading.Children.Add(Txt(volume.Name,15,Fg,true));
                    if(volume.UsedPercent.HasValue){
                        var bar=new ProgressBar{Minimum=0,Maximum=100,Value=volume.UsedPercent.Value,Height=7,Foreground=Accent,Background=Line,Margin=new Thickness(0,5,0,4)};
                        AutomationProperties.SetName(bar,volume.Name+" "+T("Занято","Used")+" "+volume.UsedPercent.Value.ToString("F1")+"%");row.Children.Add(bar);
                        row.Children.Add(Txt(T("Занято ","Used ")+CleanupSize(volume.UsedBytes.Value)+" / "+CleanupSize(volume.TotalBytes.Value),12,Muted,false));
                        row.Children.Add(Txt(T("Доступно ","Available ")+CleanupSize(volume.AvailableBytes.Value),13,Accent,true));
                        if(volume.AvailableBytes.Value/(double)volume.TotalBytes.Value<0.1)
                            row.Children.Add(Txt(T("Доступно менее 10% объёма.","Less than 10% of capacity is available."),12,Accent,true));
                        if(volume.AvailableBytes<volume.FreeBytes)row.Children.Add(Txt(T("Свободно на томе ","Free on volume ")+CleanupSize(volume.FreeBytes.Value)+
                            "  ·  "+T("место для текущего пользователя ограничено квотой","available space for the current user is limited"),12,Muted,false));
                    }else row.Children.Add(Txt(T("Размер недоступен","Size unavailable")+(String.IsNullOrEmpty(volume.Error)?"":" · "+volume.Error),13,Muted,false));
                    AddReadOnlyFileSystemCheck(row,volume);
                    AddVolumeTrimCheck(row,volume);
                    AddVolumeExtentCheck(row,volume);
                    AddVolumeDirtyCheck(row,volume);
                    rows.Children.Add(new Border{Child=row,Width=296,Background=Bg,BorderBrush=Line,BorderThickness=new Thickness(1),
                        CornerRadius=new CornerRadius(6),Padding=new Thickness(10),Margin=new Thickness(0,6,8,4)});
                }
            }catch(Exception error){if(!closed&&token==revision){rows.Children.Clear();rows.Children.Add(Txt(error.GetBaseException().Message,13,Muted,false));}}
            finally{if(storageVolumeRead==read)storageVolumeRead=null;if(!closed)UpdateStatus();}
        }
    }
}
