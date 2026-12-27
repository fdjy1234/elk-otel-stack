using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AppLogging.Hosting.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string root = TestApp.CreateDirectory();

    public void Dispose() => Directory.Delete(root, recursive: true);

    private AppLogSettings Load(params (string Name, string? Value)[] settings) =>
        AppLogSettings.Load(
            new ConfigurationBuilder()
                .AddInMemoryCollection(settings.ToDictionary(s => s.Name, s => s.Value))
                .Build(),
            root);

    // A path below an existing file cannot be created, even by root
    private string UnwritableDirectory()
    {
        var file = Path.Combine(root, "file");
        File.WriteAllText(file, "");
        return Path.Combine(file, "log-buffer");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Missing_or_blank_service_name_stops_startup(string? value)
    {
        var e = Assert.Throws<InvalidOperationException>(() => Load(("AppLog:ServiceName", value)));

        Assert.Contains("AppLog:ServiceName", e.Message);
    }

    [Fact]
    public void Defaults()
    {
        var s = Load(("AppLog:ServiceName", "orders"));

        Assert.Equal(
            ("development", new Uri("http://localhost:4318"), LogLevel.Information),
            (s.Environment, s.Endpoint, s.MinimumLevel));
        Assert.Equal(Path.Combine(root, "App_Data", "log-buffer"), s.BufferDirectory);
        Assert.Null(s.BufferError);
    }

    [Fact]
    public void Unknown_environment_stops_startup()
    {
        var e = Assert.Throws<InvalidOperationException>(
            () => Load(("AppLog:ServiceName", "orders"), ("AppLog:Environment", "docker")));

        Assert.Contains("development、staging、production", e.Message);
    }

    // "collector:4318" parses as an address with the scheme "collector"
    [Theory]
    [InlineData("collector:4318")]
    [InlineData("localhost")]
    [InlineData("/v1")]
    [InlineData("ftp://collector")]
    public void Endpoint_that_is_not_http_stops_startup(string value)
    {
        var e = Assert.Throws<InvalidOperationException>(
            () => Load(("AppLog:ServiceName", "orders"), ("AppLog:Endpoint", value)));

        Assert.Contains("AppLog:Endpoint", e.Message);
    }

    [Theory]
    [InlineData("warning", LogLevel.Warning)]
    [InlineData("DEBUG", LogLevel.Debug)]
    public void Minimum_level_ignores_case(string value, LogLevel level) =>
        Assert.Equal(level, Load(("AppLog:ServiceName", "orders"), ("AppLog:MinimumLevel", value)).MinimumLevel);

    [Theory]
    [InlineData("Verbose")]
    [InlineData("9")]
    [InlineData("Debug,Information")]
    public void Unknown_minimum_level_stops_startup(string value)
    {
        var e = Assert.Throws<InvalidOperationException>(
            () => Load(("AppLog:ServiceName", "orders"), ("AppLog:MinimumLevel", value)));

        Assert.Contains("AppLog:MinimumLevel", e.Message);
        Assert.Contains("Trace、Debug、Information、Warning、Error、Critical、None", e.Message);
        Assert.Contains(value, e.Message);
    }

    // Not an error of the file system, but one that the path itself causes
    [Fact]
    public async Task Invalid_buffer_path_does_not_stop_startup() => await AssertStartsWithoutBuffer("log\0buffer");

    [Fact]
    public async Task Unwritable_buffer_does_not_stop_startup()
    {
        var directory = UnwritableDirectory();

        await AssertStartsWithoutBuffer(directory);
    }

    // OpenTelemetry refuses such a directory and would stop the application while it is being built
    [Fact]
    public async Task Buffer_below_a_directory_others_can_write_to_does_not_stop_startup()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix file modes");
        var shared = TestApp.CreateDirectory(Path.Combine(root, "shared"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(shared, File.GetUnixFileMode(shared) | UnixFileMode.GroupWrite);
        }

        await AssertStartsWithoutBuffer(Path.Combine(shared, "log-buffer"));
    }

    private async Task AssertStartsWithoutBuffer(string directory)
    {
        var s = Load(("AppLog:ServiceName", "orders"), ("AppLog:BufferDirectory", directory));

        Assert.Null(s.BufferDirectory);
        Assert.NotNull(s.BufferError);

        var (app, logs) = TestApp.Create(builder => builder.Configuration["AppLog:BufferDirectory"] = directory);
        await using (app)
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
        }

        var warning = Assert.Single(logs, log => log.LogLevel == LogLevel.Warning);
        Assert.Contains("Log buffer directory is not writable", warning.FormattedMessage);
    }

    [Fact]
    public void Buffer_is_private()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no Unix file modes");

        var s = Load(("AppLog:ServiceName", "orders"));

        if (!OperatingSystem.IsWindows())
        {
            // The parents too: with a permissive umask they would be writable by the group
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(ownerOnly, File.GetUnixFileMode(s.BufferDirectory!));
            Assert.Equal(ownerOnly, File.GetUnixFileMode(Path.Combine(root, "App_Data")));
        }
    }

    [Fact]
    public async Task Framework_info_logs_are_not_sent()
    {
        // A category rule, as in appsettings.json, must not bring the framework's logs back
        var (app, logs) = TestApp.Create(
            builder => builder.Configuration["Logging:LogLevel:Microsoft.AspNetCore"] = "Information");
        await using (app)
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            await app.GetTestClient().GetStringAsync("/", TestContext.Current.CancellationToken);
            app.Logger.LogInformation("From the application");
        }

        Assert.Contains(logs, log => log.FormattedMessage == "From the application");
        Assert.DoesNotContain(logs, log =>
            log.CategoryName!.StartsWith("Microsoft.", StringComparison.Ordinal) && log.LogLevel < LogLevel.Warning);
    }

    [Theory]
    [InlineData("Microsoft", false)]
    [InlineData("Microsoft.Extensions.Hosting", false)]
    [InlineData("System", false)]
    [InlineData("System.Net.Http", false)]
    [InlineData("MicrosoftDynamicsSync.Orders", true)]
    [InlineData("SystemIntegration.Orders", true)]
    public async Task Only_framework_categories_are_limited_to_warnings(string category, bool informationSent)
    {
        var (app, logs) = TestApp.Create();
        await using (app)
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);
            logger.LogInformation("Information");
            logger.LogWarning("Warning");
        }

        string[] expected = informationSent ? ["Information", "Warning"] : ["Warning"];
        Assert.Equal(expected, logs.Where(log => log.CategoryName == category).Select(log => log.FormattedMessage));
    }

    [Fact]
    public async Task Starts_when_platform_is_unreachable()
    {
        var (app, _) = TestApp.Create();
        await using (app)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));

            await app.StartAsync(timeout.Token).WaitAsync(timeout.Token);

            Assert.Equal("ok", await app.GetTestClient().GetStringAsync("/", timeout.Token));
        }
    }

    [Fact]
    public async Task Second_AddAppLog_does_nothing()
    {
        var registered = 0;
        var (app, logs) = TestApp.Create(builder =>
        {
            builder.AddAppLog();
            registered = builder.Services.Count;
            builder.AddAppLog();
            Assert.Equal(registered, builder.Services.Count);
        });
        await using (app)
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            await app.GetTestClient().GetStringAsync("/", TestContext.Current.CancellationToken);
        }

        Assert.Single(logs, TestApp.IsRequestLog);
    }
}
