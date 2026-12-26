using App.Modules.Users.Data;
using App.Modules.Vacation.Data;
using App.Modules.Visit.Data;
using App.StartUp.Database;
using App.StartUp.Options;
using CSharp_Result;
using Domain.Allowance;
using Domain.Visit;
using EntityFramework.Exceptions.Common;
using IntTest.Penalty;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Visit;

// DB-backed tests for Visit rows against a real Postgres: the (UserId, Date) unique key,
// idempotent recording (also under a race), and streaks computed from the stored rows.
// Uses the NFC_TAG_TEST_DB server with its own database (visit_test). Unset -> Skip.
public class VisitIntegrationTests : IAsyncLifetime
{
  private const string SkipReason = "NFC_TAG_TEST_DB not set; skipping DB-backed visit integration test.";
  private const string Singapore = "Asia/Singapore";
  private static readonly DateOnly Today = new(2026, 12, 21);
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("NFC_TAG_TEST_DB"), nameof(VisitIntegrationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = NewContext();
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    await TestDb.DisposeAsync(_owned, _db);
  }

  private MainDbContext NewContext()
  {
    var opt = TestDb.Options(_conn!);
    var monitor = new StaticOptionsMonitor<Dictionary<string, DatabaseOption>>(
      new Dictionary<string, DatabaseOption> { [MainDbContext.Key] = opt });
    return new MainDbContext(monitor, NullLoggerFactory.Instance);
  }

  private static VisitRepository Repo(MainDbContext db) => new(db, NullLogger<VisitRepository>.Instance);

  private VisitService Service() =>
    new(Repo(_db), new VacationRepository(_db, NullLogger<VacationRepository>.Instance), new SingaporeToday());

  private async Task<string> SeedUser()
  {
    var userId = $"user-{Guid.NewGuid():N}";
    _db.Users.Add(new UserData { Id = userId, Username = userId, Email = $"{userId}@test.local" });
    await _db.SaveChangesAsync();
    return userId;
  }

