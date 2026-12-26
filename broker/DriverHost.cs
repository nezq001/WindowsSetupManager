using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Principal;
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
            if(MessageBox.Show(message,"Winluma • Driver Center",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                throw new OperationCanceledException();
        }
        // SetupAPI can finish before WMI refreshes its copy of the binding. Only repeat
        // the observation. The driver operation itself must run exactly once.
        internal static int VerifyChange(Guid id,bool rollback,Func<Guid,DriverJournalRecord> read,Action<int> wait) {
            string expected=rollback?"RolledBack":"Installed";
            string accepted=rollback?"RollbackAccepted":"InstallAccepted";
            for(int attempt=0; ; attempt++) {
                var row=read(id);
                if(row.Id!=id || row.Phase!=accepted) return 1;
                if(row.NeedReboot) return 3010;
                if(row.Status==expected || row.Status==expected+"AfterRestart") return 0;
                if(attempt>=5 || (row.Status!="Unavailable" && row.Status!="HealthUnknown" &&
                    row.Status!="Missing" && row.Status!=(rollback?"RollbackNotApplied":"InstallNotApplied"))) return 1;
                wait(1000);
            }
        }
        private static int InstallOne(DriverCandidate c,Guid backupId) {
            Guid id=DriverJournal.Install(c,()=>DriverNative.Install(c),backupId);
            return VerifyChange(id,false,DriverJournal.Get,System.Threading.Thread.Sleep);
        }
        private static void ValidateInstall(DriverCandidate candidate) {
            DriverTicket.RequireValidatedBinding(candidate);
            DriverNative.Validate(candidate,false);
            DriverJournal.ValidateInstall(candidate);
        }
        private static void ConfirmPlan(DriverCandidate[] plan,Guid backupId) {
            string summary=T("Проверка выбранных драйверов, резервирование и обновление.","Verify, back up and update selected drivers.")+"\r\n\r\n"+
                T("Резервная копия будет создана до первого обновления. При сбое или перезагрузке выполнение остановится. Откат доступен только после проверки активного драйвера.",
                  "Every original package will be backed up before the first update. A failure or restart stops processing. Rollback requires verification of each active driver.")+"\r\n\r\n"+
                Path.Combine(DriverBatch.BackupRoot,backupId.ToString("N"))+"\r\n\r\n"+
                String.Join("\r\n\r\n",plan.Select(item=>item.Name+"\r\n"+item.Instance+"\r\n"+
                    item.CurrentInf+" ("+item.CurrentVersion+") → "+item.Inf+" ("+item.Version+")\r\n"+item.Provider+" • "+item.Signer+"\r\n"+DriverTicket.Risk(item.ClassGuid,En)));
            ConfirmText(summary,T("Сохранить и обновить","Back up and update"));
        }
        private static void ConfirmText(string summary,string acceptText) {
            using(var form=new Form{Text="Winluma • Driver Center",Width=720,Height=520,StartPosition=FormStartPosition.CenterScreen}) {
                var body=new TextBox{Multiline=true,ReadOnly=true,Text=summary,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
                var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=48,FlowDirection=FlowDirection.RightToLeft};
                var cancel=new Button{Text=T("Отмена","Cancel"),DialogResult=DialogResult.Cancel,AutoSize=true};
                var accept=new Button{Text=acceptText,DialogResult=DialogResult.Yes,AutoSize=true};
                footer.Controls.Add(cancel);footer.Controls.Add(accept);form.Controls.Add(body);form.Controls.Add(footer);
                form.CancelButton=cancel;form.ActiveControl=cancel;
                if(form.ShowDialog()!=DialogResult.Yes)throw new OperationCanceledException();
            }
        }
        private static DriverCandidate ValidateOriginal(MixedDriverEntry item) {
            var active=DriverNative.GetVerifiedOriginal(item.Instance);
            if(DriverTicket.OriginalKey(active)!=item.OriginalKey)
                throw new InvalidOperationException("The original driver changed. Search again: "+active.Name);
            DriverJournal.ValidateInstall(active);
            return active;
        }
        private static DriverCandidate ResolveLocal(MixedDriverEntry item) {
            var candidate=DriverNative.List().SingleOrDefault(c=>DriverTicket.Key(c)==item.Ticket&&
                String.Equals(c.Instance,item.Instance,StringComparison.OrdinalIgnoreCase)&&DriverTicket.OriginalKey(c)==item.OriginalKey);
            if(candidate==null)throw new InvalidOperationException("Selected local driver changed. Search again.");
            ValidateInstall(candidate);return candidate;
        }
        internal static void RequireLocalPlan(MixedDriverEntry[] entries) {
            if(entries.Any(item=>item.Kind!="local"))
                throw new InvalidOperationException(T("Сначала отдельно подготовьте пакет. Установка доступна только для проверенных конфигураций.",
                    "Stage packages separately. Only validated configurations can be installed."));
        }
        private static int InstallMixedPlan(string ticket) {
            var entries=DriverMixedBatch.Parse(VendorStage.ReadBoundedRegular(DriverMixedBatch.RequestPath(ticket),DriverMixedBatch.MaxRequest),ticket);
            // External staging changes the store. Reject the whole plan before staging anything.
            RequireLocalPlan(entries);
            var description=entries.Select(item=>{
                var active=ValidateOriginal(item);
                string source;
                if(item.Kind=="local"){
                    var local=ResolveLocal(item);
                    source="Driver Store: "+local.Inf+" ("+local.Version+") • "+local.Provider;
                }else if(item.Kind=="wua")source=DriverStage.DescribeSelected(item.Ticket,item.Instance);
                else source=VendorStage.DescribeSelected(item.Ticket,item.Instance,item.Hash);
                return active.Name+"\r\n"+active.Instance+"\r\n"+active.CurrentInf+" ("+active.CurrentVersion+")\r\n"+source+"\r\n"+DriverTicket.Risk(active.ClassGuid,En);
            }).ToArray();
            ConfirmText(T("Подготовить выбранные обновления?\r\nПосле загрузки и проверки всех пакетов будет показан точный план установки. При несовместимом пакете выполнение остановится.",
                "Prepare the selected updates?\r\nAfter all packages are downloaded and verified, the exact installation plan will be shown. An incompatible package stops processing.")+
                "\r\n\r\n"+String.Join("\r\n\r\n",description),T("Подготовить выбранные","Prepare selected"));
            return DriverMixedBatch.Execute(entries,item=>{ValidateOriginal(item);},item=>{
                ValidateOriginal(item);
                if(item.Kind=="local")return ResolveLocal(item);
                var package=item.Kind=="wua"?DriverStage.StageSelected(item.Ticket,item.Instance):
                    VendorStage.StageSelected(item.Ticket,item.Instance,item.Hash);
                if(item.Kind=="vendor"&&!String.Equals(package.Hash,item.Hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Staged INF differs from the selected vendor package.");
                var resolved=DriverMixedBatch.ResolvePrepared(item,package.Inf,package.Hash,DriverNative.List());
                ValidateInstall(resolved);
                return resolved;
            },InstallPlan);
        }
        private static int InstallPlan(DriverCandidate[] plan) {
            foreach(var item in plan) ValidateInstall(item);
            Guid backupId=Guid.NewGuid();
            ConfirmPlan(plan,backupId);
            return DriverBatch.ExecuteWithBackup(plan,ValidateInstall,items=>DriverBackup.Create(backupId,items),
                item=>DriverBackup.Verify(backupId,item),item=>InstallOne(item,backupId));
        }
        private static string PrepareRollback(DriverJournalRecord row) {
            var selection=row.Selection;
            if(DriverNative.HasRollbackOriginal(selection))return selection.CurrentInf;
            if(!String.IsNullOrEmpty(row.RestoredInf) && DriverNative.HasRollbackOriginal(selection.WithOriginalInf(row.RestoredInf)))
                return row.RestoredInf;
            if(!row.BackupId.HasValue)throw new InvalidOperationException(T("Исходный пакет отсутствует в Driver Store, резервной копии нет.","The original package is missing from Driver Store and no backup was recorded."));
            string source=DriverBackup.PathFor(row.BackupId.Value,selection);
            var restored=DriverStage.PublishVerifiedInf(source);
            if(!String.Equals(restored.Hash,selection.CurrentHash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Restored INF differs from the original package.");
            DriverNative.Validate(selection.WithOriginalInf(restored.Inf),true);
            return restored.Inf;
        }
        [STAThread]
        private static int Main(string[] args)
        {
            if(args.Length!=2) return 87;
            Guid id;
            string verb=args[0],ticket=args[1];
            if(!(verb=="stage-vendor" && VendorStage.ValidTicket(ticket) || verb=="batch-update" && DriverMixedBatch.ValidTicket(ticket) || (verb=="batch"||verb=="batch-backup") && DriverBatch.Valid(ticket) || verb=="install" && Regex.IsMatch(ticket,@"\A[0-9a-f]{64}\z") ||
                 verb=="rollback" && Guid.TryParseExact(ticket,"N",out id) ||
                 verb=="stage" && DriverStage.ValidOffer(ticket))) return 87;
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Setup Manager","Wsm.DriverHost.exe");
            if(!String.Equals(path,System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase) ||
               !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
            Environment.CurrentDirectory=Environment.SystemDirectory;
            try { using(new DriverOperationLock()) {
                if(verb=="stage") { DriverStage.Run(ticket); return 0; }
                if(verb=="stage-vendor") { VendorStage.Run(ticket); return 0; }
                if(verb=="batch-update")return InstallMixedPlan(ticket);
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
                return VerifyChange(id,true,DriverJournal.Get,System.Threading.Thread.Sleep);
            } } catch(OperationCanceledException){return 1223;}
            catch(Exception e){
                MessageBox.Show(e.GetBaseException().Message,"Winluma • Driver Center",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
