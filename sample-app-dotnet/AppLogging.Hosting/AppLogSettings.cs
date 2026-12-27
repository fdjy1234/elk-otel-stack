using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace AppLogging.Hosting;

/// <summary>The AppLog section of the configuration, checked and with defaults applied.</summary>
internal sealed record AppLogSettings(
    string ServiceName,
    string Environment,
    Uri Endpoint,
    LogLevel MinimumLevel,
    string? BufferDirectory,
    Exception? BufferError)
{
    private static readonly string[] Environments = ["development", "staging", "production"];

    public static AppLogSettings Load(IConfiguration configuration, string contentRoot)
    {
        string? Setting(string name) =>
            configuration["AppLog:" + name] is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

        var serviceName = Setting("ServiceName")
            ?? throw new InvalidOperationException("缺少設定 AppLog:ServiceName（系統名稱）");
        var environment = Setting("Environment") ?? "development";
        if (!Environments.Contains(environment))
        {
            throw new InvalidOperationException(
                $"AppLog:Environment 只能是 {string.Join('、', Environments)}，目前是 {environment}");
        }
        var address = Setting("Endpoint") ?? "http://localhost:4318";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"AppLog:Endpoint 必須是 http 或 https 的完整網址，目前是 {address}");
        }
        // By name: Enum.Parse also takes numbers and combinations
        var level = Setting("MinimumLevel") ?? "Information";
        var levels = Enum.GetNames<LogLevel>();
        if (!levels.Contains(level, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"AppLog:MinimumLevel 只能是 {string.Join('、', levels)}，目前是 {level}");
        }
        var minimumLevel = Enum.Parse<LogLevel>(level, ignoreCase: true);

        var buffer = Path.Combine(contentRoot, Setting("BufferDirectory") ?? Path.Combine("App_Data", "log-buffer"));
        var bufferError = PrepareBuffer(buffer);

        return new AppLogSettings(
            serviceName, environment, endpoint, minimumLevel, bufferError == null ? buffer : null, bufferError);
    }

    // A log buffer that cannot be written must not stop the application from starting
    private static Exception? PrepareBuffer(string directory)
    {
        try
        {
            CreatePrivateDirectory(Path.GetFullPath(directory));
            var probe = Path.Combine(directory, Path.GetRandomFileName());
            File.WriteAllText(probe, "");
            File.Delete(probe);
            CheckWithOpenTelemetry(directory);
            return null;
        }
        catch (Exception e) // whatever is wrong with the path, or with what OpenTelemetry thinks of it
        {
            return e;
        }
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else if (!Directory.Exists(directory))
        {
            // One level at a time: the mode applies to the last one only, and OpenTelemetry also refuses
            // a buffer whose parents others can write to
            if (Path.GetDirectoryName(directory) is { } parent)
            {
                CreatePrivateDirectory(parent);
            }
            Directory.CreateDirectory(
                directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // OpenTelemetry refuses a directory that others can write to, or that is below one (/tmp for example), by
    // throwing while the application is being built. Building a throwaway exporter finds that out here.
    private static void CheckWithOpenTelemetry(string directory)
    {
        using var provider = Sdk.CreateTracerProviderBuilder()
            .ConfigureServices(services => services.AddSingleton<IConfiguration>(
                new ConfigurationBuilder().AddInMemoryCollection(DiskRetrySettings(directory)).Build()))
            .AddOtlpExporter()
            .Build();
    }

    /// <summary>What makes OpenTelemetry keep in a directory what it could not send.</summary>
    public static Dictionary<string, string?> DiskRetrySettings(string directory) => new()
    {
        ["OTEL_DOTNET_EXPERIMENTAL_OTLP_RETRY"] = "disk",
        ["OTEL_DOTNET_EXPERIMENTAL_OTLP_DISK_RETRY_DIRECTORY_PATH"] = directory,
    };
}
