using CSharp_Result;
using Domain.Proof;

namespace Domain.Entitlement;

public interface IEntitlementService
{
  // The counted limits; the writing repository enforces each one (see Quota).
  Task<Result<Quota>> HabitQuota(string userId);
  // The habit limit of a given plan, e.g. the one a scheduled downgrade lands on.
  Task<Result<Quota>> HabitQuotaFor(string tier);
  Task<Result<Quota>> SkipQuota(string userId);
  // Challenges at once (challenge slots), separate from the habit limit.
  Task<Result<Quota>> ChallengeQuota(string userId);
  Task<Result<Quota>> VacationWindowQuota(string userId);
  // Not counted: the longest single vacation, in days (both ends included).
  Task<Result<Quota>> VacationMaxDaysQuota(string userId);

  Task<Result<int>> GetFreezeCapForUser(string userId, int userMaxStreak);

  // Re-enabling a habit doesn't change the habit count (disabled habits count), so it only checks.
  Task<Result<Unit>> EnsureHabitsAllowed(string userId);

  // The user's plan must have the plugin's feature (a new binding; a stored one is only suspended).
  Task<Result<Unit>> EnsureProofPluginAllowed(string userId, PluginManifest plugin);
}
