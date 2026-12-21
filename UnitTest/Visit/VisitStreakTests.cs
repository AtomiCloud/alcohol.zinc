using CSharp_Result;
using Domain.Exceptions;
using Domain.Visit;
using UnitTest.NfcTag;

namespace UnitTest.Visit;

public sealed class FakeVisitRepository : IVisitRepository
{
  public HashSet<(string UserId, DateOnly Date)> Rows { get; } = [];

  public Task<Result<VisitPrincipal>> Create(string userId, VisitRecord record)
  {
    Rows.Add((userId, record.Date));
    return Task.FromResult<Result<VisitPrincipal>>(new VisitPrincipal
    {
      Id = Guid.NewGuid(), UserId = userId, CreatedAt = DateTime.UtcNow, Record = record
    });
  }

  public Task<Result<List<DateOnly>>> ListDates(string userId) =>
    Task.FromResult<Result<List<DateOnly>>>(Rows.Where(r => r.UserId == userId).Select(r => r.Date).ToList());
}

public class VisitStreakTests
{
  private const string User = "user-1";
  private const string Singapore = "Asia/Singapore"; // UTC+8, no DST
  private static readonly DateOnly Today = new(2026, 12, 21);

  private static DateOnly D(int offset) => Today.AddDays(offset);

  [Fact]
  public void FirstVisitEver_IsDay1()
  {
    var s = VisitStreakCalculator.Compute([Today], Today);

    s.Current.Should().Be(1);
    s.Best.Should().Be(1);
    s.PreviousVisit.Should().BeNull();
    s.Last7Days.Select(d => d.Ticked).Should().Equal(false, false, false, false, false, false, true);
  }

  [Fact]
  public void Gap_RestartsAt1_AndKeepsBest()
  {
    // 4-day run, 9 days off, then today.
    var s = VisitStreakCalculator.Compute([D(-13), D(-12), D(-11), D(-10), Today], Today);

    s.Current.Should().Be(1);
    s.Best.Should().Be(4);
    s.PreviousVisit.Should().Be(D(-10));
  }

  [Fact]
  public void OneDayOff_RestartsAt1()
  {
    var s = VisitStreakCalculator.Compute([D(-3), D(-2), Today], Today);

    s.Current.Should().Be(1);
    s.Best.Should().Be(2);
    s.Last7Days.Select(d => d.Ticked).Should().Equal(false, false, false, false, false, false, true);
  }

  [Fact]
  public void NotYetOpenedToday_KeepsYesterdaysRun()
  {
    var s = VisitStreakCalculator.Compute([D(-2), D(-1)], Today);

    s.Current.Should().Be(2);
    s.Last7Days.Select(d => d.Ticked).Should().Equal(false, false, false, false, true, true, false);
  }

  [Fact]
  public void LastVisitBeforeYesterday_CurrentIs0()
  {
    var s = VisitStreakCalculator.Compute([D(-3), D(-2)], Today);

    s.Current.Should().Be(0);
    s.Best.Should().Be(2);
    s.Last7Days.Should().OnlyContain(d => !d.Ticked);
  }

  [Fact]
  public void BestCanExceedCurrent_AndCurrentCanBeBest()
  {
    var older = VisitStreakCalculator.Compute([D(-20), D(-19), D(-18), D(-2), D(-1), Today], Today);
    older.Current.Should().Be(3);
    older.Best.Should().Be(3);

    var longer = VisitStreakCalculator.Compute([D(-20), D(-19), D(-18), D(-17), D(-16), D(-1), Today], Today);
    longer.Current.Should().Be(2);
    longer.Best.Should().Be(5);
  }

  [Fact]
  public void OutOfOrderAndDuplicateDates_CountByDate()
  {
    // Offline backfill arrives after today's visit, and a retry repeats a date.
    var s = VisitStreakCalculator.Compute([Today, D(-2), D(-1), D(-2)], Today);

    s.Current.Should().Be(3);
    s.Best.Should().Be(3);
  }

  [Fact]
  public async Task SameDayTwice_IsOneVisit()
  {
    var (svc, repo) = Make(Singapore);
    var now = Utc(Today, 9, 0, Singapore);

    await svc.Record(User, Today, now);
    var s = await svc.Record(User, Today, now);

    repo.Rows.Should().HaveCount(1);
    s.Get().Current.Should().Be(1);
  }

  [Fact]
  public async Task OfflineBackfill_AfterToday_ExtendsTheRun()
  {
    var (svc, _) = Make(Singapore);
    var now = Utc(Today, 9, 0, Singapore);

    await svc.Record(User, Today, now);
    (await svc.GetStreak(User, now)).Get().Current.Should().Be(1);
    var s = await svc.Record(User, D(-1), now); // queued offline yesterday

    s.Get().Current.Should().Be(2);
    s.Get().Last7Days.TakeLast(2).Should().OnlyContain(d => d.Ticked);
  }

  [Fact]
  public async Task At2359_TodayIsStillToday_AndAtMidnightTheNewDayCounts()
  {
    var (svc, _) = Make(Singapore);

    // 23:59 local: a visit for today is accepted and today is that date.
    var late = await svc.Record(User, Today, Utc(Today, 23, 59, Singapore));
    late.Get().Today.Should().Be(Today);
    late.Get().Current.Should().Be(1);

    // 00:00 local the next day: the server's today has moved; the new open is day 2.
    var midnight = await svc.Record(User, D(1), Utc(D(1), 0, 0, Singapore));
    midnight.Get().Today.Should().Be(D(1));
    midnight.Get().Current.Should().Be(2);
  }

  [Fact]
  public async Task Day_FollowsTheUsersTimeZone_NotUtc()
  {
    // 23:30 in Los Angeles is already the next day in UTC.
    var (svc, _) = Make("America/Los_Angeles");
    var now = Utc(Today, 23, 30, "America/Los_Angeles");
    DateOnly.FromDateTime(now).Should().Be(D(1));

    var s = await svc.GetStreak(User, now);

    s.Get().Today.Should().Be(Today);
  }

  [Fact]
  public async Task RejectsFarFuture_AcceptsOneDayAhead()
  {
    var (svc, repo) = Make(Singapore);
    var now = Utc(Today, 12, 0, Singapore);

    (await svc.Record(User, D(1), now)).IsSuccess().Should().BeTrue();
    var far = await svc.Record(User, D(2), now);

    far.IsFailure().Should().BeTrue();
    far.FailureOrDefault().Should().BeOfType<InvalidRequestException>();
    repo.Rows.Should().HaveCount(1);
  }

  [Fact]
  public async Task Backfill_Accepts30DaysBack_Rejects31()
  {
    var (svc, repo) = Make(Singapore);
    var now = Utc(Today, 12, 0, Singapore);

    (await svc.Record(User, D(-30), now)).IsSuccess().Should().BeTrue();
    (await svc.Record(User, D(-31), now)).FailureOrDefault().Should().BeOfType<InvalidRequestException>();
    repo.Rows.Should().HaveCount(1);
  }

  private static (VisitService, FakeVisitRepository) Make(string timezone)
  {
    var repo = new FakeVisitRepository();
    return (new VisitService(repo, new FakeAllowanceService(timezone)), repo);
  }

  private static DateTime Utc(DateOnly date, int hour, int minute, string timezone)
  {
    var local = date.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
    return TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.FindSystemTimeZoneById(timezone));
  }
}
