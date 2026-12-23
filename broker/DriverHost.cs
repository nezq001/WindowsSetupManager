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
        [STAThread]
        private static int Main(string[] args)
        {
            if(args.Length!=2) return 87;
            Guid id;
            string verb=args[0],ticket=args[1];
            if(!(verb=="install" && Regex.IsMatch(ticket,@"\A[0-9a-f]{64}\z") ||
                 verb=="rollback" && Guid.TryParseExact(ticket,"N",out id) ||
                 verb=="stage" && DriverStage.ValidOffer(ticket))) return 87;
            var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Windows Setup Manager","Wsm.DriverHost.exe");
            if(!String.Equals(path,System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase) ||
               !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
            Environment.CurrentDirectory=Environment.SystemDirectory;
            try {
                if(verb=="stage") { DriverStage.Run(ticket); return 0; }
                if(verb=="install") {
                    var c=DriverNative.List().SingleOrDefault(x=>DriverTicket.Key(x)==ticket);
                    if(c==null) throw new InvalidOperationException(T("Выбор устарел. Повторите поиск совместимых пакетов.","Selection expired. Refresh compatible packages."));
                    Confirm(T("Установить драйвер для этого устройства?","Install this driver for this device?")+"\n\n"+c.Name+"\n"+c.Instance+"\n"+
                        c.CurrentInf+" ("+c.CurrentVersion+") → "+c.Inf+" ("+c.Version+")\n"+c.Provider+" • "+c.Signer+"\n\n"+
                        T("Устройство может временно отключиться. Может потребоваться перезагрузка.","The device may disconnect temporarily. A restart may be required."));
                    id=DriverJournal.Install(c,()=>DriverNative.Install(c));
                } else {
                    id=Guid.ParseExact(ticket,"N");
                    var r=DriverJournal.Get(id);
                    if(r==null || !DriverJournal.CanRollback(r)) throw new InvalidOperationException(T("Откат недоступен. Обновите журнал.","Rollback unavailable. Refresh the journal."));
                    Confirm(T("Восстановить исходный драйвер?","Restore the original driver?")+"\n\n"+r.Instance+"\n"+r.TargetInf+" → "+r.BeforeInf);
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
