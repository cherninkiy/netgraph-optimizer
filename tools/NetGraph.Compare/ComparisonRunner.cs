using System.Diagnostics;
using NetGraph.Compare.Common;
using NetGraph.Core;

namespace NetGraph.Compare;

/// <summary>
/// Оркестратор этапа 6: матрица решателей (Beam, B&amp;B, Exhaustive, MIP) на
/// фиксированных сценариях. MIP выполняется в изолированном worker-процессе
/// (native backend нельзя грузить в процесс оркестратора вместе с Core).
/// </summary>
internal static class ComparisonRunner
{
    private enum SolverKind
    {
        Beam,
        Bnb,
        Exhaustive,
        Mip
    }

    private sealed record SolverConfig
    {
        public SolverKind Kind { get; init; }
        public string Solver { get; init; } = string.Empty;
        public string Variant { get; init; } = string.Empty;
        public string? Mode { get; init; }
        public long? Budget { get; init; }
        public int? Threads { get; init; }
        public int? BeamWidth { get; init; }
        public BranchAndBoundMode? BnbMode { get; init; }
        public string? Note { get; init; }
    }

    private static readonly int[] BeamWidths = [1, 8, 32];
    private static readonly long[] BnbBudgets = [10_000, 100_000, 1_000_000, 10_000_000];
    private const long ParallelBnbBudget = 1_000_000;

    public static async Task<int> RunAsync(ComparisonCliOptions options, TextWriter stdout)
    {
        if (options.ShowHelp)
        {
            stdout.WriteLine(ComparisonCliOptions.HelpText);
            return 0;
        }

        var selectedScenarios = ResolveScenarios(options);
        WorkerInvoker? mipWorker = null;
        var rows = new List<ComparisonRow>();

        for (int repeat = 0; repeat < options.Repeats; repeat++)
        {
            foreach (var scenario in selectedScenarios)
            {
                var configs = BuildConfigs(scenario, options);
                for (int offset = 0; offset < configs.Count; offset++)
                {
                    var config = configs[(offset + repeat) % configs.Count];
                    ComparisonRow row;
                    if (config.Kind == SolverKind.Mip)
                    {
                        mipWorker ??= WorkerInvoker.Create(options.MipBackend);
                        row = await RunMipAsync(options, config, scenario.Id, repeat, mipWorker);
                    }
                    else
                    {
                        row = RunManaged(config, scenario.Id, scenario.Instance, repeat);
                    }
                    rows.Add(row);
                }
            }
        }

        string markdown = ComparisonReportWriter.RenderMarkdown(rows);
        string csv = ComparisonReportWriter.RenderCsv(rows);
        stdout.WriteLine(markdown);

        if (!string.IsNullOrWhiteSpace(options.ExportDirectory))
        {
            Directory.CreateDirectory(options.ExportDirectory);
            string mdPath = Path.Combine(options.ExportDirectory, "optimality-gap.md");
            string csvPath = Path.Combine(options.ExportDirectory, "optimality-gap.csv");
            await File.WriteAllTextAsync(mdPath, markdown);
            await File.WriteAllTextAsync(csvPath, csv);
            stdout.WriteLine();
            stdout.WriteLine($"Markdown: {mdPath}");
            stdout.WriteLine($"CSV:      {csvPath}");
        }

        return 0;
    }

    private static IReadOnlyList<InstanceScenario> ResolveScenarios(ComparisonCliOptions options)
    {
        if (options.Scenarios.Count == 0)
            return InstanceCatalog.All;

        var selected = new List<InstanceScenario>();
        foreach (string id in options.Scenarios)
        {
            var scenario = InstanceCatalog.Find(id)
                ?? throw new ArgumentException($"Сценарий '{id}' не найден в InstanceCatalog.");
            selected.Add(scenario);
        }
        return selected;
    }

