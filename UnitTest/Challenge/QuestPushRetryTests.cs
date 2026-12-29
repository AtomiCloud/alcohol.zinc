using Domain.Challenge;

namespace UnitTest.Challenge;

// A push FCM could not take waits 1, 2, 4, 8, 16 minutes (FCM's Retry-After when longer, at most an
// hour), then is given up.
public class QuestPushRetryTests
{
  private static readonly DateTime Now = new(2027, 3, 18, 2, 0, 0, DateTimeKind.Utc);

  [Fact]
  public void WaitsTwiceAsLongEachTime_ThenGivesUp()
  {
    Enumerable.Range(0, 5).Select(r => QuestPushRetry.Next(Now, r, null) - Now)
      .Should().Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4),
        TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(16)]);
    QuestPushRetry.Next(Now, 5, null).Should().BeNull();
  }

  [Fact]
  public void HonorsALongerRetryAfter_ButNeverWaitsOverAnHour()
  {
    QuestPushRetry.Next(Now, 0, TimeSpan.FromMinutes(10)).Should().Be(Now.AddMinutes(10));
    QuestPushRetry.Next(Now, 3, TimeSpan.FromSeconds(30)).Should().Be(Now.AddMinutes(8));
    QuestPushRetry.Next(Now, 0, TimeSpan.FromHours(3)).Should().Be(Now.AddHours(1));
  }
}
