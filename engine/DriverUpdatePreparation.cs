using System;
using System.Collections.Generic;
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

        private static DriverCandidate Original(UnifiedDriverOffer offer){
            var original=DriverNative.GetVerifiedOriginal(offer.Instance);
            if(DriverTicket.OriginalKey(original)!=offer.OriginalKey)throw new InvalidOperationException("Original driver changed: "+offer.Device);
            return original;
        }

        // Network and vendor extraction stay in the ordinary UI process. A successful
        // request refers only to prepared file digests or exact WUA revisions.
        internal static string Run(DriverCandidate[] local,UnifiedDriverOffer[] external,bool en){
            ValidateSelection(local,external);
            if(!DriverCenter.Installed)throw new InvalidOperationException(DriverCenter.HostRequirement(en));
            if(external.Length==0)return DriverCenter.Run("batch-backup",String.Join(",",local.Select(DriverTicket.Key)),en);
            foreach(var candidate in local)DriverNative.Validate(candidate,false);
            foreach(var offer in external){
                if(offer.Status=="wua"&&SystemEngine.IsSkipped(offer.WuaKey))throw new InvalidOperationException(en?
                    "The selected Windows Update revision is skipped. Refresh the search.":"Выбранная редакция Windows Update пропущена. Повторите поиск.");
                Original(offer);
            }
            var entries=local.Select(c=>new MixedDriverEntry{Kind="local",Instance=c.Instance,OriginalKey=DriverTicket.OriginalKey(c),
                Ticket=DriverTicket.Key(c),Hash="-"}).ToList();
            var vendorTickets=new List<string>();string request=null;
            try{
                foreach(var offer in external){
                    var original=Original(offer);
                    if(offer.Status=="wua"){
                        entries.Add(new MixedDriverEntry{Kind="wua",Instance=offer.Instance,OriginalKey=offer.OriginalKey,Ticket=offer.WuaKey,Hash="-"});
                        continue;
                    }
                    try{
                        using(var inspection=VendorDrivers.DownloadDetailed(offer.Vendor,en)){
                            original=Original(offer);
                            var candidate=VendorPackage.SelectUpdate(inspection,original);
                            string ticket=VendorPackage.Prepare(inspection,candidate);
                            vendorTickets.Add(ticket);
                            entries.Add(new MixedDriverEntry{Kind="vendor",Instance=offer.Instance,OriginalKey=offer.OriginalKey,Ticket=ticket,Hash=candidate.Hash.ToLowerInvariant()});
                        }
                    }catch(Exception error){
                        throw new InvalidOperationException((en?"Driver download or verification failed: ":"Ошибка загрузки или проверки драйвера: ")+
                            offer.Device+Environment.NewLine+error.GetBaseException().Message+Environment.NewLine+
                            (en?"No selected device update has been applied.":"Обновление выбранных устройств ещё не выполнялось."));
                    }
                }
                request=DriverMixedBatch.CreateRequest(entries.ToArray());
                return DriverCenter.Run("batch-update",request,en);
            }finally{
                if(request!=null)try{DriverMixedBatch.RemoveRequest(request);}catch(System.IO.IOException){}catch(UnauthorizedAccessException){}catch(System.IO.InvalidDataException){}
                foreach(string ticket in vendorTickets)try{VendorPackage.RemoveRequest(ticket);}catch(System.IO.IOException){}catch(UnauthorizedAccessException){}catch(System.IO.InvalidDataException){}
            }
        }
    }
}