    private static List<SolverConfig> BuildConfigs(InstanceScenario scenario, ComparisonCliOptions options)
    {
        var configs = new List<SolverConfig>();

        foreach (int width in BeamWidths)
        {
            configs.Add(new SolverConfig
            {
                Kind = SolverKind.Beam,
                Solver = "beam",
                Variant = $"width={width}",
                Mode = BranchAndBoundMode.Unconstrained.ToString(),
                BeamWidth = width,
                BnbMode = BranchAndBoundMode.Unconstrained
            });
        }

        foreach (long budget in BnbBudgets)
        {
            configs.Add(new SolverConfig
            {
                Kind = SolverKind.Bnb,
                Solver = "bnb",
                Variant = $"budget={budget}",
                Mode = BranchAndBoundMode.Unconstrained.ToString(),
                Budget = budget,
                Threads = 1,
                BnbMode = BranchAndBoundMode.Unconstrained
            });
        }

        int parallelThreads = Math.Max(1, Environment.ProcessorCount);
        configs.Add(new SolverConfig
        {
            Kind = SolverKind.Bnb,
            Solver = "bnb",
            Variant = $"budget={ParallelBnbBudget},threads=proc",
            Mode = BranchAndBoundMode.Unconstrained.ToString(),
            Budget = ParallelBnbBudget,
            Threads = parallelThreads,
            BnbMode = BranchAndBoundMode.Unconstrained,
            Note = "parallel: MaxDegreeOfParallelism=ProcessorCount; non-deterministic"
        });

        if (TryComputeCombinations(scenario.Instance.Candidates, out long combinations)
            && combinations <= ExhaustiveSolver.DefaultMaxCombinations)
        {
            configs.Add(new SolverConfig
            {
                Kind = SolverKind.Exhaustive,
                Solver = "exhaustive",
                Variant = $"combinations={combinations}",
                Mode = BranchAndBoundMode.Unconstrained.ToString()
            });
        }

        configs.Add(new SolverConfig
        {
            Kind = SolverKind.Mip,
            Solver = "mip",
            Variant = $"{options.MipBackend},tl={FormatSeconds(options.MipTimeLimitSeconds)}s",
            Mode = BranchAndBoundMode.Unconstrained.ToString(),
            Threads = options.MipThreads
        });

        return configs;
    }

