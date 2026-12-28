using App.StartUp.Options;
using Domain.Proof;

namespace App.Modules.Proof.API.V1;

public static class ProofMapper
{
  public static ProofBindingRes ToRes(this ProofBindingPrincipal p, bool suspendedByPlan = false) =>
    new(p.HabitId, p.Record.PluginKey, p.Record.PluginVersion, p.Record.Settings, suspendedByPlan);

  // MinTier is the cheapest configured plan that has the feature, for builds that still read it.
  public static PluginManifestRes ToRes(this PluginManifest m, SubscriptionOption plans) =>
    new(m.Key, m.Name, m.Version, m.Platforms, m.SettingsSchema,
      m.Feature == null
        ? null
        : plans.Tiers.Where(t => t.Value.Features.Contains(m.Feature)).OrderBy(t => t.Value.PriceCents)
          .Select(t => t.Key).FirstOrDefault(),
      m.AlwaysBound, m.Feature, m.Measures);
}