  private static DateTime Utc(DateOnly date, int hour, int minute) =>
    TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified),
      TimeZoneInfo.FindSystemTimeZoneById(Singapore));

  [SkippableFact]
  public async Task UniqueKey_RejectsASecondRowForTheSameUserAndDate()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();
    _db.Visits.Add(new VisitData { UserId = user, Date = Today });
    await _db.SaveChangesAsync();
    _db.ChangeTracker.Clear();

    _db.Visits.Add(new VisitData { UserId = user, Date = Today });
    var act = () => _db.SaveChangesAsync();

    await act.Should().ThrowAsync<UniqueConstraintException>();
  }

  [SkippableFact]
  public async Task SameDayTwice_AndARace_KeepOneRow()
  {
    Skip.If(_conn == null, SkipReason);
    var user = await SeedUser();

    var first = await Repo(_db).Create(user, new VisitRecord { Date = Today });
    var again = await Repo(_db).Create(user, new VisitRecord { Date = Today });
    again.Get().Id.Should().Be(first.Get().Id);

    // Two contexts insert the next date at once: both succeed with the same row.
    await using var a = NewContext();
    await using var b = NewContext();
    var both = await Task.WhenAll(
      Repo(a).Create(user, new VisitRecord { Date = Today.AddDays(1) }),
      Repo(b).Create(user, new VisitRecord { Date = Today.AddDays(1) }));
    both.Should().OnlyContain(r => r.IsSuccess());
    both[0].Get().Id.Should().Be(both[1].Get().Id);

    (await _db.Visits.CountAsync(x => x.UserId == user)).Should().Be(2);
  }

  [SkippableFact]
  public async Task OfflineBackfill_GapAndBest_FromStoredRows()
  {
    Skip.If(_conn == null, SkipReason);
    var svc = Service();
    var user = await SeedUser();
    var now = Utc(Today, 9, 0);

    // A 4-day run ending 10 days ago, then 9 days off, then today.
    foreach (var d in new[] { -13, -12, -11, -10 })
      await svc.Record(user, Today.AddDays(d), now);
    var back = (await svc.Record(user, Today, now)).Get();
    back.Current.Should().Be(1);
    back.Best.Should().Be(4);
    back.PreviousVisit.Should().Be(Today.AddDays(-10));

    // Yesterday and the day before sync later from the offline queue, in reverse order.
    await svc.Record(user, Today.AddDays(-1), now);
    var synced = (await svc.Record(user, Today.AddDays(-2), now)).Get();
    synced.Current.Should().Be(3);
    synced.Best.Should().Be(4);
    synced.Last7Days.Select(d => d.Ticked).Should().Equal(false, false, false, false, true, true, true);
  }

  [SkippableFact]
  public async Task StoredVacation_BridgesTheGap_AndOtherUsersDoNot()
  {
    Skip.If(_conn == null, SkipReason);
    var svc = Service();
    var user = await SeedUser();
    var other = await SeedUser();
    var now = Utc(Today, 9, 0);
    _db.VacationPeriods.Add(new VacationPeriodData
    { UserId = user, StartDate = Today.AddDays(-3), EndDate = Today.AddDays(-1), Timezone = Singapore });
    _db.VacationPeriods.Add(new VacationPeriodData
    { UserId = other, StartDate = Today.AddDays(-6), EndDate = Today.AddDays(-5), Timezone = Singapore });
    await _db.SaveChangesAsync();

    // Visits Mon to Wed, vacation Thu to Sat, visit Sun.
    foreach (var d in new[] { -6, -5, -4 })
      await svc.Record(user, Today.AddDays(d), now);
    var s = (await svc.Record(user, Today, now)).Get();

    s.Current.Should().Be(4);
    s.Last7Days.Select(d => d.Vacation).Should().Equal(false, false, false, true, true, true, false);
    (await svc.Record(other, Today, now)).Get().Last7Days.Select(d => d.Vacation)
      .Should().Equal(true, true, false, false, false, false, false);
  }

  [SkippableFact]
  public async Task At2359AndMidnight_RecordOnePerLocalDate()
  {
    Skip.If(_conn == null, SkipReason);
    var svc = Service();
    var user = await SeedUser();

    await svc.Record(user, Today, Utc(Today, 23, 59));
    await svc.Record(user, Today, Utc(Today, 23, 59));
    var next = (await svc.Record(user, Today.AddDays(1), Utc(Today.AddDays(1), 0, 0))).Get();

    next.Today.Should().Be(Today.AddDays(1));
    next.Current.Should().Be(2);
    (await _db.Visits.CountAsync(x => x.UserId == user)).Should().Be(2);
  }

  [SkippableFact]
  public async Task Streaks_AreKeptPerUser()
  {
    Skip.If(_conn == null, SkipReason);
    var svc = Service();
    var alice = await SeedUser();
    var bob = await SeedUser();
    var now = Utc(Today, 9, 0);

    await svc.Record(alice, Today.AddDays(-1), now);
    await svc.Record(alice, Today, now);
    await svc.Record(bob, Today, now);

    (await svc.GetStreak(alice, now)).Get().Current.Should().Be(2);
    (await svc.GetStreak(bob, now)).Get().Current.Should().Be(1);
  }

  private sealed class SingaporeToday : IAllowanceService
  {
    public Task<Result<UserMonthWindow>> GetUserMonthWindow(string userId, DateTime? utcNow = null) =>
      throw new NotImplementedException();

    public Task<Result<(string Timezone, DateOnly Today)>> GetUserToday(string userId, DateTime? utcNow = null)
    {
      var tz = TimeZoneInfo.FindSystemTimeZoneById(Singapore);
      var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow ?? DateTime.UtcNow, tz));
      return Task.FromResult<Result<(string, DateOnly)>>((Singapore, today));
    }
  }
}
