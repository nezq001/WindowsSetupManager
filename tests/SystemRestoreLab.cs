using System;
using System.Linq;
using System.Threading;
using Wsm;

internal static class SystemRestoreLab
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS hosted restore point: " + message);
    }

    private static int Main()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted") return 2;
        var baseline = SystemRestorePoints.Read(CancellationToken.None);
        Require(baseline.ClientWindows && baseline.Administrator && baseline.Status == RestorePointInventoryStatus.Complete && baseline.CanPrepare,
            "complete client-only elevated inventory");
        var plan = SystemRestorePoints.Prepare(baseline);
        Require(plan.Description.StartsWith("Winquora restore point ", StringComparison.Ordinal) &&
            !baseline.Points.Any(point => point.Description == plan.Description), "fresh unique approved fixture description");
        // The hosted script enabled protection on the disposable image. This
        // is the same approved creation entry point used by the desktop UI.
        var created = SystemRestorePoints.CreateApproved(plan, CancellationToken.None);
        if (created.Status != RestorePointCreationStatus.Confirmed)
            throw new InvalidOperationException("Native creation not confirmed: " + created.Status + " code=" + created.ProviderCode + " " + created.Detail);
        Require(created.RequestStarted && created.ProviderCode == 0 && created.Point != null &&
            created.Point.Description == plan.Description && created.Point.CreatedUtc.HasValue &&
            !baseline.Points.Any(point => point.Sequence == created.Point.Sequence), "exact new native restore point verified after single public request");
        var after = SystemRestorePoints.Read(CancellationToken.None);
        Require(after.Status == RestorePointInventoryStatus.Complete && after.Points.Count(point =>
            point.Sequence == created.Point.Sequence && point.Description == plan.Description && point.CreatedUtc == created.Point.CreatedUtc) == 1,
            "fresh inventory confirms same sequence, description and UTC creation time");
        var replay = SystemRestorePoints.CreateApproved(plan, CancellationToken.None);
        Require(replay.Status == RestorePointCreationStatus.Rejected && !replay.RequestStarted, "approved request cannot be replayed");
        Console.WriteLine("PASS hosted restore point: verified public creation finalized");
        return 0;
    }
}
