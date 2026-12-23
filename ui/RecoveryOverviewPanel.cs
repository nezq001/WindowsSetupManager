using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Wsm
{
    public partial class Shell
    {
        private Task<RecoveryOverviewSnapshot> recoveryRead;
        private CancellationTokenSource recoveryReadCancellation;

        private async void RenderRecoveryOverview()
        {
            var panel=new StackPanel();
            panel.Children.Add(Txt(T("Состояние журналов восстановления","Recovery journal overview"),17,Fg,true));
            panel.Children.Add(Txt(T("Сравните сохранённые записи и результаты текущих проверок. Для восстановления откройте соответствующий модуль.",
                "Review recorded recovery entries and current observations. Open the corresponding module to perform recovery."),13,Muted,false));
            var links=new WrapPanel{Margin=new Thickness(0,8,0,4)};
            links.Children.Add(Btn(T("Драйверы","Drivers"),()=>Go("drivers"),false));
            links.Children.Add(Btn(T("Автозагрузка","Startup"),()=>Go("startup"),false));
            links.Children.Add(Btn(T("Службы","Services"),()=>Go("services"),false));
            links.Children.Add(Btn(T("Очистка накопителей","Storage cleanup"),()=>Go("storage"),false));
            panel.Children.Add(links);

            var tools=new WrapPanel();
            panel.Children.Add(tools);
            tools.Children.Add(Btn(T("Обновить журналы","Refresh journals"),Render,false));
            RecoveryOverviewSnapshot loaded=null;
            var includePaths=new CheckBox{Content=Txt(T("Включить сохранённые локальные пути","Include recorded local file paths"),13,Fg,false),
                Foreground=Fg,Margin=new Thickness(0,8,0,4),IsChecked=false};
            AutomationProperties.SetName(includePaths,T("Включить сохранённые локальные пути","Include recorded local file paths"));
            var save=Btn(T("Сохранить отчёт восстановления…","Save recovery status report…"),delegate{
                if(loaded!=null)SaveRecoveryOverviewReport(loaded,includePaths.IsChecked==true);
            },false);
            save.IsEnabled=false;tools.Children.Add(save);
            panel.Children.Add(includePaths);
            panel.Children.Add(Txt(T("Отчёт содержит статусы и безопасные идентификаторы записей. При выборе флажка он включает сохранённые пути к файлам и архивам.",
                "The report contains statuses and safe record identifiers. Selecting the checkbox includes recorded file and backup paths."),
                12,Muted,false));
            var loading=Txt(T("Чтение журналов восстановления…","Reading recovery journals…"),14,Muted,false);
            loading.Margin=new Thickness(0,10,0,0);
            panel.Children.Add(loading);
            body.Children.Add(Surface(panel));
            var results=new StackPanel();
            body.Children.Add(results);

            int token=revision;
            if(recoveryRead==null){
                recoveryReadCancellation=new CancellationTokenSource();
                var source=recoveryReadCancellation;
                recoveryRead=Task.Run(()=>RecoveryOverview.Read(source.Token),source.Token);
            }
            var pendingRead=recoveryRead;
            var cancellation=recoveryReadCancellation;
            var cancel=Btn(T("Отменить чтение журналов","Cancel journal scan"),delegate{
                if(!pendingRead.IsCompleted){
                    cancellation.Cancel();
                    loading.Text=T("Запрошена отмена. Ожидается завершение текущего чтения.","Cancellation requested. Waiting for the current read to finish.");
                }
            },false);
            tools.Children.Add(cancel);
            includePaths.IsEnabled=false;
            UpdateStatus();
            try{
                loaded=await pendingRead;
                if(token!=revision||closed)return;
                loading.Text=T("Проверено ","Checked ")+loaded.CapturedUtc.ToLocalTime().ToString("g");
                save.IsEnabled=true;
                includePaths.IsEnabled=true;
                ShowRecoveryOverviewSnapshot(results,loaded);
            }catch(OperationCanceledException){
                if(token==revision&&!closed)loading.Text=T("Чтение отменено. Обновите журналы для повторной проверки.","Scan canceled. Refresh journals to check again.");
            }catch(Exception){
                if(token==revision&&!closed)loading.Text=T("Не удалось подготовить обзор журналов. Обновите их для повторной проверки.",
                    "The journal overview could not be prepared. Refresh journals to retry.");
            }finally{
                tools.Children.Remove(cancel);
                if(recoveryRead==pendingRead){
                    recoveryRead=null;recoveryReadCancellation=null;cancellation.Dispose();
                }
                if(!closed)UpdateStatus();
            }
        }

        private void ShowRecoveryOverviewSnapshot(StackPanel target,RecoveryOverviewSnapshot snapshot)
        {
            target.Children.Clear();
            foreach(var section in snapshot.Sections){
                var panel=new StackPanel();
                panel.Children.Add(Txt(RecoveryOverview.ModuleLabel(section.Module,en),16,Fg,true));
                panel.Children.Add(Txt(section.Note.Get(en),13,Muted,false));
                var recorded=section.Items.Where(item=>item.Recorded).GroupBy(item=>item.Status).OrderBy(group=>group.Key)
                    .Select(group=>RecoveryOverview.StatusLabel(group.Key,en)+" "+group.Count()).ToArray();
                if(recorded.Length>0)
                    panel.Children.Add(Txt(String.Join("  ·  ",recorded),13,Accent,true));
                foreach(var issue in section.Issues)
                    panel.Children.Add(Txt(RecoveryOverview.StatusLabel(RecoveryStatus.Unavailable,en)+" · "+issue.Get(en),13,Muted,true));
                if(section.Items.Length==0&&section.Issues.Length==0)
                    panel.Children.Add(Txt(T("Источник не вернул записей восстановления.","No recovery entries returned by the source."),13,Muted,false));
                if(section.Items.Length>0)ShowRecoveryOverviewPage(panel,section.Items);
                panel.Children.Add(Txt(T("Проверено ","Checked ")+section.CheckedUtc.ToLocalTime().ToString("g"),12,Muted,false));
                target.Children.Add(Surface(panel));
            }
        }

        private void ShowRecoveryOverviewPage(StackPanel panel,RecoveryOverviewItem[] items)
        {
            const int pageSize=8;
            int page=0;
            var records=new StackPanel();
            panel.Children.Add(records);
            var pager=new WrapPanel{Margin=new Thickness(0,5,0,4)};
            Action render=null;
            var previous=Btn("‹",delegate{page--;render();},false);
            var next=Btn("›",delegate{page++;render();},false);
            AutomationProperties.SetName(previous,T("Предыдущие записи восстановления","Previous recovery entries"));
            AutomationProperties.SetName(next,T("Следующие записи восстановления","Next recovery entries"));
            var count=Txt("",12,Muted,false);
            pager.Children.Add(previous);pager.Children.Add(next);pager.Children.Add(count);
            if(items.Length>pageSize)panel.Children.Add(pager);
            render=delegate{
                records.Children.Clear();
                foreach(var item in items.Skip(page*pageSize).Take(pageSize)){
                    var row=new StackPanel{Margin=new Thickness(0,7,0,5)};
                    row.Children.Add(Txt(item.Title.Get(en),14,Fg,true));
                    row.Children.Add(Txt(RecoveryOverview.StatusLabel(item.Status,en),13,Accent,true));
                    row.Children.Add(Txt(item.Observation.Get(en),13,Fg,false));
                    row.Children.Add(Txt(item.Detail.Get(en),12,Muted,false));
                    if(item.Identifier!=null)row.Children.Add(Txt(T("Идентификатор ","Identifier ")+item.Identifier,12,Muted,false));
                    if(item.RecordedUtc.HasValue)row.Children.Add(Txt(item.RecordedUtc.Value.ToLocalTime().ToString("g"),12,Muted,false));
                    records.Children.Add(row);
                }
                count.Text=(page*pageSize+1)+"–"+Math.Min((page+1)*pageSize,items.Length)+" / "+items.Length;
                previous.IsEnabled=page>0;next.IsEnabled=(page+1)*pageSize<items.Length;
            };
            render();
        }

        private void SaveRecoveryOverviewReport(RecoveryOverviewSnapshot snapshot,bool includePaths)
        {
            var dialog=new SaveFileDialog{
                FileName="winquora-recovery-status-"+DateTime.Now.ToString("yyyyMMdd")+".txt",
                Filter=T("Текстовый отчёт (*.txt)|*.txt","Text report (*.txt)|*.txt"),
                DefaultExt=".txt",AddExtension=true,OverwritePrompt=true
            };
            if(dialog.ShowDialog(this)!=true)return;
            try{
                File.WriteAllText(dialog.FileName,RecoveryOverview.Report(snapshot,en,includePaths),new UTF8Encoding(false));
                MessageBox.Show(this,T("Отчёт восстановления сохранён.","Recovery status report saved."),Title);
            }catch(Exception){
                MessageBox.Show(this,T("Не удалось сохранить отчёт. Проверьте выбранное место.","Could not save the report. Check the selected location."),Title);
            }
        }
    }
}
