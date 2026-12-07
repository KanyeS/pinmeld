using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>The crawler's key: made once and kept in the file docker compose shares with the crawler's container.</summary>
internal static class CrawlerKeys
{
    public static string Make() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>The key in <paramref name="path"/>, made and written there first when there isn't one.</summary>
    public static string FromFile(string path)
    {
        if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: >= 32 } existing)
        {
            return existing;
        }

        var key = Make();
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}");
        // Readable by the server's group: the crawler's container starts in it to read the key, then leaves it.
        using (var stream = OperatingSystem.IsWindows()
            ? new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)
            : new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead,
            }))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(key);
        }

        File.Move(temporary, path, overwrite: true);
        return key;
    }
}

/// <summary>
/// In development, the crawler runs alongside the server: started once the server is listening (when it's been built, in
/// client/apps/crawler/dist) and stopped with it, so server runs work with nothing to set up. It may visit this server
/// (hosted sites), and the addresses in <c>Pinmeld:SiteMaps:DevCrawlerAllow</c>, though they're on this machine.
/// </summary>
internal sealed partial class DevCrawler(
    IServer server, IHostApplicationLifetime lifetime, IHostEnvironment environment, IOptions<SiteMapOptions> options, ILogger<DevCrawler> logger)
    : IHostedService
{
    private Process? process;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lifetime.ApplicationStarted.Register(Start);
        return Task.CompletedTask;
    }

    private void Start()
    {
        var script = FindCrawler(environment.ContentRootPath);
        if (script is null)
        {
            LogNotBuilt(logger);
            return;
        }

        var address = server.Features.Get<IServerAddressesFeature>()?.Addresses
            .Select(a => new Uri(a.Replace("://+", "://localhost", StringComparison.Ordinal).Replace("://*", "://localhost", StringComparison.Ordinal)
                .Replace("://[::]", "://localhost", StringComparison.Ordinal).Replace("://0.0.0.0", "://localhost", StringComparison.Ordinal)))
            .OrderBy(u => u.Scheme == Uri.UriSchemeHttp ? 0 : 1).FirstOrDefault();
        if (address is null)
        {
            return;
        }

        var allow = new[] { $"localhost:{address.Port}", $"127.0.0.1:{address.Port}" }
            .Concat(options.Value.DevCrawlerAllow.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var start = new ProcessStartInfo("node", [script])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(script)!,
        };
        start.Environment["PINMELD_URL"] = address.GetLeftPart(UriPartial.Authority);
        start.Environment["PINMELD_CRAWLER_KEY"] = options.Value.CrawlerKey;
        start.Environment["PINMELD_CRAWLER_ALLOW"] = string.Join(',', allow);
        start.Environment["PINMELD_CRAWLER_POLL_SECONDS"] = "5";
        try
        {
            process = Process.Start(start);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            LogNoNode(logger, ex.Message);
            return;
        }

        if (process is null)
        {
            return;
        }

        process.OutputDataReceived += (_, e) => Relay(e.Data);
        process.ErrorDataReceived += (_, e) => Relay(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        LogStarted(logger, script);
    }

    private void Relay(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            LogLine(logger, line);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (process is { HasExited: false })
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(cancellationToken);
        }

        process?.Dispose();
    }

    /// <summary>client/apps/crawler/dist/crawler.mjs, looking up from the server's folder; null when it isn't built.</summary>
    internal static string? FindCrawler(string from)
    {
        for (var folder = new DirectoryInfo(from); folder is not null; folder = folder.Parent)
        {
            var script = Path.Combine(folder.FullName, "client", "apps", "crawler", "dist", "crawler.mjs");
            if (File.Exists(script))
            {
                return script;
            }
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Site map crawler not started: build it with `pnpm --filter @pinmeld/crawler build` (in client/) and restart the server")]
    private static partial void LogNotBuilt(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Site map crawler not started: Node couldn't be run ({Reason})")]
    private static partial void LogNoNode(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Site map crawler started: {Script}")]
    private static partial void LogStarted(ILogger logger, string script);

    [LoggerMessage(Level = LogLevel.Information, Message = "crawler: {Line}")]
    private static partial void LogLine(ILogger logger, string line);
}
