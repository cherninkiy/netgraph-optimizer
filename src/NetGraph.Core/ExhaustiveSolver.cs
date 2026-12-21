using System.Diagnostics;

namespace NetGraph.Core;

/// <summary>
/// Точный managed-оракул: полный перебор декартова произведения пулов
/// кандидатов (unsplittable MCF, OPT_pool). Не требует внешних зависимостей.
/// Поддерживает InitialAssignment как начальный incumbent и отсечение по best;
/// InitialUpperBound без InitialAssignment не используется (чтобы не потерять
/// incumbent и не вернуть результат без назначения).
/// </summary>
public sealed class ExhaustiveSolver : IMcfSolver
{
    public const long DefaultMaxCombinations = 5_000_000;

    private readonly long _maxCombinations;

    public ExhaustiveSolver(long maxCombinations = DefaultMaxCombinations)
    {
        if (maxCombinations <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxCombinations));
        _maxCombinations = maxCombinations;
    }

    public string Name => "exhaustive";

    public long MaxCombinations => _maxCombinations;

    public SolverResult Solve(McfInstance instance, McfSolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var sw = Stopwatch.StartNew();
        var graph = instance.Graph;
        var candidates = instance.Candidates;
        int n = candidates.Length;

        if (n == 0)
        {
            var emptyUtil = new float[graph.LinksCount];
            return new SolverResult(0f, Array.Empty<int>(), emptyUtil, Feasible: true)
            {
                Status = SolverStatus.Optimal,
                ProvenOptimal = true,
                LowerBound = 0d,
                Stats = new SolverStats(0, false, sw.Elapsed)
            };
        }

        foreach (var pool in candidates)
            if (pool is null || pool.Length == 0)
                return Infeasible(sw.Elapsed);

        var initialAssignment = options?.InitialAssignment;
        if (initialAssignment is not null)
        {
            if (initialAssignment.Length != n)
                throw new ArgumentException(
                    $"InitialAssignment должен иметь длину {n}, получено {initialAssignment.Length}.",
                    nameof(options));

            for (int i = 0; i < n; i++)
            {
                if (initialAssignment[i] < 0 || initialAssignment[i] >= candidates[i].Length)
                    throw new ArgumentException(
                        $"InitialAssignment[{i}]={initialAssignment[i]} вне границ пула спроса #{i}.",
                        nameof(options));
            }
        }

        long combinations = 1;
        foreach (var pool in candidates)
        {
            if (pool.Length > _maxCombinations / combinations)
                return TooManyCombinations(sw.Elapsed);
            combinations *= pool.Length;
        }

        double bestMlu = double.PositiveInfinity;
        int[] bestAssignment = new int[n];
        bool hasBest = false;

        if (initialAssignment is not null)
        {
            var initialUtil = new float[graph.LinksCount];
            float initialMlu = MluEvaluator.Evaluate(graph, candidates, initialAssignment, initialUtil);
            bestMlu = initialMlu;
            Array.Copy(initialAssignment, bestAssignment, n);
            hasBest = true;
        }

        var util = new double[graph.LinksCount];
        var current = new int[n];
        long leaves = 0;

        void Search(int idx, double currentMlu)
        {
            if (idx == n)
            {
                leaves++;
                if (!hasBest || currentMlu < bestMlu)
                {
                    bestMlu = currentMlu;
                    Array.Copy(current, bestAssignment, n);
                    hasBest = true;
                }
                return;
            }

            var pool = candidates[idx];
            for (int ci = 0; ci < pool.Length; ci++)
            {
                var c = pool[ci];
                double newMlu = currentMlu;
                for (int j = 0; j < c.Edges.Length; j++)
                {
                    int e = c.Edges[j];
                    double u = util[e] + c.Loads[j];
                    util[e] = u;
                    if (u > newMlu) newMlu = u;
                }

                // Точное отсечение: утилизации только растут, поэтому частичный
                // MLU >= bestMlu не может дать строго лучшее решение.
                if (!hasBest || newMlu < bestMlu)
                {
                    current[idx] = ci;
                    Search(idx + 1, newMlu);
                }

                for (int j = 0; j < c.Edges.Length; j++)
                    util[c.Edges[j]] -= c.Loads[j];
            }
        }

        Search(0, 0d);

        // Normative MLU/utilization source of truth: recompute from graph.
        var utilization = new float[graph.LinksCount];
        float finalMlu = MluEvaluator.Evaluate(graph, candidates, bestAssignment, utilization);
        bool feasible = finalMlu <= 1f;

        return new SolverResult(finalMlu, bestAssignment, utilization, feasible)
        {
            Status = SolverStatus.Optimal,
            ProvenOptimal = true,
            LowerBound = finalMlu,
            Stats = new SolverStats(leaves, false, sw.Elapsed)
        };
    }

    private SolverResult TooManyCombinations(TimeSpan elapsed)
        => new(float.PositiveInfinity, null, null, Feasible: false)
        {
            Status = SolverStatus.Unknown,
            ProvenOptimal = false,
            LowerBound = null,
            Stats = new SolverStats(0, true, elapsed)
        };

    private static SolverResult Infeasible(TimeSpan elapsed)
        => new(float.PositiveInfinity, null, null, Feasible: false)
        {
            Status = SolverStatus.Infeasible,
            ProvenOptimal = false,
            LowerBound = null,
            Stats = new SolverStats(0, false, elapsed)
        };
}
