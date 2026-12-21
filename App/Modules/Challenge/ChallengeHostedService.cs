using Domain.Challenge;

namespace App.Modules.Challenge;

// Every 5 minutes: close joining at each deadline (cancel with fewer than 2), confirm finished
// dates in order (team streak, grace days) and release slots whose last check is final.
// Every step is idempotent, so overlapping ticks across pods are safe.
public class ChallengeHostedService(
  IServiceProvider serviceProvider,
  ILogger<ChallengeHostedService> logger
) : IHostedService, IDisposable
{
  private Timer? _timer;
  private readonly SemaphoreSlim _gate = new(1, 1);

  public Task StartAsync(CancellationToken cancellationToken)
  {
    _timer = new Timer(async _ => await DoWork(), null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5));
    logger.LogInformation("ChallengeHostedService started");
    return Task.CompletedTask;
  }

  private async Task DoWork()
  {
    if (!await _gate.WaitAsync(0)) return;
    try
    {
      using var scope = serviceProvider.CreateScope();
      var challenges = scope.ServiceProvider.GetRequiredService<IChallengeService>();
      var res = await challenges.Tick(DateTime.UtcNow);
      if (res.IsFailure()) logger.LogError(res.FailureOrDefault(), "Challenge tick failed");
      else logger.LogInformation("Challenge tick changed {Count}", res.Get());
    }
    catch (Exception e)
    {
      logger.LogError(e, "ChallengeHostedService failed");
    }
    finally
    {
      _gate.Release();
    }
  }

  public Task StopAsync(CancellationToken cancellationToken)
  {
    _timer?.Change(Timeout.Infinite, 0);
    return Task.CompletedTask;
  }

  public void Dispose()
  {
    _timer?.Dispose();
    _gate.Dispose();
  }
}
