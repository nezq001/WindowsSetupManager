using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class StorageEventTests
{
    private static readonly DateTime Now = new DateTime(2026, 4, 20, 12, 0, 0, DateTimeKind.Utc);
    private sealed class Entry : ILocalEventRecord
    {
        internal string Provider = "disk", Log = "System", Message = "fixture event";
        internal DateTime? Time = Now.AddHours(-1);
        internal byte? Severity = 2;
        internal int Number = 153, Calls;
        internal bool FailMessage, FailProvider, FailId, Disposed;
        internal long? Sequence = 1;
        internal Action BeforeFormat;
        public string ProviderName { get { if (FailProvider) throw new IOException(); return Provider; } }
        public string LogName { get { return Log; } }
        public DateTime? TimeCreated { get { return Time; } }
        public byte? Level { get { return Severity; } }
        public int Id { get { if (FailId) throw new IOException(); return Number; } }
        public long? RecordId { get { return Sequence; } }
        public object[] StructuredFields() { throw new InvalidOperationException("Storage event attribution must not guess from fields."); }
        public string FormatMessage() { Calls++; if (BeforeFormat != null) BeforeFormat(); if (FailMessage) throw new IOException(); return Message; }
        public void Dispose() { Disposed = true; }
    }

    private sealed class Reader : ILocalEventReader
    {
        private readonly Queue<Entry> entries;
        internal bool Disposed, FailedCompletion;
        internal int Calls, CompletionCalls;
        internal Action BeforeRead;
        internal readonly List<TimeSpan> Timeouts = new List<TimeSpan>();
        internal Reader(params Entry[] entries) { this.entries = new Queue<Entry>(entries); }
        public ILocalEventRecord Read(TimeSpan timeout, CancellationToken cancellation)
        { Calls++; Timeouts.Add(timeout); if (BeforeRead != null) BeforeRead(); return entries.Count == 0 ? null : entries.Dequeue(); }
        public void VerifyComplete() { CompletionCalls++; if (FailedCompletion) throw new IOException(); }
        public void Dispose() { Disposed = true; }
    }

    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
        Console.WriteLine("PASS storage event diagnostics: " + label);
    }

    private static StorageEventReport Read(Reader reader, int limit = 200)
    {
        return StorageEventDiagnostics.ReadCore(() => reader, Now, () => TimeSpan.Zero,
            TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2), limit, CancellationToken.None);
    }

    internal static void Run()
    {
        var query = StorageEventDiagnostics.QueryFilter;
        Check(query.Contains("Provider[@Name='disk']") && query.Contains("Provider[@Name='stornvme']") &&
            query.Contains("Provider[@Name='Microsoft-Windows-Ntfs']") && query.Contains("2592000000") && query.Contains("Level=1 or Level=2 or Level=3"), "fixed storage provider, severity and thirty-day query");
        Entry disk = new Entry { Sequence = 40 }, warning = new Entry { Provider = "storahci", Severity = 3, Time = Now.AddMinutes(-1), Number = 129 },
            ntfs = new Entry { Provider = "Microsoft-Windows-Ntfs", Severity = 1, Time = Now.AddDays(-30), Number = 55 },
            wrongProvider = new Entry { Provider = "disk_fake", Message = "disk" }, wrongLog = new Entry { Log = "Application" },
            info = new Entry { Severity = 4 }, old = new Entry { Time = Now.AddDays(-30).AddTicks(-1) }, future = new Entry { Time = Now.AddTicks(1) },
            missingLevel = new Entry { Severity = null }, missingTime = new Entry { Time = null }, badProvider = new Entry { FailProvider = true };
        var reader = new Reader(disk, warning, ntfs, wrongProvider, wrongLog, info, old, future, missingLevel, missingTime, badProvider);
        var result = Read(reader);
        Check(result.Status == StorageEventScanStatus.Completed && result.Reviewed == 11 && result.Events.Length == 3 && result.FilteredOut == 5 && result.MetadataUnavailable == 3 && result.IsPartial,
            "exact provider, System log, bounded severity and inclusive time checks");
        Check(result.Events.Select(e => e.EventId).SequenceEqual(new int?[] { 129, 153, 55 }) && result.Events.Select(e => e.Level).SequenceEqual(new byte[] { 3, 2, 1 }), "newest-first results with original severity and event IDs");
        Check(reader.Disposed && reader.CompletionCalls == 1 && new[] { disk, warning, ntfs, wrongProvider, wrongLog, info, old, future, missingLevel, missingTime, badProvider }.All(e => e.Disposed), "reader and every event disposed");
        Check(disk.Calls == 1 && warning.Calls == 1 && ntfs.Calls == 1 && new[] { wrongProvider, wrongLog, info, old, future, missingLevel, missingTime, badProvider }.All(e => e.Calls == 0), "message formatted only for validated events");
        Check(reader.Timeouts.All(t => t == TimeSpan.FromSeconds(2)), "bounded native event read timeout");

        var unavailable = Read(new Reader(new Entry { FailMessage = true, FailId = true, Sequence = null }, new Entry { Message = new string('x', 5000) }));
        Check(unavailable.Events.Length == 2 && unavailable.MessagesUnavailable == 1 && unavailable.MessagesTruncated == 1 && unavailable.MetadataUnavailable == 1 && unavailable.IsPartial,
            "metadata and formatting failures retain event evidence and mark partial status");
        Check(unavailable.Events.Any(e => e.Message != null && e.Message.Length == 4096 && e.MessageTruncated), "formatted description is bounded");
        var empty = Read(new Reader());
        Check(empty.Events.Length == 0 && !empty.IsPartial && StorageEventDiagnostics.Report(empty, true).Contains("Assessing hardware health") && StorageEventDiagnostics.Report(empty, false).Contains("Для оценки состояния"), "empty complete report identifies additional hardware evidence required");
        var text = StorageEventDiagnostics.Report(result, true);
        Check(text.Contains("critical 1, errors 1, warnings 1") && text.Contains("storahci · ID 129 · 1") && !text.Contains("disk_fake"), "bilingual report includes summary and provider-event counts");
        Check(StorageEventDiagnostics.Report(result, false).Contains("критических 1, ошибок 1, предупреждений 1"), "Russian report has severity summary");

        var capped = new Reader(new Entry(), new Entry(), new Entry());
        var cap = Read(capped, 2);
        Check(cap.Status == StorageEventScanStatus.RecordLimit && cap.Events.Length == 2 && capped.Calls == 2 && capped.CompletionCalls == 0 && cap.IsPartial, "explicit record limit does not perform an additional native read");
        var failed = Read(new Reader { FailedCompletion = true });
        Check(failed.Status == StorageEventScanStatus.ReadFailed && failed.IsPartial, "query status failure is not reported as complete");
        var timeout = new Reader { BeforeRead = () => { throw new TimeoutException(); } };
        Check(Read(timeout).Status == StorageEventScanStatus.ReadTimedOut && timeout.Disposed, "native timeout distinguished and reader disposed");
        var rejected = new Reader { BeforeRead = () => { throw new UnauthorizedAccessException(); } };
        Check(Read(rejected).Status == StorageEventScanStatus.ReadFailed && rejected.Disposed, "event-log access denied is partial");
        int factoryCalls = 0;
        var cancelled = StorageEventDiagnostics.ReadCore(() => { factoryCalls++; return new Reader(); }, Now, () => TimeSpan.Zero,
            TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2), 10, new CancellationToken(true));
        Check(cancelled.Status == StorageEventScanStatus.Cancelled && factoryCalls == 0, "pre-cancelled scan never opens Windows journal");
        using (var cts = new CancellationTokenSource())
        {
            var entry = new Entry { BeforeFormat = () => cts.Cancel() };
            var during = new Reader(entry, new Entry());
            var partial = StorageEventDiagnostics.ReadCore(() => during, Now, () => TimeSpan.Zero, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2), 10, cts.Token);
            Check(partial.Status == StorageEventScanStatus.Cancelled && partial.Events.Length == 1 && during.Calls == 1 && entry.Disposed, "cancellation stops before another event read");
        }
        TimeSpan elapsed = TimeSpan.FromSeconds(14);
        var spent = new Reader(new Entry()) { BeforeRead = () => elapsed = TimeSpan.FromSeconds(15) };
        var exhausted = StorageEventDiagnostics.ReadCore(() => spent, Now, () => elapsed, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2), 10, CancellationToken.None);
        Check(exhausted.Status == StorageEventScanStatus.TimeLimit && exhausted.Reviewed == 1 && exhausted.Events.Length == 0 && spent.Timeouts.Single() == TimeSpan.FromSeconds(1), "remaining time bounds native read and avoids processing past budget");
    }
}
