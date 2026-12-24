using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private CancellationTokenSource serviceEventCancellation;

        private void AddServiceEventDiagnostics(Panel panel,ServiceEntry entry)
        {
            if(entry==null||!ServiceEventDiagnostics.ValidServiceName(entry.Name))return;
            var button=Btn(T("Последние события службы","Recent service events"),()=>ShowServiceEventDiagnostics(entry.Name),false);
            button.HorizontalAlignment=HorizontalAlignment.Left;
            button.IsEnabled=serviceEventCancellation==null;
            AutomationProperties.SetName(button,T("Последние события службы","Recent service events"));
            panel.Children.Add(button);
        }

        private void ShowServiceEventDiagnostics(string serviceName)
        {
            if(closed||serviceEventCancellation!=null||!ServiceEventDiagnostics.ValidServiceName(serviceName))return;
            var cancellation=new CancellationTokenSource();
            serviceEventCancellation=cancellation;
            var dialog=new Window{
                Owner=this,Title=T("Последние события службы","Recent service events")+" — "+serviceName,
                Width=Math.Min(790,Width-50),Height=Math.Min(640,Height-50),MinWidth=360,MinHeight=280,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Bg,Foreground=Fg,FontFamily=FontFamily
            };
            var layout=new DockPanel{Margin=new Thickness(18)};
            dialog.Content=layout;
            var header=new StackPanel();
            header.Children.Add(Txt(serviceName,18,Fg,true));
            header.Children.Add(Txt(T("Локальный журнал System: Service Control Manager, ошибки и предупреждения за 7 дней. Совпадения ищутся по точному имени в структурированных полях.",
                "Local System log: Service Control Manager errors and warnings from the last 7 days. Matching uses exact names in structured fields."),13,Muted,false));
            header.Children.Add(Txt(T("До 2 000 записей, 100 совпадений и 15 секунд чтения. Текущий вызов Windows может завершиться позднее.",
                "Up to 2,000 records, 100 matches and a 15-second scan budget. The current Windows call may finish later."),12,Muted,false));
            var status=Txt(T("Чтение журнала событий…","Reading event log…"),13,Accent,true);
            status.Margin=new Thickness(0,10,0,8);header.Children.Add(status);
            DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
            var controls=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
            Button cancel=null;
            bool finished=false;
            Action requestCancellation=delegate{
                if(finished||cancellation.IsCancellationRequested)return;
                cancellation.Cancel();
                status.Text=T("Запрошена отмена. Ожидается завершение текущего вызова Windows.","Cancellation requested. Waiting for the current Windows call.");
                if(cancel!=null)cancel.IsEnabled=false;
            };
            cancel=Btn(T("Отменить чтение событий","Cancel event scan"),requestCancellation,false);
            AutomationProperties.SetName(cancel,T("Отменить чтение событий","Cancel event scan"));
            controls.Children.Add(cancel);
            var close=Btn(T("Закрыть","Close"),()=>dialog.Close(),true);
            close.IsEnabled=false;controls.Children.Add(close);
            DockPanel.SetDock(controls,Dock.Bottom);layout.Children.Add(controls);
            var report=new TextBox{Text="",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Card,Foreground=Fg,
                BorderBrush=Line,Padding=Pad(10,8),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(report,T("Отчёт о событиях службы","Service event report"));
            layout.Children.Add(report);
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){
                if(!finished){args.Cancel=true;requestCancellation();}
            };
            dialog.Loaded+=async delegate{
                try{
                    var result=await Task.Run(()=>ServiceEventDiagnostics.Read(serviceName,cancellation.Token));
                    if(closed)return;
                    report.Text=ServiceEventDiagnostics.Report(result,en);
                    status.Text=result.IsPartial?T("Чтение завершено с ограничениями.","Reading finished with limitations."):
                        T("Чтение завершено.","Reading finished.");
                }catch(Exception error){
                    if(!closed){
                        report.Text=error.GetBaseException().Message;
                        status.Text=T("Журнал событий недоступен.","Event log unavailable.");
                    }
                }finally{
                    finished=true;cancel.IsEnabled=false;close.IsEnabled=true;
                    if(serviceEventCancellation==cancellation){
                        serviceEventCancellation=null;cancellation.Dispose();
                        if(!closed)UpdateStatus();
                    }
                }
            };
            UpdateStatus();
            try{dialog.ShowDialog();}
            finally{
                if(serviceEventCancellation==cancellation){
                    cancellation.Cancel();serviceEventCancellation=null;cancellation.Dispose();
                    if(!closed)UpdateStatus();
                }
            }
        }
    }
}
