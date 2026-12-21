namespace NetGraph.Core;

/// <summary>Нарушение, найденное SolutionValidator.</summary>
public sealed record ValidationIssue(string Code, string Message);

/// <summary>Результат валидации решения и пула кандидатов.</summary>
public sealed class ValidationReport
{
    private readonly List<ValidationIssue> _issues = new();

    public IReadOnlyList<ValidationIssue> Issues => _issues;

    public bool IsValid => _issues.Count == 0;

    public void Add(string code, string message) => _issues.Add(new ValidationIssue(code, message));

    public override string ToString()
        => IsValid ? "OK" : string.Join("; ", _issues.Select(i => $"{i.Code}: {i.Message}"));
}

/// <summary>
/// Проверяет инварианты docs/model.md (разделы 9–10): входной граф и спросы,
/// пул кандидатов, назначение, пересчёт MLU/утилизации через MluEvaluator.
/// Не бросает исключений на ошибки решения/пула, а возвращает ValidationReport.
/// </summary>
public static class SolutionValidator
{
    public static ValidationReport Validate(McfInstance instance, SolverResult result)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(result);
        return Validate(instance.Graph, instance.Demands, instance.Candidates, result);
    }

    public static ValidationReport Validate(
        NetworkGraph graph,
        IReadOnlyList<TrafficDemand> demands,
        PathCandidate[][] candidates,
        SolverResult result)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(demands);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(result);

        var report = new ValidationReport();
        ValidateGraph(graph, report);
        ValidateDemands(graph, demands, report);

        if (candidates.Length != demands.Count)
        {
            report.Add("PoolCountMismatch",
                $"Ожидалось пулов: {demands.Count}, получено: {candidates.Length}.");
            return report;
        }

        bool anyEmptyPool = false;
        for (int i = 0; i < demands.Count; i++)
        {
            var pool = candidates[i];
            if (pool is null)
            {
                report.Add("NullPool", $"Пул спроса #{i} равен null.");
                anyEmptyPool = true;
                continue;
            }

            if (pool.Length == 0)
            {
                anyEmptyPool = true;
                continue;
            }

            ValidatePool(graph, demands[i], pool, i, report);
        }

        var assignment = result.PathIndices;

        if (anyEmptyPool)
        {
            if (assignment is not null)
                report.Add("AssignmentForEmptyPool", "При пустом пуле назначение должно отсутствовать.");
            if (result.Feasible)
                report.Add("FeasibleForEmptyPool", "При пустом пуле Feasible должен быть false.");
            if (!float.IsPositiveInfinity(result.Mlu))
                report.Add("MluForEmptyPool", "При пустом пуле Mlu должен быть float.PositiveInfinity.");
            if (result.Utilization is not null)
                report.Add("UtilizationForEmptyPool", "При пустом пуле Utilization должен быть null.");
            if (result.Status != SolverStatus.Infeasible)
                report.Add("InfeasibleStatusExpected",
                    $"При пустом пуле ожидался Status=Infeasible, получено {result.Status}.");
            return report;
        }

        if (assignment is null)
        {
            // Sentinel «нет решения» (constrained-неразрешимость или бюджет без incumbent):
            // канонический набор +inf / false / null при Status Infeasible или Unknown.
            bool sentinel = !result.Feasible
                && result.Utilization is null
                && float.IsPositiveInfinity(result.Mlu)
                && result.Status is SolverStatus.Infeasible or SolverStatus.Unknown;
            if (sentinel)
                return report;

            if (result.Feasible)
                report.Add("FeasibleWithoutAssignment", "Feasible = true требует непустого назначения.");
            report.Add("MissingAssignment", "Для непустых пулов отсутствует PathIndices.");
            if (result.Utilization is not null)
                report.Add("UtilizationWithoutAssignment", "Utilization передан без назначения.");
            return report;
        }

        if (assignment.Length != demands.Count)
        {
            report.Add("AssignmentLength",
                $"Ожидалось назначений: {demands.Count}, получено: {assignment.Length}.");
            return report;
        }

        bool indicesValid = true;
        for (int i = 0; i < demands.Count; i++)
        {
            var pool = candidates[i];
            int index = assignment[i];
            if (pool is null || index < 0 || index >= pool.Length)
            {
                report.Add("PathIndexOutOfRange",
                    $"Спрос #{i}: индекс {index} вне границ пула (размер {pool?.Length ?? 0}).");
                indicesValid = false;
            }
        }

        if (!indicesValid)
            return report;

        var utilization = new float[graph.LinksCount];
        float evaluatedMlu = MluEvaluator.Evaluate(graph, candidates, assignment, utilization);

        if (!ModelTolerances.ApproximatelyEqual(result.Mlu, evaluatedMlu))
            report.Add("MluMismatch",
                $"result.Mlu={result.Mlu} не совпадает с пересчитанным MLU={evaluatedMlu}.");

        bool expectedFeasible = evaluatedMlu <= 1f;
        if (result.Feasible != expectedFeasible)
            report.Add("FeasibleMismatch",
                $"result.Feasible={result.Feasible}, ожидалось {expectedFeasible} (MLU={evaluatedMlu}).");

        if (result.Status == SolverStatus.Infeasible)
            report.Add("InfeasibleWithAssignment", "Status=Infeasible несовместим с наличием назначения.");

        if (result.ProvenOptimal && result.Status != SolverStatus.Optimal)
            report.Add("ProvenOptimalStatusMismatch",
                $"ProvenOptimal=true требует Status=Optimal, получено {result.Status}.");

        if (result.Status == SolverStatus.Optimal && !result.ProvenOptimal)
            report.Add("OptimalStatusWithoutProof",
                "Status=Optimal требует ProvenOptimal=true.");

        if (result.ProvenOptimal)
        {
            if (result.LowerBound is null)
            {
                report.Add("MissingLowerBound",
                    "ProvenOptimal=true требует LowerBound = OPT_pool.");
            }
            else if (!ModelTolerances.ApproximatelyEqual(result.LowerBound.Value, evaluatedMlu))
            {
                report.Add("LowerBoundMismatch",
                    $"ProvenOptimal=true: LowerBound={result.LowerBound.Value}, MLU={evaluatedMlu}.");
            }
        }

        if (result.Utilization is null)
        {
            if (demands.Count > 0)
                report.Add("MissingUtilization", "Для валидного назначения отсутствует Utilization.");
        }
        else if (result.Utilization.Length != graph.LinksCount)
        {
            report.Add("UtilizationLength",
                $"Ожидалась длина Utilization {graph.LinksCount}, получено {result.Utilization.Length}.");
        }
        else
        {
            for (int e = 0; e < graph.LinksCount; e++)
            {
                if (!ModelTolerances.ApproximatelyEqual(result.Utilization[e], utilization[e]))
                {
                    report.Add("UtilizationMismatch",
                        $"Ребро {e}: result.Utilization={result.Utilization[e]}, пересчёт={utilization[e]}.");
                    break;
                }
            }
        }

        return report;
    }

    private static void ValidateGraph(NetworkGraph graph, ValidationReport report)
    {
        for (int e = 0; e < graph.LinksCount; e++)
        {
            var link = graph.GetLink(e);
            if (!float.IsFinite(link.Bandwidth) || link.Bandwidth <= 0f)
                report.Add("InvalidBandwidth", $"Ребро {e}: Bandwidth={link.Bandwidth} (ожидается > 0).");
            if (!float.IsFinite(link.Latency) || link.Latency < 0f)
                report.Add("InvalidLatency", $"Ребро {e}: Latency={link.Latency} (ожидается >= 0).");
            if (!float.IsFinite(link.Cost) || link.Cost < 0f)
                report.Add("InvalidCost", $"Ребро {e}: Cost={link.Cost} (ожидается >= 0).");
        }
    }

    private static void ValidateDemands(
        NetworkGraph graph, IReadOnlyList<TrafficDemand> demands, ValidationReport report)
    {
        for (int i = 0; i < demands.Count; i++)
        {
            var d = demands[i];
            if (d.From < 0 || d.From >= graph.NodeCount || d.To < 0 || d.To >= graph.NodeCount)
                report.Add("DemandNodeOutOfRange",
                    $"Спрос #{i}: {d.From}->{d.To} вне диапазона узлов [0, {graph.NodeCount}).");
            if (d.From == d.To)
                report.Add("DemandSelfLoop", $"Спрос #{i}: From == To == {d.From}.");
            if (!float.IsFinite(d.RequiredBandwidth) || d.RequiredBandwidth <= 0f)
                report.Add("InvalidRequiredBandwidth",
                    $"Спрос #{i}: RequiredBandwidth={d.RequiredBandwidth} (ожидается > 0).");
            if (!float.IsFinite(d.MaxLatency) || d.MaxLatency < 0f)
                report.Add("InvalidMaxLatency",
                    $"Спрос #{i}: MaxLatency={d.MaxLatency} (ожидается >= 0).");
        }
    }

    private static void ValidatePool(
        NetworkGraph graph, TrafficDemand demand, PathCandidate[] pool, int demandIndex, ValidationReport report)
    {
        for (int p = 0; p < pool.Length; p++)
        {
            var candidate = pool[p];
            if (candidate is null)
            {
                report.Add("NullCandidate", $"Спрос #{demandIndex}, кандидат #{p}: null.");
                continue;
            }

            ValidateCandidate(graph, demand, candidate, demandIndex, p, report);
        }

        for (int a = 0; a < pool.Length; a++)
        {
            var first = pool[a];
            if (first is null) continue;
            for (int b = a + 1; b < pool.Length; b++)
            {
                var second = pool[b];
                if (second is null) continue;
                if (SameSequence(first.Nodes, second.Nodes) || SameSequence(first.Edges, second.Edges))
                {
                    report.Add("DuplicatePath",
                        $"Спрос #{demandIndex}: кандидаты #{a} и #{b} дублируют путь.");
                    break;
                }
            }
        }
    }

    private static bool SameSequence(int[]? a, int[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private static bool HasRepeatedNodes(int[] nodes)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            for (int j = i + 1; j < nodes.Length; j++)
            {
                if (nodes[i] == nodes[j]) return true;
            }
        }
        return false;
    }

    private static void ValidateCandidate(
        NetworkGraph graph,
        TrafficDemand demand,
        PathCandidate candidate,
        int demandIndex,
        int candidateIndex,
        ValidationReport report)
    {
        string prefix = $"Спрос #{demandIndex}, кандидат #{candidateIndex}";

        if (candidate.Nodes is null || candidate.Edges is null || candidate.Loads is null)
        {
            report.Add("CandidateNullField", $"{prefix}: null в Nodes/Edges/Loads.");
            return;
        }

        if (candidate.Nodes.Length == 0)
        {
            report.Add("EmptyNodes", $"{prefix}: пустая последовательность узлов.");
            return;
        }

        if (candidate.Nodes[0] != demand.From || candidate.Nodes[^1] != demand.To)
            report.Add("CandidateEndpoints",
                $"{prefix}: Nodes {candidate.Nodes[0]}..{candidate.Nodes[^1]} не совпадают с {demand.From}..{demand.To}.");

        if (HasRepeatedNodes(candidate.Nodes))
            report.Add("NonSimplePath", $"{prefix}: Nodes содержит повторяющиеся узлы.");

        if (!ModelTolerances.ApproximatelyEqual(candidate.RequiredBandwidth, demand.RequiredBandwidth))
            report.Add("CandidateBandwidthMismatch",
                $"{prefix}: RequiredBandwidth={candidate.RequiredBandwidth}, спрос={demand.RequiredBandwidth}.");

        if (candidate.Edges.Length != candidate.Nodes.Length - 1)
        {
            report.Add("EdgesNodesLength",
                $"{prefix}: Edges.Length={candidate.Edges.Length}, Nodes.Length={candidate.Nodes.Length}.");
            return;
        }

        float latencySum = 0f;
        bool edgesValid = true;

        for (int j = 0; j < candidate.Edges.Length; j++)
        {
            int e = candidate.Edges[j];
            if (e < 0 || e >= graph.LinksCount)
            {
                report.Add("EdgeIndexOutOfRange",
                    $"{prefix}: Edges[{j}]={e} вне границ [0, {graph.LinksCount}).");
                edgesValid = false;
                continue;
            }

            var link = graph.GetLink(e);
            if (link.From != candidate.Nodes[j] || link.To != candidate.Nodes[j + 1])
            {
                report.Add("EdgeNodeMismatch",
                    $"{prefix}: Edges[{j}]={e} ({link.From}->{link.To}) не соответствует " +
                    $"{candidate.Nodes[j]}->{candidate.Nodes[j + 1]}.");
                edgesValid = false;
            }

            latencySum += link.Latency;
        }

        if (!float.IsFinite(candidate.Latency))
        {
            report.Add("CandidateLatencyInvalid", $"{prefix}: Latency={candidate.Latency}.");
        }
        else
        {
            if (edgesValid && Math.Abs(candidate.Latency - latencySum) > ModelTolerances.LatencyEpsilon)
                report.Add("CandidateLatencyMismatch",
                    $"{prefix}: Latency={candidate.Latency}, сумма Link.Latency={latencySum}.");

            if (candidate.Latency > demand.MaxLatency + ModelTolerances.LatencyEpsilon)
                report.Add("MaxLatencyExceeded",
                    $"{prefix}: Latency={candidate.Latency} > MaxLatency={demand.MaxLatency}.");
        }

        if (candidate.Loads.Length != candidate.Edges.Length)
        {
            report.Add("LoadsLength",
                $"{prefix}: Loads.Length={candidate.Loads.Length}, Edges.Length={candidate.Edges.Length}.");
            return;
        }

        for (int j = 0; j < candidate.Loads.Length; j++)
        {
            int e = candidate.Edges[j];
            if (e < 0 || e >= graph.LinksCount) continue;

            var link = graph.GetLink(e);
            if (link.Bandwidth <= 0f || !float.IsFinite(link.Bandwidth)) continue;

            float expectedLoad = candidate.RequiredBandwidth / link.Bandwidth;
            if (!ModelTolerances.ApproximatelyEqual(candidate.Loads[j], expectedLoad))
            {
                report.Add("LoadsMismatch",
                    $"{prefix}: Loads[{j}]={candidate.Loads[j]}, пересчёт={expectedLoad}.");
                break;
            }
        }
    }
}



