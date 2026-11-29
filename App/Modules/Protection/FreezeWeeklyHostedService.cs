using CSharp_Result;
using Domain.Protection;

namespace App.Modules.Protection;

// Hourly freeze maintenance (starter-weekly-v1): reconciles every user (rollout grants, lapse cuts)
// and evaluates up to four ended weeks each, oldest first. Does nothing before the policy is
// activated. The user's lock and the unique week rows make overlapping pods safe; the gate only
// avoids overlapping work in one pod.
public class FreezeWeeklyHostedService(
  IServiceProvider serviceProvider,
  ILogger<FreezeWeeklyHostedService> logger
) : IHostedService, IDisposable
{
  public const int WeeksPerTick = 4;
  public const int PageSize = 200;

  private Timer? _timer;
  private readonly SemaphoreSlim _gate = new(1, 1);
  private readonly CancellationTokenSource _stopping = new();

  public Task StartAsync(CancellationToken cancellationToken)
  {
    _timer = new Timer(async _ => await DoWork(), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(1));
    logger.LogInformation("FreezeWeeklyHostedService started");
    return Task.CompletedTask;
  }

  public record TickSummary(int Users, int Credited, int WeeksRecorded, int Deferred, int Backlog, int Failures);

  // One pass over all users, page by page. Public for tests.
  public static async Task<Result<TickSummary>> RunOnce(IServiceProvider provider, ILogger logger,
    CancellationToken ct = default)
  {
    using var scope = provider.CreateScope();
    var freezes = scope.ServiceProvider.GetRequiredService<IFreezeCapService>();
    var repo = scope.ServiceProvider.GetRequiredService<IProtectionRepository>();

    var active = await freezes.PolicyActive();
    if (active.IsFailure()) return active.FailureOrDefault();
    if (!active.Get()) return new TickSummary(0, 0, 0, 0, 0, 0);

    int users = 0, credited = 0, weeks = 0, deferred = 0, backlog = 0, failures = 0;
    string? after = null;
    while (!ct.IsCancellationRequested)
    {
      var page = await repo.ListUserIds(after, PageSize);
      if (page.IsFailure()) return page.FailureOrDefault();
      foreach (var userId in page.Get())
      {
        if (ct.IsCancellationRequested) break;
        users++;
        try
        {
          var r = await freezes.EvaluateWeeks(userId, WeeksPerTick);
          if (r.IsFailure())
          {
            failures++;
            logger.LogWarning(r.FailureOrDefault(), "Freeze weekly evaluation failed for {UserId}", userId);
            continue;
          }

          var run = r.Get();
          credited += run.Credited;
          weeks += run.WeeksRecorded;
          if (run.Deferred) deferred++;
          if (run.BacklogLeft) backlog++;
        }
        catch (Exception e)
        {
          // One user's failure must not stop the others.
          failures++;
          logger.LogError(e, "Freeze weekly evaluation threw for {UserId}", userId);
        }
      }

      if (page.Get().Count < PageSize) break;
      after = page.Get()[^1];
    }

    return new TickSummary(users, credited, weeks, deferred, backlog, failures);
  }

  private async Task DoWork()
  {
    if (!await _gate.WaitAsync(0))
    {
      logger.LogInformation("FreezeWeekly previous tick still running; skipping");
      return;
    }
    try
    {
      var res = await RunOnce(serviceProvider, logger, _stopping.Token);
      if (res.IsFailure()) logger.LogError(res.FailureOrDefault(), "FreezeWeekly tick failed");
      else if (res.Get().Users > 0) logger.LogInformation("FreezeWeekly tick {@Summary}", res.Get());
    }
    catch (Exception e)
    {
      logger.LogError(e, "FreezeWeeklyHostedService failed");
    }
    finally
    {
      try { _gate.Release(); }
      catch (ObjectDisposedException) { }
    }
  }

  public Task StopAsync(CancellationToken cancellationToken)
  {
    _timer?.Change(Timeout.Infinite, 0);
    _stopping.Cancel();
    logger.LogInformation("FreezeWeeklyHostedService stopping");
    return Task.CompletedTask;
  }

  public void Dispose()
  {
    _timer?.Dispose();
    _gate.Dispose();
    _stopping.Dispose();
  }
}
