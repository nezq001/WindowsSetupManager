using System;
using System.Linq;

namespace Wsm
{
    internal static class DriverUpdatePreparation
    {
        internal static void ValidateSelection(DriverCandidate[] local,UnifiedDriverOffer[] external){
            if(local==null||external==null||local.Length+external.Length<1||local.Length+external.Length>DriverBatch.Limit||
                local.Any(c=>c==null||String.IsNullOrWhiteSpace(c.Instance))||external.Any(o=>o==null||!o.BatchEligible||
                    String.IsNullOrWhiteSpace(o.Instance)||!DriverMixedBatch.ValidTicket(o.OriginalKey)||
                    (!(o.Status=="wua"&&DriverMixedBatch.ValidWua(o.WuaKey))&&!(o.Status=="vendor"&&String.IsNullOrEmpty(o.WuaKey)&&o.Vendor!=null&&!String.IsNullOrEmpty(o.Vendor.Download)&&
                    String.Equals(o.Instance,o.Vendor.Instance,StringComparison.OrdinalIgnoreCase)&&VendorPackage.SupportsExtraction(o.Vendor)))))
                throw new InvalidOperationException("Choose 1–20 eligible driver updates from the current search.");
            if(local.Select(c=>c.Instance).Concat(external.Select(o=>o.Instance)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=local.Length+external.Length)
                throw new InvalidOperationException("Choose only one driver package per device.");
        }

        internal static void ValidateBindingPlan(DriverCandidate[] local,UnifiedDriverOffer[] external,bool en){
            ValidateSelection(local,external);
            if(external.Length!=0)throw new InvalidOperationException(en?"Stage external packages separately.":"Подготовьте внешние пакеты отдельно.");
            foreach(var item in local)DriverTicket.RequireValidatedBinding(item);
        }

        internal static string Run(DriverCandidate[] local,UnifiedDriverOffer[] external,bool en){
            ValidateBindingPlan(local,external,en);
            if(!DriverCenter.Installed)throw new InvalidOperationException(DriverCenter.HostRequirement(en));
            var baseline=new RegistryDriverJournal().Read().Select(r=>r.Sequence).DefaultIfEmpty().Max();
            string result;
            try{result=DriverCenter.Run("batch-backup",String.Join(",",local.Select(DriverTicket.Key)),en);}
            catch(InvalidOperationException error){result=error.Message;}
            try{return result+Environment.NewLine+Environment.NewLine+BatchOutcome(local,baseline,DriverJournal.Records(),en);}
            catch(Exception error){
                return result+Environment.NewLine+(en?"Could not verify device results. ":"Не удалось проверить результат по устройствам. ")+error.GetBaseException().Message;
            }
        }

        internal static string BatchOutcome(DriverCandidate[] plan,long baseline,DriverJournalRecord[] rows,bool en){
            var recent=rows.Where(r=>r.Sequence>baseline&&r.Status!="Superseded").ToDictionary(r=>DriverTicket.Key(r.Selection));
            return String.Join(Environment.NewLine+Environment.NewLine,plan.Select(item=>{
                string name=item.Name+Environment.NewLine+item.Instance+Environment.NewLine;
                DriverJournalRecord row;
                if(!recent.TryGetValue(DriverTicket.Key(item),out row))
                    return name+(en?"No new transaction recorded. Check the device before retrying.":"Новой записи нет. Проверьте устройство перед повтором.");
                return name+DriverJournal.Describe(row.Status,en)+Environment.NewLine+
                    (en?"Active INF ":"Активный INF ")+(String.IsNullOrEmpty(row.ActiveInf)?(en?"unavailable":"недоступен"):row.ActiveInf)+
                    (row.BackupId.HasValue?Environment.NewLine+(en?"Backup ":"Копия ")+System.IO.Path.Combine(DriverBatch.BackupRoot,row.BackupId.Value.ToString("N")):"");
            }));
        }
    }
}
