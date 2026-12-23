using App.Modules.Check.Data;
using App.Modules.Configurations.Data;
using App.Modules.Friend.Data;
using App.Modules.Habit.Data;
using App.Modules.Users.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Friend;
using IntTest.Penalty;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Friend;

// GET Friend/{userId}/today against a real Postgres: each person's counts are for their own local
// today, friends only, counts only (no habit names or stakes reach the response).
public class CircleTodayTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed circle tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(CircleTodayTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  // 20:00 UTC on Wed 25 Nov: still the 25th in UTC, already Thu 26th in Singapore.
  private static readonly DateTime Now = new(2026, 11, 25, 20, 0, 0, DateTimeKind.Utc);
  private static readonly DateOnly Wed = new(2026, 11, 25);
  private static readonly DateOnly Thu = new(2026, 11, 26);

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

  private FriendService Service() => new(new FriendRepository(_db, NullLogger<FriendRepository>.Instance), null!,
    NullLogger<FriendService>.Instance);

  private async Task<string> User(string name, string timezone)
  {
    _db.Users.Add(new UserData { Id = name, Username = name, Email = $"{name}@test.local" });
    _db.Configurations.Add(new ConfigurationData { UserId = name, Timezone = timezone });
    await _db.SaveChangesAsync();
    return name;
  }

  private async Task Befriend(string a, string b)
  {
    _db.Friendships.Add(new FriendshipData { UserId = a, FriendUserId = b });
    _db.Friendships.Add(new FriendshipData { UserId = b, FriendUserId = a });
    await _db.SaveChangesAsync();
  }

  private async Task Checks(string userId, DateOnly date, bool deleted, params HabitCheckStatusData[] statuses)
  {
    foreach (var status in statuses)
    {
      var habitId = Guid.NewGuid();
      _db.Habits.Add(new HabitData
      {
        Id = habitId, UserId = userId, Version = 1, Enabled = true, DeletedAt = deleted ? DateTime.UtcNow : null
      });
      var opens = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
      _db.HabitChecks.Add(new HabitCheckData
      {
        HabitId = habitId, LocalDate = date, Timezone = "UTC", OpensAtUtc = opens, DeadlineUtc = opens.AddDays(1),
        Status = status
      });
    }

    await _db.SaveChangesAsync();
  }

  [SkippableFact]
  public async Task CircleToday_EachPersonsOwnToday_FriendsOnly_SkipAndVacationNotScheduled()
  {
    Skip.If(_conn == null, SkipReason);
    var me = await User("me", "UTC");
    var zed = await User("zed", "Asia/Singapore");
    var amy = await User("amy", "UTC");
    var stranger = await User("stranger", "UTC");
    await Befriend(me, zed);
    await Befriend(me, amy);

    await Checks(me, Wed, false, HabitCheckStatusData.Done, HabitCheckStatusData.Pending, HabitCheckStatusData.Skipped);
    await Checks(me, Wed, true, HabitCheckStatusData.Missed); // a deleted habit no longer shows
    // zed's Wednesday is their yesterday; only Thursday counts.
    await Checks(zed, Wed, false, HabitCheckStatusData.Done, HabitCheckStatusData.Done);
    await Checks(zed, Thu, false, HabitCheckStatusData.Done, HabitCheckStatusData.Vacation, HabitCheckStatusData.Missed);
    await Checks(stranger, Wed, false, HabitCheckStatusData.Done);

    var circle = (await Service().ListCircleToday(me, Now)).Get();

    circle.Should().Equal(
      new CircleProgress(new FriendUser(me, me), true, Wed, 1, 2),
      new CircleProgress(new FriendUser(amy, amy), false, Wed, 0, 0),
      new CircleProgress(new FriendUser(zed, zed), false, Thu, 1, 2));
  }
}
