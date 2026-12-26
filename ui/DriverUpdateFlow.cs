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
            try{
                DriverUpdatePreparation.ValidateSelection(local,external);
                if(external.Length!=0) throw new InvalidOperationException(T("Подготовьте внешние пакеты отдельно.","Stage external packages separately."));
                foreach(var item in local)DriverTicket.RequireValidatedBinding(item);
            }
            catch(Exception error){MessageBox.Show(this,error.Message,title);return;}
            bool acceptingVendor=external.Any(o=>!DriverMixedBatch.ValidWua(o.WuaKey));
            var localRows=local.Select(c=>c.Name+" • Driver Store\n"+c.Instance+"\n"+
                c.CurrentInf+" ("+c.CurrentVersion+") → "+c.Inf+" ("+c.Version+")\n"+c.Provider+" • "+c.Signer+"\n"+DriverTicket.Risk(c.ClassGuid,en));
            var remoteRows=external.Select(o=>o.Device+" • "+o.Source+"\n"+o.Instance+"\n"+o.CurrentInf+" ("+o.CurrentVersion+")\n"+
                o.Title+"\n"+T("Будет загружен и проверен конкретный INF.","The exact INF will be downloaded and verified.")+"\n"+
                (o.Vendor==null?"":o.Vendor.Page+"\n"+o.Vendor.Download+"\n")+DriverTicket.Risk(o.ClassGuid,en));
            string summary=T("Winluma проверит все выбранные исходные драйверы, загрузит внешние пакеты и проверит совместимость, подпись и ранг. После уточнения INF будет показан план установки. Все исходные пакеты сохраняются до первого обновления; сбой или перезагрузка остановят очередь.",
                "Winluma will check all selected original drivers, download external packages and verify compatibility, signature and rank. After resolving the exact INFs, the installation plan will be shown. All original packages are backed up before the first update; a failure or restart stops the queue.")+"\n\n"+
                T("Резервные копии","Driver backups")+"\n"+DriverCenter.BackupRoot+"\n\n"+
                T("Выбрано устройств ","Devices selected ")+(local.Length+external.Length)+"\n\n"+String.Join("\n\n",localRows.Concat(remoteRows));
            if(acceptingVendor)summary+="\n\n"+T("Откройте перечисленные официальные сайты и прочитайте условия лицензий. Подтверждение означает согласие на загрузку всех выбранных пакетов производителей. Условия Windows Update будут показаны при необходимости.",
                "Read the license terms on the official sites listed above. Confirming accepts the download terms for all selected manufacturer packages. Windows Update terms will be shown if required.");
            string accept=acceptingVendor?T("Принимаю условия, начать","Accept terms and start"):T("Начать проверку и обновление","Start verification and update");
            if(!PreviewConfirm(title,summary,accept))return;
            bool english=en;
            ResetDriverPanel();RunAction(title,()=>DriverUpdatePreparation.Run(local,external,english));
        }
    }
}
