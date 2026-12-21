using System.ComponentModel;
using System.Text.Json.Serialization;
using NJsonSchema.Annotations;

namespace App.Error.V1;

[Description(
  "This error means Sign in with Apple cannot store the token now: it is not set up on this server, or Apple did not answer. Try again later.")]
public class AppleUnavailable : IDomainProblem
{
  public AppleUnavailable() { }

  public AppleUnavailable(string reason)
  {
    this.Reason = reason;
  }

  [JsonIgnore, JsonSchemaIgnore] public string Id { get; } = "apple_unavailable";
  [JsonIgnore, JsonSchemaIgnore] public string Title { get; } = "Apple Unavailable";
  [JsonIgnore, JsonSchemaIgnore] public string Version { get; } = "v1";

  [JsonIgnore, JsonSchemaIgnore]
  public string Detail { get; } = "Sign in with Apple is unavailable right now.";

  [Description("not_configured (Apple is off on this server) or apple_error (Apple failed or did not answer)")]
  public string Reason { get; } = string.Empty;
}
