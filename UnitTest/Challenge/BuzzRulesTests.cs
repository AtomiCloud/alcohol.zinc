using Domain.Challenge;

namespace UnitTest.Challenge;

// Calm quest pushes: nothing before 8 am in the person's own time, at most 3 buzzes a day across all
// quests, 2 hours apart; pushes are 8 words or fewer.
public class BuzzRulesTests
{
  private static readonly TimeZoneInfo Saigon = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"); // UTC+7

  // A time on 18 March 2027 in Saigon, as UTC.
  private static DateTime At(int hour, int minute = 0) =>
    new DateTime(2027, 3, 18, hour, minute, 0, DateTimeKind.Utc).AddHours(-7);

  [Fact]
  public void BeforeEightInTheMorning_WaitsUntilEight_InTheirOwnTime()
  {
    var d = BuzzRules.Decide(At(7, 59), Saigon, true, []);

    d.Send.Should().BeFalse();
    d.WaitUntilUtc.Should().Be(At(8));
    BuzzRules.Decide(At(8), Saigon, true, []).Should().Be(new PushDecision(true, true, null));
  }

  [Fact]
  public void ASilentPush_AlsoWaitsForEight_ButNeverCountsAsABuzz()
  {
    BuzzRules.Decide(At(6), Saigon, false, []).Send.Should().BeFalse();
    BuzzRules.Decide(At(9), Saigon, false, [At(8, 30), At(9) - TimeSpan.FromMinutes(1)])
      .Should().Be(new PushDecision(true, false, null));
  }

  [Fact]
  public void ABuzzUnderTwoHoursAfterTheLast_WaitsForTheGap()
  {
    var d = BuzzRules.Decide(At(13), Saigon, true, [At(12, 10)]);

    d.Should().Be(new PushDecision(false, false, At(14, 10)));
  }

  [Fact]
  public void AfterThreeBuzzesToday_PushesArriveSilently()
  {
    var d = BuzzRules.Decide(At(20, 30), Saigon, true, [At(8, 30), At(12, 10), At(16)]);

    d.Should().Be(new PushDecision(true, false, null));
  }

  [Fact]
  public void YesterdaysBuzzes_DoNotCountToday()
  {
    // Three buzzes yesterday evening (local), the last more than 2 hours ago: today starts fresh.
    var d = BuzzRules.Decide(At(8, 5), Saigon, true, [At(17).AddDays(-1), At(19).AddDays(-1), At(21).AddDays(-1)]);

    d.Should().Be(new PushDecision(true, true, null));
  }

  [Theory]
  [InlineData("Mia, Sam and 2 others finished", "Sunday crew", "Mia, Sam and 2 others finished", "Sunday crew")]
  [InlineData("Mia, Sam and 2 others finished", "Run club of Saigon", "Mia, Sam and 2 others finished", "")]
  [InlineData("2 quests open now", "Sunday crew needs you", "2 quests open now", "Sunday crew needs you")]
  [InlineData("The very long name of our running club needs you", "Still open today",
    "The very long name of our running club", "")]
  public void Pushes_AreEightWordsOrFewer(string title, string body, string expectedTitle, string expectedBody)
  {
    var (t, b) = ChallengeTexts.Push(title, body);

    (t, b).Should().Be((expectedTitle, expectedBody));
    (ChallengeTexts.Words(t) + ChallengeTexts.Words(b)).Should().BeLessThanOrEqualTo(8);
  }
}
