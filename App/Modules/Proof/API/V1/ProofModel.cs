namespace App.Modules.Proof.API.V1;

// Settings is a JSON object as text; its shape is the plugin's SettingsSchema.
public record BindProofReq(
  string PluginKey,
  string Settings
);

// A habit with no binding reports the manual proof. SuspendedByPlan: the binding is stored but the
// user's plan doesn't run it (Strava on Free); Check in proves the habit until an upgrade.
public record ProofBindingRes(
  Guid HabitId,
  string PluginKey,
  int PluginVersion,
  string Settings,
  bool SuspendedByPlan = false
);

public record PluginManifestRes(
  string Key,
  string Name,
  int Version,
  string[] Platforms,
  string SettingsSchema,
  string? MinTier,   // cheapest plan with Feature; kept for old app builds
  bool AlwaysBound,
  string? Feature,   // plan feature key that runs it ("proof.strava"); null = every plan
  string[] Measures  // what it can prove: done, count, time, distance (the app greys out the rest)
);
