using System.Diagnostics;
using System.Text.Json;
using NetGraph.Compare.Common;

namespace NetGraph.Compare;

/// <summary>
/// Запуск одного замера в изолированном worker-процессе. Для OR-Tools и HiGHS
/// используются разные worker-приложения (один native-пакет на процесс).
/// </summary>
internal sealed class WorkerInvoker
{
    private readonly string? _workerDll;

    public string Backend { get; }

    public string? WorkerDll => _workerDll;

    public string? UnavailableReason { get; }

    private WorkerInvoker(string backend, string? workerDll, string? unavailableReason)
    {
        Backend = backend;
        _workerDll = workerDll;
        UnavailableReason = unavailableReason;
    }

    public static WorkerInvoker Create(string backend)
    {
        string? repoRoot = FindRepoRoot();
        string? buildConfig = DetectBuildConfig();
        string projectDir;
        string assemblyName;
        string envVariable;
        if (backend.StartsWith("ortools-", StringComparison.Ordinal))
        {
            projectDir = "NetGraph.Compare.OrTools";
            assemblyName = "NetGraph.Compare.OrTools";
            envVariable = "NETGRAPH_COMPARE_ORTOOLS_WORKER_DLL";
        }
        else if (string.Equals(backend, "highs-native", StringComparison.Ordinal))
        {
            projectDir = "NetGraph.Compare.Highs";
            assemblyName = "NetGraph.Compare.Highs";
            envVariable = "NETGRAPH_COMPARE_HIGHS_WORKER_DLL";
        }
        else
        {
            return new WorkerInvoker(backend, null, $"Неизвестный backend '{backend}'.");
        }

        string? envPath = Environment.GetEnvironmentVariable(envVariable);
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
            return new WorkerInvoker(backend, envPath, null);

        if (repoRoot is null)
        {
            return new WorkerInvoker(
                backend, null,
                $"Не найден корень репозитория (NetGraph.slnx); worker '{assemblyName}' не найден.");
        }

        var configs = new List<string>();
        if (!string.IsNullOrWhiteSpace(buildConfig)) configs.Add(buildConfig);
        foreach (string cfg in new[] { "Debug", "Release" })
            if (!configs.Contains(cfg, StringComparer.OrdinalIgnoreCase)) configs.Add(cfg);

        foreach (string config in configs)
        {
            string candidate = Path.Combine(
                repoRoot, "tools", projectDir, "bin", config, "net10.0", assemblyName + ".dll");
            if (File.Exists(candidate))
                return new WorkerInvoker(backend, candidate, null);
        }

        return new WorkerInvoker(
            backend, null,
            $"Worker '{assemblyName}.dll' не собран (ожидался в tools/{projectDir}/bin/[Debug|Release]/net10.0/). " +
            $"Соберите solution или задайте {envVariable}.");
    }

    public async Task<MipBenchResponse> RunAsync(MipBenchRequest request)
    {
        if (_workerDll is null)
            throw new InvalidOperationException(UnavailableReason ?? "Worker недоступен.");
        if (!File.Exists(_workerDll))
            return new MipBenchResponse { Error = $"Worker не найден: {_workerDll}." };

        string tempDir = Path.Combine(Path.GetTempPath(), $"netgraph-compare-{Guid.NewGuid():N}");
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
            startInfo.ArgumentList.Add(_workerDll);
            startInfo.ArgumentList.Add(requestPath);
            startInfo.ArgumentList.Add(responsePath);

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Не удалось запустить worker-процесс.");

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();

            int timeoutMs = request.TimeLimitSeconds is double seconds
                ? (int)Math.Ceiling(Math.Max(1d, seconds) * 1000d) + 120_000
                : 600_000;
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                try { await process.WaitForExitAsync(); } catch { /* ignore */ }
                return new MipBenchResponse
                {
                    Error = $"worker timeout (>{timeoutMs} ms), backend={request.Backend}, scenario={request.ScenarioId}"
                };
            }

            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            if (!File.Exists(responsePath))
            {
                return new MipBenchResponse
                {
                    Error = $"worker не создал response.json (exit={process.ExitCode}): " +
                            $"stderr={Truncate(stderr)} stdout={Truncate(stdout)}"
                };
            }

            var response = JsonSerializer.Deserialize<MipBenchResponse>(
                File.ReadAllText(responsePath), MipBenchJson.Options);
            if (response is null)
                return new MipBenchResponse { Error = "worker вернул пустой response.json." };
            if (response.Error is null && process.ExitCode != 0)
                return new MipBenchResponse { Error = $"worker exit code {process.ExitCode}: stderr={Truncate(stderr)}" };
            return response;
        }
        catch (Exception ex)
        {
            return new MipBenchResponse { Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private static string Truncate(string value, int max = 400)
        => value.Length <= max ? value : value[..max] + "…";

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
}
