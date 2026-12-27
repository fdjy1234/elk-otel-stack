using AppLogging.Hosting;

namespace SampleWorker;

/// <summary>Runs ProductCountJob at the start and then every Worker:IntervalSeconds, one run at a time.</summary>
public sealed class ProductCountService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly JobRunner _jobs;
    private readonly TimeSpan _interval;

    public ProductCountService(IServiceScopeFactory scopes, JobRunner jobs, IConfiguration configuration)
    {
        _scopes = scopes;
        _jobs = jobs;

        // Checked here, so that a wrong value stops the program at its start
        var value = configuration["Worker:IntervalSeconds"] ?? "30";
        if (!int.TryParse(value, out var seconds) || seconds <= 0)
        {
            throw new InvalidOperationException($"Worker:IntervalSeconds 必須是大於 0 的整數秒數，目前是 {value}");
        }

        _interval = TimeSpan.FromSeconds(seconds);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // A run that takes longer than the interval delays the next one; runs never overlap
        using var timer = new PeriodicTimer(_interval);
        do
        {
            try
            {
                await _jobs.RunAsync(ProductCountJob.Name, RunOnceAsync, stoppingToken);
            }
            catch (Exception)
            {
                // JobRunner has logged how the run ended. A failed run must not stop the service.
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    // A scope for each run, as a request has in a web application
    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProductCountJob>().RunAsync(cancellationToken);
    }
}
