namespace App.StartUp.Options;

// Phone pushes through Firebase Cloud Messaging (HTTP v1). Off (Enabled false, or a value below
// empty): nothing is pushed; the Inbox still gets every notification. ServiceAccountJson is the
// Firebase Admin SDK service account key file's text, from the environment
// (Atomi_Firebase__ServiceAccountJson).
public class FirebaseOption
{
  public const string Key = "Firebase";

  public bool Enabled { get; set; } = false;

  // The Firebase project the landscape's apps belong to.
  public string ProjectId { get; set; } = string.Empty;

  public string ServiceAccountJson { get; set; } = string.Empty;

  public bool Configured => Enabled
                            && !string.IsNullOrWhiteSpace(ProjectId)
                            && !string.IsNullOrWhiteSpace(ServiceAccountJson);
}
