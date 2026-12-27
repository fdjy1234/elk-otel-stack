using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace AppLogging.Hosting;

/// <summary>Wraps one run of background work: a trace of its own, and one line that says how it ended.</summary>
public sealed class JobRunner(ILogger<JobRunner> logger)
{
    internal const string SourceName = "AppLogging.Hosting.Jobs";

    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>
    /// Runs the work once. Whatever it throws reaches the caller. It counts as canceled only when
    /// <paramref name="cancellationToken"/> asked for that. The host must have been started, otherwise a run has
    /// no trace.
    /// </summary>
    public async Task RunAsync(
        string jobName, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        // Not part of whatever trace started the run. The caller keeps its own: an async method's change to
        // Activity.Current does not flow back.
        Activity.Current = null;
        using var activity = Source.StartActivity(jobName);
        using var scope = logger.BeginScope("Job {app.job_name}", jobName); // for everything the work logs
        var started = Stopwatch.GetTimestamp();

        try
        {
            await work(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogResult(LogLevel.Information, null, jobName, "canceled", started);
            throw;
        }
        catch (Exception e)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.AddException(e);
            LogResult(LogLevel.Error, e, jobName, "failed", started);
            throw;
        }

        LogResult(LogLevel.Information, null, jobName, "succeeded", started);
    }

    private void LogResult(LogLevel level, Exception? error, string jobName, string result, long started) =>
        logger.Log(
            level, error, "Job {app.job_name} {app.job_result} in {app.job_duration} s",
            jobName, result, Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 4));
}
