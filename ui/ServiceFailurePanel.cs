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
        private CancellationTokenSource serviceFailureCancellation;

        private void AddServiceFailureDetails(Panel panel,ServiceEntry entry)
        {
            if(entry==null||!ServiceEventDiagnostics.ValidServiceName(entry.Name))return;
            var button=Btn(T("Политика восстановления службы","Failure policy"),()=>ShowServiceFailureDetails(entry.Name),false);
            button.HorizontalAlignment=HorizontalAlignment.Left;
            button.IsEnabled=serviceFailureCancellation==null;
            AutomationProperties.SetName(button,T("Политика восстановления службы","Failure policy"));
            panel.Children.Add(button);
        }

        private void ShowServiceFailureDetails(string serviceName)
        {
            if(closed||serviceFailureCancellation!=null||!ServiceEventDiagnostics.ValidServiceName(serviceName))return;
            var cancellation=new CancellationTokenSource();
            var token=cancellation.Token;
            serviceFailureCancellation=cancellation;
            var dialog=new Window{
                Owner=this,Title=T("Политика восстановления службы","Failure policy")+" — "+serviceName,
                Width=Math.Min(790,Width-50),Height=Math.Min(640,Height-50),MinWidth=360,MinHeight=280,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Bg,Foreground=Fg,FontFamily=FontFamily
            };
            var layout=new DockPanel{Margin=new Thickness(18)};
            dialog.Content=layout;
            var header=new StackPanel();
            header.Children.Add(Txt(serviceName,18,Fg,true));
            header.Children.Add(Txt(T("Действия SCM при сбоях службы. Только чтение.",
                "Read-only inspection of service failure actions configured in Windows."),13,Muted,false));
            header.Children.Add(Txt(T("Содержимое команды и сообщения скрыто. Отмена ожидает завершения текущего вызова Windows.",
                "Command and message contents are omitted. Cancellation waits for the current Windows call."),12,Muted,false));
            var status=Txt(T("Чтение политики…","Reading policy…"),13,Accent,true);
            status.Margin=new Thickness(0,10,0,8);header.Children.Add(status);
            DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
            var controls=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
            Button cancel=null;
            bool finished=false;
            Action requestCancellation=delegate{
                if(finished||token.IsCancellationRequested)return;
                cancellation.Cancel();
                status.Text=T("Запрошена отмена. Ожидается завершение текущего вызова Windows.","Cancellation requested. Waiting for the current Windows call.");
                if(cancel!=null)cancel.IsEnabled=false;
            };
            cancel=Btn(T("Отменить чтение политики","Cancel failure policy review"),requestCancellation,false);
            AutomationProperties.SetName(cancel,T("Отменить чтение политики","Cancel failure policy review"));
            controls.Children.Add(cancel);
            var close=Btn(T("Закрыть","Close"),()=>dialog.Close(),true);
            close.IsEnabled=false;controls.Children.Add(close);
            DockPanel.SetDock(controls,Dock.Bottom);layout.Children.Add(controls);
            var report=new TextBox{Text="",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Card,Foreground=Fg,
                BorderBrush=Line,Padding=Pad(10,8),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(report,T("Отчёт о политике восстановления","Service failure policy report"));
            layout.Children.Add(report);
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){
                if(!finished){args.Cancel=true;requestCancellation();}
            };
            dialog.Loaded+=async delegate{
                try{
                    var result=await Task.Run(()=>ServiceFailureOverview.Read(serviceName,token));
                    if(closed)return;
                    report.Text=ServiceFailureOverview.Report(result,en);
                    status.Text=result.Status!=ServiceFailureReadStatus.Available?T("Чтение завершено с ограничениями.","Reading finished with limitations."):
                        T("Чтение завершено.","Reading finished.");
                }catch(Exception error){
                    if(!closed){
                        report.Text=error.GetBaseException().Message;
                        status.Text=T("Политика недоступна.","Failure policy unavailable.");
                    }
                }finally{
                    finished=true;cancel.IsEnabled=false;close.IsEnabled=true;
                    if(serviceFailureCancellation==cancellation){
                        serviceFailureCancellation=null;cancellation.Dispose();
                        if(!closed)UpdateStatus();
                    }
                }
            };
            UpdateStatus();
            try{dialog.ShowDialog();}
            finally{
                if(serviceFailureCancellation==cancellation){
                    cancellation.Cancel();serviceFailureCancellation=null;cancellation.Dispose();
                    if(!closed)UpdateStatus();
                }
            }
        }
    }
}
