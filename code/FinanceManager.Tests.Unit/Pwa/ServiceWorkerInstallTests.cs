using System.ComponentModel;
using System.Diagnostics;

namespace FinanceManager.Tests.Unit.Pwa;

/// <summary>
/// Runs the published service worker's install handler (#1496, #1649) in Node, which the CI runners already have.
/// Skipped on a developer machine without Node; fails in CI.
/// </summary>
public class ServiceWorkerInstallTests
{
    [Theory]
    [InlineData("firstInstall")]
    [InlineData("reusesUnchanged")]
    [InlineData("unchangedHtml")]
    [InlineData("damaged")]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("errorResponse")]
    [InlineData("redirected")]
    [InlineData("unreadable")]
    [InlineData("cacheReadFails")]
    [InlineData("copyFails")]
    [InlineData("storageFull")]
    [InlineData("noSubtleCrypto")]
    [InlineData("hashingFails")]
    [InlineData("leftoverPartialCache")]
    [InlineData("fewAtATime")]
    [InlineData("failedDownload")]
    [InlineData("failedDownloadKeepsExistingCache")]
    [InlineData("cacheDeletedDuringInstall")]
    public async Task Install_EndsInTheExpectedState(string scenario)
    {
        string code = GetCodeDirectory();
        ProcessStartInfo start = new("node")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        start.ArgumentList.Add(Path.Combine(code, "FinanceManager.Tests.Unit", "Pwa", "ServiceWorkerHarness.js"));
        start.ArgumentList.Add(Path.Combine(code, "FinanceManager", "wwwroot", "service-worker.published.js"));
        start.ArgumentList.Add(scenario);

        Process? process = null;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception) when (Environment.GetEnvironmentVariable("CI") is null)
        {
            Assert.Skip("Node is not installed.");
        }

        using (process)
        {
            Assert.NotNull(process);
            Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.True(process.ExitCode == 0, $"{await output}{await error}");
        }
    }

    private static string GetCodeDirectory()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FinanceManager.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the code directory from " + AppContext.BaseDirectory);
    }
}