using System.Net;
using App.Modules.Device;
using Domain.Device;

namespace UnitTest.Device;

// What a failed FCM send does to the token: drop it only when FCM says the token itself is bad, try
// again later when FCM is busy, and fail (log) when the fault is ours. Bodies are FCM's own answers,
// captured from fcm.googleapis.com on 2026-12-29.
public class FcmErrorTests
{
  private const string BadToken = """
    {"error":{"code":400,"message":"The registration token is not a valid FCM registration token","status":"INVALID_ARGUMENT",
    "details":[{"@type":"type.googleapis.com/google.firebase.fcm.v1.FcmError","errorCode":"INVALID_ARGUMENT"},
    {"@type":"type.googleapis.com/google.rpc.BadRequest","fieldViolations":[{"field":"message.token","description":"The registration token is not a valid FCM registration token"}]}]}}
    """;

  private const string BadDataKey = """
    {"error":{"code":400,"message":"Invalid data payload key: from","status":"INVALID_ARGUMENT",
    "details":[{"@type":"type.googleapis.com/google.rpc.BadRequest","fieldViolations":[{"field":"message.data","description":"Invalid data payload key: from"}]},
    {"@type":"type.googleapis.com/google.firebase.fcm.v1.FcmError","errorCode":"INVALID_ARGUMENT"}]}}
    """;

  private const string NotRegistered = """
    {"error":{"code":404,"message":"NotRegistered","status":"NOT_FOUND",
    "details":[{"@type":"type.googleapis.com/google.firebase.fcm.v1.FcmError","errorCode":"UNREGISTERED"}]}}
    """;

  private static PushResult? Classify(HttpStatusCode status, string body, TimeSpan? retryAfter = null) =>
    FcmPushSender.Classify(status, FcmPushSender.ParseError(body), retryAfter);

  private static string Error(int code, string status, string? errorCode)
  {
    var details = errorCode == null ? "" : "{\"errorCode\":\"" + errorCode + "\"}";
    return "{\"error\":{\"code\":" + code + ",\"status\":\"" + status + "\",\"details\":[" + details + "]}}";
  }

  [Fact]
  public void ADeadToken_IsDropped()
  {
    Classify(HttpStatusCode.NotFound, NotRegistered).Should().Be(PushResult.Dead);
    Classify(HttpStatusCode.BadRequest, BadToken).Should().Be(PushResult.Dead);
  }

  [Fact]
  public void ABadMessage_FailsAndKeepsTheToken()
  {
    // Same INVALID_ARGUMENT as a bad token, but the field is ours: every token would be dropped.
    Classify(HttpStatusCode.BadRequest, BadDataKey).Should().BeNull();
    // A foreign token, or every token when the deploy has another landscape's Firebase settings.
    Classify(HttpStatusCode.Forbidden, Error(403, "PERMISSION_DENIED", "SENDER_ID_MISMATCH")).Should().BeNull();
    Classify(HttpStatusCode.Unauthorized, Error(401, "UNAUTHENTICATED", "THIRD_PARTY_AUTH_ERROR")).Should().BeNull();
    Classify(HttpStatusCode.Forbidden, Error(403, "PERMISSION_DENIED", null)).Should().BeNull();
  }

  [Fact]
  public void ABusyFcm_IsTriedAgain_WithItsRetryAfter()
  {
    var after = TimeSpan.FromSeconds(90);
    Classify(HttpStatusCode.TooManyRequests, Error(429, "RESOURCE_EXHAUSTED", "QUOTA_EXCEEDED"), after)
      .Should().Be(PushResult.Retry(after));
    Classify(HttpStatusCode.ServiceUnavailable, Error(503, "UNAVAILABLE", "UNAVAILABLE"))
      .Should().Be(PushResult.Retry());
    Classify(HttpStatusCode.InternalServerError, Error(500, "INTERNAL", "INTERNAL"))
      .Should().Be(PushResult.Retry());
    // A gateway's HTML 502, or our own expired access token: no FCM code, the status decides.
    Classify(HttpStatusCode.BadGateway, "<html>bad gateway</html>").Should().Be(PushResult.Retry());
    Classify(HttpStatusCode.Unauthorized, Error(401, "UNAUTHENTICATED", null)).Should().Be(PushResult.Retry());
  }
}
