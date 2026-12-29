using CSharp_Result;
using Domain.Habit;

namespace Domain.Check;

public interface ICheckService
{
  // Creates the Pending checks for today and tomorrow (user-local) of every enabled habit.
  Task<Result<int>> OpenUpcoming(DateTime nowUtc);

  // Settles every Pending check whose day has settled (local midnight + the habit's wait,
  // ICheckSettlePolicy): vacation, then freeze, then missed.
  Task<Result<int>> CloseDue(DateTime nowUtc);

  // Delivers settled-check outbox events to stake bindings.
  Task<Result<int>> DispatchEvents(DateTime nowUtc);

  // OpenUpcoming + CloseDue + DispatchEvents.
  Task<Result<int>> Tick(DateTime nowUtc);

  // The one way to complete (or fail) a habit. Settles the check that was open at
  // evidence.OccurredAtUtc. Null when nothing changed (replay, already settled, too late).
  Task<Result<HabitExecutionPrincipal?>> Report(string userId, Guid habitId, Evidence evidence, DateTime? nowUtc = null);

  // The Pending check whose window contains atUtc (clamped to now), created on demand like
  // Report does. Null when that moment's day is settled, unscheduled, or over (past grace).
  Task<Result<CheckPrincipal?>> PendingCheckAt(string userId, Guid habitId, DateTime atUtc, DateTime? nowUtc = null);

  // The user's check covering atUtc when it has settled (any status but Pending), with its
  // execution. Null when that moment's day is still open or no day covers it. NotFound like
  // Report for a habit that isn't the user's, enabled and unpaused.
  Task<Result<SettledDay?>> SettledAt(string userId, Guid habitId, DateTime atUtc);

  // Skips the check that is open now, within the user's monthly skips. CheckDayNotOpenException
  // when there is none to skip (already settled, a repeat skip included, or no day covers now).
  Task<Result<HabitExecutionPrincipal>> Skip(string userId, Guid habitId, string? notes, SkipQuota quota,
    DateTime? nowUtc = null);

  // Undoes a completion tapped in the app: the check of localDate (default: the user's today) is
  // Pending again, without its execution, evidence or events. Already Pending: returned as is.
  // tagged: the habit has an NFC tag, whose taps can't be told apart from app taps, so they
  // can't be undone. CheckNotUndoableException for any other settle, CheckDayLockedException
  // once the day has settled.
  Task<Result<CheckPrincipal>> Undo(string userId, Guid habitId, DateOnly? localDate, bool tagged,
    DateTime? nowUtc = null);

  // Re-times Pending checks after a habit change (days, enabled). Started
  // checks never get a shorter deadline; checks no longer scheduled are removed.
  Task<Result<int>> RetimePending(string? userId, List<Guid>? habitIds, DateTime? nowUtc = null);

  // Moves the user's Pending checks to their new timezone: Start and End follow the phone,
  // earlier or later. Days whose new End (+ grace) has already passed are settled now
  // (vacation, then freeze, then missed) and returned. Settled checks never change.
  Task<Result<List<SettledCheck>>> MoveToTimezone(string userId, DateTime? nowUtc = null);
}

// Told after a user's check changed through Report, Skip or Undo (not the scheduler), so features
// like challenges can update teammates at once. Best effort: a failure never fails the check.
public interface ICheckObserver
{
  Task OnCheckChanged(string userId, Guid habitId, DateOnly localDate, CheckStatus status, DateTime nowUtc);
}

// What a stake tells the registry and the dispatcher about itself. Key names its deliveries
// (penalty, friends); Feature is the plan feature that runs it (stake.money); null means every plan.
public record StakeManifest
{
  public required string Key { get; init; }
  public required string Name { get; init; }
  public string? Feature { get; init; }
}

// A stake plugin: what happens when a habit is missed. Delivery must be idempotent per
// (event, stake); the dispatcher records each delivery so it fires at most once. Losing the
// streak is core logic, not a stake.
public interface IStakeBinding
{
  StakeManifest Manifest { get; }
  bool AppliesTo(CheckEventPrincipal e);
  Task<Result<Unit>> Deliver(CheckEventPrincipal e);
}

public interface IStakeRegistry
{
  IReadOnlyList<IStakeBinding> List();
  IStakeBinding? Get(string key);
}

// Every IStakeBinding registered in DI. Adding a stake is a class plus one registration.
public class StakeRegistry(IEnumerable<IStakeBinding> stakes) : IStakeRegistry
{
  // Duplicate keys throw here, at startup, rather than sharing one delivery record.
  private readonly Dictionary<string, IStakeBinding> _byKey = stakes.ToDictionary(s => s.Manifest.Key);

  public IReadOnlyList<IStakeBinding> List() => [.. _byKey.Values.OrderBy(s => s.Manifest.Key)];

  public IStakeBinding? Get(string key) => _byKey.GetValueOrDefault(key);
}
