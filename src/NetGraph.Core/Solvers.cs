using System.Diagnostics;

namespace NetGraph.Core;

/// <summary>
/// Последовательный Beam Search: обходим спросы по очереди,
/// оставляем beamWidth лучших частичных решений по MLU.
/// Векторы утилизации берём из пула — минимум давления на GC.
/// </summary>
public sealed class SequentialBeamSolver : IMcfSolver
{
    private readonly struct State
    {
        public readonly int[] Assignment;
        public readonly float[] Utilization;
        public readonly float Mlu;

        public State(int[] assignment, float[] utilization, float mlu)
        {
            Assignment = assignment;
            Utilization = utilization;
            Mlu = mlu;
        }
    }

    public string Name => "beam";

    public SolverResult Solve(McfInstance instance, McfSolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return SolveCore(instance.Graph, instance.Candidates, options?.BeamWidth ?? 1);
    }

    public SolverResult Solve(NetworkGraph graph, PathCandidate[][] candidates, int beamWidth)
        => Solve(
            LegacyMcfInstance.FromCandidates(graph, candidates),
            new McfSolverOptions { BeamWidth = beamWidth });

    private SolverResult SolveCore(NetworkGraph graph, PathCandidate[][] candidates, int beamWidth)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(candidates);
        var sw = Stopwatch.StartNew();
        beamWidth = Math.Max(1, beamWidth);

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

        foreach (var c in candidates)
            if (c is null || c.Length == 0)
                return Infeasible(sw.Elapsed);

        var states = new List<State> { new State(new int[n], new float[graph.LinksCount], 0f) };

        for (int d = 0; d < n; d++)
        {
            var next = new List<State>(states.Count * Math.Min(4, candidates[d].Length));
            var cands = candidates[d];

            foreach (var st in states)
            {
                for (int ci = 0; ci < cands.Length; ci++)
                {
                    var c = cands[ci];

                    var util = PathPool.RentFloat(graph.LinksCount);
                    Array.Copy(st.Utilization, util, graph.LinksCount);
                    float mlu = st.Mlu;
                    for (int j = 0; j < c.Edges.Length; j++)
                    {
                        int e = c.Edges[j];
                        float u = util[e] + c.Loads[j];
                        util[e] = u;
                        if (u > mlu) mlu = u;
                    }

                    var assign = PathPool.Rent(n);
                    Array.Copy(st.Assignment, assign, n);
                    assign[d] = ci;

                    next.Add(new State(assign, util, mlu));
                }
            }

            // Детерминированный tie-break: MLU, затем лексикографически Assignment.
            next.Sort(CompareStates);

            // лишние состояния возвращаем в пул
            for (int i = beamWidth; i < next.Count; i++)
            {
                PathPool.Return(next[i].Assignment);
                PathPool.Return(next[i].Utilization);
            }
            if (next.Count > beamWidth)
                next.RemoveRange(beamWidth, next.Count - beamWidth);

            // освобождаем массивы отброшенных предыдущих состояний
            foreach (var st in states)
            {
                PathPool.Return(st.Assignment);
                PathPool.Return(st.Utilization);
            }

            states = next;
        }

        var best = states[0];
        bool feasible = best.Mlu <= 1f;
        var bestUtil = best.Utilization.AsSpan(0, graph.LinksCount).ToArray();
        var bestAssign = best.Assignment.AsSpan(0, n).ToArray(); // пул может вернуть массив длиннее n

        foreach (var st in states)
        {
            PathPool.Return(st.Assignment);
            PathPool.Return(st.Utilization);
        }

        return new SolverResult(best.Mlu, bestAssign, bestUtil, feasible)
        {
            Status = SolverStatus.Feasible,
            ProvenOptimal = false,
            LowerBound = null,
            Stats = new SolverStats(0, false, sw.Elapsed)
        };
    }

    private static int CompareStates(State a, State b)
    {
        int cmp = a.Mlu.CompareTo(b.Mlu);
        if (cmp != 0) return cmp;

        int len = Math.Min(a.Assignment.Length, b.Assignment.Length);
        for (int i = 0; i < len; i++)
        {
            cmp = a.Assignment[i].CompareTo(b.Assignment[i]);
            if (cmp != 0) return cmp;
        }

        return a.Assignment.Length.CompareTo(b.Assignment.Length);
    }

    private static SolverResult Infeasible(TimeSpan elapsed)
        => new(float.PositiveInfinity, null, null, Feasible: false)
        {
            Status = SolverStatus.Infeasible,
            ProvenOptimal = false,
            LowerBound = null,
            Stats = new SolverStats(0, false, elapsed)
        };
}

