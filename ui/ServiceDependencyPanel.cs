using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private ServiceEntry[] serviceDependencyInventory;
        private DateTime serviceDependencyInventoryUtc;

        private void AddServiceDependencyDetails(Panel panel,ServiceEntry entry)
        {
            if(entry==null||String.IsNullOrWhiteSpace(entry.Name))return;
            var inventory=serviceDependencyInventory;
            var completedUtc=serviceDependencyInventoryUtc;
            var button=Btn(T("Сведения о зависимостях","Dependency details"),()=>ShowServiceDependencyDetails(entry.Name,inventory,completedUtc),false);
            button.HorizontalAlignment=HorizontalAlignment.Left;
            button.IsEnabled=inventory!=null&&inventory.Any(item=>item!=null&&String.Equals(item.Name,entry.Name,StringComparison.OrdinalIgnoreCase));
            AutomationProperties.SetName(button,T("Сведения о зависимостях","Dependency details"));
            panel.Children.Add(button);
        }

        private void ShowServiceDependencyDetails(string selectedName,ServiceEntry[] inventory,DateTime completedUtc)
        {
            if(closed||inventory==null)return;
            try{
                var overview=ServiceDependencyOverview.Build(selectedName,inventory,completedUtc);
                var dialog=new Window{
                    Owner=this,Title=T("Сведения о зависимостях","Dependency details")+" — "+selectedName,
                    Width=Math.Min(790,Width-50),Height=Math.Min(650,Height-50),MinWidth=360,MinHeight=280,
                    WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Bg,Foreground=Fg,FontFamily=FontFamily
                };
                var layout=new DockPanel{Margin=new Thickness(18)};
                dialog.Content=layout;
                var controls=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
                var close=Btn(T("Закрыть","Close"),()=>dialog.DialogResult=false,true);close.IsCancel=true;
                controls.Children.Add(close);
                DockPanel.SetDock(controls,Dock.Bottom);layout.Children.Add(controls);
                var report=new TextBox{
                    Text=ServiceDependencyOverview.Report(overview,en),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                    Background=Card,Foreground=Fg,BorderBrush=Line,Padding=Pad(10,8),VerticalScrollBarVisibility=ScrollBarVisibility.Auto
                };
                AutomationProperties.SetName(report,T("Отчёт о зависимостях служб","Service dependency report"));
                layout.Children.Add(report);
                dialog.ShowDialog();
            }catch(Exception error){
                MessageBox.Show(this,error.GetBaseException().Message,T("Сведения о зависимостях","Dependency details"));
            }
        }
    }
}
