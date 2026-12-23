using Domain.Strava;

namespace UnitTest.Strava;

// The words of the Strava done notice, from the "Strava done notification" spec.
public class StravaDoneWordsTests
{
  private static readonly Guid HabitId = Guid.Parse("3f2a9c10-0000-4000-8000-000000000001");
  private static readonly DateOnly Monday = new(2026, 1, 5);

  private static StravaDoneFacts Facts(DateOnly? date = null, string name = "Morning run", string sport = "Run",
    double? distance = 5210, int? time = 1800, bool late = false, int streak = 1, bool staked = false) =>
    new(HabitId, date ?? Monday, name, sport, distance, time, late, streak, staked);

  [Theory]
  [InlineData("Run", 5210d, 1800, "5.2 km run")]
  [InlineData("Run", 10000d, 3000, "10 km run")]
  [InlineData("Yoga", 0d, 2700, "45 min yoga")] // a zero distance falls back to time
  [InlineData("Ride", null, 4800, "1 h 20 min ride")]
  [InlineData("Ride", null, 7200, "2 h ride")]
  [InlineData("Run", null, null, "run")]
  [InlineData("AlpineSki", null, 600, "10 min alpine ski")]
  public void Activity_UsesDistanceThenTimeThenTheSportOnly(string sport, double? distance, int? time, string expected) =>
    StravaDoneWords.Activity(sport, distance, time).Should().Be(expected);

  [Fact]
  public void EverydayMessages_TakeTurnsDayByDay()
  {
    var titles = Enumerable.Range(0, 5).Select(i => StravaDoneWords.Done(Facts(Monday.AddDays(i))).Title).ToList();

    titles.Should().OnlyHaveUniqueItems().And.AllSatisfy(t => t.Should().Contain("Morning run is done"));
    StravaDoneWords.Done(Facts(Monday.AddDays(5))).Title.Should().Be(titles[0]);
    titles.Should().Contain("Wisp: Morning run is done\u00A0🦥");
  }

  [Fact]
  public void SpecialDays_LateBeatsStreakBeatsStake()
  {
    StravaDoneWords.Done(Facts(late: true, streak: 7, staked: true)).Should()
      .Be(("Morning run is done for yesterday", "Your 5.2 km run came in late, but it still counted. Good job."));
    StravaDoneWords.Done(Facts(streak: 7, staked: true)).Should()
      .Be(("7 in a row! Morning run done\u00A0🔥", "Your 5.2 km run made it 7. Great job."));
  }

  [Fact]
  public void Stake_ShowsAboutOneDayInThree_WithoutTheAmount()
  {
    var bodies = Enumerable.Range(0, 30)
      .Select(i => StravaDoneWords.Done(Facts(Monday.AddDays(i), staked: true)).Body).ToList();

    bodies.Count(b => b == "Your 5.2 km run counted, so your stake is safe.").Should().Be(10);
    Enumerable.Range(0, 30).Select(i => StravaDoneWords.Done(Facts(Monday.AddDays(i))).Body)
      .Should().NotContain(b => b.Contains("stake"));
  }

  [Theory]
  [InlineData(2, false)]
  [InlineData(3, true)]
  [InlineData(7, true)]
  [InlineData(8, false)]
  [InlineData(14, true)]
  [InlineData(30, true)]
  [InlineData(50, true)]
  [InlineData(75, false)]
  [InlineData(100, true)]
  [InlineData(150, true)]
  [InlineData(175, false)]
  public void Streak_CheersOnlyOnMilestones(int streak, bool milestone) =>
    StravaDoneWords.Milestone(streak).Should().Be(milestone);

  [Fact]
  public void LongNames_AreCut_SoEveryMessageFits()
  {
    var name = "Run around the whole lake before breakfast";
    var all = Enumerable.Range(0, 15)
      .SelectMany(i => new[]
      {
        Facts(Monday.AddDays(i), name, "MountainBikeRide", 123456, 36000, staked: true),
        Facts(Monday.AddDays(i), name, late: true),
        Facts(Monday.AddDays(i), name, streak: 1050)
      })
      .Select(StravaDoneWords.Done).ToList();

    all.Should().AllSatisfy(m =>
    {
      m.Title.Should().Contain("Run around the whole…");
      m.Title.Length.Should().BeLessThanOrEqualTo(45);
      m.Body.Length.Should().BeLessThanOrEqualTo(90);
    });
  }
}
