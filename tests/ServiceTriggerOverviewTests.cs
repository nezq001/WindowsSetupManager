using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Wsm;

internal static class ServiceTriggerOverviewTests
{
    private static void Check(bool result,string description)
    {
        if(!result)throw new InvalidOperationException(description);
        Console.WriteLine("PASS service triggers: "+description);
    }
    private static void Reject(Action action,string description)
    {
        try{action();}
        catch(InvalidDataException){Check(true,description);return;}
        throw new InvalidOperationException("Accepted malformed trigger fixture: "+description);
    }
    internal static void Run()
    {
        int size=512,headerSize=Marshal.SizeOf(typeof(ServiceTriggerOverview.TriggerInfo)),
            rowSize=Marshal.SizeOf(typeof(ServiceTriggerOverview.Trigger)),dataSize=Marshal.SizeOf(typeof(ServiceTriggerOverview.DataItem));
        var buffer=Marshal.AllocHGlobal(size);
        try{
            Marshal.Copy(new byte[size],0,buffer,size);
            Check(IntPtr.Size!=8||(headerSize==24&&rowSize==32&&dataSize==16),"x64 native structure layout");
            Check(ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None).Length==0,"successful zero-trigger buffer");
            var header=new ServiceTriggerOverview.TriggerInfo{Count=2,Triggers=IntPtr.Add(buffer,headerSize)};
            var subtype=new Guid("4f27f2de-14e2-430b-a549-7cd48cbc8245");
            var row=new ServiceTriggerOverview.Trigger{Type=2,Action=1,Subtype=IntPtr.Add(buffer,headerSize+rowSize*2)};
            var second=new ServiceTriggerOverview.Trigger{Type=65535,Action=42,DataCount=1,
                Data=IntPtr.Add(row.Subtype,16)};
            var data=new ServiceTriggerOverview.DataItem{Type=2,Size=16,Bytes=IntPtr.Add(second.Data,dataSize)};
            Marshal.StructureToPtr(header,buffer,false);
            Marshal.StructureToPtr(row,header.Triggers,false);
            Marshal.StructureToPtr(second,IntPtr.Add(header.Triggers,rowSize),false);
            Marshal.StructureToPtr(subtype,row.Subtype,false);
            Marshal.StructureToPtr(data,second.Data,false);
            Marshal.Copy(new byte[]{83,69,67,82,69,84,0},0,data.Bytes,7);
            var records=ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None);
            Check(records.Length==2&&records[0].Action==1&&records[0].Type==2&&records[0].Subtype==subtype&&
                records[0].DataItemCount==0&&records[1].Action==42&&records[1].Type==65535&&!records[1].Subtype.HasValue&&records[1].DataItemCount==1,
                "known and unknown numeric values and nullable GUID preserved");
            var result=new ServiceTriggerResult{ServiceName="Fixture",ObservedUtc=DateTime.UtcNow,Records=records,Status=ServiceTriggerReadStatus.Available};
            var report=ServiceTriggerOverview.Report(result,true);
            Check(report.Contains("First IP address arrival")&&report.Contains(subtype.ToString("D"))&&report.Contains("Unknown action [42]")&&
                report.Contains("Unknown type [65535]")&&report.Contains("Condition data items: 1")&&!report.Contains("SECRET"),
                "report labels known subtype, preserves unknown values and omits data");
            Check(ServiceTriggerOverview.Report(result,false).Contains("Неизвестный тип"),"Russian report");
            Reject(()=>ServiceTriggerOverview.Parse(buffer,headerSize-1,CancellationToken.None),"short header");
            Reject(()=>ServiceTriggerOverview.Parse(buffer,ServiceTriggerOverview.MaxBuffer+1,CancellationToken.None),"oversized buffer");
            header.Count=UInt32.MaxValue;Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"huge trigger count rejected before allocation");
            header.Count=2;header.Triggers=IntPtr.Add(buffer,size-1);Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"trigger array crosses buffer end");
            header.Triggers=IntPtr.Add(buffer,headerSize);header.Reserved=buffer;Marshal.StructureToPtr(header,buffer,false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"reserved pointer must be null");
            header.Reserved=IntPtr.Zero;Marshal.StructureToPtr(header,buffer,false);
            var validRow=row;row.Subtype=IntPtr.Add(buffer,-1);Marshal.StructureToPtr(row,header.Triggers,false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"subtype before buffer rejected");
            row.Subtype=IntPtr.Add(buffer,size-15);Marshal.StructureToPtr(row,header.Triggers,false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"truncated subtype rejected");
            Marshal.StructureToPtr(validRow,header.Triggers,false);
            var validSecond=second;second.DataCount=UInt32.MaxValue;Marshal.StructureToPtr(second,IntPtr.Add(header.Triggers,rowSize),false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"huge data array rejected");
            second=validSecond;second.Data=IntPtr.Zero;Marshal.StructureToPtr(second,IntPtr.Add(header.Triggers,rowSize),false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"nonzero data count with null array rejected");
            Marshal.StructureToPtr(validSecond,IntPtr.Add(header.Triggers,rowSize),false);
            var repeated=validSecond;repeated.DataCount=(uint)((size-(validSecond.Data.ToInt64()-buffer.ToInt64()))/dataSize);
            Marshal.StructureToPtr(repeated,header.Triggers,false);
            Marshal.StructureToPtr(repeated,IntPtr.Add(header.Triggers,rowSize),false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"aggregate data metadata budget rejects overlapping oversized arrays");
            Marshal.StructureToPtr(validRow,header.Triggers,false);
            Marshal.StructureToPtr(validSecond,IntPtr.Add(header.Triggers,rowSize),false);
            data.Size=UInt32.MaxValue;Marshal.StructureToPtr(data,validSecond.Data,false);
            Reject(()=>ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None),"payload extent rejected without payload read");
            data.Size=0;data.Bytes=IntPtr.Zero;Marshal.StructureToPtr(data,validSecond.Data,false);
            Check(ServiceTriggerOverview.Parse(buffer,size,CancellationToken.None).Length==2,"empty data payload does not need pointer");
            using(var cancellation=new CancellationTokenSource()){
                cancellation.Cancel();
                try{ServiceTriggerOverview.Parse(buffer,size,cancellation.Token);throw new InvalidOperationException("Cancellation ignored");}
                catch(OperationCanceledException){Check(true,"parser honors prior cancellation");}
                // No Win32 call is reached for a pre-cancelled native read.
                result=ServiceTriggerOverview.Read("EventLog",cancellation.Token);
                Check(result.Status==ServiceTriggerReadStatus.Cancelled&&result.Records.Length==0,"cancelled native entry avoids querying SCM");
            }
            result.Status=ServiceTriggerReadStatus.Unavailable;result.Detail="fixture failure";
            Check(ServiceTriggerOverview.Report(result,true).Contains("configuration unavailable")&&
                !ServiceTriggerOverview.Report(result,true).Contains("Windows returned no configured triggers"),"unavailable distinct from empty success");
        }finally{Marshal.FreeHGlobal(buffer);}
    }
}
