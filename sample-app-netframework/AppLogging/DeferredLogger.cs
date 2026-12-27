using System;
using Microsoft.Extensions.Logging;

namespace AppLogging
{
    /// <summary>
    /// Finds the real logger at each call. A static field can ask for its logger before
    /// <see cref="AppLog.Start"/> has run, and would otherwise never log anything.
    /// </summary>
    internal sealed class DeferredLogger : ILogger
    {
        private readonly Func<ILogger> find;

        public DeferredLogger(Func<ILogger> find) => this.find = find;

        public IDisposable BeginScope<TState>(TState state) => find().BeginScope(state);

        public bool IsEnabled(LogLevel level) => find().IsEnabled(level);

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception error, Func<TState, Exception, string> format) =>
            find().Log(level, id, state, error, format);
    }
}
