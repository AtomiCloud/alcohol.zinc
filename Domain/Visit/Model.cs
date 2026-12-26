namespace Domain.Visit;

// A visit is one signed-in app open on a local date (the user's Today time zone).
// It is separate from habit streaks: freezes, skips and vacations never touch it.
public record VisitRecord
{
  public required DateOnly Date { get; init; }
}

public record VisitPrincipal
{
  public required Guid Id { get; init; }
  public required string UserId { get; init; }
  public required DateTime CreatedAt { get; init; }
  public required VisitRecord Record { get; init; }
}

// The visit streak, computed from the user's Visit rows (no stored counters).
public record VisitStreak
{
  // Consecutive visit days ending at LastVisit, or 0 when LastVisit is before yesterday.
  public required int Current { get; init; }
  // The longest run of consecutive visit days ever.
  public required int Best { get; init; }
  public required DateOnly Today { get; init; }
  public DateOnly? LastVisit { get; init; }
  // The visit before LastVisit: the gap between them is the days off before the last visit.
  public DateOnly? PreviousVisit { get; init; }
  // Today - 6 to Today, oldest first. Ticked only for days in the current run.
  public required List<VisitDay> Last7Days { get; init; }
}

// Vacation: the user was on vacation that day. It keeps the run alive but is never Ticked.
public record VisitDay(DateOnly Date, bool Ticked, bool Vacation);
