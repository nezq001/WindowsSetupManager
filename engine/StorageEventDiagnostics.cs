using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum StorageEventScanStatus { Completed, RecordLimit, TimeLimit, ReadTimedOut, Cancelled, ReadFailed }

    public sealed class StorageEventDiagnostic
    {
        public string Provider { get; internal set; }
        public int? EventId { get; internal set; }
        public long? RecordId { get; internal set; }
        public DateTime TimeUtc { get; internal set; }
        public byte Level { get; internal set; }
        public string Message { get; internal set; }
        public bool MessageTruncated { get; internal set; }
    }

    public sealed class StorageEventReport
    {
        public DateTime WindowStartUtc { get; internal set; }
        public DateTime WindowEndUtc { get; internal set; }
        public StorageEventScanStatus Status { get; internal set; }
        public int Reviewed { get; internal set; }
        public int FilteredOut { get; internal set; }
        public int MetadataUnavailable { get; internal set; }
        public int MessagesUnavailable { get; internal set; }
        public int MessagesTruncated { get; internal set; }
        public StorageEventDiagnostic[] Events { get; internal set; }
        public bool IsPartial { get { return Status != StorageEventScanStatus.Completed || MetadataUnavailable != 0 || MessagesUnavailable != 0 || MessagesTruncated != 0; } }
    }

    public static class StorageEventDiagnostics
    {
        internal const int RecordLimit = 200, MessageLimit = 4096;
        private const string LogName = "System";
        private static readonly string[] Providers = { "disk", "Ntfs", "Microsoft-Windows-Ntfs", "storahci", "stornvme", "storport", "Microsoft-Windows-StorPort", "volmgr", "partmgr", "ReFS", "Microsoft-Windows-ReFS", "iaStorA", "iaStorAC", "iaStorAVC", "iaStorVD" };
        private static readonly HashSet<string> ProviderNames = new HashSet<string>(Providers, StringComparer.OrdinalIgnoreCase);
        internal static readonly string QueryFilter = "*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 2592000000] and (" +
            String.Join(" or ", Providers.Select(provider => "Provider[@Name='" + provider + "']")) + ")]]";

        public static StorageEventReport Read(CancellationToken cancellation)
        {
            var timer = Stopwatch.StartNew();
            return ReadCore(() => new WindowsLocalEventReader(LogName, QueryFilter), DateTime.UtcNow, () => timer.Elapsed,
                TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(2), RecordLimit, cancellation);
        }

        internal static StorageEventReport ReadCore(Func<ILocalEventReader> factory, DateTime utcNow, Func<TimeSpan> elapsed,
            TimeSpan budget, TimeSpan perRead, int limit, CancellationToken cancellation)
        {
            if (budget <= TimeSpan.Zero || perRead <= TimeSpan.Zero || limit < 1 || limit > RecordLimit)
                throw new ArgumentException("Invalid storage event scan bounds.");
            utcNow = utcNow.ToUniversalTime();
            var result = new StorageEventReport { WindowEndUtc = utcNow, WindowStartUtc = utcNow.AddDays(-30) };
            var events = new List<StorageEventDiagnostic>();
            try
            {
                cancellation.ThrowIfCancellationRequested();
                using (var reader = factory())
                {
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (result.Reviewed >= limit) { result.Status = StorageEventScanStatus.RecordLimit; break; }
                        var remaining = budget - elapsed();
                        if (remaining <= TimeSpan.Zero) { result.Status = StorageEventScanStatus.TimeLimit; break; }
                        using (var record = reader.Read(remaining < perRead ? remaining : perRead, cancellation))
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (record == null)
                            {
                                reader.VerifyComplete();
                                result.Status = elapsed() >= budget ? StorageEventScanStatus.TimeLimit : StorageEventScanStatus.Completed;
                                break;
                            }
                            result.Reviewed++;
                            if (elapsed() >= budget) { result.Status = StorageEventScanStatus.TimeLimit; break; }
                            var item = ReadEntry(record, result);
                            if (item == null) continue;
                            if (!cancellation.IsCancellationRequested && elapsed() < budget)
                            {
                                try
                                {
                                    string message = record.FormatMessage();
                                    if (!String.IsNullOrWhiteSpace(message))
                                    {
                                        item.MessageTruncated = message.Length > MessageLimit;
                                        item.Message = item.MessageTruncated ? message.Substring(0, MessageLimit) : message;
                                    }
                                }
                                catch (Exception) { }
                            }
                            if (item.Message == null) result.MessagesUnavailable++;
                            if (item.MessageTruncated) result.MessagesTruncated++;
                            events.Add(item);
                        }
                    }
                }
            }
            catch (TimeoutException) { result.Status = cancellation.IsCancellationRequested ? StorageEventScanStatus.Cancelled : elapsed() >= budget ? StorageEventScanStatus.TimeLimit : StorageEventScanStatus.ReadTimedOut; }
            catch (Exception) { result.Status = cancellation.IsCancellationRequested ? StorageEventScanStatus.Cancelled : elapsed() >= budget ? StorageEventScanStatus.TimeLimit : StorageEventScanStatus.ReadFailed; }
            result.Events = events.OrderByDescending(item => item.TimeUtc).ThenByDescending(item => item.RecordId).ToArray();
            return result;
        }

        private static StorageEventDiagnostic ReadEntry(ILocalEventRecord record, StorageEventReport result)
        {
            try
            {
                string provider = record.ProviderName, log = record.LogName;
                byte? level = record.Level;
                DateTime? time = record.TimeCreated;
                if (String.IsNullOrEmpty(provider) || String.IsNullOrEmpty(log) || !level.HasValue || !time.HasValue)
                { result.MetadataUnavailable++; return null; }
                DateTime utc = time.Value.ToUniversalTime();
                if (log != LogName || !ProviderNames.Contains(provider) || level < 1 || level > 3 || utc < result.WindowStartUtc || utc > result.WindowEndUtc)
                { result.FilteredOut++; return null; }
                var item = new StorageEventDiagnostic { Provider = provider, Level = level.Value, TimeUtc = utc };
                try { item.EventId = record.Id; } catch (Exception) { }
                try { item.RecordId = record.RecordId; } catch (Exception) { }
                if (!item.EventId.HasValue || !item.RecordId.HasValue) result.MetadataUnavailable++;
                return item;
            }
            catch (Exception) { result.MetadataUnavailable++; return null; }
        }

        private static string T(bool en, string ru, string english) { return en ? english : ru; }

        public static string Report(StorageEventReport result, bool en)
        {
            if (result == null) throw new ArgumentNullException("result");
            var report = new StringBuilder();
            report.AppendLine(T(en, "Локальный журнал System · критические события, ошибки, предупреждения", "Local System log · critical events, errors, warnings"));
            report.AppendLine(T(en, "Поставщики: ", "Providers: ") + String.Join(", ", Providers));
            report.AppendLine(T(en, "Период (UTC) ", "Window (UTC) ") + result.WindowStartUtc.ToString("u", CultureInfo.InvariantCulture) + " — " + result.WindowEndUtc.ToString("u", CultureInfo.InvariantCulture));
            string status;
            switch (result.Status)
            {
                case StorageEventScanStatus.Completed: status = T(en, "Завершено", "Completed"); break;
                case StorageEventScanStatus.RecordLimit: status = T(en, "Достигнут предел записей", "Record limit reached"); break;
                case StorageEventScanStatus.TimeLimit: status = T(en, "Достигнут предел времени", "Time limit reached"); break;
                case StorageEventScanStatus.ReadTimedOut: status = T(en, "Истекло время ожидания чтения", "Read timed out"); break;
                case StorageEventScanStatus.Cancelled: status = T(en, "Отменено", "Cancelled"); break;
                default: status = T(en, "Журнал недоступен либо чтение прервано ошибкой", "Log unavailable or reading failed"); break;
            }
            report.AppendLine(status + (result.IsPartial ? T(en, " · неполные данные", " · partial data") : ""));
            var events = result.Events;
            report.AppendLine(String.Format(CultureInfo.InvariantCulture, T(en, "Просмотрено {0}, событий {1}, критических {2}, ошибок {3}, предупреждений {4}.", "Reviewed {0}, events {1}, critical {2}, errors {3}, warnings {4}."), result.Reviewed, events.Length, events.Count(e => e.Level == 1), events.Count(e => e.Level == 2), events.Count(e => e.Level == 3)));
            report.AppendLine(String.Format(CultureInfo.InvariantCulture, T(en, "Отфильтровано {0}, неполные метаданные {1}, сообщения отсутствуют {2}, сокращены {3}.", "Filtered {0}, incomplete metadata {1}, messages unavailable {2}, truncated {3}."), result.FilteredOut, result.MetadataUnavailable, result.MessagesUnavailable, result.MessagesTruncated));
            report.AppendLine(T(en, "События относятся к подсистеме хранения. Для оценки состояния и определения конкретного физического диска нужны дополнительные данные.", "Events concern the storage subsystem. Assessing hardware health and identifying a physical disk require additional evidence."));
            foreach (var group in events.GroupBy(e => new { e.Provider, e.EventId }).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Provider))
                report.AppendLine(group.Key.Provider + " · ID " + (group.Key.EventId.HasValue ? group.Key.EventId.Value.ToString(CultureInfo.InvariantCulture) : "?") + " · " + group.Count());
            foreach (var item in events)
            {
                report.AppendLine();
                report.AppendLine(item.TimeUtc.ToString("u", CultureInfo.InvariantCulture) + " · " + item.Provider + " · ID " + (item.EventId.HasValue ? item.EventId.Value.ToString(CultureInfo.InvariantCulture) : "?") + " · " + (item.Level == 1 ? T(en, "Критическое", "Critical") : item.Level == 2 ? T(en, "Ошибка", "Error") : T(en, "Предупреждение", "Warning")) + " · #" + (item.RecordId.HasValue ? item.RecordId.Value.ToString(CultureInfo.InvariantCulture) : "?"));
                report.AppendLine(item.Message ?? T(en, "Сообщение недоступно", "Message unavailable"));
                if (item.MessageTruncated) report.AppendLine(T(en, "Сообщение сокращено", "Message truncated"));
            }
            return report.ToString();
        }
    }
}
