using CoreBanking.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CoreBanking.Infrastructure;

internal sealed class AccessGrantLock(BankingDbContext db, string applicationName, string query) : IAsyncDisposable
{
    private NpgsqlConnection? connection;
    private NpgsqlTransaction? transaction;

    public async Task<bool> HasAccessAsync(AuditActor actor, Guid id, CancellationToken cancellationToken)
    {
        if (actor.Kind != "Oidc") return false;
        if (connection is null)
        {
            var settings = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
            settings.ApplicationName += applicationName;
            connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            transaction = await connection.BeginTransactionAsync(cancellationToken);
        }

        await using var command = new NpgsqlCommand(query, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("issuer", actor.Issuer!);
        command.Parameters.AddWithValue("subject", actor.Subject!);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (transaction is not null) await transaction.DisposeAsync();
        }
        finally
        {
            if (connection is not null) await connection.DisposeAsync();
            transaction = null;
            connection = null;
        }
    }
}
