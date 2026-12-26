using System;
using System.Linq;
using System.Windows;

namespace Wsm
{
    public partial class Shell
    {
        private void RunMixedDriverBatch(DriverCandidate[] local,UnifiedDriverOffer[] external){
            if(busy||vendorBusy||driverSearchRunning||loadingCandidates)return;
            string title=T("План обновления выбранных драйверов","Selected driver update plan");
            try{DriverUpdatePreparation.ValidateBindingPlan(local,external,en);}
            catch(Exception error){MessageBox.Show(this,error.Message,title);return;}
            var localRows=local.Select(c=>c.Name+" • Driver Store\n"+c.Instance+"\n"+
                c.CurrentInf+" ("+c.CurrentVersion+") → "+c.Inf+" ("+c.Version+")\n"+c.Provider+" • "+c.Signer+"\n"+DriverTicket.Risk(c.ClassGuid,en));
            string summary=T("Winluma повторно проверит совместимость, подпись и ранг. Перед первой установкой будут сохранены все исходные пакеты. При сбое или запросе перезагрузки очередь остановится. Откат доступен после проверки активного драйвера.",
                "Winluma will recheck compatibility, signature and rank, then back up every original package before installation. Failure or a restart request stops the queue. Rollback requires a verified active driver.")+"\n\n"+
                T("Резервные копии","Driver backups")+"\n"+DriverCenter.BackupRoot+"\n\n"+
                T("Выбрано устройств ","Devices selected ")+local.Length+"\n\n"+String.Join("\n\n",localRows);
            string accept=T("Начать проверку и обновление","Start verification and update");
            if(!PreviewConfirm(title,summary,accept))return;
            bool english=en;
            ResetDriverPanel();RunAction(title,()=>DriverUpdatePreparation.Run(local,external,english));
        }
    }
}
