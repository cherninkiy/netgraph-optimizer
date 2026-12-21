using System.Diagnostics;
using NetGraph.Core;

namespace NetGraph.Oracle;

/// <summary>
/// Оракул unsplittable MCF через path-based MIP-модель и IMipBackend.
/// Базовая модель (вариант A) не ограничивает z сверху; constrained-режим
/// (BranchAndBoundMode.Constrained) добавляет z &lt;= 1. Итоговый MLU всегда
/// пересчитывается через MluEvaluator, z модели сохраняется в MluModel.
/// </summary>
public sealed class MipOracleSolver : IMcfSolver
{
    private readonly IMipBackend _backend;
    private readonly bool _includeLatencyConstraint;
    private readonly double? _upperBoundOnZ;
    private readonly double _relativeGap;

    public string Name => $"mip-{_backend.Name}";

    public MipOracleSolver(
        IMipBackend backend,
        bool includeLatencyConstraint = false,
        double? upperBoundOnZ = null,
        double relativeGap = MipNumericalPolicy.TestRelativeGap)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (!double.IsFinite(relativeGap) || relativeGap < 0d)
            throw new ArgumentOutOfRangeException(
                nameof(relativeGap), $"RelativeGap должен быть конечным >= 0, получено {relativeGap}.");
        _backend = backend;
        _includeLatencyConstraint = includeLatencyConstraint;
        _upperBoundOnZ = upperBoundOnZ;
        _relativeGap = relativeGap;
    }

    public SolverResult Solve(McfInstance instance, McfSolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        options ??= new McfSolverOptions();

        var stopwatch = Stopwatch.StartNew();
        var graph = instance.Graph;
        var demands = instance.Demands;
        var candidates = instance.Candidates;
        int demandCount = demands.Count;
        BranchAndBoundMode? mode = options.BranchAndBoundMode;
        bool constrained = mode == BranchAndBoundMode.Constrained;

        var mipOptions = new MipSolveOptions
        {
            TimeLimit = options.TimeLimit,
            RelativeGap = _relativeGap,
            Threads = options.MaxDegreeOfParallelism ?? MipNumericalPolicy.TestThreads,
            NodeLimit = options.NodeBudget
        };
        MipNumericalPolicy.Validate(mipOptions);

        if (demandCount == 0)
        {
            var emptyUtilization = new float[graph.LinksCount];
            return new SolverResult(0f, Array.Empty<int>(), emptyUtilization, Feasible: true)
            {
                Status = SolverStatus.Optimal,
                ProvenOptimal = true,
                LowerBound = 0d,
                MluModel = 0d,
                Stats = new SolverStats(0, BudgetExhausted: false, stopwatch.Elapsed, mode),
                RunInfo = CreateRunInfo(mipOptions, 0, 0, "no_demands", warmStartHintProvided: false)
            };
        }

        for (int d = 0; d < demandCount; d++)
        {
            if (candidates[d] is null || candidates[d].Length == 0)
            {
                return new SolverResult(float.PositiveInfinity, PathIndices: null, Utilization: null, Feasible: false)
                {
                    Status = SolverStatus.Infeasible,
                    ProvenOptimal = false,
                    LowerBound = null,
                    Stats = new SolverStats(0, BudgetExhausted: false, stopwatch.Elapsed, mode),
                    Message = $"Пул спроса #{d} пуст.",
                    RunInfo = CreateRunInfo(mipOptions, 0, 0, "empty_pool", warmStartHintProvided: false)
                };
            }
        }

        double? upperBound = _upperBoundOnZ ?? (constrained ? 1d : null);
        var model = MipModelBuilder.Build(instance, new MpsModelOptions
        {
            IncludeLatencyConstraint = _includeLatencyConstraint,
            UpperBoundOnZ = upperBound,
            WarmStartAssignment = options.InitialAssignment
        });
        bool warmStartHintProvided = model.SolutionHint is not null;

        var solveStopwatch = Stopwatch.StartNew();
        var solution = _backend.Solve(model, mipOptions);
        solveStopwatch.Stop();
        string terminationReason = string.IsNullOrWhiteSpace(solution.TerminationReason)
            ? solution.Status.ToString()
            : solution.TerminationReason!;
        var runInfo = CreateRunInfo(
            mipOptions,
            model.Variables.Count,
            model.Rows.Count,
            terminationReason,
            warmStartHintProvided,
            solveStopwatch.Elapsed.TotalMilliseconds);

        if (solution.Status == MipStatus.Infeasible)
        {
            if (constrained)
            {
                return new SolverResult(float.PositiveInfinity, PathIndices: null, Utilization: null, Feasible: false)
                {
                    Status = SolverStatus.Infeasible,
                    ProvenOptimal = false,
                    LowerBound = solution.BestBound,
                    Message = solution.Message,
                    Stats = new SolverStats(
                        solution.NodeCount ?? 0,
                        BudgetExhausted: false,
                        stopwatch.Elapsed,
                        mode,
                        solution.TimeToFirstIncumbentMs,
                        solution.TimeToProofMs),
                    RunInfo = runInfo
                };
            }

            // Вариант A при непустых пулах всегда допустим (z без верхней границы):
            // infeasible от бэкенда — дефект модели/бэкенда, не тихий Infeasible.
            return UnknownResult(
                stopwatch.Elapsed,
                mode,
                solution.NodeCount,
                solution.ObjectiveValue,
                $"Бэкенд '{_backend.Name}' вернул Infeasible при непустых пулах в базовой модели: {solution.Message}",
                runInfo);
        }

        if (solution.Status is MipStatus.Unbounded or MipStatus.Unknown)
        {
            return UnknownResult(
                stopwatch.Elapsed,
                mode,
                solution.NodeCount,
                solution.ObjectiveValue,
                $"Бэкенд '{_backend.Name}' вернул {solution.Status}: {solution.Message}",
                runInfo);
        }

        if (solution.Values is null || solution.Values.Length != model.Variables.Count)
        {
            return UnknownResult(
                stopwatch.Elapsed,
                mode,
                solution.NodeCount,
                solution.ObjectiveValue,
                $"Бэкенд '{_backend.Name}' вернул {solution.Status} без корректного вектора значений: {solution.Message}",
                runInfo);
        }

        var values = solution.Values;
        int[] assignment = new int[demandCount];
        for (int d = 0; d < demandCount; d++)
        {
            int offset = model.DemandOffsets[d];
            int poolLength = candidates[d].Length;
            int chosen = -1;
            int positives = 0;
            for (int p = 0; p < poolLength; p++)
            {
                if (values[offset + p] > 0.5)
                {
                    positives++;
                    chosen = p;
                }
            }

            if (positives != 1)
            {
                return UnknownResult(
                    stopwatch.Elapsed,
                    mode,
                    solution.NodeCount,
                    solution.ObjectiveValue,
                    $"MIP-решение содержит {positives} выбранных путей для спроса #{d} (ожидается ровно 1): {solution.Message}",
                    runInfo);
            }

            assignment[d] = chosen;
        }

        var utilization = new float[graph.LinksCount];
        float mlu = MluEvaluator.Evaluate(graph, candidates, assignment, utilization);
        int zIndex = model.ZVariableIndex;
        double zValue = values[zIndex];
        double? mluModel = double.IsFinite(zValue)
            ? zValue
            : solution.ObjectiveValue is double objective && double.IsFinite(objective) ? objective : null;

        double? bestBound = solution.BestBound is double bound && double.IsFinite(bound) ? bound : null;
        double? objectiveForGap = solution.ObjectiveValue is double backendObjective && double.IsFinite(backendObjective)
            ? backendObjective
            : mluModel;

        // ProvenOptimal только для optimal-статуса при relative_gap=0 и разрыве
        // objective/best_bound в пределах канонических EpsAbs/EpsRel.
        bool provenOptimal = solution.Status == MipStatus.Optimal
            && mipOptions.RelativeGap == MipNumericalPolicy.TestRelativeGap
            && MipNumericalPolicy.IsGapWithinTolerance(objectiveForGap, bestBound);
        double? lowerBound = provenOptimal ? mlu : bestBound;

        string? message = solution.Message;
        if (solution.Status == MipStatus.Optimal && !provenOptimal)
        {
            message = $"{message}; optimal status not accepted as proven: relative_gap={mipOptions.RelativeGap}, " +
                      $"objective={objectiveForGap}, best_bound={bestBound}";
        }

        var resultRunInfo = provenOptimal || solution.Status != MipStatus.Optimal
            ? runInfo
            : runInfo with { TerminationReason = $"{runInfo.TerminationReason}:not_proven" };

        return new SolverResult(mlu, assignment, utilization, Feasible: mlu <= 1f)
        {
            Status = provenOptimal ? SolverStatus.Optimal : SolverStatus.Feasible,
            ProvenOptimal = provenOptimal,
            LowerBound = lowerBound,
            MluModel = mluModel,
            Message = message,
            RunInfo = resultRunInfo,
            Stats = new SolverStats(
                solution.NodeCount ?? 0,
                BudgetExhausted: !provenOptimal,
                stopwatch.Elapsed,
                mode,
                solution.TimeToFirstIncumbentMs,
                solution.TimeToProofMs ?? (provenOptimal && solution.WallTimeMs is double proof ? proof : null))
        };
    }

    private SolverRunInfo CreateRunInfo(
        MipSolveOptions options,
        int modelVariables,
        int modelRows,
        string terminationReason,
        bool warmStartHintProvided,
        double? solveWallTimeMs = null)
        => new(
            Backend: _backend.Name,
            Version: _backend.Version,
            Threads: options.Threads,
            TimeLimit: options.TimeLimit,
            RelativeGap: options.RelativeGap,
            EpsAbs: ModelTolerances.EpsAbs,
            EpsRel: ModelTolerances.EpsRel,
            ModelVariables: modelVariables,
            ModelRows: modelRows,
            TerminationReason: terminationReason,
            WarmStartHintProvided: warmStartHintProvided,
            SolveWallTimeMs: solveWallTimeMs);

    private static SolverResult UnknownResult(
        TimeSpan elapsed,
        BranchAndBoundMode? mode,
        long? nodeCount,
        double? objectiveValue,
        string message,
        SolverRunInfo runInfo)
        => new(float.PositiveInfinity, PathIndices: null, Utilization: null, Feasible: false)
        {
            Status = SolverStatus.Unknown,
            ProvenOptimal = false,
            LowerBound = null,
            MluModel = objectiveValue,
            Message = message,
            RunInfo = runInfo,
            Stats = new SolverStats(nodeCount ?? 0, BudgetExhausted: false, elapsed, mode)
        };
}
