using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum StorageReliabilityState
    {
        NotRead, Available, NotReported, Ambiguous, IdentityMismatch, ProviderFailure, TimedOut, Cancelled
    }

    public sealed class StorageReliabilityCounters
    {
        public byte? TemperatureCelsius { get; internal set; }
        public byte? TemperatureMaxCelsius { get; internal set; }
        public byte? WearPercent { get; internal set; }
        public ushort? PowerOnHours { get; internal set; }
        public ulong? ReadErrorsTotal { get; internal set; }
        public ulong? ReadErrorsUncorrected { get; internal set; }
        public ulong? WriteErrorsTotal { get; internal set; }
        public ulong? WriteErrorsUncorrected { get; internal set; }
    }

    public sealed class StorageHealthDisk
    {
        public string FriendlyName { get; internal set; }
        public ulong? SizeBytes { get; internal set; }
        public ushort? BusType { get; internal set; }
        public ushort? MediaType { get; internal set; }
        public ushort? HealthStatus { get; internal set; }
        public ushort[] OperationalStatus { get; internal set; }
        public StorageReliabilityState ReliabilityState { get; internal set; }
        public StorageReliabilityCounters Reliability { get; internal set; }
    }

    public sealed class StorageHealthSnapshot
    {
        public StorageHealthSnapshot() { Disks = new StorageHealthDisk[0]; }
        public DateTime CapturedUtc { get; internal set; }
        public StorageHealthDisk[] Disks { get; internal set; }
        public bool IsPartial { get; internal set; }
        public bool IsLimited { get; internal set; }
        public bool IsCancelled { get; internal set; }
        public string InventoryError { get; internal set; }
    }

    // The provider instance path and DeviceId are private inputs to association
    // matching. Neither appears in the returned snapshot or diagnostic messages.
    internal sealed class StorageHealthRawDisk : IDisposable
    {
        internal IDictionary<string, object> Values;
        internal Func<TimeSpan, IEnumerable<IDictionary<string, object>>> Related;
        internal Action Release;

        public void Dispose()
        {
            var release = Release;
            Release = null;
            if (release != null) release();
        }
    }

    public static class StorageHealthInventory
    {
        internal const int MaxDisks = 64;
        private const int MaxStatuses = 64, MaxNameLength = 256, MaxDeviceIdLength = 512;
        private const string StorageNamespace = @"root\Microsoft\Windows\Storage";
        private const string PhysicalDiskClass = "MSFT_PhysicalDisk";
        private const string ReliabilityClass = "MSFT_StorageReliabilityCounter";
        private const string ReliabilityAssociation = "MSFT_PhysicalDiskToStorageReliabilityCounter";
        private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(25);
        private static readonly object InvalidValue = new object();
        private static readonly string[] DiskFields = {
            "DeviceId", "FriendlyName", "Size", "BusType", "MediaType", "HealthStatus", "OperationalStatus"
        };
        private static readonly string[] CounterFields = {
            "DeviceId", "Temperature", "TemperatureMax", "Wear", "PowerOnHours",
            "ReadErrorsTotal", "ReadErrorsUncorrected", "WriteErrorsTotal", "WriteErrorsUncorrected"
        };

        public static StorageHealthSnapshot Read(CancellationToken cancel)
        { return ReadCore(EnumeratePhysicalDisks, cancel, ReadBudget); }

        internal static StorageHealthSnapshot ReadCore(Func<TimeSpan, IEnumerable<StorageHealthRawDisk>> provider,
            CancellationToken cancel, TimeSpan budget)
        {
            if (provider == null) throw new ArgumentNullException("provider");
            var snapshot = new StorageHealthSnapshot { CapturedUtc = DateTime.UtcNow, Disks = new StorageHealthDisk[0] };
            var raw = new List<StorageHealthRawDisk>();
            var disks = new List<StorageHealthDisk>();
            var elapsed = Stopwatch.StartNew();
            try
            {
                try
                {
                    using (var enumerator = provider(BoundedTimeout(elapsed, budget, cancel)).GetEnumerator())
                    {
                        while (true)
                        {
                            BoundedTimeout(elapsed, budget, cancel);
                            if (!enumerator.MoveNext()) break;
                            var row = enumerator.Current;
                            if (cancel.IsCancellationRequested || elapsed.Elapsed >= budget)
                            {
                                if (row != null) row.Dispose();
                                BoundedTimeout(elapsed, budget, cancel);
                            }
                            if (raw.Count >= MaxDisks)
                            {
                                if (row != null) row.Dispose();
                                snapshot.IsLimited = true;
                                snapshot.IsPartial = true;
                                break;
                            }
                            if (row == null)
                            {
                                snapshot.IsPartial = true;
                                snapshot.InventoryError = "ProviderFailure";
                                break;
                            }
                            raw.Add(row);
                            disks.Add(ParseDisk(row.Values, snapshot));
                        }
                    }
                    BoundedTimeout(elapsed, budget, cancel);
                }
                catch (OperationCanceledException) { MarkCancelled(snapshot); }
                catch (Exception e)
                {
                    snapshot.IsPartial = true;
                    snapshot.InventoryError = InventoryFailure(e);
                }

                // DeviceId is documented as a unique physical-disk identifier.
                // If the observed inventory violates that contract, refuse all
                // associated counters for the duplicate identities.
                var ids = raw.Select(row => DeviceId(row.Values)).ToArray();
                var duplicates = new HashSet<string>(ids.Where(id => id != null).GroupBy(id => id, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.Ordinal);
                if (snapshot.InventoryError == null && !snapshot.IsCancelled)
                {
                    for (int i = 0; i < disks.Count; i++)
                    {
                        if (cancel.IsCancellationRequested)
                        {
                            MarkCancelled(snapshot);
                            break;
                        }
                        if (elapsed.Elapsed >= budget)
                        {
                            snapshot.InventoryError = "TimedOut";
                            snapshot.IsPartial = true;
                            break;
                        }
                        if (ids[i] == null)
                        {
                            disks[i].ReliabilityState = StorageReliabilityState.IdentityMismatch;
                            snapshot.IsPartial = true;
                            continue;
                        }
                        if (duplicates.Contains(ids[i]))
                        {
                            disks[i].ReliabilityState = StorageReliabilityState.Ambiguous;
                            snapshot.IsPartial = true;
                            continue;
                        }
                        ReadCounters(raw[i], ids[i], disks[i], snapshot, elapsed, budget, cancel);
                        if (snapshot.IsCancelled) break;
                    }
                }
                if (cancel.IsCancellationRequested) MarkCancelled(snapshot);
                if (snapshot.IsCancelled)
                    foreach (var disk in disks.Where(d => d.ReliabilityState == StorageReliabilityState.NotRead))
                        disk.ReliabilityState = StorageReliabilityState.Cancelled;
                snapshot.Disks = disks.ToArray();
                return snapshot;
            }
            finally
            {
                foreach (var row in raw)
                {
                    try { row.Dispose(); }
                    catch (Exception)
                    {
                        // Disposal must not expose a provider path or hide the
                        // already collected data.
                        snapshot.IsPartial = true;
                        if (snapshot.InventoryError == null) snapshot.InventoryError = "ProviderFailure";
                    }
                }
            }
        }

        private static StorageHealthDisk ParseDisk(IDictionary<string, object> values, StorageHealthSnapshot snapshot)
        {
            var id = DeviceId(values);
            string name = Value<string>(values, "FriendlyName", snapshot);
            if (name != null && String.Equals(name, id, StringComparison.Ordinal)) name = null;
            if (name != null)
            {
                if (name.Length > MaxNameLength) snapshot.IsPartial = true;
                var clean = new StringBuilder();
                foreach (char c in name.Take(MaxNameLength))
                    clean.Append(Char.IsControl(c) ? ' ' : c);
                name = clean.ToString().Trim();
                if (name.Length == 0) name = null;
            }
            ushort[] statuses = Value<ushort[]>(values, "OperationalStatus", snapshot);
            if (statuses != null && statuses.Length > MaxStatuses)
            {
                statuses = statuses.Take(MaxStatuses).ToArray();
                snapshot.IsPartial = true;
            }
            return new StorageHealthDisk { FriendlyName = name,
                SizeBytes = Number<ulong>(values, "Size", snapshot),
                BusType = Number<ushort>(values, "BusType", snapshot),
                MediaType = Number<ushort>(values, "MediaType", snapshot),
                HealthStatus = Number<ushort>(values, "HealthStatus", snapshot),
                OperationalStatus = statuses == null ? null : (ushort[])statuses.Clone() };
        }

        private static void ReadCounters(StorageHealthRawDisk raw, string id, StorageHealthDisk disk, StorageHealthSnapshot snapshot,
            Stopwatch elapsed, TimeSpan budget, CancellationToken cancel)
        {
            try
            {
                if (raw.Related == null) throw new InvalidOperationException();
                using (var enumerator = raw.Related(BoundedTimeout(elapsed, budget, cancel)).GetEnumerator())
                {
                    BoundedTimeout(elapsed, budget, cancel);
                    if (!enumerator.MoveNext())
                    {
                        BoundedTimeout(elapsed, budget, cancel);
                        disk.ReliabilityState = StorageReliabilityState.NotReported;
                        return;
                    }
                    var counter = enumerator.Current;
                    // A failed or timed-out attempt at the second row cannot
                    // establish that the first association was unique.
                    BoundedTimeout(elapsed, budget, cancel);
                    if (enumerator.MoveNext())
                    {
                        disk.ReliabilityState = StorageReliabilityState.Ambiguous;
                        snapshot.IsPartial = true;
                        return;
                    }
                    BoundedTimeout(elapsed, budget, cancel);
                    if (!String.Equals(id, DeviceId(counter), StringComparison.Ordinal))
                    {
                        disk.ReliabilityState = StorageReliabilityState.IdentityMismatch;
                        snapshot.IsPartial = true;
                        return;
                    }
                    disk.Reliability = new StorageReliabilityCounters {
                        TemperatureCelsius = Number<byte>(counter, "Temperature", snapshot),
                        TemperatureMaxCelsius = Number<byte>(counter, "TemperatureMax", snapshot),
                        WearPercent = Number<byte>(counter, "Wear", snapshot),
                        PowerOnHours = Number<ushort>(counter, "PowerOnHours", snapshot),
                        ReadErrorsTotal = Number<ulong>(counter, "ReadErrorsTotal", snapshot),
                        ReadErrorsUncorrected = Number<ulong>(counter, "ReadErrorsUncorrected", snapshot),
                        WriteErrorsTotal = Number<ulong>(counter, "WriteErrorsTotal", snapshot),
                        WriteErrorsUncorrected = Number<ulong>(counter, "WriteErrorsUncorrected", snapshot)
                    };
                    disk.ReliabilityState = StorageReliabilityState.Available;
                }
            }
            catch (OperationCanceledException)
            {
                disk.Reliability = null;
                disk.ReliabilityState = StorageReliabilityState.Cancelled;
                MarkCancelled(snapshot);
            }
            catch (Exception e)
            {
                disk.Reliability = null;
                disk.ReliabilityState = IsTimeout(e) ? StorageReliabilityState.TimedOut : StorageReliabilityState.ProviderFailure;
                snapshot.IsPartial = true;
            }
        }

        private static string DeviceId(IDictionary<string, object> values)
        {
            string id = RawValue(values, "DeviceId") as string;
            return String.IsNullOrWhiteSpace(id) || id.Length > MaxDeviceIdLength ? null : id;
        }
        private static object RawValue(IDictionary<string, object> values, string name)
        {
            object value;
            return values != null && values.TryGetValue(name, out value) && value != DBNull.Value ? value : null;
        }
        private static T Value<T>(IDictionary<string, object> values, string name, StorageHealthSnapshot snapshot) where T : class
        {
            object value = RawValue(values, name);
            if (value == null) return null;
            var typed = value as T;
            if (typed == null) snapshot.IsPartial = true;
            return typed;
        }
        private static T? Number<T>(IDictionary<string, object> values, string name, StorageHealthSnapshot snapshot) where T : struct
        {
            object value = RawValue(values, name);
            if (value == null) return null;
            if (value is T) return (T)value;
            // System.Management maps the declared CIM unsigned types to CLR
            // unsigned types. Do not reinterpret strings, signed or floating
            // values, booleans, or out-of-range provider data as real counters.
            snapshot.IsPartial = true;
            return null;
        }
        private static void MarkCancelled(StorageHealthSnapshot snapshot)
        { snapshot.IsCancelled = true; snapshot.IsPartial = true; }
        private static TimeSpan BoundedTimeout(Stopwatch elapsed, TimeSpan budget, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            TimeSpan remaining = budget - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException();
            return remaining < QueryTimeout ? remaining : QueryTimeout;
        }
        private static bool IsTimeout(Exception error)
        {
            var management = error as ManagementException;
            return error is TimeoutException || (management != null && management.ErrorCode == ManagementStatus.Timedout);
        }
        private static string InventoryFailure(Exception error)
        {
            if (IsTimeout(error)) return "TimedOut";
            var management = error as ManagementException;
            if (error is UnauthorizedAccessException || (management != null &&
                (management.ErrorCode == ManagementStatus.InvalidNamespace || management.ErrorCode == ManagementStatus.InvalidClass ||
                 management.ErrorCode == ManagementStatus.AccessDenied || management.ErrorCode == ManagementStatus.ProviderNotFound ||
                 management.ErrorCode == ManagementStatus.ProviderLoadFailure)))
                return "ProviderUnavailable";
            return "ProviderFailure";
        }

        private static EnumerationOptions Options(TimeSpan timeout)
        {
            return new EnumerationOptions { ReturnImmediately = true, Rewindable = false, BlockSize = 1,
                EnsureLocatable = true, Timeout = timeout };
        }
        private static IEnumerable<StorageHealthRawDisk> EnumeratePhysicalDisks(TimeSpan timeout)
        {
            var scope = new ManagementScope(StorageNamespace);
            var query = new ObjectQuery("SELECT " + String.Join(",", DiskFields) + " FROM " + PhysicalDiskClass);
            using (var searcher = new ManagementObjectSearcher(scope, query, Options(timeout)))
            using (var results = searcher.Get())
            {
                foreach (ManagementObject physicalDisk in results)
                {
                    StorageHealthRawDisk raw;
                    try
                    {
                        var disk = physicalDisk;
                        raw = new StorageHealthRawDisk { Values = ReadProperties(disk, DiskFields),
                            Related = remaining => EnumerateRelated(disk, remaining), Release = disk.Dispose };
                    }
                    catch { physicalDisk.Dispose(); throw; }
                    yield return raw;
                }
            }
        }
        private static IEnumerable<IDictionary<string, object>> EnumerateRelated(ManagementObject disk, TimeSpan timeout)
        {
            // Exact association and roles documented by the Storage provider.
            // There is no join by name, ordering, drive letter or disk number.
            using (var rows = disk.GetRelated(ReliabilityClass, ReliabilityAssociation, null, null,
                "StorageReliabilityCounter", "PhysicalDisk", false, Options(timeout)))
            {
                foreach (ManagementObject counter in rows)
                using (counter)
                    yield return String.Equals(counter.ClassPath.ClassName, ReliabilityClass, StringComparison.OrdinalIgnoreCase)
                        ? ReadProperties(counter, CounterFields) : new Dictionary<string, object>();
            }
        }
        private static IDictionary<string, object> ReadProperties(ManagementObject item, IEnumerable<string> names)
        {
            var values = new Dictionary<string, object>();
            foreach (string name in names)
            {
                try
                {
                    var property = item.Properties[name];
                    if (property != null) values[name] = property.Value;
                }
                catch (ManagementException e) { if (e.ErrorCode != ManagementStatus.NotFound) throw; }
                catch (InvalidCastException) { values[name] = InvalidValue; }
                catch (FormatException) { values[name] = InvalidValue; }
                catch (OverflowException) { values[name] = InvalidValue; }
            }
            return values;
        }
    }
}
