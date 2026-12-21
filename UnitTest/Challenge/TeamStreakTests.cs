using Domain.Challenge;

namespace UnitTest.Challenge;

// The team streak rules (A1): the streak grows only when everyone finished; each member's 1 grace
// day holds it once; dates confirm in order once every result is final.
public class TeamStreakTests
{
  private static readonly DateOnly Mon = new(2027, 3, 8);
  private static readonly DateOnly Wed = new(2027, 3, 10);
  private static readonly DateOnly Fri = new(2027, 3, 12);

  private static MemberOutcome Done(string u) => new(u, MemberDayStatus.Done, true);
  private static MemberOutcome Missed(string u) => new(u, MemberDayStatus.Missed, true);
  private static MemberOutcome Protected(string u) => new(u, MemberDayStatus.Protected, true);

  private static (DateOnly, List<MemberOutcome>) Day(DateOnly d, params MemberOutcome[] m) => (d, m.ToList());

  [Fact]
  public void EachMemberHasOneGraceDay_ThenTheNextMissResets()
  {
    // The UX example: the streak is 4. Mia forgets Monday, Sam forgets Wednesday, Mia again Friday.
    var grace = new HashSet<string> { "mia", "sam", "jo" };
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(4, 5, Mon.AddDays(-1)),
      [Day(Mon, Missed("mia"), Done("sam"), Done("jo")),
        Day(Wed, Done("mia"), Missed("sam"), Done("jo")),
        Day(Fri, Missed("mia"), Done("sam"), Done("jo"))], grace);

    verdicts.Select(v => (v.Result, v.StreakAfter)).Should().Equal(
      (DayResult.Held, 4), (DayResult.Held, 4), (DayResult.Reset, 0));
    verdicts[0].GraceUsedBy.Should().Equal("mia");
    verdicts[1].GraceUsedBy.Should().Equal("sam");
    verdicts[2].BestAfter.Should().Be(5, "a reset keeps the best streak");
    grace.Should().Equal("jo");
  }

  [Fact]
  public void SkipsAndFreezesCountAsUnfinished_AndAllWhoMissedNeedAGraceDay()
  {
    // Mia skipped and Sam used a freeze: both need a grace day. Sam has none left, so the streak
    // resets, and Mia's grace day is not spent on a day that reset anyway.
    var grace = new HashSet<string> { "mia", "jo" };
    var v = TeamStreak.ConfirmInOrder(new ChallengeStreak(3, 3, null),
      [Day(Mon, Protected("mia"), Protected("sam"), Done("jo"))], grace).Single();

    v.Result.Should().Be(DayResult.Reset);
    v.GraceUsedBy.Should().BeEmpty();
    grace.Should().BeEquivalentTo(["mia", "jo"]);
  }

  [Fact]
  public void TwoMembersWithGraceMissingTheSameDay_BothSpendIt()
  {
    var grace = new HashSet<string> { "mia", "sam" };
    var v = TeamStreak.ConfirmInOrder(new ChallengeStreak(2, 2, null),
      [Day(Mon, Protected("mia"), Missed("sam"), Done("jo"))], grace).Single();

    (v.Result, v.StreakAfter).Should().Be((DayResult.Held, 2));
    v.GraceUsedBy.Should().BeEquivalentTo(["mia", "sam"]);
  }

  [Fact]
  public void EveryoneFinished_AddsOne_AndRaisesBestOnlyPastIt()
  {
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(4, 5, null),
      [Day(Mon, Done("mia"), Done("sam")), Day(Wed, Done("mia"), Done("sam"))], new HashSet<string>());

    verdicts.Select(v => (v.StreakAfter, v.BestAfter)).Should().Equal((5, 5), (6, 6));
  }

  [Fact]
  public void ALaterDate_NeverConfirmsBeforeAnEarlierOne()
  {
    // Wednesday is all done and final, but Monday still waits for Sam's late Strava proof.
    var stillOpen = new MemberOutcome("sam", MemberDayStatus.Done, Final: false);
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(1, 1, null),
      [Day(Wed, Done("mia"), Done("sam")), Day(Mon, Done("mia"), stillOpen)], new HashSet<string>());

    verdicts.Should().BeEmpty();
  }

  [Fact]
  public void AlreadyConfirmedDates_AreSkipped()
  {
    var verdicts = TeamStreak.ConfirmInOrder(new ChallengeStreak(1, 1, Mon),
      [Day(Mon, Missed("mia"), Done("sam")), Day(Wed, Done("mia"), Done("sam"))], new HashSet<string>());

    verdicts.Single().Date.Should().Be(Wed);
    verdicts.Single().StreakAfter.Should().Be(2);
  }

  [Fact]
  public void SomeoneWhoLeft_CannotEarnTheTeamADay_NorCostAGraceDay()
  {
    var grace = new HashSet<string> { "lee" };
    var left = new MemberOutcome("lee", MemberDayStatus.Missed, true, Departed: true);
    var v = TeamStreak.ConfirmInOrder(new ChallengeStreak(4, 4, null),
      [Day(Mon, Done("mia"), Done("sam"), left)], grace).Single();

    (v.Result, v.StreakAfter).Should().Be((DayResult.Held, 4));
    v.GraceUsedBy.Should().BeEmpty();
    grace.Should().Contain("lee");
  }
}