/// <summary>
/// Branch &amp; Bound с многопоточным обходом дерева:
/// первый уровень спроса распараллелен через Parallel.For,
/// лучший MLU разделяется (Volatile-чтение + lock-обновление),
/// ветки отсекаются по текущему best (и по утилизации > 1 в Constrained-режиме).
/// </summary>
public sealed class ParallelBranchAndBoundSolver : IMcfSolver
{
    private NetworkGraph _graph = null!;
    private PathCandidate[][] _candidates = null!; // порядок внутренний, по убыванию полосы
    private int[] _bestAssignment = null!;
    private float _best;
    private readonly object _gate = new();
    private long _explored;
    private long _budget;
    private volatile bool _stop;
    private bool _hasIncumbent;
    private BranchAndBoundMode _mode;

    public long ExploredNodes => Interlocked.Read(ref _explored);

    public string Name => "bnb";

    public SolverResult Solve(McfInstance instance, McfSolverOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return SolveCore(
            instance.Graph,
            instance.Candidates,
            options?.MaxDegreeOfParallelism,
            options?.InitialUpperBound,
            options?.NodeBudget ?? 10_000_000,
            options?.InitialAssignment,
            options?.BranchAndBoundMode ?? BranchAndBoundMode.Constrained);
    }

    public SolverResult Solve(
        NetworkGraph graph,
        PathCandidate[][] candidates,
        int? maxDegreeOfParallelism = null,
        float? initialUpperBound = null,
        long nodeBudget = 10_000_000,
        int[]? initialAssignment = null,
        BranchAndBoundMode mode = BranchAndBoundMode.Constrained)
        => Solve(
            LegacyMcfInstance.FromCandidates(graph, candidates),
            new McfSolverOptions
            {
                MaxDegreeOfParallelism = maxDegreeOfParallelism,
                InitialUpperBound = initialUpperBound,
                NodeBudget = nodeBudget,
                InitialAssignment = initialAssignment,
                BranchAndBoundMode = mode
            });

    private SolverResult SolveCore(
        NetworkGraph graph,
        PathCandidate[][] candidates,
        int? maxDegreeOfParallelism,
        float? initialUpperBound,
        long nodeBudget,
        int[]? initialAssignment,
        BranchAndBoundMode mode)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(candidates);

        var sw = Stopwatch.StartNew();
        _budget = nodeBudget;
        _stop = false;
        _hasIncumbent = false;
        _mode = mode;
        _graph = graph;

        int n = candidates.Length;
        if (n == 0)
        {
            var emptyUtil = new float[graph.LinksCount];
            return new SolverResult(0f, Array.Empty<int>(), emptyUtil, Feasible: true)
            {
                Status = SolverStatus.Optimal,
                ProvenOptimal = true,
                LowerBound = 0d,
                Stats = new SolverStats(0, false, sw.Elapsed, mode)
            };
        }

        foreach (var c in candidates)
            if (c is null || c.Length == 0)
                return Infeasible(sw.Elapsed, mode);

        if (initialAssignment is not null)
        {
            if (initialAssignment.Length != n)
                throw new ArgumentException(
                    $"InitialAssignment должен иметь длину {n}, получено {initialAssignment.Length}.",
                    nameof(initialAssignment));

            for (int i = 0; i < n; i++)
            {
                if (initialAssignment[i] < 0 || initialAssignment[i] >= candidates[i].Length)
                    throw new ArgumentException(
                        $"InitialAssignment[{i}]={initialAssignment[i]} вне границ пула спроса #{i}.",
                        nameof(initialAssignment));
            }
        }

        // сначала «тяжёлые» спросы — так отсечения срабатывают раньше
        var order = Enumerable.Range(0, n)
            .OrderByDescending(i => candidates[i][0].RequiredBandwidth)
            .ToArray();
        _candidates = order.Select(i => candidates[i]).ToArray();

        _best = initialUpperBound ?? float.PositiveInfinity;
        _bestAssignment = new int[n];
        Interlocked.Exchange(ref _explored, 0);

