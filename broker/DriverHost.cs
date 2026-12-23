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
            if(MessageBox.Show(message,"Windows Setup Manager • Driver Center",MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                throw new OperationCanceledException();
        }
        private static int InstallOne(DriverCandidate c) {
            Confirm(T("Установить драйвер для этого устройства?","Install this driver for this device?")+"\n\n"+c.Name+"\n"+c.Instance+"\n"+
                c.CurrentInf+" ("+c.CurrentVersion+") → "+c.Inf+" ("+c.Version+")\n"+c.Provider+" • "+c.Signer+"\n\n"+
                DriverTicket.Risk(c.ClassGuid,En));
            Guid id=DriverJournal.Install(c,()=>DriverNative.Install(c));
            var result=DriverJournal.Get(id);
            if(result.NeedReboot) return 3010;
            if(result.Status!="Installed" && result.Status!="InstalledAfterRestart") return 1;
            return 0;
        }
        [STAThread]
        private static int Main(string[] args)
        {
            if(args.Length!=2) return 87;
            Guid id;
            string verb=args[0],ticket=args[1];
            if(!(verb=="stage-vendor" && VendorStage.ValidTicket(ticket) || verb=="batch" && DriverBatch.Valid(ticket) || verb=="install" && Regex.IsMatch(ticket,@"\A[0-9a-f]{64}\z") ||
                 verb=="rollback" && Guid.TryParseExact(ticket,"N",out id) ||
                 verb=="stage" && DriverStage.ValidOffer(ticket))) return 87;
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Setup Manager","Wsm.DriverHost.exe");
            if(!String.Equals(path,System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase) ||
               !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
            Environment.CurrentDirectory=Environment.SystemDirectory;
            try {
                if(verb=="stage") { DriverStage.Run(ticket); return 0; }
                if(verb=="stage-vendor") { VendorStage.Run(ticket); return 0; }
                if(verb=="batch") {
                    var plan=DriverBatch.Resolve(ticket,DriverNative.List());
                    foreach(var item in plan) DriverNative.Validate(item,false);
                    Confirm(T("Применить выбранные драйверы последовательно?","Apply selected drivers sequentially?")+"\n\n"+
                        String.Join("\n",plan.Select(item=>item.Name+": "+item.CurrentInf+" → "+item.Inf))+"\n\n"+
                        T("При сбое, отмене или необходимости перезагрузки очередь остановится. Уже выполненные изменения можно откатить через журнал.","The queue stops on failure, cancellation or restart. Completed changes remain in the rollback journal."));
                    return DriverBatch.Execute(plan,InstallOne);
                }
                if(verb=="install") {
                    var c=DriverNative.List().SingleOrDefault(x=>DriverTicket.Key(x)==ticket);
                    if(c==null) throw new InvalidOperationException(T("Выбор устарел. Повторите поиск совместимых пакетов.","Selection expired. Refresh compatible packages."));
                    return InstallOne(c);
                } else {
                    id=Guid.ParseExact(ticket,"N");
                    var r=DriverJournal.Get(id);
                    if(r==null || !DriverJournal.CanRollback(r)) throw new InvalidOperationException(T("Откат недоступен. Обновите журнал.","Rollback unavailable. Refresh the journal."));
                    Confirm(T("Восстановить исходный драйвер?","Restore the original driver?")+"\n\n"+r.Instance+"\n"+r.TargetInf+" → "+r.BeforeInf+"\n\n"+DriverTicket.Risk(r.Selection.ClassGuid,En));
                    DriverJournal.Rollback(id,c=>DriverNative.Rollback(c));
                }
                return DriverJournal.Get(id).NeedReboot?3010:0;
            } catch(OperationCanceledException){return 1223;}
            catch(Exception e){
                MessageBox.Show(e.GetBaseException().Message,"Windows Setup Manager • Driver Center",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
