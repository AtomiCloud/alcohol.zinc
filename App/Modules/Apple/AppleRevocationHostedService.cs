using App.StartUp.Options;
using Domain.Apple;
using Microsoft.Extensions.Options;

namespace App.Modules.Apple;

// Retries the Apple revokes that failed at account deletion (AppleService.RetryRevocation), with
// backoff, until Apple accepts or MaxAttempts runs out. Idle while Apple is not configured.
public class AppleRevocationHostedService(
  IServiceProvider serviceProvider,
  IOptionsMonitor<AppleOption> options,
  ILogger<AppleRevocationHostedService> logger
) : IHostedService, IDisposable
{
  // Hides a claimed row from other pods while this one calls Apple.
  private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
  private Timer? _timer;
  private readonly SemaphoreSlim _gate = new(1, 1);

  public Task StartAsync(CancellationToken cancellationToken)
  {
    _timer = new Timer(async _ => await DoWork(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    logger.LogInformation("AppleRevocationHostedService started");
    return Task.CompletedTask;
  }

  private async Task DoWork()
  {
    if (!options.CurrentValue.Configured) return;
    if (!await _gate.WaitAsync(0)) return;
    try
    {
      using var scope = serviceProvider.CreateScope();
      var queue = scope.ServiceProvider.GetRequiredService<IAppleRevocationRepository>();
      var service = scope.ServiceProvider.GetRequiredService<IAppleService>();
      var claimed = await queue.Claim(batchSize: 50, Lease);
      if (claimed.IsFailure())
      {
        logger.LogError(claimed.FailureOrDefault(), "Apple revocation claim failed");
        return;
      }

      foreach (var item in claimed.Get())
      {
        try
        {
          await service.RetryRevocation(item, options.CurrentValue.MaxAttempts);
        }
        catch (Exception e)
        {
          // One bad row must not stop the batch; it is tried again after its lease.
          logger.LogError(e, "Apple revocation {Id} threw (attempt {Attempts})", item.Id, item.Attempts);
        }
      }
    }
    catch (Exception e)
    {
      logger.LogError(e, "AppleRevocationHostedService failed");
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
