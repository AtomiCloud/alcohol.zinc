using Domain.Challenge;

namespace UnitTest.Challenge;

// The group streak rules: grace days are shared by the group (1 per friend each week, new on
// Monday) and a covered miss still grows the streak; first days and rests count only when done.
public class TeamStreakTests
{
  // Monday 8 March 2027.
  private static readonly DateOnly Mon = new(2027, 3, 8);
  private static readonly DateOnly Tue = Mon.AddDays(1);
  private static readonly DateOnly Wed = Mon.AddDays(2);
  private static readonly DateOnly NextMon = Mon.AddDays(7);

  private static MemberOutcome Done(string u) => new(u, MemberDayStatus.Done, true);
  private static MemberOutcome Missed(string u) => new(u, MemberDayStatus.Missed, true);
  private static MemberOutcome Protected(string u) => new(u, MemberDayStatus.Protected, true);

  private static (DateOnly, List<MemberOutcome>) Day(DateOnly d, params MemberOutcome[] m) => (d, m.ToList());

  [Fact]
  public void SharedGraceDays_CoverAnyonesMisses_AndTheStreakStillGrows()
  {
    // 3 friends, so 3 grace days this week. Mia misses Monday and Tuesday, Sam misses Wednesday:
    // the pool covers all three, whoever missed, and the streak grows every day.
    var left = new Dictionary<DateOnly, int> { [Mon] = 3 };
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(4, 4, Mon.AddDays(-1)),
      [Day(Mon, Missed("mia"), Done("sam"), Done("jo")),
        Day(Tue, Missed("mia"), Done("sam"), Done("jo")),
        Day(Wed, Done("mia"), Protected("sam"), Done("jo"))], left);

    verdicts.Select(v => (v.Result, v.StreakAfter, v.GraceUsed)).Should().Equal(
      (DayResult.Covered, 5, 1), (DayResult.Covered, 6, 1), (DayResult.Covered, 7, 1));
    verdicts[^1].BestAfter.Should().Be(7);
    left[Mon].Should().Be(0);
  }

  [Fact]
  public void MoreMissesThanGraceDaysLeft_ResetsWithoutSpendingAny()
  {
    // 1 grace day left, 2 friends missed: it resets, and the leaf is kept for later.
    var left = new Dictionary<DateOnly, int> { [Mon] = 1 };
    var v = TeamStreak.ConfirmInOrder(new ChallengeStreak(9, 12, null),
      [Day(Mon, Missed("mia"), Missed("sam"), Done("jo"))], left).Single();

    (v.Result, v.StreakAfter, v.BestAfter, v.GraceUsed).Should().Be((DayResult.Reset, 0, 12, 0));
    left[Mon].Should().Be(1);
  }

  [Fact]
  public void GraceDays_RenewOnMonday()
  {
    // The week's last leaf goes on Monday; Tuesday's miss resets. The next Monday has new ones.
    var left = new Dictionary<DateOnly, int> { [Mon] = 1, [NextMon] = 2 };
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(1, 1, null),
      [Day(Mon, Missed("mia"), Done("sam")), Day(Tue, Done("mia"), Missed("sam")),
        Day(NextMon, Missed("mia"), Done("sam"))], left);

    verdicts.Select(v => v.Result).Should().Equal(DayResult.Covered, DayResult.Reset, DayResult.Covered);
    verdicts[^1].StreakAfter.Should().Be(1);
  }

  [Fact]
  public void AFirstDayMiss_CostsNothing_ButAFirstDayFinishCounts()
  {
    // Jo joined today: their miss neither resets nor spends a leaf; the rest finishing grows it.
    var left = new Dictionary<DateOnly, int> { [Mon] = 0 };
    var miss = TeamStreak.Confirm(Mon, 3, 3,
      [Done("mia"), Done("sam"), new MemberOutcome("jo", MemberDayStatus.Missed, true, Practice: true)], 0)!;
    var done = TeamStreak.Confirm(Mon, 3, 3,
      [Done("mia"), new MemberOutcome("jo", MemberDayStatus.Done, true, Practice: true)], 0)!;

    (miss.Result, miss.StreakAfter, miss.GraceUsed).Should().Be((DayResult.EveryoneFinished, 4, 0));
    (done.Result, done.StreakAfter).Should().Be((DayResult.EveryoneFinished, 4));
    left[Mon].Should().Be(0);
  }

  [Fact]
  public void OnTheVeryFirstDay_NobodyFinishing_LeavesTheStreakAlone()
  {
    var v = TeamStreak.Confirm(Mon, 0, 0,
      [new MemberOutcome("host", MemberDayStatus.Missed, true, Practice: true),
        new MemberOutcome("mia", MemberDayStatus.Missed, true, Practice: true)], 0)!;

    (v.Result, v.StreakAfter).Should().Be((DayResult.Held, 0));
  }

  [Fact]
  public void ARestingFriend_StopsCounting_UntilTheyCheckIn()
  {
    var resting = new MemberOutcome("jo", MemberDayStatus.Missed, true, Resting: true);
    var back = new MemberOutcome("jo", MemberDayStatus.Done, true, Resting: true);

    TeamStreak.Confirm(Mon, 5, 5, [Done("mia"), resting], 0)!.Should()
      .Be(new DayVerdict(Mon, DayResult.EveryoneFinished, 6, 6, 0));
    TeamStreak.Confirm(Mon, 5, 5, [Missed("mia"), back], 0)!.Result.Should().Be(DayResult.Reset);
  }

  [Fact]
  public void ThreeMissesInARow_MakeAFriendRest_AnythingElseDoesNot()
  {
    var m = MemberDayStatus.Missed;
    TeamStreak.Resting([m, m, m]).Should().BeTrue();
    TeamStreak.Resting([m, m]).Should().BeFalse("only 2 dates so far");
    TeamStreak.Resting([m, m, MemberDayStatus.Protected]).Should().BeFalse("a skip is not being away");
    TeamStreak.Resting([MemberDayStatus.Done, m, m, m]).Should().BeFalse("they checked in last time");
  }

  [Fact]
  public void DatesConfirmInOrder_AndStopAtTheFirstOpenOne()
  {
    var left = new Dictionary<DateOnly, int> { [Mon] = 2 };
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(2, 2, null),
      [Day(Wed, Done("mia"), Done("sam")),
        Day(Mon, Done("mia"), Done("sam")),
        Day(Tue, Done("mia"), new MemberOutcome("sam", MemberDayStatus.Done, false))], left);

    verdicts.Select(v => v.Date).Should().Equal(Mon);
  }

  [Fact]
  public void GracePool_IsOnePerFriendInTheQuestThatWeek()
  {
    // Mia all along, Sam joins on Sunday, Jo left last week, Ana joins next week.
    var members = new (DateOnly, DateOnly?)[]
    {
      (Mon.AddDays(-14), null), (Mon.AddDays(6), null), (Mon.AddDays(-14), Mon.AddDays(-2)), (NextMon, null),
    };

    TeamStreak.GracePool(members, Mon).Should().Be(2);
    TeamStreak.WeekOf(Mon.AddDays(6)).Should().Be(Mon);
  }
}
