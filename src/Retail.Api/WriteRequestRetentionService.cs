using Microsoft.Data.SqlClient;

namespace Retail.Api;

internal sealed class WriteRequestRetentionService(
    string connectionString,
    ILogger<WriteRequestRetentionService> logger) : BackgroundService
{
    private const int RetentionDays = 90;
    private const int BatchSize = 1000;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CleanupInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var deletedCount = await DeleteExpiredRequestsAsync(stoppingToken);
                if (deletedCount > 0)
                    logger.LogInformation("Removed {DeletedCount} expired write requests.", deletedCount);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Write request retention cleanup failed.");
            }
        }
    }

    private async Task<int> DeleteExpiredRequestsAsync(CancellationToken token)
    {
        var totalDeleted = 0;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);

        while (true)
        {
            await using var command = new SqlCommand("""
                DELETE TOP (@batchSize) FROM dbo.WriteRequests
                WHERE CreatedAtUtc < DATEADD(DAY, -@retentionDays, SYSUTCDATETIME());
                """, connection);
            command.Parameters.AddWithValue("@batchSize", BatchSize);
            command.Parameters.AddWithValue("@retentionDays", RetentionDays);

            var deleted = await command.ExecuteNonQueryAsync(token);
            totalDeleted += deleted;
            if (deleted < BatchSize) return totalDeleted;
        }
    }
}
