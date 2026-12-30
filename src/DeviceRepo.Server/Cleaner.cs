using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

/// <summary>Removes sign-ups and sign-ins that have run out every hour, and file contents that nothing uses any more once a day.</summary>
internal sealed class Cleaner(Repository repository, Accounts accounts, ILogger<Cleaner> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        for (var hour = 0; ; hour = (hour + 1) % 24)
        {
            // Not at the start, when the server has better things to do.
            try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { return; }
            try { accounts.RemoveExpired(DateTimeOffset.UtcNow); }
            catch (Exception ex) { log.LogError(ex, "Old sign-ups and sign-ins could not be removed."); }
            if (hour != 0) continue;
            try
            {
                var (files, bytes) = repository.RemoveUnusedContents(DateTimeOffset.UtcNow);
                if (files > 0) log.LogInformation("Removed {Files} files that nothing used any more, {Size} MB.", files, bytes / 1_000_000);
            }
            catch (Exception ex) { log.LogError(ex, "Unused files could not be removed."); }
        }
    }
}
