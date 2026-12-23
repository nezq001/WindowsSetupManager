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
        private CancellationTokenSource fileSystemCheckCancellation;

        private void AddReadOnlyFileSystemCheck(Panel row,StorageVolumeInfo volume)
        {
            bool eligible=FileSystemCheck.Eligible(volume);
            bool elevated=FileSystemCheck.Administrator;
            var button=Btn(T("Проверить файловую систему","Check file system"),()=>BeginFileSystemCheck(volume),false);
            button.IsEnabled=eligible&&elevated&&fileSystemCheckCancellation==null;
            AutomationProperties.SetName(button,T("Проверить файловую систему","Check file system"));
            button.HorizontalAlignment=HorizontalAlignment.Left;
            button.Margin=new Thickness(0,7,0,2);
            row.Children.Add(button);
            if(!elevated)row.Children.Add(Txt(T("Проверка без исправлений требует прав администратора.","Read-only check requires administrator access."),12,Muted,false));
            if(!eligible)row.Children.Add(Txt(T("Требуется готовый локальный том NTFS, FAT, FAT32 или exFAT.","Requires a ready local NTFS, FAT, FAT32 or exFAT volume."),12,Muted,false));
        }

        private async void BeginFileSystemCheck(StorageVolumeInfo selected)
        {
            if(fileSystemCheckCancellation!=null||!FileSystemCheck.Eligible(selected)||!FileSystemCheck.Administrator)return;
            var cancellation=new CancellationTokenSource();
            fileSystemCheckCancellation=cancellation;
            int token=revision;
            FileSystemCheckSnapshot preview=null;
            FileSystemCheckResult result=null;
            UpdateStatus();
            try{
                preview=await Task.Run(()=>FileSystemCheck.Prepare(selected),cancellation.Token);
                if(closed||token!=revision||cancellation.IsCancellationRequested)return;
                string summary=preview.Root+"  ·  "+preview.FileSystem+"\n"+
                    T("Серийный номер тома: ","Volume serial number: ")+preview.SerialNumber.ToString("X8")+"\n"+
                    T("Ёмкость: ","Capacity: ")+CleanupSize(preview.CapacityBytes)+"\n"+
                    T("Идентификатор тома: ","Volume ID: ")+preview.VolumeId.ToString("D")+"\n\n"+
                    "chkdsk.exe "+preview.Root.Substring(0,2)+"\n\n"+
                    T("Это запрос проверки состояния файловой системы без параметров исправления. Перед запуском Winquora повторно проверит идентификатор тома. Вывод Windows будет показан в отчёте. На активном томе возможны временные ошибки проверки. Предел ожидания — 5 минут с возможностью отмены.",
                      "This is a filesystem status check without repair options. Winquora rechecks the volume identity before launch and displays the Windows output. On an active volume, changing filesystem data may affect the result. The check has a five-minute wait limit and can be canceled.");
                if(!PreviewConfirm(T("Проверить файловую систему?","Check file system?"),summary,
                    T("Запустить проверку без исправлений","Start read-only check")))return;
                if(cancellation.IsCancellationRequested)return;
                result=RunFileSystemCheckProgress(preview,cancellation);
            }catch(OperationCanceledException){
                // The user canceled before the owned check was launched.
            }catch(Exception error){
                if(!closed&&token==revision)MessageBox.Show(this,error.GetBaseException().Message,T("Проверка файловой системы","File system check"));
            }finally{
                if(fileSystemCheckCancellation==cancellation)fileSystemCheckCancellation=null;
                cancellation.Dispose();
                if(!closed){
                    UpdateStatus();
                    if(token!=revision&&current=="storage")Render();
                }
            }
            if(result!=null&&!closed&&token==revision)
                ReportDialog(T("Результат проверки файловой системы","File system check result"),FileSystemCheck.Report(preview,result,en));
        }

        private FileSystemCheckResult RunFileSystemCheckProgress(FileSystemCheckSnapshot preview,CancellationTokenSource cancellation)
        {
            var dialog=new Window{Owner=this,Title=T("Проверка файловой системы","File system check")+" — "+preview.Root,
                Width=Math.Min(560,Width-50),Height=230,MinWidth=340,MinHeight=200,Background=Bg,Foreground=Fg,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily,ResizeMode=ResizeMode.NoResize};
            var panel=new StackPanel{Margin=new Thickness(18)};
            dialog.Content=panel;
            panel.Children.Add(Txt(preview.Root+"  ·  "+preview.FileSystem,18,Fg,true));
            var status=Txt(T("Выполняется проверка без исправлений…","Read-only file system check in progress…"),14,Muted,false);
            status.Margin=new Thickness(0,10,0,10);
            panel.Children.Add(status);
            if(BrandDesign.Motion)panel.Children.Add(new ProgressBar{Height=5,IsIndeterminate=true,Foreground=Accent});
            Button cancel=null;
            Action requestCancellation=delegate{
                cancellation.Cancel();
                status.Text=T("Запрошена отмена. Ожидается завершение процесса проверки.","Cancellation requested. Waiting for the check process to exit.");
                if(cancel!=null)cancel.IsEnabled=false;
            };
            cancel=Btn(T("Отменить проверку","Cancel check"),requestCancellation,false);
            cancel.HorizontalAlignment=HorizontalAlignment.Left;cancel.Margin=new Thickness(0,12,0,0);
            panel.Children.Add(cancel);
            FileSystemCheckResult result=null;
            Exception failure=null;
            bool finished=false;
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){
                if(!finished){args.Cancel=true;requestCancellation();}
            };
            dialog.Loaded+=async delegate{
                try{result=await Task.Run(()=>FileSystemCheck.Run(preview,cancellation.Token));}
                catch(Exception error){failure=error;}
                finally{finished=true;dialog.Close();}
            };
            dialog.ShowDialog();
            if(failure!=null)throw failure;
            return result;
        }
    }
}
