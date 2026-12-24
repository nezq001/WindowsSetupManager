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
        private CancellationTokenSource serviceRecoveryReviewCancellation;

        private void AddServiceRecoveryReview(Panel panel,ServiceEntry entry)
        {
            if(entry==null||!ServiceManager.Optional(entry.Name)||
                (entry.Backup==null&&entry.RuntimeBackup==null&&String.IsNullOrEmpty(entry.Error)))return;
            var button=Btn(T("Проверить готовность восстановления","Review recovery readiness"),()=>ShowServiceRecoveryReview(entry.Name),false);
            AutomationProperties.SetName(button,T("Проверить готовность восстановления","Review recovery readiness"));
            button.HorizontalAlignment=HorizontalAlignment.Left;
            button.IsEnabled=serviceRecoveryReviewCancellation==null;
            panel.Children.Add(button);
        }

        private void ShowServiceRecoveryReview(string serviceName)
        {
            if(closed||serviceRecoveryReviewCancellation!=null||!ServiceManager.Optional(serviceName))return;
            var cancellation=new CancellationTokenSource();
            var token=cancellation.Token;
            serviceRecoveryReviewCancellation=cancellation;
            var dialog=new Window{
                Owner=this,Title=T("Готовность восстановления","Recovery readiness")+" — "+serviceName,
                Width=Math.Min(790,Width-50),Height=Math.Min(640,Height-50),MinWidth=360,MinHeight=280,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Bg,Foreground=Fg,FontFamily=FontFamily
            };
            var layout=new DockPanel{Margin=new Thickness(18)};dialog.Content=layout;
            var header=new StackPanel();
            header.Children.Add(Txt(serviceName,18,Fg,true));
            header.Children.Add(Txt(T("Проверка обоих журналов, текущей конфигурации и условий восстановления. Только чтение.",
                "Read-only review of both journals, current configuration and recovery prerequisites."),13,Muted,false));
            var status=Txt(T("Проверка…","Reviewing…"),13,Accent,true);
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
            cancel=Btn(T("Отменить проверку восстановления","Cancel recovery review"),requestCancellation,false);
            AutomationProperties.SetName(cancel,T("Отменить проверку восстановления","Cancel recovery review"));
            controls.Children.Add(cancel);
            var close=Btn(T("Закрыть","Close"),()=>dialog.Close(),true);
            close.IsEnabled=false;controls.Children.Add(close);
            DockPanel.SetDock(controls,Dock.Bottom);layout.Children.Add(controls);
            var report=new TextBox{Text="",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Card,Foreground=Fg,
                BorderBrush=Line,Padding=Pad(10,8),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(report,T("Отчёт о готовности восстановления службы","Service recovery readiness report"));
            layout.Children.Add(report);
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){
                if(!finished){args.Cancel=true;requestCancellation();}
            };
            dialog.Loaded+=async delegate{
                try{
                    var result=await Task.Run(()=>ServiceRecoveryReview.Read(serviceName,token));
                    if(closed)return;
                    report.Text=ServiceRecoveryReview.Report(result,en);
                    status.Text=result.Cancelled?T("Проверка отменена.","Review canceled."):T("Проверка завершена.","Review finished.");
                }catch(Exception error){
                    if(!closed){
                        report.Text=error.GetBaseException().Message;
                        status.Text=T("Проверка недоступна.","Review unavailable.");
                    }
                }finally{
                    finished=true;cancel.IsEnabled=false;close.IsEnabled=true;
                    if(serviceRecoveryReviewCancellation==cancellation){
                        serviceRecoveryReviewCancellation=null;cancellation.Dispose();
                        if(!closed)UpdateStatus();
                    }
                }
            };
            UpdateStatus();
            try{dialog.ShowDialog();}
            finally{
                if(serviceRecoveryReviewCancellation==cancellation){
                    cancellation.Cancel();serviceRecoveryReviewCancellation=null;cancellation.Dispose();
                    if(!closed)UpdateStatus();
                }
            }
        }
    }
}
