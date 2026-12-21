namespace App.Modules.Visit.API.V1;

public record RecordVisitReq(
  string Date // the phone's local date in the user's Today time zone, dd-MM-yyyy
);

public record VisitDayRes(
  string Date,
  bool Ticked // in the current run
);

public record VisitStreakRes(
  int Current,
  int Best,
  string Today,
  string? LastVisit,
  string? PreviousVisit, // the visit before LastVisit; the gap is the days off
  List<VisitDayRes> Last7Days // Today - 6 to Today, oldest first
);
