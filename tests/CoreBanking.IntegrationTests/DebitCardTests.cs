using System.Net;
using System.Net.Http.Json;
using CoreBanking.Application;
using CoreBanking.Application.Cards;
using CoreBanking.Infrastructure;
using CoreBanking.Infrastructure.Cards;
using CoreBanking.Worker;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CoreBanking.IntegrationTests;

public sealed class DebitCardTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18-alpine").Build();

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await postgres.DisposeAsync();

    [Fact]
    public async Task BlockedCard_RejectsNewPurchases_ButAllowsReplaysAndFinalization()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 1000);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        Assert.False(card.IsBlocked);
        var path = $"/api/v1/debit-cards/{card.Id}";
        using var purchase = await PostAsync(client, $"{path}/authorizations", "purchase", new { amountMinor = 250 });
        var authorization = (await purchase.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        using var purchaseToSettle = await PostAsync(client, $"{path}/authorizations", "settle", new { amountMinor = 150 });
        var settlementAuthorization = (await purchaseToSettle.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        using var insufficient = await PostAsync(client, $"{path}/authorizations", "insufficient", new { amountMinor = 2000 });
        var insufficientAuthorization = (await insufficient.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;

        using var blocked = await client.PostAsync($"{path}/block", null);
        using var repeatedBlock = await client.PostAsync($"{path}/block", null);
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.True((await blocked.Content.ReadFromJsonAsync<DebitCardResult>())!.IsBlocked);
        Assert.True((await repeatedBlock.Content.ReadFromJsonAsync<DebitCardResult>())!.IsBlocked);
        using var repeatedIssue = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        Assert.True((await repeatedIssue.Content.ReadFromJsonAsync<DebitCardResult>())!.IsBlocked);
        using var replay = await PostAsync(client, $"{path}/authorizations", "purchase", new { amountMinor = 250 });
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(authorization.Id, (await replay.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!.Id);
        using var insufficientReplay = await PostAsync(client, $"{path}/authorizations", "insufficient", new { amountMinor = 2000 });
        Assert.Equal(HttpStatusCode.Conflict, insufficientReplay.StatusCode);
        Assert.Equal(insufficientAuthorization.Id, (await insufficientReplay.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!.Id);
        using var denied = await PostAsync(client, $"{path}/authorizations", "new", new { amountMinor = 100 });
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        using var cancellation = await client.PostAsync($"/api/v1/debit-authorizations/{authorization.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancellation.StatusCode);
        using var settlement = await client.PostAsync($"/api/v1/debit-authorizations/{settlementAuthorization.Id}/settle", null);
        Assert.Equal(HttpStatusCode.OK, settlement.StatusCode);
        Assert.Equal(850, await BalanceAsync(client, account));
        using var unblocked = await client.PostAsync($"{path}/unblock", null);
        using var repeatedUnblock = await client.PostAsync($"{path}/unblock", null);
        Assert.False((await unblocked.Content.ReadFromJsonAsync<DebitCardResult>())!.IsBlocked);
        Assert.Equal(HttpStatusCode.OK, repeatedUnblock.StatusCode);
        using var accepted = await PostAsync(client, $"{path}/authorizations", "new", new { amountMinor = 100 });
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await using var db = CreateContext();
        Assert.Equal(1, await AuditCountAsync(db, card.Id, "CardBlock"));
        Assert.Equal(1, await AuditCountAsync(db, card.Id, "CardUnblock"));
        await LoadTestHelpers.AssertLedgerAsync(db);
        await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync("20261201095000_AddCustomerAccess"));
    }

    [Fact]
    public async Task AuthorizationWaitsForConcurrentBlock_AndIsRejectedAfterCommit()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 1000);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        await using var db = CreateContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION pause_card_block() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_advisory_xact_lock(781123); RETURN NEW; END $$;
            CREATE TRIGGER pause_card_block AFTER UPDATE ON "DebitCards"
                FOR EACH ROW EXECUTE FUNCTION pause_card_block();
            SELECT pg_advisory_lock(781123);
            """);
        var block = client.PostAsync($"/api/v1/debit-cards/{card.Id}/block", null);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND NOT granted) AS "Value"
            """).SingleAsync())
        {
            if (block.IsCompleted) throw new InvalidOperationException("O bloqueio terminou antes de adquirir a trava.");
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("O bloqueio não chegou à trava de teste.");
            await Task.Delay(50);
        }
        var authorization = PostAsync(client, $"/api/v1/debit-cards/{card.Id}/authorizations", "concurrent", new { amountMinor = 100 });
        deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE wait_event_type = 'Lock'
                AND wait_event <> 'advisory' AND query LIKE '%DebitCards%') AS "Value"
            """).SingleAsync())
        {
            if (authorization.IsCompleted) throw new InvalidOperationException("A autorização não aguardou o bloqueio.");
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("A autorização não chegou à trava do cartão.");
            await Task.Delay(50);
        }
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(781123);");
        using var blockResult = await block;
        using var authorizationResult = await authorization;
        Assert.Equal(HttpStatusCode.OK, blockResult.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, authorizationResult.StatusCode);
        Assert.Empty(await db.DebitAuthorizations.ToListAsync());
        Assert.Equal(1000, await BalanceAsync(client, account));
        await LoadTestHelpers.AssertLedgerAsync(db);
    }

    [Fact]
    public async Task BlockAuditFailure_RollsBackCardState()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        await using var db = CreateContext();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_card_block_audit() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."Action" = 'CardBlock' THEN RAISE EXCEPTION 'blocked audit'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER reject_card_block_audit BEFORE INSERT ON "OperationAuditEvents"
                FOR EACH ROW EXECUTE FUNCTION reject_card_block_audit();
            """);
        using var response = await client.PostAsync($"/api/v1/debit-cards/{card.Id}/block", null);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False((await client.GetFromJsonAsync<DebitCardResult>($"/api/v1/debit-cards/{card.Id}"))!.IsBlocked);
    }

    [Fact]
    public async Task BlockingMigration_RollsBackAndReappliesWhenNoHistoryExists()
    {
        await using var db = CreateContext();
        await db.GetService<IMigrator>().MigrateAsync("20261201095000_AddCustomerAccess");
        await db.Database.MigrateAsync();
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        Assert.False((await issued.Content.ReadFromJsonAsync<DebitCardResult>())!.IsBlocked);
    }

    [Fact]
    public async Task AuthorizationAndSettlement_AreIdempotentAndAudited()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 1000);
        var issues = await Task.WhenAll(
            PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account }),
            PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account }));
        using var firstIssue = issues[0];
        using var secondIssue = issues[1];
        Assert.All(issues, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var card = (await firstIssue.Content.ReadFromJsonAsync<DebitCardResult>())!;
        Assert.Equal(card.Id, (await secondIssue.Content.ReadFromJsonAsync<DebitCardResult>())!.Id);

        var path = $"/api/v1/debit-cards/{card.Id}/authorizations";
        var requests = await Task.WhenAll(
            PostAsync(client, path, "purchase", new { amountMinor = 400 }),
            PostAsync(client, path, "purchase", new { amountMinor = 400 }));
        using var first = requests[0];
        using var second = requests[1];
        Assert.All(requests, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        var authorization = (await first.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        Assert.Equal(authorization.Id, (await second.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!.Id);
        Assert.Equal("Authorized", authorization.Status);
        Assert.Equal(600, await BalanceAsync(client, account));
        using var conflict = await PostAsync(client, path, "purchase", new { amountMinor = 401 });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var anotherCardResponse = await PostAsync(client, "/api/v1/debit-cards", "another-card", new { accountId = account });
        var anotherCard = (await anotherCardResponse.Content.ReadFromJsonAsync<DebitCardResult>())!;
        using var differentCard = await PostAsync(client, $"/api/v1/debit-cards/{anotherCard.Id}/authorizations",
            "purchase", new { amountMinor = 400 });
        Assert.Equal(HttpStatusCode.Conflict, differentCard.StatusCode);
        using var invalidAmount = await PostAsync(client, path, "invalid", new { amountMinor = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalidAmount.StatusCode);

        var finalPath = $"/api/v1/debit-authorizations/{authorization.Id}";
        using var partial = await client.PostAsJsonAsync($"{finalPath}/settle", new { amountMinor = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);
        var settlements = await Task.WhenAll(client.PostAsync($"{finalPath}/settle", null),
            client.PostAsync($"{finalPath}/settle", null));
        using var firstSettlement = settlements[0];
        using var secondSettlement = settlements[1];
        Assert.All(settlements, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var settled = (await firstSettlement.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        Assert.Equal("Settled", settled.Status);
        Assert.NotNull(settled.ReservationEntryId);
        Assert.NotNull(settled.FinalizationEntryId);
        Assert.Equal(settled.FinalizationEntryId, (await secondSettlement.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!.FinalizationEntryId);
        using var cancelled = await client.PostAsync($"{finalPath}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        Assert.Equal(600, await BalanceAsync(client, account));

        await using var db = CreateContext();
        Assert.Equal(2, await db.DebitCards.CountAsync());
        Assert.Equal(1, await db.DebitAuthorizations.CountAsync());
        Assert.Equal(0, await InternalBalanceAsync(db, DebitCardService.ReserveAccountId));
        Assert.Equal(400, await InternalBalanceAsync(db, DebitCardService.ClearingAccountId));
        Assert.Equal(1, await AuditCountAsync(db, card.Id, "CardIssue"));
        Assert.Equal(1, await AuditCountAsync(db, authorization.Id, "CardAuthorize"));
        Assert.Equal(1, await AuditCountAsync(db, authorization.Id, "CardSettle"));
        await LoadTestHelpers.AssertLedgerAsync(db);
        await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>()
            .MigrateAsync("20261127011543_PersistTraceContext"));
        Assert.Equal(1, await db.DebitAuthorizations.CountAsync());
    }

    [Fact]
    public async Task CancellationRestoresFunds_AndInsufficientFundsReplayDoesNotReserve()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 100);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        var path = $"/api/v1/debit-cards/{card.Id}/authorizations";
        var concurrent = await Task.WhenAll(PostAsync(client, path, "a", new { amountMinor = 70 }),
            PostAsync(client, path, "b", new { amountMinor = 70 }));
        using var first = concurrent[0];
        using var second = concurrent[1];
        var accepted = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Created);
        var rejected = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
        var authorization = (await accepted.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        var insufficient = (await rejected.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        Assert.Equal("InsufficientFunds", insufficient.Status);
        Assert.Null(insufficient.ReservationEntryId);
        Assert.Equal(30, await BalanceAsync(client, account));

        var finalPath = $"/api/v1/debit-authorizations/{authorization.Id}";
        using var cancellation = await client.PostAsync($"{finalPath}/cancel", null);
        using var replayCancellation = await client.PostAsync($"{finalPath}/cancel", null);
        using var wrongFinalization = await client.PostAsync($"{finalPath}/settle", null);
        Assert.Equal(HttpStatusCode.OK, cancellation.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayCancellation.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, wrongFinalization.StatusCode);
        Assert.Equal(100, await BalanceAsync(client, account));
        var failedKey = accepted == first ? "b" : "a";
        using var replayInsufficient = await PostAsync(client, path, failedKey, new { amountMinor = 70 });
        Assert.Equal(HttpStatusCode.Conflict, replayInsufficient.StatusCode);
        Assert.Equal(insufficient.Id, (await replayInsufficient.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!.Id);
        using var cancelInsufficient = await client.PostAsync($"/api/v1/debit-authorizations/{insufficient.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, cancelInsufficient.StatusCode);
        Assert.Equal(100, await BalanceAsync(client, account));

        await using var db = CreateContext();
        Assert.Equal(0, await InternalBalanceAsync(db, DebitCardService.ReserveAccountId));
        Assert.Equal(1, await AuditCountAsync(db, authorization.Id, "CardCancel"));
        Assert.Equal(1, await AuditCountAsync(db, insufficient.Id, "CardAuthorize"));
        await LoadTestHelpers.AssertLedgerAsync(db);
    }

    [Fact]
    public async Task SettlementAndCancellation_RaceWithOnlyOneFinalization()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 100);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        using var created = await PostAsync(client, $"/api/v1/debit-cards/{card.Id}/authorizations", "purchase", new { amountMinor = 70 });
        var authorization = (await created.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        var path = $"/api/v1/debit-authorizations/{authorization.Id}";
        var results = await Task.WhenAll(client.PostAsync($"{path}/settle", null), client.PostAsync($"{path}/cancel", null));
        using var first = results[0];
        using var second = results[1];
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
        var final = (await client.GetFromJsonAsync<DebitAuthorizationResult>(path))!;
        Assert.Contains(final.Status, new[] { "Settled", "Cancelled" });
        Assert.Equal(final.Status == "Settled" ? 30 : 100, await BalanceAsync(client, account));
        await using var db = CreateContext();
        Assert.Equal(0, await InternalBalanceAsync(db, DebitCardService.ReserveAccountId));
        Assert.Equal(1, await AuditCountAsync(db, authorization.Id, final.Status == "Settled" ? "CardSettle" : "CardCancel"));
        Assert.Equal(0, await AuditCountAsync(db, authorization.Id, final.Status == "Settled" ? "CardCancel" : "CardSettle"));
        await LoadTestHelpers.AssertLedgerAsync(db);
    }

    [Fact]
    public async Task AuditFailure_RollsBackCancellationAndLedger()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 100);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        using var created = await PostAsync(client, $"/api/v1/debit-cards/{card.Id}/authorizations", "purchase", new { amountMinor = 70 });
        var authorization = (await created.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        await using var db = CreateContext();
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "OperationAuditEvents" ADD CONSTRAINT "test_no_card_cancel" CHECK ("Action" <> 'CardCancel')""");
        var service = new DebitCardService(db);
        await Assert.ThrowsAsync<PostgresException>(() =>
            service.FinalizeAsync(authorization.Id, false, AuditActor.Local("test"), CancellationToken.None));
        await using var verify = CreateContext();
        var stored = await verify.DebitAuthorizations.AsNoTracking().SingleAsync(item => item.Id == authorization.Id);
        Assert.Equal("Authorized", stored.Status);
        Assert.Null(stored.FinalizationEntryId);
        Assert.Equal(70, await InternalBalanceAsync(verify, DebitCardService.ReserveAccountId));
        Assert.Equal(30, await BalanceAsync(client, account));
        await LoadTestHelpers.AssertLedgerAsync(verify);
    }

    [Fact]
    public async Task PendingAuthorizations_AreAccountScopedAndPaginated()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        var otherAccount = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 1000);
        await DepositAsync(client, otherAccount, 1000);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        using var otherIssued = await PostAsync(client, "/api/v1/debit-cards", "issue-other", new { accountId = otherAccount });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        var otherCard = (await otherIssued.Content.ReadFromJsonAsync<DebitCardResult>())!;

        async Task<DebitAuthorizationResult> AuthorizeAsync(Guid cardId, string key)
        {
            using var response = await PostAsync(client, $"/api/v1/debit-cards/{cardId}/authorizations", key,
                new { amountMinor = 100 });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        }

        var first = await AuthorizeAsync(card.Id, "first");
        var second = await AuthorizeAsync(card.Id, "second");
        var settled = await AuthorizeAsync(card.Id, "settled");
        var other = await AuthorizeAsync(otherCard.Id, "other");
        using var settledResponse = await client.PostAsync($"/api/v1/debit-authorizations/{settled.Id}/settle", null);
        settledResponse.EnsureSuccessStatusCode();

        using var missingAccount = await client.GetAsync("/api/v1/debit-authorizations/pending");
        Assert.Equal(HttpStatusCode.BadRequest, missingAccount.StatusCode);
        using var invalidPageSize = await client.GetAsync($"/api/v1/debit-authorizations/pending?accountId={account}&pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPageSize.StatusCode);
        using var incompleteCursor = await client.GetAsync($"/api/v1/debit-authorizations/pending?accountId={account}&beforeId={first.Id}");
        Assert.Equal(HttpStatusCode.BadRequest, incompleteCursor.StatusCode);
        using var notFound = await client.GetAsync($"/api/v1/debit-authorizations/pending?accountId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        var path = $"/api/v1/debit-authorizations/pending?accountId={account}&pageSize=1";
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var page = (await response.Content.ReadFromJsonAsync<DebitAuthorizationPage>())!;
        var item = Assert.Single(page.Items);
        Assert.Equal("Authorized", item.Status);
        Assert.NotNull(page.NextCursor);
        Assert.Contains(item.Id, new[] { first.Id, second.Id });
        Assert.DoesNotContain(page.Items, authorization => authorization.Id == settled.Id || authorization.Id == other.Id);

        var cursor = page.NextCursor!;
        var cursorPath = $"/api/v1/debit-authorizations/pending?accountId={account}&pageSize=1" +
            $"&beforeCreatedAt={Uri.EscapeDataString(cursor.CreatedAt.ToString("O"))}&beforeId={cursor.Id}";
        using var nextResponse = await client.GetAsync(cursorPath);
        nextResponse.EnsureSuccessStatusCode();
        var nextPage = (await nextResponse.Content.ReadFromJsonAsync<DebitAuthorizationPage>())!;
        Assert.Null(nextPage.NextCursor);
        Assert.Single(nextPage.Items);
        Assert.NotEqual(item.Id, nextPage.Items[0].Id);
        Assert.DoesNotContain(nextPage.Items, authorization => authorization.Id == settled.Id || authorization.Id == other.Id);
        await using var db = CreateContext();
        await LoadTestHelpers.AssertLedgerAsync(db);
    }

    [Fact]
    public async Task ReservationMetrics_CountOnlyOpenReservations_AndResetWhenEmpty()
    {
        using var api = CreateApi();
        using var client = api.CreateClient();
        var account = await LoadTestHelpers.CreateAccountAsync(client);
        await DepositAsync(client, account, 1000);
        using var issued = await PostAsync(client, "/api/v1/debit-cards", "issue", new { accountId = account });
        var card = (await issued.Content.ReadFromJsonAsync<DebitCardResult>())!;
        using var openResponse = await PostAsync(client, $"/api/v1/debit-cards/{card.Id}/authorizations", "open", new { amountMinor = 100 });
        using var closedResponse = await PostAsync(client, $"/api/v1/debit-cards/{card.Id}/authorizations", "closed", new { amountMinor = 100 });
        openResponse.EnsureSuccessStatusCode();
        closedResponse.EnsureSuccessStatusCode();
        var open = (await openResponse.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        var closed = (await closedResponse.Content.ReadFromJsonAsync<DebitAuthorizationResult>())!;
        using var settled = await client.PostAsync($"/api/v1/debit-authorizations/{closed.Id}/settle", null);
        settled.EnsureSuccessStatusCode();
        await using var db = CreateContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "DebitAuthorizations" SET "CreatedAt" = clock_timestamp() - interval '25 hours' WHERE "Id" = {open.Id}
            """);

        await using var services = new ServiceCollection()
            .AddDbContext<BankingDbContext>(options => options.UseNpgsql(postgres.GetConnectionString()))
            .BuildServiceProvider();
        async Task<(long Count, double Age, long Sampled)> SampleAsync()
        {
            using var metrics = new WorkerMetricRecorder();
            using var monitor = new DebitAuthorizationMonitor(services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<DebitAuthorizationMonitor>.Instance);
            await monitor.StartAsync(CancellationToken.None);
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (!metrics.Counts.Any(item => item.Name == "corebanking.debit.authorization.open.sampled")
                    && DateTime.UtcNow < deadline)
                {
                    if (monitor.ExecuteTask is { IsFaulted: true }) await monitor.ExecuteTask;
                    await Task.Delay(50);
                }
                return (
                    Assert.Single(metrics.Counts, item => item.Name == "corebanking.debit.authorization.open.count").Value,
                    Assert.Single(metrics.Durations, item => item.Name == "corebanking.debit.authorization.open.oldest.age").Value,
                    Assert.Single(metrics.Counts, item => item.Name == "corebanking.debit.authorization.open.sampled").Value);
            }
            finally { await monitor.StopAsync(CancellationToken.None); }
        }

        var first = await SampleAsync();
        Assert.Equal(1, first.Count);
        Assert.InRange(first.Age, 25 * 3600, 25 * 3600 + 60);
        Assert.InRange(first.Sampled, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 30, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1);
        using var cancelled = await client.PostAsync($"/api/v1/debit-authorizations/{open.Id}/cancel", null);
        cancelled.EnsureSuccessStatusCode();
        var empty = await SampleAsync();
        Assert.Equal(0, empty.Count);
        Assert.Equal(0, empty.Age);
        await LoadTestHelpers.AssertLedgerAsync(db);
    }

    private BankingDbContext CreateContext() => new(new DbContextOptionsBuilder<BankingDbContext>()
        .UseNpgsql(postgres.GetConnectionString()).Options);
    private WebApplicationFactory<Program> CreateApi() => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseSetting("ConnectionStrings:Banking", postgres.GetConnectionString());
        builder.UseTestLoopback();
    });

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string key, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static async Task DepositAsync(HttpClient client, Guid accountId, long amountMinor)
    {
        using var response = await PostAsync(client, "/api/v1/deposits", "deposit", new { accountId, amountMinor });
        response.EnsureSuccessStatusCode();
    }

    private static async Task<long> BalanceAsync(HttpClient client, Guid accountId) =>
        (await client.GetFromJsonAsync<AccountBalance>($"/api/v1/accounts/{accountId}"))!.BalanceMinor;

    private static Task<long> InternalBalanceAsync(BankingDbContext db, Guid id) =>
        db.LedgerAccounts.Where(item => item.Id == id).Select(item => item.BalanceMinor).SingleAsync();

    private static Task<long> AuditCountAsync(BankingDbContext db, Guid id, string action) =>
        db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM "OperationAuditEvents" WHERE "OperationId" = {id} AND "Action" = {action}
            """).SingleAsync();

    private sealed record AccountBalance(long BalanceMinor);
}
