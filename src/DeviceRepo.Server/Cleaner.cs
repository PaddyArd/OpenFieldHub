using DeviceRepo.Core.Storage;

namespace DeviceRepo.Server;

/// <summary>Once a day, removes file contents that nothing uses any more.</summary>
internal sealed class Cleaner(Repository repository, ILogger<Cleaner> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            // Not at the start, when the server has better things to do.
            try { await Task.Delay(TimeSpan.FromHours(1), stoppingToken); } catch (OperationCanceledException) { return; }
            try
            {
                var (files, bytes) = repository.RemoveUnusedContents(DateTimeOffset.UtcNow);
                if (files > 0) log.LogInformation("Removed {Files} files that nothing used any more, {Size} MB.", files, bytes / 1_000_000);
            }
            catch (Exception ex) { log.LogError(ex, "Unused files could not be removed."); }
            try { await Task.Delay(TimeSpan.FromHours(23), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
