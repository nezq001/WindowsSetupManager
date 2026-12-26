using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Wsm;

internal static class MixedDriverTests
{
    private static void Check(bool value,string name){
        if(!value)throw new InvalidOperationException(name);
        Console.WriteLine("PASS mixed driver updates: "+name);
    }
    private static void Reject<T>(Action action,string name) where T:Exception{
        try{action();}catch(T){Check(true,name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    private static DriverCandidate Candidate(string instance,string inf,string version,string hash){
        return new DriverCandidate{Instance=instance,Name=instance,ClassGuid=DriverTicket.ClassId("Net"),
            CurrentInf="oem10.inf",CurrentVersion="1.0.0.0",CurrentProvider="Intel",CurrentSection="Old",CurrentHash=new string('a',64),
            Inf=inf,Version=version,Provider="Intel Corporation",Section="New",Hash=hash,Signer="WHQL",Rank=0};
    }
    internal static void Run(){
        var local=Candidate(@"PCI\LOCAL\1","oem11.inf","1.1.0.0",new string('b',64));
        var wua=Candidate(@"PCI\WUA\1","oem12.inf","2.0.0.0",new string('c',64));
        var vendor=Candidate(@"PCI\VENDOR\1","oem13.inf","3.0.0.0",new string('d',64));
        var backup=Guid.NewGuid();
        var result=DriverUpdatePreparation.BatchOutcome(new[]{local,wua},3,new[]{
            new DriverJournalRecord{Sequence=3,Selection=wua,Status="Installed",ActiveInf="stale.inf"},
            new DriverJournalRecord{Sequence=4,Selection=local,Status="PendingRestart",ActiveInf=local.CurrentInf,BackupId=backup}
        },true);
        Check(result.Contains("No new transaction")&&!result.Contains("stale.inf")&&result.Contains("Active INF "+local.CurrentInf)&&
            result.Contains(backup.ToString("N"))&&result.Contains(DriverJournal.Describe("PendingRestart",true)),"partial batch shows verified state and ignores earlier transactions");
        var entries=new[]{
            new MixedDriverEntry{Kind="local",Instance=local.Instance,OriginalKey=DriverTicket.OriginalKey(local),Ticket=DriverTicket.Key(local),Hash="-"},
            new MixedDriverEntry{Kind="wua",Instance=wua.Instance,OriginalKey=DriverTicket.OriginalKey(wua),Ticket="00000000-1234-4321-1234-123456789000.2",Hash="-"},
            new MixedDriverEntry{Kind="vendor",Instance=vendor.Instance,OriginalKey=DriverTicket.OriginalKey(vendor),Ticket=new string('e',64),Hash=vendor.Hash}
        };
        string token;byte[] bytes=DriverMixedBatch.Serialize(entries,out token);
        var read=DriverMixedBatch.Parse(bytes,token);
        Check(read.Select(e=>e.Ticket).SequenceEqual(entries.Select(e=>e.Ticket))&&read[2].Hash==vendor.Hash,"mixed manifest preserves approved source and target identity");
        bytes[0]^=1;
        Reject<InvalidDataException>(()=>DriverMixedBatch.Parse(bytes,token),"changed request rejected");
        string ignored;
        Reject<InvalidDataException>(()=>DriverMixedBatch.Serialize(new[]{entries[0],entries[0]},out ignored),"duplicate device rejected across entire plan");
        string wuaTicket=entries[1].Ticket;entries[1].Ticket="../package.inf";
        Reject<InvalidDataException>(()=>DriverMixedBatch.Serialize(entries,out ignored),"arbitrary package path cannot be requested");
        entries[1].Ticket=wuaTicket;
        Check(DriverMixedBatch.ResolvePrepared(entries[2],vendor.Inf,vendor.Hash,new[]{vendor,wua})==vendor,"resolve exact published vendor INF and hash");
        Reject<InvalidDataException>(()=>DriverMixedBatch.ResolvePrepared(entries[2],vendor.Inf,wua.Hash,new[]{vendor}),"wrong vendor digest rejected");
        Reject<InvalidOperationException>(()=>DriverMixedBatch.ResolvePrepared(entries[1],wua.Inf,wua.Hash,new[]{local,vendor}),"wrong instance cannot substitute WUA offer");
        Reject<InvalidOperationException>(()=>DriverMixedBatch.ResolvePrepared(entries[1],"oem99.inf",wua.Hash,new[]{wua}),"wrong published INF rejected");
        Reject<InvalidOperationException>(()=>DriverMixedBatch.ResolvePrepared(entries[1],wua.Inf,wua.Hash,new[]{wua,wua}),"ambiguous native node rejected");
        wua.Version="1.0.0.0";
        Reject<InvalidOperationException>(()=>DriverMixedBatch.ResolvePrepared(entries[1],wua.Inf,wua.Hash,new[]{wua}),"current or older external version rejected");
        wua.Version="2.0.0.0";wua.Provider="Unrelated";
        Reject<InvalidOperationException>(()=>DriverMixedBatch.ResolvePrepared(entries[1],wua.Inf,wua.Hash,new[]{wua}),"incomparable provider version rejected");
        wua.Provider="Intel Corporation";
        wua.CurrentHash=new string('f',64);
        Reject<InvalidOperationException>(()=>DriverMixedBatch.ResolvePrepared(entries[1],wua.Inf,wua.Hash,new[]{wua}),"original changed after staging rejected");
        wua.CurrentHash=new string('a',64);
        var choices=new[]{local,wua,vendor};var events=new List<string>();
        Action<MixedDriverEntry> validate=e=>events.Add("validate:"+e.Kind);
        Func<MixedDriverEntry,DriverCandidate> prepare=e=>{events.Add("prepare:"+e.Kind);return choices.Single(c=>c.Instance==e.Instance);};
        Func<DriverCandidate[],int> install=plan=>{Check(plan.SequenceEqual(choices),"resolved plan includes only selected devices in order");events.Add("bind-plan");return 0;};
        Check(DriverMixedBatch.Execute(entries,validate,prepare,install)==0&&events.IndexOf("validate:vendor")<events.IndexOf("prepare:local")&&
            events.IndexOf("prepare:vendor")<events.IndexOf("bind-plan"),"all external packages resolved before backup and install callback");
        events.Clear();
        Reject<IOException>(()=>DriverMixedBatch.Execute(entries,validate,e=>{if(e.Kind=="vendor")throw new IOException("Download failed");return prepare(e);},install),"failed third source aborts mixed queue");
        Check(!events.Contains("bind-plan"),"no device changes after preparation failure");
        events.Clear();
        Reject<OperationCanceledException>(()=>DriverMixedBatch.Execute(entries,validate,e=>{if(e.Kind=="wua")throw new OperationCanceledException();return prepare(e);},install),"declined WUA terms stop the whole queue");
        Check(!events.Contains("bind-plan"),"declined license leaves binding untouched");
        local.Inf="oem99.inf";
        Reject<InvalidOperationException>(()=>DriverMixedBatch.Execute(entries,validate,prepare,install),"local target cannot be silently substituted");
        local.Inf="oem11.inf";
        Check(DriverMixedBatch.Newer("NVIDIA Corporation","32.0.16.2200","NVIDIA","32.0.16.2147")&&
            !DriverMixedBatch.Newer("Realtek","99.0","Intel","1.0"),"comparable publisher aliases only");
        var selected=new UnifiedDriverOffer{Status="wua",Instance=wua.Instance,OriginalKey=entries[1].OriginalKey,WuaKey=entries[1].Ticket,BatchEligible=true};
        DriverUpdatePreparation.ValidateSelection(new[]{local},new[]{selected});
        selected.Instance=local.Instance;
        Reject<InvalidOperationException>(()=>DriverUpdatePreparation.ValidateSelection(new[]{local},new[]{selected}),"UI duplicate local/remote device rejected");
        selected.BatchEligible=false;
        Reject<InvalidOperationException>(()=>DriverUpdatePreparation.ValidateSelection(new DriverCandidate[0],new[]{selected}),"unverified remote row cannot enter queue");
    }
}
