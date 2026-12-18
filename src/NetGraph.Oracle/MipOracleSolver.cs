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

    public string Name => $"mip-{_backend.Name}";

    public MipOracleSolver(
        IMipBackend backend,
        bool includeLatencyConstraint = false,
        double? upperBoundOnZ = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
        _includeLatencyConstraint = includeLatencyConstraint;
        _upperBoundOnZ = upperBoundOnZ;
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

        if (demandCount == 0)
        {
            var emptyUtilization = new float[graph.LinksCount];
            return new SolverResult(0f, Array.Empty<int>(), emptyUtilization, Feasible: true)
            {
                Status = SolverStatus.Optimal,
                ProvenOptimal = true,
                LowerBound = 0d,
                MluModel = 0d,
                Stats = new SolverStats(0, BudgetExhausted: false, stopwatch.Elapsed, mode)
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
                    Message = $"Пул спроса #{d} пуст."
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

        var mipOptions = new MipSolveOptions
        {
            TimeLimit = options.TimeLimit,
            RelativeGap = 0d,
            Threads = options.MaxDegreeOfParallelism ?? 1,
            NodeLimit = options.NodeBudget
        };

        var solution = _backend.Solve(model, mipOptions);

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
                        solution.TimeToProofMs)
                };
            }

            // Вариант A при непустых пулах всегда допустим (z без верхней границы):
            // infeasible от бэкенда — дефект модели/бэкенда, не тихий Infeasible.
            return UnknownResult(
                stopwatch.Elapsed,
                mode,
                solution.NodeCount,
                solution.ObjectiveValue,
                $"Бэкенд '{_backend.Name}' вернул Infeasible при непустых пулах в базовой модели: {solution.Message}");
        }

        if (solution.Status is MipStatus.Unbounded or MipStatus.Unknown)
        {
            return UnknownResult(
                stopwatch.Elapsed,
                mode,
                solution.NodeCount,
                solution.ObjectiveValue,
                $"Бэкенд '{_backend.Name}' вернул {solution.Status}: {solution.Message}");
        }

        if (solution.Values is null || solution.Values.Length != model.Variables.Count)
        {
            return UnknownResult(
                stopwatch.Elapsed,
                mode,
                solution.NodeCount,
                solution.ObjectiveValue,
                $"Бэкенд '{_backend.Name}' вернул {solution.Status} без корректного вектора значений: {solution.Message}");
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
                    $"MIP-решение содержит {positives} выбранных путей для спроса #{d} (ожидается ровно 1): {solution.Message}");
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

        bool provenOptimal = solution.Status == MipStatus.Optimal;
        double? bestBound = solution.BestBound is double bound && double.IsFinite(bound) ? bound : null;
        double? lowerBound = provenOptimal ? mlu : bestBound;

        return new SolverResult(mlu, assignment, utilization, Feasible: mlu <= 1f)
        {
            Status = provenOptimal ? SolverStatus.Optimal : SolverStatus.Feasible,
            ProvenOptimal = provenOptimal,
            LowerBound = lowerBound,
            MluModel = mluModel,
            Message = solution.Message,
            Stats = new SolverStats(
                solution.NodeCount ?? 0,
                BudgetExhausted: !provenOptimal,
                stopwatch.Elapsed,
                mode,
                solution.TimeToFirstIncumbentMs,
                solution.TimeToProofMs ?? (provenOptimal && solution.WallTimeMs is double proof ? proof : null))
        };
    }

    private static SolverResult UnknownResult(
        TimeSpan elapsed,
        BranchAndBoundMode? mode,
        long? nodeCount,
        double? objectiveValue,
        string message)
        => new(float.PositiveInfinity, PathIndices: null, Utilization: null, Feasible: false)
        {
            Status = SolverStatus.Unknown,
            ProvenOptimal = false,
            LowerBound = null,
            MluModel = objectiveValue,
            Message = message,
            Stats = new SolverStats(nodeCount ?? 0, BudgetExhausted: false, elapsed, mode)
        };
}
