using System.Text.Json;
using App.Modules.Device;
using Domain.Device;

namespace UnitTest.Device;

// What FCM is asked to send. A data-only push must show and sound nothing on either phone, and reach
// an iPhone as the background push Apple asks for; a shown one keeps its notification.
public class FcmBodyTests
{
  private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

  private static JsonElement Body(PushMessage m) =>
    JsonSerializer.SerializeToElement(FcmPushSender.Body("tok", m, Now)).GetProperty("message");

  private static readonly Dictionary<string, string> Data = new() { ["kind"] = "quest_faces", ["challengeId"] = "c1" };

  [Fact]
  public void DataOnly_ShowsNothing_AndWakesTheIPhoneInTheBackground()
  {
    var m = Body(new PushMessage("Hi", "there", Data, TimeSpan.FromHours(1))
      { DataOnly = true, Silent = false, ThreadId = "q", Category = "QUEST_OPEN", CollapseKey = "faces" });

    m.TryGetProperty("notification", out _).Should().BeFalse();
    m.GetProperty("data").GetProperty("kind").GetString().Should().Be("quest_faces");
    var android = m.GetProperty("android");
    android.TryGetProperty("notification", out _).Should().BeFalse();
    android.GetProperty("priority").GetString().Should().Be("normal");
    var headers = m.GetProperty("apns").GetProperty("headers");
    (headers.GetProperty("apns-push-type").GetString(), headers.GetProperty("apns-priority").GetString())
      .Should().Be(("background", "5"));
    headers.GetProperty("apns-expiration").GetString().Should().Be(Now.AddHours(1).ToUnixTimeSeconds().ToString());
    var aps = m.GetProperty("apns").GetProperty("payload").GetProperty("aps");
    aps.EnumerateObject().Select(p => p.Name).Should().Equal("content-available");
    aps.GetProperty("content-available").GetInt32().Should().Be(1);
  }

  [Fact]
  public void Shown_KeepsItsNotificationSoundAndGroup()
  {
    var m = Body(new PushMessage("2/4 done", "mia and sam", Data, TimeSpan.FromHours(12)) { ThreadId = "q" });

    m.GetProperty("notification").GetProperty("title").GetString().Should().Be("2/4 done");
    m.GetProperty("android").GetProperty("notification").GetProperty("channel_id").GetString().Should().Be("quest");
    m.GetProperty("apns").GetProperty("headers").GetProperty("apns-priority").GetString().Should().Be("10");
    var aps = m.GetProperty("apns").GetProperty("payload").GetProperty("aps");
    (aps.GetProperty("sound").GetString(), aps.GetProperty("thread-id").GetString()).Should().Be(("default", "q"));
  }
}
