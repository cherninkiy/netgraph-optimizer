namespace NetGraph.Core;

/// <summary>Кандидат-путь для одного спроса: узлы, рёбра и нагрузка на каждое ребро.</summary>
public sealed record PathCandidate(int[] Nodes, int[] Edges, float[] Loads, float Latency, float RequiredBandwidth);

/// <summary>Результат солвера: MLU, назначение путей по спросам и вектор утилизации линков.</summary>
public sealed record SolverResult(float Mlu, int[]? PathIndices, float[]? Utilization, bool Feasible);

public static class CandidateBuilder
{
    /// <summary>
    /// Для каждого спроса находит k путей-кандидатов, пересчитывает задержку по
    /// Link.Latency (не по стоимости) и считает нагрузки на рёбра.
    /// </summary>
    public static PathCandidate[][] Build(
        NetworkGraph graph, TrafficDemand[] demands, int k, KShortestPathsFinder? finder = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(demands);

        finder ??= new KShortestPathsFinder();
        var result = new PathCandidate[demands.Length][];

        for (int i = 0; i < demands.Length; i++)
        {
            var d = demands[i];
            var paths = finder.FindKPaths(graph, d.From, d.To, k, d.MaxLatency);
            var list = new List<PathCandidate>(paths.Count);

            foreach (var p in paths)
            {
                if (p.Edges.Length == 0) continue; // тривиальный путь from == to

                var loads = new float[p.Edges.Length];
                float latency = 0f;
                for (int j = 0; j < p.Edges.Length; j++)
                {
                    var link = graph.GetLink(p.Edges[j]);
                    loads[j] = d.RequiredBandwidth / link.Bandwidth;
                    latency += link.Latency;
                }

                if (latency > d.MaxLatency + ModelTolerances.LatencyEpsilon)
                    continue; // страховка: задержка пути должна укладываться в лимит спроса

                list.Add(new PathCandidate(p.Nodes, p.Edges, loads, latency, d.RequiredBandwidth));
            }

            result[i] = list.ToArray();
        }

        return result;
    }
}

/// <summary>
/// Нормативный источник истины для MLU и утилизации: пересчитывает утилизацию
/// по рёбрам из графа (RequiredBandwidth / Link.Bandwidth), а не суммирует
/// PathCandidate.Loads (Loads — только float-кэш для солверов).
/// </summary>
public static class MluEvaluator
{
    /// <summary>Заполняет вектор утилизации (порядок — по индексам рёбер графа) и возвращает MLU.</summary>
    public static float Evaluate(
        NetworkGraph graph, PathCandidate[][] candidates, ReadOnlySpan<int> assignment, Span<float> utilization)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(candidates);
        utilization.Clear();

        for (int i = 0; i < candidates.Length; i++)
        {
            var c = candidates[i][assignment[i]];
            for (int j = 0; j < c.Edges.Length; j++)
            {
                int edge = c.Edges[j];
                utilization[edge] += c.RequiredBandwidth / graph.GetLink(edge).Bandwidth;
            }
        }

        float mlu = 0f;
        for (int e = 0; e < utilization.Length; e++)
            if (utilization[e] > mlu) mlu = utilization[e];
        return mlu;
    }
}
