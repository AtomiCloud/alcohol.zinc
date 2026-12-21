using System.ComponentModel;
using System.Text.Json.Serialization;
using NJsonSchema.Annotations;

namespace App.Error.V1;

[Description(
  "This error means Apple refused the authorization code: it expired (codes last 5 minutes), was already used, or belongs to another app. Sign in with Apple again for a new code.")]
public class AppleCodeRejected : IDomainProblem
{
  [JsonIgnore, JsonSchemaIgnore] public string Id { get; } = "apple_code_rejected";
  [JsonIgnore, JsonSchemaIgnore] public string Title { get; } = "Apple Code Rejected";
  [JsonIgnore, JsonSchemaIgnore] public string Version { get; } = "v1";

  [JsonIgnore, JsonSchemaIgnore]
  public string Detail { get; } = "Apple refused the authorization code. Sign in with Apple again.";
}
