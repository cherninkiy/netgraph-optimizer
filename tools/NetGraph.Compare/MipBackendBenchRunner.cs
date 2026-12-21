using NetGraph.Compare.Common;
using NetGraph.Core;
using NetGraph.Oracle;

namespace NetGraph.Compare;

/// <summary>
/// Оркестратор этапа 4.3: матрица backend × scenario × time_limit × threads ×
/// warm start × repeats, запуск каждого замера в изолированном worker-процессе
/// (чередование порядка между повторами), агрегация median/spread и выгрузка
/// CSV/Markdown.
/// </summary>
internal static class MipBackendBenchRunner
{
    private sealed record BenchConfig(
        string ScenarioId,
        string Backend,
        double TimeLimitSeconds,
        int Threads,
        bool WarmStart);

    public static async Task<int> RunAsync(MipBenchCliOptions options, TextWriter stdout)
    {
        if (options.ShowHelp)
        {
            stdout.WriteLine(MipBenchCliOptions.HelpText);
            return 0;
        }

        var selectedScenarios = ResolveScenarios(options);
        var warmModes = options.IncludeWarmStart ? new[] { false, true } : new[] { false };

        // Валидация численной политики до запуска worker'ов.
        foreach (double timeLimit in options.TimeLimitSeconds)
        {
            foreach (int threads in options.Threads)
            {
                MipNumericalPolicy.Validate(new MipSolveOptions
                {
                    TimeLimit = TimeSpan.FromSeconds(timeLimit),
                    RelativeGap = options.RelativeGap,
                    Threads = threads,
                    NodeLimit = options.NodeLimit
                });
            }
        }

        var configs = new List<BenchConfig>();
        foreach (string scenarioId in selectedScenarios)
        {
            foreach (string backend in options.Backends)
            {
                foreach (double timeLimit in options.TimeLimitSeconds)
                {
                    foreach (int threads in options.Threads)
                    {
                        foreach (bool warmStart in warmModes)
                            configs.Add(new BenchConfig(scenarioId, backend, timeLimit, threads, warmStart));
                    }
                }
            }
        }

        if (configs.Count == 0)
        {
            stdout.WriteLine("Нет конфигураций для прогона.");
            return 0;
        }

        var workers = options.Backends.ToDictionary(
            backend => backend,
            backend => WorkerInvoker.Create(backend),
            StringComparer.Ordinal);

        var rows = new List<MipBenchMeasurement>();
        var skippedWorkers = new HashSet<string>(StringComparer.Ordinal);

        for (int repeat = 0; repeat < options.Repeats; repeat++)
        {
            // Чередование порядка конфигураций/бэкендов между повторами.
            for (int offset = 0; offset < configs.Count; offset++)
            {
                var config = configs[(offset + repeat) % configs.Count];
                var worker = workers[config.Backend];

                if (worker.WorkerDll is null)
                {
                    if (skippedWorkers.Add(config.Backend))
                        rows.Add(CreateSkipped(config, repeat, worker.UnavailableReason ?? "worker недоступен"));
                    continue;
                }

                var request = new MipBenchRequest
                {
                    Backend = config.Backend,
                    ScenarioId = config.ScenarioId,
                    TimeLimitSeconds = config.TimeLimitSeconds,
                    Threads = config.Threads,
                    RelativeGap = options.RelativeGap,
                    NodeLimit = options.NodeLimit,
                    WarmStart = config.WarmStart,
                    WarmStartBeamWidth = options.WarmStartBeamWidth,
                    Warmup = options.Warmup,
                    RepeatIndex = repeat
                };

                MipBenchResponse response;
                try
                {
                    response = await worker.RunAsync(request);
                }
                catch (Exception ex)
                {
                    response = new MipBenchResponse { Error = $"{ex.GetType().Name}: {ex.Message}" };
                }

                if (response.Measurement is not null)
                {
                    rows.Add(response.Measurement);
                }
                else
                {
                    rows.Add(CreateError(config, repeat, response.Error ?? "worker вернул ошибку без описания"));
                }
            }
        }

        string markdown = BenchReportWriter.RenderMarkdown(rows);
        string csv = BenchReportWriter.RenderCsv(rows);
        stdout.WriteLine(markdown);

        if (!string.IsNullOrWhiteSpace(options.ExportDirectory))
        {
            string exportDirectory = ExportPath.WithTimestamp(options.ExportDirectory);
            Directory.CreateDirectory(exportDirectory);
            string mdPath = Path.Combine(exportDirectory, "mip-backends.md");
            string csvPath = Path.Combine(exportDirectory, "mip-backends.csv");
            await File.WriteAllTextAsync(mdPath, markdown);
            await File.WriteAllTextAsync(csvPath, csv);
            stdout.WriteLine();
            stdout.WriteLine($"Export dir: {exportDirectory}");
            stdout.WriteLine($"Markdown:   {mdPath}");
            stdout.WriteLine($"CSV:        {csvPath}");
        }

        return 0;
    }

    private static IReadOnlyList<string> ResolveScenarios(MipBenchCliOptions options)
    {
        if (options.Scenarios.Count == 0)
            return InstanceCatalog.All.Select(s => s.Id).ToArray();

        foreach (string id in options.Scenarios)
        {
            if (InstanceCatalog.Find(id) is null)
                throw new ArgumentException($"Сценарий '{id}' не найден в InstanceCatalog.");
        }
        return options.Scenarios;
    }

    private static MipBenchMeasurement CreateSkipped(BenchConfig config, int repeat, string reason)
        => CreateError(config, repeat, reason) with
        {
            Error = null,
            Skipped = true,
            SkipReason = reason
        };

    private static MipBenchMeasurement CreateError(BenchConfig config, int repeat, string error)
        => new()
        {
            Backend = config.Backend,
            ScenarioId = config.ScenarioId,
            RepeatIndex = repeat,
            TimeLimitSeconds = config.TimeLimitSeconds,
            Threads = config.Threads,
            WarmStartRequested = config.WarmStart,
            NodeLimit = null,
            Error = error
        };
}
