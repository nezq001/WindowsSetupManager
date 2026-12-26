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
            return DriverCenter.Run("batch-backup",String.Join(",",local.Select(DriverTicket.Key)),en);
        }
    }
}
