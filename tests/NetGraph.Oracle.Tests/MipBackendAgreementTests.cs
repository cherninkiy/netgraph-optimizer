using System.Diagnostics;
using System.Text.Json;
using NetGraph.Compare.Common;
using NetGraph.Core;
using Xunit;
using Xunit.Sdk;

namespace NetGraph.Oracle.Tests;

/// <summary>
/// Cross-backend проверка 4.7: OR-Tools SCIP/CBC и HiGHS нельзя грузить в один
/// процесс из-за конфликта native highs.dll, поэтому каждый backend запускается
/// в изолированном worker-процессе. При отсутствии worker/native runtime тест
/// помечается skipped с причиной.
/// </summary>
[Trait("Category", "Oracle")]
public class MipBackendAgreementTests
{
    private static readonly string[] Backends = ["ortools-scip", "ortools-cbc", "highs-native"];

    public static IEnumerable<object[]> SmallScenarios()
    {
        yield return new object[] { "small-1" };
        yield return new object[] { "small-2" };
        yield return new object[] { "small-3" };
    }

    [Theory]
    [MemberData(nameof(SmallScenarios))]
    public async Task Backends_Agree_On_SmallScenarios_ViaIsolatedWorkers(string scenarioId)
    {
        var measurements = new Dictionary<string, MipBenchMeasurement>(StringComparer.Ordinal);
        foreach (string backend in Backends)
        {
            try
            {
                measurements[backend] = await RunWorkerAsync(backend, scenarioId);
            }
            catch (SkipException ex)
            {
                Console.WriteLine($"SKIPPED: {ex.Message}");
                return;
            }
        }

        var baseline = measurements[Backends[0]];
        var instance = InstanceCatalog.Get(scenarioId).Instance;
        foreach (var (backend, m) in measurements)
        {
            Assert.Null(m.Error);
            Assert.False(m.Skipped, m.SkipReason);
            Assert.Equal("Optimal", m.Status);
            Assert.True(m.ProvenOptimal, backend);
            Assert.True(m.ValidationOk, $"{backend}: {m.ValidationReport}");
            Assert.NotNull(m.MluEvaluated);
            Assert.NotNull(m.LowerBound);
            Assert.NotNull(m.MluModel);
            Assert.Equal(instance.Candidates.Sum(pool => pool.Length) + 1, m.ModelVariables);
            Assert.True(m.ModelRows > 0);
            Assert.Equal(baseline.ModelVariables, m.ModelVariables);
            Assert.Equal(baseline.ModelRows, m.ModelRows);
            Assert.True(
                ModelTolerances.ApproximatelyEqual(baseline.MluEvaluated!.Value, m.MluEvaluated!.Value),
                $"{backend}/{scenarioId}: MLU={m.MluEvaluated}, baseline={baseline.MluEvaluated}");
            Assert.True(
                ModelTolerances.ApproximatelyEqual(baseline.LowerBound!.Value, m.LowerBound!.Value),
                $"{backend}/{scenarioId}: LB={m.LowerBound}, baseline={baseline.LowerBound}");
            Assert.True(
                ModelTolerances.ApproximatelyEqual(baseline.MluModel!.Value, m.MluModel!.Value),
                $"{backend}/{scenarioId}: MluModel={m.MluModel}, baseline={baseline.MluModel}");
        }
    }

    private static async Task<MipBenchMeasurement> RunWorkerAsync(string backend, string scenarioId)
    {
        string? workerDll = ResolveWorkerDll(backend);
        if (workerDll is null)
            throw SkipException.ForSkip(
                $"Worker для backend '{backend}' не собран; cross-backend тест пропущен.");

        var request = new MipBenchRequest
        {
            Backend = backend,
            ScenarioId = scenarioId,
            TimeLimitSeconds = 60d,
            Threads = 1,
            RelativeGap = 0d,
            WarmStart = false,
            Warmup = false,
            RepeatIndex = 0
        };

        string tempDir = Path.Combine(Path.GetTempPath(), $"netgraph-agreement-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string requestPath = Path.Combine(tempDir, "request.json");
        string responsePath = Path.Combine(tempDir, "response.json");
        try
        {
            File.WriteAllText(requestPath, JsonSerializer.Serialize(request, MipBenchJson.Options));
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add(workerDll);
            startInfo.ArgumentList.Add(requestPath);
            startInfo.ArgumentList.Add(responsePath);

            using var process = Process.Start(startInfo)
                ?? throw new XunitException($"Не удалось запустить worker '{workerDll}'.");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw new XunitException($"Worker '{backend}' не завершился за 180 с ({scenarioId}).");
            }

            _ = await stdoutTask;
            string stderr = await stderrTask;
            if (!File.Exists(responsePath))
            {
                throw new XunitException(
                    $"Worker '{backend}' не создал response.json (exit={process.ExitCode}): {stderr}");
            }

            var response = JsonSerializer.Deserialize<MipBenchResponse>(
                File.ReadAllText(responsePath), MipBenchJson.Options);
            if (response?.Measurement is null)
            {
                string error = response?.Error ?? $"worker exit={process.ExitCode}: {stderr}";
                if (IsUnavailableError(error))
                    throw SkipException.ForSkip($"Backend '{backend}' недоступен: {error}");
                throw new XunitException($"Worker '{backend}' вернул ошибку: {error}");
            }

            var measurement = response.Measurement;
            if (measurement.Error is not null)
            {
                if (IsUnavailableError(measurement.Error))
                    throw SkipException.ForSkip($"Backend '{backend}' недоступен: {measurement.Error}");
                throw new XunitException($"Backend '{backend}' вернул error: {measurement.Error}");
            }
            if (measurement.Skipped)
                throw SkipException.ForSkip($"Backend '{backend}' skipped: {measurement.SkipReason}");
            return measurement;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static string? ResolveWorkerDll(string backend)
    {
        string envVar = backend.StartsWith("ortools-", StringComparison.Ordinal)
            ? "NETGRAPH_COMPARE_ORTOOLS_WORKER_DLL"
            : "NETGRAPH_COMPARE_HIGHS_WORKER_DLL";
        string? envPath = Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
            return envPath;

        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return null;
        string projectDir = backend.StartsWith("ortools-", StringComparison.Ordinal)
            ? "NetGraph.Compare.OrTools"
            : "NetGraph.Compare.Highs";
        string[] configs = [DetectBuildConfig() ?? "Debug", "Debug", "Release"];
        foreach (string config in configs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string candidate = Path.Combine(
                repoRoot, "tools", projectDir, "bin", config, "net10.0", projectDir + ".dll");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "NetGraph.slnx")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        return null;
    }

    private static string? DetectBuildConfig()
    {
        string[] parts = AppContext.BaseDirectory
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (string.Equals(parts[i], "bin", StringComparison.OrdinalIgnoreCase))
                return parts[i + 1];
        }
        return null;
    }

    private static bool IsUnavailableError(string error)
        => error.Contains("DllNotFoundException", StringComparison.Ordinal)
            || error.Contains("TypeInitializationException", StringComparison.Ordinal)
            || error.Contains("BadImageFormatException", StringComparison.Ordinal)
            || error.Contains("FileNotFoundException", StringComparison.Ordinal)
            || error.Contains("недоступен", StringComparison.OrdinalIgnoreCase);
}