public class ChallengeTimingTests
{
  // Monday 1 March 2027 at noon in Singapore.
  private static readonly DateTime Now = new(2027, 3, 1, 4, 0, 0, DateTimeKind.Utc);
  private static readonly DateOnly Wed = new(2027, 3, 3);
  private static readonly DateOnly Thu = new(2027, 3, 4);
  private static readonly string[] Daily =
    ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

  [Fact]
  public void TheEarliestMidnightAmongTheTeam_Decides()
  {
    // Wednesday's midnight is 36 hours away in Singapore but 52 in Los Angeles.
    ChallengeTiming.StartsInTime(Wed, ["America/Los_Angeles"], Now).Should().BeTrue();
    ChallengeTiming.StartsInTime(Wed, ["America/Los_Angeles", "Asia/Singapore"], Now).Should().BeFalse();
    ChallengeTiming.StartsInTime(Thu, ["America/Los_Angeles", "Asia/Singapore"], Now).Should().BeTrue();
    ChallengeTiming.EarliestStart(Daily, ["America/Los_Angeles", "Asia/Singapore"], Now).Should().Be(Thu);
  }

  [Fact]
  public void AnOpenLink_AllowsForTheFirstTimeZoneToReachMidnight()
  {
    // Thursday midnight in UTC+14 is Wednesday 10:00 UTC: only 54 hours, fine; Wednesday is not.
    ChallengeTiming.StartsInTime(Thu, [ChallengeRules.EarliestTimezone], Now).Should().BeTrue();
    ChallengeTiming.EarliestStart(["Wednesday", "Friday"], ["America/Los_Angeles", ChallengeRules.EarliestTimezone], Now)
      .Should().Be(new DateOnly(2027, 3, 5));
  }

  [Fact]
  public void JoiningCloses_AtTheEarlierOfAWeekAndTheFirstMidnight()
  {
    ChallengeTiming.JoinDeadline(Thu, ["Asia/Singapore", "America/Los_Angeles"], Now)
      .Should().Be(new DateTime(2027, 3, 3, 16, 0, 0, DateTimeKind.Utc), "Singapore's Thursday starts first");
    ChallengeTiming.JoinDeadline(new DateOnly(2027, 3, 22), ["Asia/Singapore"], Now)
      .Should().Be(Now.AddDays(7));
  }
}

public class ChallengeTextsTests
{
  [Fact]
  public void Names_AndFinishedTitles()
  {
    ChallengeTexts.Names(["Mia"]).Should().Be("Mia");
    ChallengeTexts.Names(["Mia", "Sam"]).Should().Be("Mia and Sam");
    ChallengeTexts.Names(["Mia", "Sam", "Jo"]).Should().Be("Mia, Sam and 1 other");
    ChallengeTexts.Names(["Mia", "Sam", "Jo", "Lee"]).Should().Be("Mia, Sam and 2 others");
    ChallengeTexts.Finished(["Mia", "Sam"]).Should().Be("Mia and Sam finished");
    ChallengeTexts.Finished(["Mia", "Sam", "Jo"]).Should().Be("3 friends finished");
    ChallengeTexts.NudgeQuestion("Walk 20 min").Should().Be("Want to walk 20 min today?");
  }
}
