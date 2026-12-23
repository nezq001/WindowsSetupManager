using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Wsm
{
    internal static class DriverHost
    {
        private static readonly bool En=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName!="ru";
        internal static string T(string ru,string en){return En?en:ru;}
        internal static void Confirm(string message)
        {
            if(MessageBox.Show(message,"Windows Setup Manager • Driver Center",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                throw new OperationCanceledException();
        }
        private static int InstallOne(DriverCandidate c,Guid backupId) {
            Guid id=DriverJournal.Install(c,()=>DriverNative.Install(c),backupId);
            var result=DriverJournal.Get(id);
            if(result.NeedReboot) return 3010;
            if(result.Status!="Installed" && result.Status!="InstalledAfterRestart") return 1;
            return 0;
        }
        private static void ValidateInstall(DriverCandidate candidate) {
            DriverNative.Validate(candidate,false);
            DriverJournal.ValidateInstall(candidate);
        }
        private static void ConfirmPlan(DriverCandidate[] plan,Guid backupId) {
            string summary=T("Проверка выбранных драйверов, резервирование и обновление.","Verify, back up and update selected drivers.")+"\r\n\r\n"+
                T("Резервная копия будет создана до первого обновления. При сбое или перезагрузке выполнение остановится. Откат доступен по устройствам в журнале.",
                  "Every original package will be backed up before the first update. A failure or restart stops processing. Per-device rollback is available in the journal.")+"\r\n\r\n"+
                Path.Combine(DriverBatch.BackupRoot,backupId.ToString("N"))+"\r\n\r\n"+
                String.Join("\r\n\r\n",plan.Select(item=>item.Name+"\r\n"+item.Instance+"\r\n"+
                    item.CurrentInf+" ("+item.CurrentVersion+") → "+item.Inf+" ("+item.Version+")\r\n"+item.Provider+" • "+item.Signer+"\r\n"+DriverTicket.Risk(item.ClassGuid,En)));
            using(var form=new Form{Text="Windows Setup Manager • Driver Center",Width=720,Height=520,StartPosition=FormStartPosition.CenterScreen}) {
                var body=new TextBox{Multiline=true,ReadOnly=true,Text=summary,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
                var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,FlowDirection=FlowDirection.RightToLeft};
                var cancel=new Button{Text=T("Отмена","Cancel"),DialogResult=DialogResult.Cancel,AutoSize=true};
                var accept=new Button{Text=T("Сохранить и обновить","Back up and update"),DialogResult=DialogResult.Yes,AutoSize=true};
                footer.Controls.Add(cancel);footer.Controls.Add(accept);form.Controls.Add(body);form.Controls.Add(footer);
                form.CancelButton=cancel;form.ActiveControl=cancel;
                if(form.ShowDialog()!=DialogResult.Yes)throw new OperationCanceledException();
            }
        }
        private static int InstallPlan(DriverCandidate[] plan) {
            foreach(var item in plan) ValidateInstall(item);
            Guid backupId=Guid.NewGuid();
            ConfirmPlan(plan,backupId);
            return DriverBatch.ExecuteWithBackup(plan,ValidateInstall,items=>DriverBackup.Create(backupId,items),
                item=>DriverBackup.Verify(backupId,item),item=>InstallOne(item,backupId));
        }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupCopyOEMInfW(string source,string media,uint mediaType,uint style,
            StringBuilder destination,uint capacity,out uint required,IntPtr component);

        private static string PrepareRollback(DriverJournalRecord row) {
            var selection=row.Selection;
            if(DriverNative.HasRollbackOriginal(selection))return selection.CurrentInf;
            if(!String.IsNullOrEmpty(row.RestoredInf) && DriverNative.HasRollbackOriginal(selection.WithOriginalInf(row.RestoredInf)))
                return row.RestoredInf;
            if(!row.BackupId.HasValue)throw new InvalidOperationException(T("Исходный пакет отсутствует в Driver Store, резервной копии нет.","The original package is missing from Driver Store and no backup was recorded."));
            string source=DriverBackup.PathFor(row.BackupId.Value,selection);
            var destination=new StringBuilder(32768);uint required;
            // SPOST_PATH stages the exact protected, signed backup and returns its
            // published INF. No install flag or device binding is involved.
            if(!SetupCopyOEMInfW(source,null,1,0,destination,(uint)destination.Capacity,out required,IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Windows could not stage the original driver backup.");
            string full=Path.GetFullPath(destination.ToString());
            if(!String.Equals(Path.GetDirectoryName(full),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected restored INF location.");
            string inf=Path.GetFileName(full);
            DriverNative.Validate(selection.WithOriginalInf(inf),true);
            return inf;
        }
        [STAThread]
        private static int Main(string[] args)
        {
            if(args.Length!=2) return 87;
            Guid id;
            string verb=args[0],ticket=args[1];
            if(!(verb=="stage-vendor" && VendorStage.ValidTicket(ticket) || (verb=="batch"||verb=="batch-backup") && DriverBatch.Valid(ticket) || verb=="install" && Regex.IsMatch(ticket,@"\A[0-9a-f]{64}\z") ||
                 verb=="rollback" && Guid.TryParseExact(ticket,"N",out id) ||
                 verb=="stage" && DriverStage.ValidOffer(ticket))) return 87;
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Setup Manager","Wsm.DriverHost.exe");
            if(!String.Equals(path,System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase) ||
               !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
            Environment.CurrentDirectory=Environment.SystemDirectory;
            try { using(new DriverOperationLock()) {
                if(verb=="stage") { DriverStage.Run(ticket); return 0; }
                if(verb=="stage-vendor") { VendorStage.Run(ticket); return 0; }
                if(verb=="batch"||verb=="batch-backup") {
                    var plan=DriverBatch.Resolve(ticket,DriverNative.List());
                    return InstallPlan(plan);
                }
                if(verb=="install") {
                    var c=DriverNative.List().SingleOrDefault(x=>DriverTicket.Key(x)==ticket);
                    if(c==null) throw new InvalidOperationException(T("Выбор устарел. Повторите поиск совместимых пакетов.","Selection expired. Refresh compatible packages."));
                    return InstallPlan(new[]{c});
                } else {
                    id=Guid.ParseExact(ticket,"N");
                    var r=DriverJournal.Get(id);
                    if(r==null || !DriverJournal.CanRollback(r)) throw new InvalidOperationException(T("Откат недоступен. Обновите журнал.","Rollback unavailable. Refresh the journal."));
                    Confirm(T("Восстановить исходный драйвер?","Restore the original driver?")+"\n\n"+r.Instance+"\n"+r.TargetInf+" → "+r.BeforeInf+"\n\n"+DriverTicket.Risk(r.Selection.ClassGuid,En));
                    DriverJournal.Rollback(id,c=>DriverNative.Rollback(c),PrepareRollback);
                }
                var restored=DriverJournal.Get(id);
                if(restored.NeedReboot)return 3010;
                return restored.Status=="RolledBack"||restored.Status=="RolledBackAfterRestart"?0:1;
            } } catch(OperationCanceledException){return 1223;}
            catch(Exception e){
                MessageBox.Show(e.GetBaseException().Message,"Windows Setup Manager • Driver Center",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