        bool hasValidInitialIncumbent = false;
        if (initialAssignment is not null)
        {
            var initialUtil = new float[graph.LinksCount];
            float initialMlu = MluEvaluator.Evaluate(graph, candidates, initialAssignment, initialUtil);
            if (mode == BranchAndBoundMode.Unconstrained || initialMlu <= 1f)
            {
                lock (_gate)
                {
                    _best = initialMlu;
                    for (int k = 0; k < n; k++)
                        _bestAssignment[k] = initialAssignment[order[k]];
                    _hasIncumbent = true;
                }
                hasValidInitialIncumbent = true;
            }
            // В Constrained-режиме incumbent с MLU > 1 недопустим и игнорируется;
            // в качестве границы отсечения остаётся initialUpperBound (если задан).
        }

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism ?? Environment.ProcessorCount
        };

        int firstCount = _candidates[0].Length;
        Parallel.For(0, firstCount, options, ci0 =>
        {
            var util = new float[graph.LinksCount];
            var assign = new int[n];
            assign[0] = ci0;

            var c0 = _candidates[0][ci0];
            float mlu = 0f;
            for (int j = 0; j < c0.Edges.Length; j++)
            {
                int e = c0.Edges[j];
                float u = util[e] + c0.Loads[j];
                util[e] = u;
                if (u > mlu) mlu = u;
            }

            if (_mode == BranchAndBoundMode.Constrained && mlu > 1f)
                return;

            if (mlu < Volatile.Read(ref _best))
                Dfs(1, util, mlu, assign);
        });

        long explored = Interlocked.Read(ref _explored);
        bool budgetExhausted = _stop || explored > _budget;

        bool hasIncumbent;
        int[] bestInternal;
        lock (_gate)
        {
            hasIncumbent = _hasIncumbent;
            bestInternal = (int[])_bestAssignment.Clone();
        }

        if (!hasIncumbent)
        {
            // Если внешняя верхняя граница без валидного назначения могла отсечь
            // весь поиск, нельзя утверждать Infeasible — это неопределённый результат.
            // В Constrained-режиме граница > 1 не отсекает допустимые (MLU <= 1) ветви,
            // поэтому завершённый поиск без incumbent доказывает неразрешимость.
            bool externalBoundPruning = initialUpperBound.HasValue && !hasValidInitialIncumbent;
            bool boundMayHideFeasible = externalBoundPruning
                && (mode == BranchAndBoundMode.Unconstrained || initialUpperBound!.Value <= 1f);

            var status = budgetExhausted || boundMayHideFeasible
                ? SolverStatus.Unknown
                : SolverStatus.Infeasible;
            return new SolverResult(float.PositiveInfinity, null, null, Feasible: false)
            {
                Status = status,
                ProvenOptimal = false,
                LowerBound = null,
                Stats = new SolverStats(explored, budgetExhausted, sw.Elapsed, mode)
            };
        }

        // _bestAssignment хранится во внутреннем порядке спросов — вернуть исходный.
        var originalAssignment = new int[n];
        for (int k = 0; k < n; k++)
            originalAssignment[order[k]] = bestInternal[k];

        var utilization = new float[graph.LinksCount];
        float finalMlu = MluEvaluator.Evaluate(graph, candidates, originalAssignment, utilization);
        bool feasible = finalMlu <= 1f;
        bool proven = !budgetExhausted;

        return new SolverResult(finalMlu, originalAssignment, utilization, feasible)
        {
            Status = proven ? SolverStatus.Optimal : SolverStatus.Feasible,
            ProvenOptimal = proven,
            LowerBound = proven ? finalMlu : null,
            Stats = new SolverStats(explored, budgetExhausted, sw.Elapsed, mode)
        };
    }

    private void Dfs(int idx, float[] util, float mlu, int[] assign)
    {
        if (_stop) return;

        long explored = Interlocked.Increment(ref _explored);
        if (explored > _budget)
        {
            _stop = true;
            return;
        }

        if (idx == _candidates.Length)
        {
            TryUpdate(mlu, assign);
            return;
        }

        var cands = _candidates[idx];
        for (int ci = 0; ci < cands.Length; ci++)
        {
            var c = cands[ci];

            if (_mode == BranchAndBoundMode.Constrained)
            {
                // проверка ёмкости линков (жёсткое MLU <= 1)
                bool ok = true;
                for (int j = 0; j < c.Edges.Length; j++)
                {
                    if (util[c.Edges[j]] + c.Loads[j] > 1f) { ok = false; break; }
                }
                if (!ok) continue;
            }

            // применяем путь (temporary apply)
            float newMlu = mlu;
            for (int j = 0; j < c.Edges.Length; j++)
            {
                int e = c.Edges[j];
                float u = util[e] + c.Loads[j];
                util[e] = u;
                if (u > newMlu) newMlu = u;
            }

            // Branch & Bound: нижняя граница = текущий MLU (утилизации только растут)
            if (newMlu >= Volatile.Read(ref _best))
            {
                Rollback(c, util);
                continue;
            }

            assign[idx] = ci;
            Dfs(idx + 1, util, newMlu, assign);
            Rollback(c, util);
        }
    }

    private static void Rollback(PathCandidate c, float[] util)
    {
        for (int j = 0; j < c.Edges.Length; j++)
            util[c.Edges[j]] -= c.Loads[j];
    }

    private void TryUpdate(float mlu, int[] assign)
    {
        lock (_gate)
        {
            if (!_hasIncumbent || mlu < _best)
            {
                _best = mlu;
                Array.Copy(assign, _bestAssignment, assign.Length);
                _hasIncumbent = true;
            }
        }
    }

    private static SolverResult Infeasible(TimeSpan elapsed, BranchAndBoundMode mode)
        => new(float.PositiveInfinity, null, null, Feasible: false)
        {
            Status = SolverStatus.Infeasible,
            ProvenOptimal = false,
            LowerBound = null,
            Stats = new SolverStats(0, false, elapsed, mode)
        };
}


