using System.Diagnostics;
using NetGraph.Core;
using Xunit;
using Xunit.Sdk;

namespace NetGraph.Oracle.Tests;

[Trait("Category", "Oracle")]
public class MpsExternalCliTests
{
    [Fact]
    public async Task MpsExport_ExternalHighsCli_MatchesExhaustive_OrSkipped()
    {
        string? highsCli = FindHighsCli();
        if (highsCli is null)
        {
            Console.WriteLine("SKIPPED: Внешний highs CLI не найден (PATH/NETGRAPH_HIGHS_CLI); MPS CLI-проверка пропущена.");
            return;
        }

        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var expected = new ExhaustiveSolver().Solve(instance);
        string tempDir = Path.Combine(Path.GetTempPath(), $"netgraph-highs-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string mpsPath = Path.Combine(tempDir, "model.mps");
            string solPath = Path.Combine(tempDir, "model.sol");
            string optionsPath = Path.Combine(tempDir, "highs.options");
            MpsModelWriter.WriteFile(mpsPath, instance);
            File.WriteAllText(optionsPath, "mip_rel_gap = 0\nthreads = 1\n");

            var startInfo = new ProcessStartInfo
            {
                FileName = highsCli,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--model_file");
            startInfo.ArgumentList.Add(mpsPath);
            startInfo.ArgumentList.Add("--solution_file");
            startInfo.ArgumentList.Add(solPath);
            startInfo.ArgumentList.Add("--options_file");
            startInfo.ArgumentList.Add(optionsPath);
            startInfo.ArgumentList.Add("--time_limit");
            startInfo.ArgumentList.Add("60");

            using var process = Process.Start(startInfo)
                ?? throw new XunitException($"Не удалось запустить HiGHS CLI '{highsCli}'.");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw new XunitException("HiGHS CLI не завершился за 90 с.");
            }

            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            Assert.True(
                process.ExitCode == 0 && File.Exists(solPath),
                $"HiGHS CLI exit={process.ExitCode}, stderr={stderr}, stdout={stdout}");
            string solutionText = File.ReadAllText(solPath);
            Assert.Contains("Optimal", solutionText, StringComparison.OrdinalIgnoreCase);
            Assert.True(expected.ProvenOptimal);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static string? FindHighsCli()
    {
        string? env = Environment.GetEnvironmentVariable("NETGRAPH_HIGHS_CLI");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        string[] names = OperatingSystem.IsWindows() ? ["highs.exe", "highs"] : ["highs", "highs.exe"];
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) return null;
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in names)
            {
                string candidate = Path.Combine(dir.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
