using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class ServiceEventDiagnosticsTests
{
    private const string Name="FixtureService", Display="Fixture Service";
    private static readonly DateTime Now=new DateTime(2026,1,12,12,0,0,DateTimeKind.Utc);

    private sealed class Record : IServiceEventRecord
    {
        internal string Provider=ServiceEventDiagnostics.ProviderName,Log=ServiceEventDiagnostics.LogName;
        internal byte? Severity=2;
        internal DateTime? Time=Now.AddHours(-1);
        internal object[] Fields=new object[0];
        internal string Description="fixture event message";
        internal long? Sequence=42;
        internal bool FailFields,FailMessage,FailMetadata,FailProvider,Disposed;
        internal int FormatCalls;
        internal Action BeforeFormat;
        public string ProviderName {get{if(FailProvider)throw new IOException("fixture provider metadata failed");return Provider;}}
        public string LogName {get{return Log;}}
        public byte? Level {get{return Severity;}}
        public DateTime? TimeCreated {get{return Time;}}
        public int Id {get{if(FailMetadata)throw new IOException("fixture event id unavailable");return 7000;}}
        public long? RecordId {get{return Sequence;}}
        public object[] StructuredFields(){if(FailFields)throw new IOException("fixture structured fields unavailable");return Fields;}
        public string FormatMessage()
        {
            FormatCalls++;
            if(BeforeFormat!=null)BeforeFormat();
            if(FailMessage)throw new IOException("fixture event message unavailable");
            return Description;
        }
        public void Dispose(){Disposed=true;}
    }
    private sealed class Reader : IServiceEventReader
    {
        private readonly Queue<Record> records;
        internal int Reads,VerifyCalls;
        internal bool Disposed,FailComplete;
        internal Action<int,TimeSpan> BeforeRead;
        internal readonly List<TimeSpan> Timeouts=new List<TimeSpan>();
        internal Reader(params Record[] entries){records=new Queue<Record>(entries);}
        public IServiceEventRecord Read(TimeSpan timeout,CancellationToken cancellation)
        {
            Reads++;Timeouts.Add(timeout);
            if(BeforeRead!=null)BeforeRead(Reads,timeout);
            return records.Count==0?null:records.Dequeue();
        }
        public void VerifyComplete(){VerifyCalls++;if(FailComplete)throw new IOException("fixture query completion unavailable");}
        public void Dispose(){Disposed=true;}
    }
    private sealed class NonString
    {
        public override string ToString(){return Name;}
    }

    private static void Check(bool value,string label)
    {
        if(!value)throw new InvalidOperationException(label);
        Console.WriteLine("PASS service event diagnostics: "+label);
    }
    private static ServiceEventName Service(string name,string display){return new ServiceEventName{Name=name,DisplayName=display};}
    private static ServiceEventName[] Names(){return new[]{Service(Name,Display),Service("OtherService","Other display")};}
    private static Record Event(params object[] values){return new Record{Fields=values};}
    private static ServiceEventDiagnosticsResult Read(Reader reader,ServiceEventName[] names=null,ServiceEventLimits limits=null)
    {
        return ServiceEventDiagnostics.ReadCore(Name,token=>names??Names(),()=>reader,Now,()=>TimeSpan.Zero,
            limits??new ServiceEventLimits(),CancellationToken.None);
    }

    internal static void Run()
    {
        Check(ServiceEventDiagnostics.QueryFilter.Contains("Provider[@Name='Service Control Manager']")&&
            ServiceEventDiagnostics.QueryFilter.Contains("Level=2 or Level=3")&&
            ServiceEventDiagnostics.QueryFilter.Contains("604800000")&&
            !ServiceEventDiagnostics.QueryFilter.Contains(Name),
            "fixed SCM provider, error/warning and seven-day XPath filters");

        var canonical=Event("fixtureservice");canonical.Time=Now.AddHours(-3);canonical.Sequence=1;
        var display=Event(Display);display.Time=Now.AddHours(-1);display.Sequence=2;display.Severity=3;
        var both=Event(Display,Name);both.Time=Now.AddHours(-2);both.Sequence=3;
        var substring=Event(Name+"_suffix");substring.Description="UNMATCHED_FIXTURE_MESSAGE "+Name;
        var whitespace=Event(" "+Name);
        var nonString=Event(new NonString(),new string[]{Name},42,null);
        var wrongProvider=Event(Name);wrongProvider.Provider="Other Provider";
        var wrongLog=Event(Name);wrongLog.Log="Application";
        var critical=Event(Name);critical.Severity=1;
        var information=Event(Name);information.Severity=4;
        var old=Event(Name);old.Time=Now.AddDays(-7).AddTicks(-1);
        var future=Event(Name);future.Time=Now.AddTicks(1);
        var edge=Event(Name);edge.Time=Now.AddDays(-7);edge.Sequence=4;
        var reader=new Reader(canonical,display,both,substring,whitespace,nonString,wrongProvider,wrongLog,critical,information,old,future,edge);
        var result=Read(reader);
        Check(result.Status==ServiceEventScanStatus.Completed&&result.DisplayStatus==ServiceEventDisplayStatus.Unique&&
            result.Reviewed==13&&result.Matches.Length==4&&result.FilteredOut==6&&result.NoStructuredStringFields==1,
            "strict prefix-free structured strings and local provider, log, severity and time filtering");
        Check(result.Matches[0].RecordId==2&&result.Matches[1].RecordId==3&&result.Matches[2].RecordId==1&&
            result.Matches[3].RecordId==4,"matched results sorted reverse chronologically including cutoff boundary");
        Check(result.Matches[0].MatchKind==ServiceEventMatchKind.DisplayName&&
            result.Matches[1].MatchKind==ServiceEventMatchKind.CanonicalName&&result.Matches[2].MatchKind==ServiceEventMatchKind.CanonicalName,
            "canonical evidence preferred when both names occur");
        Check(substring.FormatCalls==0&&whitespace.FormatCalls==0&&nonString.FormatCalls==0&&wrongProvider.FormatCalls==0&&
            wrongLog.FormatCalls==0&&critical.FormatCalls==0&&information.FormatCalls==0&&old.FormatCalls==0&&future.FormatCalls==0,
            "unmatched event messages and non-string values never used to infer a service mention");
        Check(reader.Disposed&&reader.VerifyCalls==1&&new[]{canonical,display,both,substring,whitespace,nonString,wrongProvider,
            wrongLog,critical,information,old,future,edge}.All(record=>record.Disposed),"records and reader disposed after normal exhaustion");
        string report=ServiceEventDiagnostics.Report(result,true);
        Check(report.Contains("fixture event message")&&report.Contains("structured event field")&&
            report.Contains("does not establish the cause")&&!report.Contains("UNMATCHED_FIXTURE_MESSAGE"),
            "local report retains matched message and evidence-only interpretation");

        var duplicateDisplay=Event("Shared display");
        var exactName=Event(Name);
        result=Read(new Reader(duplicateDisplay,exactName),new[]{Service(Name,"Shared display"),Service("Other","Shared display")});
        Check(result.DisplayStatus==ServiceEventDisplayStatus.Ambiguous&&result.Matches.Length==1&&result.IsPartial&&
            result.Matches[0].MatchKind==ServiceEventMatchKind.CanonicalName&&duplicateDisplay.FormatCalls==0,
            "duplicate display name suppresses display association but retains canonical mention");
        var displayAsOtherName=Event("Other");
        result=Read(new Reader(displayAsOtherName,Event(Name)),new[]{Service(Name,"Other"),Service("Other","Other display")});
        Check(result.DisplayStatus==ServiceEventDisplayStatus.Ambiguous&&result.Matches.Length==1&&displayAsOtherName.FormatCalls==0,
            "display name colliding with another canonical service name is suppressed");
        result=Read(new Reader(Event(Name)),new[]{Service(Name,Display),Service("Other",Name)});
        Check(result.CanonicalNameAlsoDisplayName&&result.IsPartial&&result.Matches.Length==1,
            "canonical mention with another service display collision is explicitly qualified");
        result=Read(new Reader(Event(Name),Event(Display)),new[]{Service(Name,Name)});
        Check(result.DisplayStatus==ServiceEventDisplayStatus.CanonicalOnly&&result.Matches.Length==1,
            "matching identical display and canonical name requires no additional alias");
        result=Read(new Reader(Event(Name),Event(Display)),new[]{Service("Other","Other display")});
        Check(result.DisplayStatus==ServiceEventDisplayStatus.Missing&&result.Matches.Length==1&&result.IsPartial,
            "missing selected service permits historical canonical mentions only");
        result=Read(new Reader(Event(Name),Event(Display)),new[]{Service(Name,Display),Service("Other",null)});
        Check(result.DisplayStatus==ServiceEventDisplayStatus.Unavailable&&result.Matches.Length==1,
            "incomplete display-name inventory suppresses unverified display association");
        result=ServiceEventDiagnostics.ReadCore(Name,token=>{throw new UnauthorizedAccessException("fixture name lookup failure");},
            ()=>new Reader(Event(Name),Event(Display)),Now,()=>TimeSpan.Zero,new ServiceEventLimits(),CancellationToken.None);
        Check(result.DisplayStatus==ServiceEventDisplayStatus.Unavailable&&result.IdentityError!=null&&result.Matches.Length==1&&
            result.Status==ServiceEventScanStatus.Completed,"identity lookup failure still permits exact canonical scan");

        var unavailableProvider=Event(Name);unavailableProvider.FailProvider=true;
        var unavailableLevel=Event(Name);unavailableLevel.Severity=null;
        var unavailableTime=Event(Name);unavailableTime.Time=null;
        var unavailableProperties=Event(Name);unavailableProperties.FailFields=true;
        var nullFields=Event(Name);nullFields.Fields=null;
        var capped=Event("unrelated","unrelated",Name);
        var missingMessage=Event(Name);missingMessage.FailMessage=true;missingMessage.FailMetadata=true;missingMessage.Sequence=null;
        var longMessage=Event(Name);longMessage.Description=new string('a',50);
        var blankMessage=Event(Name);blankMessage.Description="   ";
        result=Read(new Reader(unavailableProvider,unavailableLevel,unavailableTime,unavailableProperties,nullFields,capped,
            missingMessage,longMessage,blankMessage),limits:new ServiceEventLimits{PropertyLimit=2,MessageLimit=8});
        Check(result.UnavailableFields==6&&result.Matches.Length==3&&result.MetadataUnavailable==1&&result.MessagesUnavailable==2&&
            result.MessagesTruncated==1&&result.IsPartial,
            "unavailable, capped, missing metadata and missing/truncated message evidence remains visible");
        Check(result.Matches.Single(item=>item.MessageTruncated).Message.Length==8&&capped.FormatCalls==0&&
            unavailableProperties.FormatCalls==0,"message size and property match limits preserve exact semantics");
        report=ServiceEventDiagnostics.Report(result,true);
        Check(report.Contains("Records with unavailable or capped fields: 6")&&report.Contains("Event message unavailable")&&
            report.Contains("Message truncated at output limit"),"local report displays field and message gaps");

        var untouched=Event(Name);
        reader=new Reader(Event("unrelated"),Event("unrelated"),untouched);
        result=Read(reader,limits:new ServiceEventLimits{ReviewLimit=2});
        Check(result.Status==ServiceEventScanStatus.ReviewLimit&&result.Reviewed==2&&reader.Reads==2&&
            result.Matches.Length==0&&untouched.FormatCalls==0,"record review cap prevents extra read");
        untouched=Event(Name);
        reader=new Reader(Event(Name),untouched);
        result=Read(reader,limits:new ServiceEventLimits{MatchLimit=1});
        Check(result.Status==ServiceEventScanStatus.MatchLimit&&result.Matches.Length==1&&reader.Reads==1&&untouched.FormatCalls==0,
            "match cap avoids formatting additional events");

        TimeSpan elapsed=TimeSpan.Zero;
        reader=new Reader(Event(Name),Event(Name),Event(Name));
        reader.BeforeRead=(count,timeout)=>elapsed+=TimeSpan.FromSeconds(count==1?1:5);
        result=ServiceEventDiagnostics.ReadCore(Name,token=>Names(),()=>reader,Now,()=>elapsed,
            new ServiceEventLimits{Budget=TimeSpan.FromSeconds(5),PerRead=TimeSpan.FromSeconds(2)},CancellationToken.None);
        Check(result.Status==ServiceEventScanStatus.TimeLimit&&result.Matches.Length==1&&reader.Reads==2&&
            reader.Timeouts.All(timeout=>timeout<=TimeSpan.FromSeconds(2)),"overall budget retains partial results and per-read timeout");
        elapsed=TimeSpan.FromSeconds(14);
        reader=new Reader();
        result=ServiceEventDiagnostics.ReadCore(Name,token=>Names(),()=>reader,Now,()=>elapsed,new ServiceEventLimits(),CancellationToken.None);
        Check(result.Status==ServiceEventScanStatus.Completed&&reader.Timeouts.Single()==TimeSpan.FromSeconds(1),
            "remaining overall budget restricts the next read timeout");
        int opened=0;
        elapsed=TimeSpan.Zero;
        result=ServiceEventDiagnostics.ReadCore(Name,token=>{elapsed=TimeSpan.FromSeconds(16);return Names();},
            ()=>{opened++;return new Reader();},Now,()=>elapsed,new ServiceEventLimits(),CancellationToken.None);
        Check(result.Status==ServiceEventScanStatus.TimeLimit&&opened==0,"budget exhausted during identity lookup prevents event query");

        reader=new Reader(Event(Name));
        reader.BeforeRead=(count,timeout)=>{if(count==2)throw new IOException("fixture event provider failure");};
        result=Read(reader);
        Check(result.Status==ServiceEventScanStatus.ReadFailed&&result.Matches.Length==1&&result.Error!=null&&reader.Disposed,
            "provider read failure retains matching records and disposes reader");
        reader=new Reader();reader.BeforeRead=(count,timeout)=>{throw new System.TimeoutException("fixture read timeout");};
        result=Read(reader);
        Check(result.Status==ServiceEventScanStatus.ReadTimedOut&&result.Matches.Length==0&&result.Error!=null,"per-read timeout visible");
        reader=new Reader(Event(Name)){FailComplete=true};
        result=Read(reader);
        Check(result.Status==ServiceEventScanStatus.ReadFailed&&result.Matches.Length==1,"query completion failure is not an empty-success result");
        result=ServiceEventDiagnostics.ReadCore(Name,token=>Names(),()=>{throw new UnauthorizedAccessException("fixture access denied");},
            Now,()=>TimeSpan.Zero,new ServiceEventLimits(),CancellationToken.None);
        Check(result.Status==ServiceEventScanStatus.ReadFailed&&result.Reviewed==0&&result.Error!=null,"provider open/access failure visible");

        int lookups=0;opened=0;
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();
            result=ServiceEventDiagnostics.ReadCore(Name,token=>{lookups++;return Names();},
                ()=>{opened++;return new Reader();},Now,()=>TimeSpan.Zero,new ServiceEventLimits(),cancellation.Token);
            Check(result.Status==ServiceEventScanStatus.Cancelled&&lookups==0&&opened==0,"pre-cancellation performs no identity or log reads");
        }
        using(var cancellation=new CancellationTokenSource()){
            result=ServiceEventDiagnostics.ReadCore(Name,token=>{cancellation.Cancel();return Names();},
                ()=>{opened++;return new Reader();},Now,()=>TimeSpan.Zero,new ServiceEventLimits(),cancellation.Token);
            Check(result.Status==ServiceEventScanStatus.Cancelled&&opened==0,"cancellation during identity lookup prevents log query");
        }
        using(var cancellation=new CancellationTokenSource()){
            var unprocessed=Event(Name);
            reader=new Reader(Event(Name),unprocessed,Event(Name));
            reader.BeforeRead=(count,timeout)=>{if(count==2)cancellation.Cancel();};
            result=ServiceEventDiagnostics.ReadCore(Name,token=>Names(),()=>reader,Now,()=>TimeSpan.Zero,
                new ServiceEventLimits(),cancellation.Token);
            Check(result.Status==ServiceEventScanStatus.Cancelled&&result.Matches.Length==1&&reader.Reads==2&&
                unprocessed.Disposed&&unprocessed.FormatCalls==0&&reader.Disposed,"cancellation returns partial records and releases readers");
        }
        using(var cancellation=new CancellationTokenSource()){
            reader=new Reader(new Record{Fields=new object[]{Name},BeforeFormat=()=>cancellation.Cancel()},Event(Name));
            result=ServiceEventDiagnostics.ReadCore(Name,token=>Names(),()=>reader,Now,()=>TimeSpan.Zero,
                new ServiceEventLimits(),cancellation.Token);
            Check(result.Status==ServiceEventScanStatus.Cancelled&&result.Matches.Length==1&&reader.Reads==1,
                "message formatting cancellation stops subsequent event reads");
        }

        const string unusual="Service' or Level=1";
        result=ServiceEventDiagnostics.ReadCore(unusual,token=>new[]{Service(unusual,unusual)},()=>new Reader(Event(unusual)),
            Now,()=>TimeSpan.Zero,new ServiceEventLimits(),CancellationToken.None);
        Check(result.Matches.Length==1&&!ServiceEventDiagnostics.QueryFilter.Contains(unusual),
            "selected name with query punctuation is compared only as a full string");
    }
}
