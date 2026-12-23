using App.Modules.Apple.Data;
using App.Modules.System;
using App.StartUp.Database;
using App.StartUp.Options;
using Domain.Apple;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IntTest.Apple;

// The Apple token store and revoke retry queue against a real Postgres (PENALTY_TEST_DB).
public class AppleRepositoryTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed Apple tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(AppleRepositoryTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  private static readonly Encryptor Encryptor =
    new(Options.Create(new EncryptionOption { Secret = new string('k', 32) }));

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = PenaltyIntegrationTests.NewContext(_conn);
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    if (_owned != null) await _owned.DisposeAsync();
    await _db.DisposeAsync();
  }

  private AppleTokenRepository Tokens() => new(_db, Encryptor, NullLogger<AppleTokenRepository>.Instance);

  private AppleRevocationRepository Queue() => new(_db, Encryptor, NullLogger<AppleRevocationRepository>.Instance);

  [SkippableFact]
  public async Task Upsert_KeepsOneEncryptedTokenPerUser_WithoutAUserRow()
  {
    Skip.If(_conn == null, SkipReason);
    var userId = $"user-{Guid.NewGuid():N}"; // no Users row: the app may link before it creates the user

    await Tokens().Upsert(userId, new AppleTokenRecord { RefreshToken = "r-1", CodeHash = "h1" });
    var second = await Tokens().Upsert(userId, new AppleTokenRecord { RefreshToken = "r-2", CodeHash = "h2" });

    second.Get().Record.RefreshToken.Should().Be("r-2");
    var rows = await _db.AppleTokens.AsNoTracking().Where(x => x.UserId == userId).ToListAsync();
    rows.Should().ContainSingle();
    rows[0].RefreshToken.Should().NotContain("r-2", "the token is stored encrypted");
    (await Tokens().Get(userId)).Get()!.Record.Should().Be(new AppleTokenRecord { RefreshToken = "r-2", CodeHash = "h2" });

    (await Tokens().Delete(userId)).Get().Should().NotBeNull();
    (await Tokens().Delete(userId)).Get().Should().BeNull();
    (await Tokens().Get(userId)).Get().Should().BeNull();
  }

  [SkippableFact]
  public async Task Claim_TakesOnlyDueRows_CountsTheAttempt_AndHidesThemForTheLease()
  {
    Skip.If(_conn == null, SkipReason);
    await Queue().Enqueue(new AppleRevocationRecord { RefreshToken = "due" });
    await Queue().Enqueue(new AppleRevocationRecord { RefreshToken = "later" });
    // Enqueue waits a minute; make the first one due now and the second one due tomorrow.
    var all = await _db.AppleRevocations.ToListAsync();
    var due = all.Single(x => Encryptor.Decrypt(x.RefreshToken) == "due");
    var later = all.Single(x => x.Id != due.Id);
    due.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1);
    later.NextAttemptAtUtc = DateTime.UtcNow.AddDays(1);
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();

    var claimed = (await Queue().Claim(10, TimeSpan.FromMinutes(5))).Get();

    claimed.Should().ContainSingle();
    claimed[0].Id.Should().Be(due.Id);
    claimed[0].Attempts.Should().Be(1);
    claimed[0].Record.RefreshToken.Should().Be("due");
    (await Queue().Claim(10, TimeSpan.FromMinutes(5))).Get().Should().BeEmpty("a claimed row waits for its lease");

    await Queue().Reschedule(due.Id, DateTime.UtcNow.AddSeconds(-1));
    (await Queue().Claim(10, TimeSpan.FromMinutes(5))).Get().Single().Attempts.Should().Be(2);

    await Queue().Delete(due.Id);
    (await _db.AppleRevocations.AsNoTracking().Select(x => x.Id).ToListAsync()).Should().Equal(later.Id);
  }
}
