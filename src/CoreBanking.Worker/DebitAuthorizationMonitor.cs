using System.Data.Common;
using CoreBanking.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CoreBanking.Worker;

public sealed class DebitAuthorizationMonitor(IServiceScopeFactory scopeFactory, ILogger<DebitAuthorizationMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            if (WorkerMetrics.DebitAuthorizationMonitoringEnabled)
            {
                try
                {
                    await SampleAsync(stoppingToken);
                }
                catch (DbException exception)
                {
                    logger.LogError(exception, "Não foi possível coletar as métricas das reservas de cartão.");
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SampleAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BankingDbContext>();
        var snapshot = await db.Database.SqlQueryRaw<DebitSnapshot>("""
            SELECT count(*) AS "Count",
                COALESCE(GREATEST(0, EXTRACT(EPOCH FROM clock_timestamp() - min("CreatedAt"))), 0)::double precision AS "Age",
                EXTRACT(EPOCH FROM clock_timestamp())::bigint AS "SampledAt"
            FROM "DebitAuthorizations" WHERE "Status" = 'Authorized'
            """).SingleAsync(cancellationToken);
        WorkerMetrics.RecordOpenDebitAuthorizations(snapshot.Count, snapshot.Age, snapshot.SampledAt);
    }

    private sealed class DebitSnapshot
    {
        public long Count { get; set; }
        public double Age { get; set; }
        public long SampledAt { get; set; }
    }
}
