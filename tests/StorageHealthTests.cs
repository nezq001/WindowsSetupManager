using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Wsm;

internal static class StorageHealthTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("Storage health: " + label);
        Console.WriteLine("PASS storage health: " + label);
    }

    private static Dictionary<string, object> Properties(params object[] pairs)
    {
        var values = new Dictionary<string, object>();
        for (int i = 0; i < pairs.Length; i += 2) values.Add((string)pairs[i], pairs[i + 1]);
        return values;
    }

    private static StorageHealthRawDisk Disk(string id, string name, params IDictionary<string, object>[] counters)
    {
        return new StorageHealthRawDisk {
            Values = Properties("DeviceId", id, "FriendlyName", name, "Size", 1000000UL,
                "BusType", (ushort)17, "MediaType", (ushort)4, "HealthStatus", (ushort)0,
                "OperationalStatus", new ushort[] { 2, 999 }),
            Related = timeout => counters
        };
    }

    private static StorageHealthSnapshot Read(params StorageHealthRawDisk[] disks)
    { return StorageHealthInventory.ReadCore(timeout => disks, CancellationToken.None, Budget); }

    private static IEnumerable<StorageHealthRawDisk> FailedInventory(StorageHealthRawDisk disk)
    {
        yield return disk;
        throw new InvalidOperationException("private provider object path");
    }

    private static IEnumerable<StorageHealthRawDisk> CancelledInventory(CancellationTokenSource cancel,
        StorageHealthRawDisk first, StorageHealthRawDisk second)
    {
        yield return first;
        cancel.Cancel();
        yield return second;
    }

    private static IEnumerable<IDictionary<string, object>> CancelledAssociation(CancellationTokenSource cancel,
        IDictionary<string, object> first)
    {
        yield return first;
        cancel.Cancel();
    }
    private static IEnumerable<IDictionary<string, object>> FailedAssociation(IDictionary<string, object> first)
    {
        yield return first;
        throw new TimeoutException("private object");
    }

    private static IEnumerable<IDictionary<string, object>> AmbiguousAssociation(IDictionary<string, object> row, Action advance)
    {
        advance();
        yield return row;
        advance();
        yield return row;
        throw new InvalidOperationException("Third association must not be enumerated.");
    }

    private static IEnumerable<StorageHealthRawDisk> ManyDisks(Action released, Action associated, Action enumerated)
    {
        for (int i = 0; i < 70; i++)
        {
            enumerated();
            string id = i.ToString();
            var disk = Disk(id, "Fixture disk", Properties("DeviceId", id, "Temperature", (byte)0));
            disk.Release = released;
            disk.Related = timeout =>
            {
                associated();
                return new[] { Properties("DeviceId", id, "Temperature", (byte)0) };
            };
            yield return disk;
        }
    }

    internal static void Run()
    {
        var primary = Disk("private-device-a", "Model A",
            Properties("DeviceId", "private-device-a", "Temperature", (byte)0, "TemperatureMax", (byte)70,
                "Wear", (byte)120, "PowerOnHours", (ushort)0, "ReadErrorsTotal", UInt64.MaxValue,
                "ReadErrorsUncorrected", 0UL, "WriteErrorsTotal", DBNull.Value, "WriteErrorsUncorrected", 5UL));
        var noCounters = Disk("private-device-b", "Model B");
        noCounters.Values.Remove("Size");
        noCounters.Values["HealthStatus"] = DBNull.Value;
        noCounters.Values["OperationalStatus"] = null;
        var valid = Read(primary, noCounters);
        Check(valid.Disks.Length == 2 && valid.CapturedUtc <= DateTime.UtcNow && valid.CapturedUtc.Kind == DateTimeKind.Utc &&
            !valid.IsPartial && !valid.IsCancelled && !valid.IsLimited && valid.InventoryError == null, "complete provider snapshot");
        var first = valid.Disks[0];
        Check(first.FriendlyName == "Model A" && first.SizeBytes == 1000000UL && first.HealthStatus == 0 &&
            first.BusType == 17 && first.MediaType == 4 && first.OperationalStatus.SequenceEqual(new ushort[] { 2, 999 }),
            "typed metadata and raw operational status");
        Check(first.ReliabilityState == StorageReliabilityState.Available && first.Reliability.TemperatureCelsius == 0 &&
            first.Reliability.TemperatureMaxCelsius == 70 && first.Reliability.WearPercent == 120 &&
            first.Reliability.PowerOnHours == 0 && first.Reliability.ReadErrorsTotal == UInt64.MaxValue &&
            first.Reliability.ReadErrorsUncorrected == 0 && !first.Reliability.WriteErrorsTotal.HasValue &&
            first.Reliability.WriteErrorsUncorrected == 5, "exact counters distinguish reported zero, null and full unsigned range");
        Check(valid.Disks[1].ReliabilityState == StorageReliabilityState.NotReported && valid.Disks[1].Reliability == null &&
            !valid.Disks[1].SizeBytes.HasValue && !valid.Disks[1].HealthStatus.HasValue &&
            valid.Disks[1].OperationalStatus == null, "unreported association and null metadata remain unavailable");
        var empty = Read();
        Check(empty.Disks.Length == 0 && !empty.IsPartial && empty.InventoryError == null, "empty successful inventory is distinct from a provider error");
        var nullFields = Disk("null-fields", "Model", Properties("DeviceId", "null-fields", "Temperature", DBNull.Value));
        nullFields.Values["OperationalStatus"] = new ushort[0];
        var nullResult = Read(nullFields);
        Check(!nullResult.IsPartial && nullResult.Disks.Single().ReliabilityState == StorageReliabilityState.Available &&
            nullResult.Disks.Single().Reliability != null && !nullResult.Disks.Single().Reliability.TemperatureCelsius.HasValue &&
            nullResult.Disks.Single().OperationalStatus.Length == 0, "verified association with unavailable counters and empty status remains distinct");

        var malformed = Disk("three", "Model\u0000C", Properties("DeviceId", "three", "Temperature", -1,
            "TemperatureMax", "60", "Wear", true, "PowerOnHours", 1.5, "ReadErrorsTotal", -2L,
            "ReadErrorsUncorrected", 0UL, "WriteErrorsTotal", "0", "WriteErrorsUncorrected", null));
        malformed.Values["Size"] = "1000";
        malformed.Values["HealthStatus"] = -1;
        malformed.Values["BusType"] = (ushort)65535;
        malformed.Values["OperationalStatus"] = new int[] { 2 };
        var invalid = Read(malformed);
        var invalidDisk = invalid.Disks.Single();
        Check(invalid.IsPartial && invalidDisk.FriendlyName == "Model C" && !invalidDisk.SizeBytes.HasValue &&
            !invalidDisk.HealthStatus.HasValue && invalidDisk.BusType == 65535 && invalidDisk.OperationalStatus == null,
            "invalid types are unavailable, unknown valid status codes retained");
        var invalidCounters = invalidDisk.Reliability;
        Check(invalidDisk.ReliabilityState == StorageReliabilityState.Available && invalidCounters != null &&
            !invalidCounters.TemperatureCelsius.HasValue && !invalidCounters.TemperatureMaxCelsius.HasValue &&
            !invalidCounters.WearPercent.HasValue && !invalidCounters.PowerOnHours.HasValue &&
            !invalidCounters.ReadErrorsTotal.HasValue && invalidCounters.ReadErrorsUncorrected == 0 &&
            !invalidCounters.WriteErrorsTotal.HasValue && !invalidCounters.WriteErrorsUncorrected.HasValue,
            "malformed counter types are not coerced into numbers");

        var mismatch = Read(Disk("ExactId", "Model", Properties("DeviceId", "exactid", "Temperature", (byte)40)));
        Check(mismatch.IsPartial && mismatch.Disks.Single().ReliabilityState == StorageReliabilityState.IdentityMismatch &&
            mismatch.Disks.Single().Reliability == null, "counter identity mismatch refuses assignment");
        var absentIdentity = Disk("", "Model");
        absentIdentity.Related = timeout => { throw new InvalidOperationException("Must not query missing identity."); };
        var missing = Read(absentIdentity);
        Check(missing.Disks.Single().ReliabilityState == StorageReliabilityState.IdentityMismatch &&
            missing.Disks.Single().Reliability == null, "missing physical disk identity refuses assignment");
        int duplicateReads = 0;
        var duplicateOne = Disk("duplicate", "duplicate");
        var duplicateTwo = Disk("duplicate", "Model");
        duplicateOne.Related = duplicateTwo.Related = timeout => { duplicateReads++; return new IDictionary<string, object>[0]; };
        var duplicate = Read(duplicateOne, duplicateTwo);
        Check(duplicateReads == 0 && duplicate.Disks.All(d => d.ReliabilityState == StorageReliabilityState.Ambiguous && d.Reliability == null) &&
            duplicate.Disks[0].FriendlyName == null, "duplicate disk identity and exposed display identifier rejected");
        int associationRows = 0;
        var ambiguous = Disk("ambiguous", "Model");
        ambiguous.Related = timeout => AmbiguousAssociation(Properties("DeviceId", "ambiguous"),
            () => associationRows++);
        var ambiguity = Read(ambiguous);
        Check(associationRows == 2 && ambiguity.Disks.Single().ReliabilityState == StorageReliabilityState.Ambiguous &&
            ambiguity.Disks.Single().Reliability == null, "duplicate association refused after two observed rows");

        var failed = StorageHealthInventory.ReadCore(timeout =>
            { throw new UnauthorizedAccessException("private provider identity"); }, CancellationToken.None, Budget);
        Check(failed.IsPartial && failed.Disks.Length == 0 && failed.InventoryError == "ProviderUnavailable",
            "unavailable provider reported without fabricated inventory");
        int disposed = 0, partialQueries = 0;
        var partialDisk = Disk("partial", "Model");
        partialDisk.Release = () => disposed++;
        partialDisk.Related = timeout => { partialQueries++; return new IDictionary<string, object>[0]; };
        var partial = StorageHealthInventory.ReadCore(timeout => FailedInventory(partialDisk), CancellationToken.None, Budget);
        Check(partial.IsPartial && partial.InventoryError == "ProviderFailure" && partial.Disks.Length == 1 &&
            partialQueries == 0 && disposed == 1 && partial.Disks.Single().ReliabilityState == StorageReliabilityState.NotRead,
            "partial provider enumeration retains metadata and disposes observed disk");
        var failureDisk = Disk("failure", "Model");
        failureDisk.Related = timeout => { throw new InvalidOperationException("private path"); };
        var timeoutDisk = Disk("timeout", "Model");
        timeoutDisk.Related = timeout => { throw new TimeoutException("private path"); };
        var recovered = Read(failureDisk, timeoutDisk, Disk("next", "Model", Properties("DeviceId", "next", "Wear", (byte)0)));
        Check(recovered.IsPartial && recovered.Disks[0].ReliabilityState == StorageReliabilityState.ProviderFailure &&
            recovered.Disks[1].ReliabilityState == StorageReliabilityState.TimedOut &&
            recovered.Disks.Take(2).All(d => d.Reliability == null) &&
            recovered.Disks[2].ReliabilityState == StorageReliabilityState.Available, "per-disk provider failure and timeout do not invent counters or block other disks");
        var partialAssociation = Disk("partial-counter", "Model");
        partialAssociation.Related = timeout => FailedAssociation(Properties("DeviceId", "partial-counter", "Temperature", (byte)41));
        var associationTimeout = Read(partialAssociation);
        Check(associationTimeout.IsPartial && associationTimeout.Disks.Single().ReliabilityState == StorageReliabilityState.TimedOut &&
            associationTimeout.Disks.Single().Reliability == null, "association timeout after first row cannot establish uniqueness");

        using (var cancel = new CancellationTokenSource())
        {
            int calls = 0;
            cancel.Cancel();
            var cancelled = StorageHealthInventory.ReadCore(timeout =>
                { calls++; return new StorageHealthRawDisk[0]; }, cancel.Token, Budget);
            Check(calls == 0 && cancelled.IsCancelled && cancelled.IsPartial && cancelled.Disks.Length == 0,
                "pre-cancellation prevents provider calls");
        }
        using (var cancel = new CancellationTokenSource())
        {
            int released = 0;
            var beforeCancel = Disk("before", "Model");
            var afterCancel = Disk("after", "Model");
            beforeCancel.Release = afterCancel.Release = () => released++;
            var cancelled = StorageHealthInventory.ReadCore(timeout => CancelledInventory(cancel, beforeCancel, afterCancel),
                cancel.Token, Budget);
            Check(cancelled.IsCancelled && cancelled.IsPartial && cancelled.Disks.Length == 1 && released == 2 &&
                cancelled.Disks[0].ReliabilityState == StorageReliabilityState.Cancelled, "mid-enumeration cancellation retains only observed metadata and disposes rows");
        }
        using (var cancel = new CancellationTokenSource())
        {
            var disk = Disk("cancel-association", "Model");
            disk.Related = timeout => CancelledAssociation(cancel, Properties("DeviceId", "cancel-association", "Temperature", (byte)42));
            var following = Disk("following", "Model");
            var cancelled = StorageHealthInventory.ReadCore(timeout => new[] { disk, following }, cancel.Token, Budget);
            Check(cancelled.IsCancelled && cancelled.Disks.All(d => d.ReliabilityState == StorageReliabilityState.Cancelled &&
                d.Reliability == null), "association cancellation cannot assign an unverified unique counter");
        }
        int enumerated = 0, associated = 0, releasedRows = 0;
        var capped = StorageHealthInventory.ReadCore(timeout =>
        {
            Check(timeout > TimeSpan.Zero && timeout <= TimeSpan.FromSeconds(3), "bounded enumeration timeout passed to provider");
            return ManyDisks(() => releasedRows++, () => associated++, () => enumerated++);
        }, CancellationToken.None, Budget);
        Check(capped.IsLimited && capped.IsPartial && capped.Disks.Length == 64 && enumerated == 65 &&
            releasedRows == 65 && associated == 64, "inventory capped at 64 disks and excess row disposed");
        int zeroBudgetCalls = 0;
        var expired = StorageHealthInventory.ReadCore(timeout =>
            { zeroBudgetCalls++; return new StorageHealthRawDisk[0]; }, CancellationToken.None, TimeSpan.Zero);
        Check(zeroBudgetCalls == 0 && expired.IsPartial && expired.InventoryError == "TimedOut" && expired.Disks.Length == 0,
            "expired overall budget prevents provider calls");
        var statusBound = Disk("bounded", new string('n', 400));
        statusBound.Values["OperationalStatus"] = Enumerable.Repeat((ushort)42, 100).ToArray();
        var bounded = Read(statusBound);
        Check(bounded.IsPartial && bounded.Disks.Single().FriendlyName.Length == 256 &&
            bounded.Disks.Single().OperationalStatus.Length == 64, "provider display and status collection bounds");
    }
}
