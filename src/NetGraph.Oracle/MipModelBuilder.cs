using NetGraph.Core;

namespace NetGraph.Oracle;

/// <summary>
/// Строит универсальную path-based MIP-модель (аналог MpsModelWriter) для
/// передачи в IMipBackend. Порядок переменных: y_{d,p} в порядке Demands/Candidates,
/// затем z; ограничения: link L_e, assignment C_d, опционально latency LAT_d.
/// WarmStartAssignment валидируется и превращается в SolutionHint (y=1 для выбранных
/// путей, z — наибольшая нагрузка выбранного назначения).
/// </summary>
public static class MipModelBuilder
{
    public static MipModel Build(McfInstance instance, MpsModelOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        options ??= new MpsModelOptions();

        var graph = instance.Graph;
        var demands = instance.Demands;
        var candidates = instance.Candidates;
        int demandCount = demands.Count;

        if (demandCount != candidates.Length)
            throw new ArgumentException("Количество пулов не совпадает с количеством спросов.", nameof(instance));

        for (int d = 0; d < demandCount; d++)
        {
            if (candidates[d] is null || candidates[d].Length == 0)
                throw new ArgumentException(
                    $"MIP-модель требует непустых пулов: пул спроса #{d} пуст.", nameof(instance));
        }

        ValidateWarmStart(demands, candidates, options.WarmStartAssignment);

        double? upperBound = null;
        if (options.UpperBoundOnZ is double ub)
        {
            if (!double.IsFinite(ub) || ub < 0d)
                throw new ArgumentOutOfRangeException(
                    nameof(options), $"UpperBoundOnZ должен быть конечным >= 0, получено {ub}.");
            upperBound = ub;
        }

        int[] demandOffsets = new int[demandCount];
        int candidateCount = 0;
        for (int d = 0; d < demandCount; d++)
        {
            demandOffsets[d] = candidateCount;
            candidateCount += candidates[d].Length;
        }

        int zIndex = candidateCount;
        var variables = new List<MipVariable>(candidateCount + 1);
        for (int d = 0; d < demandCount; d++)
        {
            var pool = candidates[d];
            for (int p = 0; p < pool.Length; p++)
                variables.Add(new MipVariable($"y_{d}_{p}", 0d, 1d, IsInteger: true));
        }
        variables.Add(new MipVariable("z", 0d, upperBound ?? double.PositiveInfinity, IsInteger: false));

        var objective = new double[candidateCount + 1];
        objective[zIndex] = 1d;

        bool[] usedEdges = new bool[graph.LinksCount];
        for (int d = 0; d < demandCount; d++)
        {
            var pool = candidates[d];
            for (int p = 0; p < pool.Length; p++)
            {
                var c = pool[p];
                if (c is null)
                    throw new ArgumentException($"Спрос #{d}: кандидат null.", nameof(instance));
                foreach (int e in c.Edges)
                {
                    if (e < 0 || e >= graph.LinksCount)
                        throw new ArgumentException($"Спрос #{d}: индекс ребра {e} вне границ графа.", nameof(instance));
                    usedEdges[e] = true;
                }
            }
        }

        var edgeList = new List<int>();
        for (int e = 0; e < graph.LinksCount; e++)
            if (usedEdges[e]) edgeList.Add(e);

        var rows = new List<MipRow>(edgeList.Count + demandCount + (options.IncludeLatencyConstraint ? demandCount : 0));

        // Link-строки: sum load_{e,d,p} y_{d,p} - z <= 0 (только используемые рёбра).
        foreach (int e in edgeList)
        {
            var terms = new List<MipTerm>();
            for (int d = 0; d < demandCount; d++)
            {
                var pool = candidates[d];
                for (int p = 0; p < pool.Length; p++)
                {
                    var candidate = pool[p];
                    double load = 0d;
                    foreach (int pathEdge in candidate.Edges)
                    {
                        var link = graph.GetLink(pathEdge);
                        if (!float.IsFinite(link.Bandwidth) || link.Bandwidth <= 0f)
                            throw new ArgumentException(
                                $"Ребро {pathEdge}: Bandwidth={link.Bandwidth} (ожидается > 0).", nameof(instance));
                        if (pathEdge == e)
                            load += (double)demands[d].RequiredBandwidth / link.Bandwidth;
                    }
                    if (load != 0d)
                        terms.Add(new MipTerm(demandOffsets[d] + p, load));
                }
            }
            terms.Add(new MipTerm(zIndex, -1d));
            rows.Add(new MipRow($"L_{e}", MipRowSense.LessOrEqual, 0d, terms.ToArray()));
        }

        // Assignment-строки: sum_p y_{d,p} = 1.
        for (int d = 0; d < demandCount; d++)
        {
            var pool = candidates[d];
            var terms = new MipTerm[pool.Length];
            for (int p = 0; p < pool.Length; p++)
                terms[p] = new MipTerm(demandOffsets[d] + p, 1d);
            rows.Add(new MipRow($"C_{d}", MipRowSense.Equal, 1d, terms));
        }

        // Опциональные latency-строки: sum_p latency_{d,p} y_{d,p} <= MaxLatency_d.
        if (options.IncludeLatencyConstraint)
        {
            for (int d = 0; d < demandCount; d++)
            {
                var pool = candidates[d];
                var terms = new MipTerm[pool.Length];
                for (int p = 0; p < pool.Length; p++)
                {
                    double pathLatency = 0d;
                    foreach (int pathEdge in pool[p].Edges)
                        pathLatency += graph.GetLink(pathEdge).Latency;
                    terms[p] = new MipTerm(demandOffsets[d] + p, pathLatency);
                }
                rows.Add(new MipRow($"LAT_{d}", MipRowSense.LessOrEqual, demands[d].MaxLatency, terms));
            }
        }

        double[]? hint = null;
        if (options.WarmStartAssignment is int[] warmStart)
        {
            hint = new double[candidateCount + 1];
            double[] edgeLoads = new double[graph.LinksCount];
            for (int d = 0; d < demandCount; d++)
            {
                int p = warmStart[d];
                hint[demandOffsets[d] + p] = 1d;
                var candidate = candidates[d][p];
                foreach (int pathEdge in candidate.Edges)
                {
                    double load = (double)demands[d].RequiredBandwidth / graph.GetLink(pathEdge).Bandwidth;
                    edgeLoads[pathEdge] += load;
                }
            }
            double maxLoad = 0d;
            for (int e = 0; e < edgeLoads.Length; e++)
                if (edgeLoads[e] > maxLoad) maxLoad = edgeLoads[e];
            hint[zIndex] = maxLoad;
        }

        return new MipModel(
            variables.ToArray(),
            rows.ToArray(),
            objective,
            isMinimization: true,
            hint,
            demandOffsets.ToArray(),
            demandCount,
            candidateCount);
    }

    private static void ValidateWarmStart(
        IReadOnlyList<TrafficDemand> demands,
        PathCandidate[][] candidates,
        int[]? warmStart)
    {
        if (warmStart is null) return;
        if (warmStart.Length != demands.Count)
            throw new ArgumentException(
                $"WarmStartAssignment должен иметь длину {demands.Count}, получено {warmStart.Length}.",
                nameof(warmStart));

        for (int i = 0; i < warmStart.Length; i++)
        {
            if (warmStart[i] < 0 || warmStart[i] >= candidates[i].Length)
                throw new ArgumentException(
                    $"WarmStartAssignment[{i}]={warmStart[i]} вне границ пула спроса #{i}.",
                    nameof(warmStart));
        }
    }
}
