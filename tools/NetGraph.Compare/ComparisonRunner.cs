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
        public string? Role { get; init; }
        public string? Backend { get; init; }
        public string? Mode { get; init; }
        public long? Budget { get; init; }
        public int? Threads { get; init; }
        public double? TimeLimitSeconds { get; init; }
        public double? RelativeGap { get; init; }
        public int? BeamWidth { get; init; }
        public BranchAndBoundMode? BnbMode { get; init; }
        public bool GapEligible { get; init; } = true;
        public string? Note { get; init; }
    }

    private static readonly int[] BeamWidths = [1, 8, 32];
    private static readonly long[] BnbBudgets = [10_000, 100_000, 1_000_000, 10_000_000];
    private const double SmallMipTimeLimitSeconds = 5d;

    public static async Task<int> RunAsync(ComparisonCliOptions options, TextWriter stdout)
    {
        if (options.ShowHelp)
        {
            stdout.WriteLine(ComparisonCliOptions.HelpText);
            return 0;
        }

        var selectedScenarios = ResolveScenarios(options);
        var mipWorkers = new Dictionary<string, WorkerInvoker>(StringComparer.Ordinal);
        var rows = new List<ComparisonRow>();

        for (int repeat = 0; repeat < options.Repeats; repeat++)
        {
            foreach (var scenario in selectedScenarios)
            {
                var configs = BuildConfigs(scenario, options);
                ValidateConfigs(configs);
                for (int offset = 0; offset < configs.Count; offset++)
                {
                    var config = configs[(offset + repeat) % configs.Count];
                    ComparisonRow row;
                    if (config.Kind == SolverKind.Mip)
                    {
                        string backend = config.Backend ?? options.MipBackend;
                        if (!mipWorkers.TryGetValue(backend, out var worker))
                        {
                            worker = WorkerInvoker.Create(backend);
                            mipWorkers[backend] = worker;
                        }
                        row = await RunMipAsync(config, scenario.Id, repeat, worker);
                    }
                    else
                    {
                        row = RunManaged(config, scenario.Id, scenario.Instance, repeat);
                    }
                    rows.Add(row);
                }
            }
        }

        var rowsWithGaps = AddGapMetrics(rows);
        string markdown = ComparisonReportWriter.RenderMarkdown(rowsWithGaps);
        string csv = ComparisonReportWriter.RenderCsv(rowsWithGaps);
        stdout.WriteLine(markdown);

        if (!string.IsNullOrWhiteSpace(options.ExportDirectory))
        {
            string exportDirectory = ExportPath.WithTimestamp(options.ExportDirectory);
            Directory.CreateDirectory(exportDirectory);
            string mdPath = Path.Combine(exportDirectory, "optimality-gap.md");
            string csvPath = Path.Combine(exportDirectory, "optimality-gap.csv");
            await File.WriteAllTextAsync(mdPath, markdown);
            await File.WriteAllTextAsync(csvPath, csv);
            stdout.WriteLine();
            stdout.WriteLine($"Export dir: {exportDirectory}");
            stdout.WriteLine($"Markdown:   {mdPath}");
            stdout.WriteLine($"CSV:        {csvPath}");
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

        int parallelThreads = Math.Max(1, Environment.ProcessorCount);
        foreach (long budget in BnbBudgets)
        {
            configs.Add(new SolverConfig
            {
                Kind = SolverKind.Bnb,
                Solver = "bnb",
                Variant = $"budget={budget},threads=1",
                Mode = BranchAndBoundMode.Unconstrained.ToString(),
                Budget = budget,
                Threads = 1,
                BnbMode = BranchAndBoundMode.Unconstrained
            });
            configs.Add(new SolverConfig
            {
                Kind = SolverKind.Bnb,
                Solver = "bnb",
                Variant = $"budget={budget},threads=proc",
                Mode = BranchAndBoundMode.Unconstrained.ToString(),
                Budget = budget,
                Threads = parallelThreads,
                BnbMode = BranchAndBoundMode.Unconstrained,
                Note = "parallel: MaxDegreeOfParallelism=ProcessorCount; non-deterministic"
            });
        }

        if (ShouldIncludeConstrained(scenario))
        {
            foreach (long budget in BnbBudgets)
            {
                configs.Add(new SolverConfig
                {
                    Kind = SolverKind.Bnb,
                    Solver = "bnb",
                    Variant = $"budget={budget},mode=Constrained",
                    Mode = BranchAndBoundMode.Constrained.ToString(),
                    Budget = budget,
                    Threads = 1,
                    BnbMode = BranchAndBoundMode.Constrained,
                    GapEligible = false,
                    Note = "Constrained: only feasible instances; excluded from gap to MIP/Beam; not for overload"
                });
            }
        }

        if (TryComputeCombinations(scenario.Instance.Candidates, out long combinations)
            && combinations <= ExhaustiveSolver.DefaultMaxCombinations)
        {
            configs.Add(new SolverConfig
            {
                Kind = SolverKind.Exhaustive,
                Solver = "exhaustive",
                Variant = $"combinations={combinations}",
                Mode = BranchAndBoundMode.Unconstrained.ToString(),
                BnbMode = BranchAndBoundMode.Unconstrained
            });
        }

        AddMipConfig(
            configs, options.MipBackend, options.MipTimeLimitSeconds, options.RelativeGap,
            options.MipThreads, "role=primary");
        if (Math.Abs(options.MipTimeLimitSeconds - SmallMipTimeLimitSeconds) > 1e-9)
        {
            AddMipConfig(
                configs, options.MipBackend, SmallMipTimeLimitSeconds, options.RelativeGap,
                options.MipThreads, "role=time-limit-curve");
        }

        string? crossBackend = ResolveCrossCheckBackend(options);
        if (crossBackend is not null
            && IsCrossCheckScenario(scenario.Id)
            && !string.Equals(crossBackend, options.MipBackend, StringComparison.Ordinal))
        {
            AddMipConfig(
                configs, crossBackend, options.MipTimeLimitSeconds, options.RelativeGap,
                options.MipThreads, "role=cross-check");
        }

        return configs;
    }

    private static void AddMipConfig(
        List<SolverConfig> configs,
        string backend,
        double timeLimitSeconds,
        double relativeGap,
        int threads,
        string note)
    {
        configs.Add(new SolverConfig
        {
            Kind = SolverKind.Mip,
            Solver = "mip",
            Variant = $"{backend},tl={FormatSeconds(timeLimitSeconds)}s",
            Role = note,
            Backend = backend,
            Mode = BranchAndBoundMode.Unconstrained.ToString(),
            Threads = threads,
            TimeLimitSeconds = timeLimitSeconds,
            RelativeGap = relativeGap,
            BnbMode = BranchAndBoundMode.Unconstrained,
            Note = note
        });
    }

    private static void ValidateConfigs(IReadOnlyList<SolverConfig> configs)
    {
        foreach (var config in configs)
        {
            if (config.Kind is SolverKind.Beam or SolverKind.Bnb or SolverKind.Exhaustive
                && config.BnbMode is null)
            {
                throw new InvalidOperationException(
                    $"Harness: BranchAndBoundMode должен быть явно задан для {config.Solver}/{config.Variant}.");
            }
            if (config.Kind == SolverKind.Bnb && config.Budget is null)
                throw new InvalidOperationException(
                    $"Harness: NodeBudget должен быть явно задан для {config.Solver}/{config.Variant}.");
        }
    }

    private static bool ShouldIncludeConstrained(InstanceScenario scenario)
    {
        if (string.Equals(scenario.Id, "overload", StringComparison.Ordinal))
            return false;
        var beam = new SequentialBeamSolver().Solve(scenario.Instance, new McfSolverOptions
        {
            BeamWidth = 32,
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });
        return beam.Feasible;
    }

    private static string? ResolveCrossCheckBackend(ComparisonCliOptions options)
    {
        if (string.Equals(options.MipCrossCheckBackend, "none", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!string.Equals(options.MipCrossCheckBackend, "auto", StringComparison.OrdinalIgnoreCase))
            return options.MipCrossCheckBackend;
        return string.Equals(options.MipBackend, "highs-native", StringComparison.Ordinal)
            ? "ortools-scip"
            : "highs-native";
    }

    private static bool IsCrossCheckScenario(string scenarioId)
        => scenarioId.StartsWith("tiny-", StringComparison.Ordinal)
            || scenarioId.StartsWith("small-", StringComparison.Ordinal);

    private static List<ComparisonRow> AddGapMetrics(IReadOnlyList<ComparisonRow> rows)
    {
        var optByScenario = new Dictionary<string, (double? OptPool, string? Source)>(StringComparer.Ordinal);
        foreach (var group in rows.GroupBy(r => r.ScenarioId, StringComparer.Ordinal))
        {
            var optRow = SelectOptRow(group);
            double? optPool = optRow?.Mlu is double m && double.IsFinite(m) ? m : null;
            string? source = optRow is null ? null : $"{optRow.Solver}/{optRow.Variant}";
            optByScenario[group.Key] = (optPool, source);
        }

        var result = new List<ComparisonRow>(rows.Count);
        foreach (var row in rows)
        {
            optByScenario.TryGetValue(row.ScenarioId, out var optInfo);
            double? gapToOpt = null;
            if (optInfo.OptPool is double opt && opt > 0d && IsValidGapRow(row) && row.Mlu is double mlu)
                gapToOpt = RelativeGapOrZero(mlu, opt);

            double? gapToLb = null;
            if (IsValidGapRow(row) && row.Mlu is double mluForLb && row.LowerBound is double lb)
                gapToLb = RelativeGapOrZero(mluForLb, lb);

            string? notes = row.Notes;
            if (optInfo.OptPool is double optPool
                && IsValidGapRow(row)
                && row.Mlu is double rowMlu
                && IsBelowOptByMoreThanEps(rowMlu, optPool))
            {
                string warning = $"WARN: Mlu < OPT_pool - eps (Mlu={rowMlu:0.######}, OPT_pool={optPool:0.######}; bug/different semantics)";
                notes = string.IsNullOrWhiteSpace(notes) ? warning : $"{notes}; {warning}";
            }

            result.Add(row with
            {
                OptPool = optInfo.OptPool,
                OptPoolSource = optInfo.Source,
                GapToOptPool = gapToOpt,
                GapToLowerBound = gapToLb,
                Notes = notes
            });
        }
        return result;
    }

    private static ComparisonRow? SelectOptRow(IEnumerable<ComparisonRow> scenarioRows)
    {
        return scenarioRows
            .Where(r => IsValidGapRow(r) && r.ProvenOptimal
                && r.Mlu is double m && double.IsFinite(m))
            .OrderBy(OptPriority)
            .ThenBy(r => r.Mlu)
            .FirstOrDefault();
    }

    private static int OptPriority(ComparisonRow row)
    {
        if (string.Equals(row.Solver, "exhaustive", StringComparison.Ordinal)) return 0;
        if (string.Equals(row.Solver, "mip", StringComparison.Ordinal)
            && string.Equals(row.Role, "role=primary", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }
        if (string.Equals(row.Solver, "mip", StringComparison.Ordinal)) return 2;
        return 3;
    }

    private static bool IsValidGapRow(ComparisonRow row)
        => row.GapEligible
            && row.Error is null
            && !row.Skipped
            && string.Equals(row.Validation, "ok", StringComparison.Ordinal)
            && row.Mlu is double m
            && double.IsFinite(m);

    private static double? RelativeGapOrZero(double value, double reference)
    {
        if (!double.IsFinite(value) || !double.IsFinite(reference)) return null;
        if (reference > 0d)
        {
            double raw = (value - reference) / reference;
            double tolerance = ModelTolerances.EpsAbs
                + ModelTolerances.EpsRel * Math.Max(Math.Abs(value), Math.Abs(reference));
            if (raw < 0d && Math.Abs(value - reference) <= tolerance)
                return 0d;
            return raw;
        }
        if (reference == 0d && Math.Abs(value) <= ModelTolerances.EpsAbs)
            return 0d;
        return null;
    }

    private static bool IsBelowOptByMoreThanEps(double mlu, double optPool)
    {
        double tolerance = ModelTolerances.EpsAbs
            + ModelTolerances.EpsRel * Math.Max(Math.Abs(mlu), Math.Abs(optPool));
        return mlu < optPool && Math.Abs(mlu - optPool) > tolerance;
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
        double? mlu = ComputeMlu(instance, result);
        return new ComparisonRow
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Role = config.Role,
            Backend = null,
            Version = null,
            Mode = config.Mode,
            Budget = config.Budget,
            Threads = config.Threads,
            TimeLimitSeconds = null,
            RelativeGap = null,
            Status = result.Status.ToString(),
            Feasible = result.Feasible,
            ProvenOptimal = result.ProvenOptimal,
            Mlu = mlu,
            MluModel = null,
            IncumbentMlu = mlu,
            LowerBound = Finite(result.LowerBound),
            ModelVariables = null,
            ModelRows = null,
            ElapsedMs = sw.Elapsed.TotalMilliseconds,
            TimeToFirstIncumbentMs = Finite(result.Stats?.TimeToFirstIncumbentMs),
            TimeToProofMs = Finite(result.Stats?.TimeToProofMs),
            ExploredNodes = result.Stats?.ExploredNodes,
            BudgetExhausted = result.Stats?.BudgetExhausted,
            GapEligible = config.GapEligible,
            Allocations = "n/a",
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

        string backend = config.Backend
            ?? throw new InvalidOperationException("MIP backend должен быть задан явно.");
        double timeLimit = config.TimeLimitSeconds
            ?? throw new InvalidOperationException("MIP time limit должен быть задан явно.");

        var request = new MipBenchRequest
        {
            Backend = backend,
            ScenarioId = scenarioId,
            TimeLimitSeconds = timeLimit,
            Threads = config.Threads ?? 1,
            RelativeGap = config.RelativeGap ?? 0d,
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

        string notes = string.IsNullOrWhiteSpace(config.Note)
            ? $"termination={m.TerminationReason}"
            : $"{config.Note}; termination={m.TerminationReason}";
        return new ComparisonRow
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Role = config.Role,
            Backend = m.Backend,
            Version = m.Version,
            Mode = config.Mode,
            Budget = null,
            Threads = m.Threads,
            TimeLimitSeconds = Finite(m.TimeLimitSeconds) ?? timeLimit,
            RelativeGap = m.RelativeGap,
            Status = m.Status,
            Feasible = m.Feasible,
            ProvenOptimal = m.ProvenOptimal,
            Mlu = Finite(m.MluEvaluated),
            MluModel = Finite(m.MluModel),
            IncumbentMlu = Finite(m.MluEvaluated),
            LowerBound = Finite(m.LowerBound),
            ModelVariables = m.ModelVariables,
            ModelRows = m.ModelRows,
            ElapsedMs = Finite(m.SolveMs) ?? Finite(m.EndToEndMs),
            TimeToFirstIncumbentMs = Finite(m.TimeToFirstIncumbentMs),
            TimeToProofMs = Finite(m.TimeToProofMs),
            ExploredNodes = null,
            BudgetExhausted = null,
            GapEligible = config.GapEligible,
            Allocations = "n/a",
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
            Role = config.Role,
            Backend = config.Backend,
            Mode = config.Mode,
            Budget = config.Budget,
            Threads = config.Threads,
            TimeLimitSeconds = config.TimeLimitSeconds,
            RelativeGap = config.RelativeGap,
            GapEligible = false,
            Allocations = "n/a",
            Skipped = true,
            SkipReason = reason,
            Validation = "skipped",
            Notes = config.Note
        };

    private static ComparisonRow CreateErrorRow(
        SolverConfig config, string scenarioId, int repeat, string error)
        => new()
        {
            ScenarioId = scenarioId,
            RepeatIndex = repeat,
            Solver = config.Solver,
            Variant = config.Variant,
            Role = config.Role,
            Backend = config.Backend,
            Mode = config.Mode,
            Budget = config.Budget,
            Threads = config.Threads,
            TimeLimitSeconds = config.TimeLimitSeconds,
            RelativeGap = config.RelativeGap,
            GapEligible = false,
            Allocations = "n/a",
            Error = error,
            Validation = "error",
            Notes = config.Note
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
