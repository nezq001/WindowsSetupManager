using System;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Wsm
{
    internal interface ILocalEventRecord : IDisposable
    {
        string ProviderName {get;}
        string LogName {get;}
        byte? Level {get;}
        DateTime? TimeCreated {get;}
        int Id {get;}
        long? RecordId {get;}
        object[] StructuredFields();
        string FormatMessage();
    }
    internal interface ILocalEventReader : IDisposable
    {
        ILocalEventRecord Read(TimeSpan timeout,CancellationToken cancellation);
        void VerifyComplete();
    }

    internal sealed class WindowsLocalEventReader : ILocalEventReader
    {
        private readonly EventLogReader reader;
        internal WindowsLocalEventReader(string logName,string queryFilter)
        {
            var query=new EventLogQuery(logName,PathType.LogName,queryFilter){
                ReverseDirection=true,TolerateQueryErrors=false,Session=EventLogSession.GlobalSession
            };
            reader=new EventLogReader(query){BatchSize=16};
        }
        public ILocalEventRecord Read(TimeSpan timeout,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            using(cancellation.Register(CancelRead)){
                cancellation.ThrowIfCancellationRequested();
                var record=reader.ReadEvent(timeout);
                return record==null?null:new WindowsLocalEventRecord(record);
            }
        }
        private void CancelRead()
        {
            try{reader.CancelReading();}
            catch(Exception){} // Completion or disposal may have won the race.
        }
        public void VerifyComplete()
        {
            foreach(var status in reader.LogStatus)
                if(status.StatusCode!=0)throw new InvalidOperationException("Windows event log query status "+status.StatusCode.ToString(CultureInfo.InvariantCulture)+".");
        }
        public void Dispose(){reader.Dispose();}
    }
    internal sealed class WindowsLocalEventRecord : ILocalEventRecord
    {
        private readonly EventRecord record;
        internal WindowsLocalEventRecord(EventRecord record){this.record=record;}
        public string ProviderName {get{return record.ProviderName;}}
        public string LogName {get{return record.LogName;}}
        public byte? Level {get{return record.Level;}}
        public DateTime? TimeCreated {get{return record.TimeCreated;}}
        public int Id {get{return record.Id;}}
        public long? RecordId {get{return record.RecordId;}}
        public object[] StructuredFields()
        {
            var properties=record.Properties;
            return properties==null?null:properties.Take(129).Select(item=>item==null?null:item.Value).ToArray();
        }
        public string FormatMessage(){return record.FormatDescription();}
        public void Dispose(){record.Dispose();}
    }

}