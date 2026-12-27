using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace AppLogging
{
    public static partial class AppLog
    {
        private static readonly ActivitySource Jobs = new ActivitySource("AppLogging.Jobs");
        private static readonly ILogger JobLog = For(typeof(AppLog));

        /// <summary>
        /// Runs one unit of background work. Logs its start, end and failure, and gives everything logged
        /// during the run the same trace.id and app.job_name. Returns false when the work threw.
        /// </summary>
        public static bool RunJob(string name, Action work)
        {
            using (var activity = Jobs.StartActivity(name))
            {
                // These lines are outside the scope, which would add app.job_name a second time
                JobLog.LogInformation("Job {app.job_name} started", name);
                var timer = Stopwatch.StartNew();
                try
                {
                    using (JobLog.BeginScope(new Dictionary<string, object> { ["app.job_name"] = name }))
                    {
                        work();
                    }
                    JobLog.LogInformation("Job {app.job_name} {app.job_result} in {app.job_duration} s",
                        name, "succeeded", Seconds(timer));
                    return true;
                }
                catch (Exception e)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, e.Message);
                    JobLog.LogError(e, "Job {app.job_name} {app.job_result} in {app.job_duration} s",
                        name, "failed", Seconds(timer));
                    return false;
                }
            }
        }

        private static double Seconds(Stopwatch timer) => Math.Round(timer.Elapsed.TotalSeconds, 4);
    }
}
