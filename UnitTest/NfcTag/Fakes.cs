using App.Error.V1;
using App.Utility;
using CSharp_Result;
using Domain.Allowance;
using Domain.Habit;
using Domain.NfcTag;

namespace UnitTest.NfcTag;

// Hand-rolled fakes implementing the real contracts (no Moq, matching the
// UnitTest/Handoff style) for the NfcTagService tests.

public sealed class FakeNfcTagRepository : INfcTagRepository
{
  public Task<Result<HashSet<Guid>>> ListTaggedHabits(string userId) => throw new NotImplementedException();

  public Dictionary<string, NfcTagPrincipal> Tags { get; } = [];
  public Dictionary<(Guid HabitId, DateOnly Date), HabitExecutionPrincipal> Executions { get; } = [];

  public Task<Result<NfcTagPrincipal?>> Get(string tagId)
  {
    Tags.TryGetValue(tagId, out var tag);
    return Task.FromResult<Result<NfcTagPrincipal?>>(tag);
  }

  public Task<Result<NfcTagPrincipal>> Upsert(string tagId, string userId, Guid habitId)
  {
    // Mirrors the real repository: the update path never re-points a tag
    // owned by someone else (defense-in-depth against the claim race).
    if (Tags.TryGetValue(tagId, out var existing) && existing.UserId != userId)
    {
      return Task.FromResult<Result<NfcTagPrincipal>>(
        new EntityConflict("NFC tag is already linked by another user", typeof(NfcTagPrincipal)).ToException());
    }

    var tag = new NfcTagPrincipal
    {
      Id = tagId,
      UserId = userId,
      ClaimedAt = existing?.ClaimedAt ?? DateTime.UtcNow,
      Record = new NfcTagRecord { HabitId = habitId }
    };
    Tags[tagId] = tag;
    return Task.FromResult<Result<NfcTagPrincipal>>(tag);
  }

  public Task<Result<Unit?>> Delete(string tagId, string userId)
  {
    if (Tags.TryGetValue(tagId, out var tag) && tag.UserId == userId)
    {
      Tags.Remove(tagId);
      return Task.FromResult<Result<Unit?>>(new Unit());
    }
    return Task.FromResult<Result<Unit?>>((Unit?)null);
  }

  public Task<Result<HabitExecutionPrincipal?>> GetExecutionForDate(Guid habitId, DateOnly date)
  {
    Executions.TryGetValue((habitId, date), out var exec);
    return Task.FromResult<Result<HabitExecutionPrincipal?>>(exec);
  }
}

public sealed class FakeHabitService : IHabitService
{
  // (userId, habitId) → current version; unknown pairs resolve to null.
  public Dictionary<(string UserId, Guid HabitId), HabitVersionPrincipal> Versions { get; } = [];

  public Task<Result<HabitVersionPrincipal?>> GetCurrentHabitVersion(string userId, Guid habitId)
  {
    Versions.TryGetValue((userId, habitId), out var hv);
    return Task.FromResult<Result<HabitVersionPrincipal?>>(hv);
  }

  public Task<Result<List<HabitVersionPrincipal>>> SearchHabits(HabitSearch habitSearch) =>
    throw new NotImplementedException();

  // No habit-level fields (picture keys) are faked: resolutions carry none.
  public Task<Result<List<HabitPrincipal>>> GetHabits(string userId, List<Guid> habitIds) =>
    Task.FromResult<Result<List<HabitPrincipal>>>(new List<HabitPrincipal>());

  public Task<Result<HabitVersionPrincipal>> Create(string userId, HabitVersionRecord versionRecord, Guid? routineId,
    string? pictureKey = null) =>
    throw new NotImplementedException();

  public Task<Result<HabitVersionPrincipal?>> Update(string userId, Guid habitId, HabitVersionRecord versionRecord, bool enabled,
    string? pictureKey = null) =>
    throw new NotImplementedException();

  public Task<Result<Unit?>> Delete(Guid habitId, string userId) => throw new NotImplementedException();

  public Task<Result<List<Guid>>> Reorder(string userId, List<Guid> habitIds) => throw new NotImplementedException();

  public Task<Result<HabitExecutionPrincipal>> CompleteHabit(string userId, Guid habitId, string? notes) =>
    throw new NotImplementedException();

  public Task<Result<HabitExecutionPrincipal>> SkipHabit(string userId, Guid habitVersionId, string? notes,
    Domain.Allowance.UserMonthWindow month) =>
    throw new NotImplementedException();

  public Task<Result<Domain.Check.CheckPrincipal>> UndoCompletion(string userId, Guid habitVersionId,
    DateOnly? localDate, DateTime? nowUtc = null) =>
    throw new NotImplementedException();

  public Task<Result<List<HabitExecutionPrincipal>>> SearchHabitExecutions(string userId, HabitExecutionSearch habitExecutionSearch) =>
    throw new NotImplementedException();
}

public sealed class FakeAllowanceService(string timezone) : IAllowanceService
{
  public Task<Result<UserMonthWindow>> GetUserMonthWindow(string userId, DateTime? utcNow = null) =>
    throw new NotImplementedException();

  public Task<Result<(string Timezone, DateOnly Today)>> GetUserToday(string userId, DateTime? utcNow = null)
  {
    var tz = TimeZoneInfo.FindSystemTimeZoneById(timezone);
    var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow ?? DateTime.UtcNow, tz));
    return Task.FromResult<Result<(string, DateOnly)>>((timezone, today));
  }
}