    private static ComparisonRow RunManaged(
        SolverConfig config, string scenarioId, McfInstance instance, int repeat)
    {
        var sw = Stopwatch.StartNew();
        SolverResult result;
        try
        {
            result = config.Kind switch
            {
                SolverKind.Beam => new SequentialBeamSolver().Solve(instance, new McfSolverOptions
                {
                    BeamWidth = config.BeamWidth
                        ?? throw new InvalidOperationException("BeamWidth должен быть задан явно."),
                    BranchAndBoundMode = config.BnbMode
                        ?? throw new InvalidOperationException("BranchAndBoundMode должен быть задан явно.")
                }),
                SolverKind.Bnb => RunBnb(instance, config),
                SolverKind.Exhaustive => new ExhaustiveSolver().Solve(instance),
                _ => throw new InvalidOperationException($"Неизвестный managed solver kind: {config.Kind}.")
            };
            sw.Stop();
        }
        catch (Exception ex)
        {
            sw.Stop();
            return CreateErrorRow(config, scenarioId, repeat, ex.GetType().Name + ": " + ex.Message);
        }

        var validation = SolutionValidator.Validate(instance, result);
        return new ComparisonRow
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Mode = config.Mode,
            Budget = config.Budget,
            Threads = config.Threads,
            Status = result.Status.ToString(),
            Feasible = result.Feasible,
            ProvenOptimal = result.ProvenOptimal,
            Mlu = ComputeMlu(instance, result),
            LowerBound = Finite(result.LowerBound),
            ElapsedMs = sw.Elapsed.TotalMilliseconds,
            ExploredNodes = result.Stats?.ExploredNodes,
            BudgetExhausted = result.Stats?.BudgetExhausted,
            Validation = validation.IsValid ? "ok" : validation.ToString(),
            Notes = config.Note
        };
    }

    private static SolverResult RunBnb(McfInstance instance, SolverConfig config)
    {
        // Harness обязан требовать явно заданный режим: не подставляем Constrained по умолчанию.
        if (config.BnbMode is null)
            throw new InvalidOperationException("BranchAndBoundMode должен быть явно задан harness'ом.");
        if (config.Budget is null)
            throw new InvalidOperationException("NodeBudget должен быть задан явно для B&B.");
        var solver = new ParallelBranchAndBoundSolver();
        return solver.Solve(instance, new McfSolverOptions
        {
            NodeBudget = config.Budget,
            MaxDegreeOfParallelism = config.Threads ?? 1,
            BranchAndBoundMode = config.BnbMode,
            InitialAssignment = null,
            InitialUpperBound = null
        });
    }

    private static double? ComputeMlu(McfInstance instance, SolverResult result)
    {
        if (result.PathIndices is { } assignment && assignment.Length == instance.Demands.Count)
        {
            var utilization = new float[instance.Graph.LinksCount];
            float mlu = MluEvaluator.Evaluate(instance.Graph, instance.Candidates, assignment, utilization);
            return float.IsFinite(mlu) ? mlu : null;
        }
        return float.IsFinite(result.Mlu) ? result.Mlu : null;
    }

    private static async Task<ComparisonRow> RunMipAsync(
        ComparisonCliOptions options,
        SolverConfig config,
        string scenarioId,
        int repeat,
        WorkerInvoker worker)
    {
        if (worker.WorkerDll is null)
        {
            return CreateSkippedRow(
                config, scenarioId, repeat,
                worker.UnavailableReason ?? "MIP worker недоступен.");
        }

        var request = new MipBenchRequest
        {
            Backend = options.MipBackend,
            ScenarioId = scenarioId,
            TimeLimitSeconds = options.MipTimeLimitSeconds,
            Threads = options.MipThreads,
            RelativeGap = options.RelativeGap,
            WarmStart = false,
            Warmup = false,
            RepeatIndex = repeat
        };

        MipBenchResponse response;
        try
        {
            response = await worker.RunAsync(request);
        }
        catch (Exception ex)
        {
            return CreateErrorRow(config, scenarioId, repeat, ex.GetType().Name + ": " + ex.Message);
        }

        var m = response.Measurement;
        if (m is null)
            return CreateErrorRow(config, scenarioId, repeat, response.Error ?? "worker вернул ошибку без описания.");
        if (m.Skipped)
            return CreateSkippedRow(config, scenarioId, repeat, m.SkipReason ?? "worker вернул skipped без причины.");
        if (m.Error is not null)
            return CreateErrorRow(config, scenarioId, repeat, m.Error);

        string notes =
            $"backend={m.Backend}, version={m.Version}, vars={m.ModelVariables}, rows={m.ModelRows}, " +
            $"termination={m.TerminationReason}";
        return new ComparisonRow
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Mode = config.Mode,
            Budget = null,
            Threads = m.Threads,
            Status = m.Status,
            Feasible = m.Feasible,
            ProvenOptimal = m.ProvenOptimal,
            Mlu = Finite(m.MluEvaluated),
            LowerBound = Finite(m.LowerBound),
            ElapsedMs = Finite(m.SolveMs) ?? Finite(m.EndToEndMs),
            ExploredNodes = null,
            BudgetExhausted = null,
            Validation = m.ValidationOk ? "ok" : (m.ValidationReport ?? "invalid"),
            Notes = notes
        };
    }

    private static ComparisonRow CreateSkippedRow(
        SolverConfig config, string scenarioId, int repeat, string reason)
        => new()
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Mode = config.Mode,
            Budget = config.Budget,
            Threads = config.Threads,
            Skipped = true,
            SkipReason = reason,
            Validation = "skipped"
        };

    private static ComparisonRow CreateErrorRow(
        SolverConfig config, string scenarioId, int repeat, string error)
        => new()
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Mode = config.Mode,
            Budget = config.Budget,
            Threads = config.Threads,
            Error = error,
            Validation = "error"
        };

    private static bool TryComputeCombinations(PathCandidate[][] candidates, out long combinations)
    {
        combinations = 1;
        foreach (var pool in candidates)
        {
            if (pool.Length == 0)
            {
                combinations = 0;
                return true;
            }
            if (combinations > ExhaustiveSolver.DefaultMaxCombinations / pool.Length)
                return false;
            combinations *= pool.Length;
        }
        return true;
    }

    private static double? Finite(double? value)
        => value is double d && double.IsFinite(d) ? d : null;

    private static string FormatSeconds(double seconds)
        => seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
