using System.Globalization;
using System.Text;

namespace NetGraph.Core;

/// <summary>Параметры экспорта path-based MIP в MPS.</summary>
public sealed record MpsModelOptions
{
    /// <summary>
    /// Добавлять ограничения по латентности (sum Link.Latency по пути &lt;= MaxLatency).
    /// По умолчанию false: пул уже отфильтрован по MaxLatency.
    /// </summary>
    public bool IncludeLatencyConstraint { get; init; }

    /// <summary>
    /// Верхняя граница для z (например, 1 для constrained-варианта).
    /// Null — без верхней границы (z &gt;= 0).
    /// </summary>
    public double? UpperBoundOnZ { get; init; }

    /// <summary>
    /// Проверяемое тёплое назначение. MPS не имеет стандартной секции warm start,
    /// поэтому значение валидируется, но в файл не записывается; адаптеры могут
    /// использовать его отдельно (hint).
    /// </summary>
    public int[]? WarmStartAssignment { get; init; }
}

/// <summary>Сводка размеров записанной MPS-модели.</summary>
public sealed record MpsModelStats(
    int DemandCount,
    int CandidateCount,
    int VariableCount,
    int ConstraintRowCount,
    int AssignmentRowCount,
    int EdgeRowCount,
    int LatencyRowCount,
    long NonZeroCount);

/// <summary>
/// Экспорт path-based MIP для unsplittable MCF в free-format MPS:
/// y_{d,p} binary, z continuous; assignment и link-ограничения; цель min z.
/// Все коэффициенты считаются в double по graph (RequiredBandwidth / Bandwidth),
/// числа пишутся в CultureInfo.InvariantCulture с точностью G17.
/// </summary>
public static class MpsModelWriter
{
    public static MpsModelStats WriteFile(
        string path, McfInstance instance, MpsModelOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(instance);

        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return Write(writer, instance, options);
    }

    public static MpsModelStats Write(
        TextWriter writer, McfInstance instance, MpsModelOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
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
                    $"MPS-модель требует непустых пулов: пул спроса #{d} пуст.", nameof(instance));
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

        bool[] usedEdges = new bool[graph.LinksCount];
        int candidateCount = 0;
        for (int d = 0; d < demandCount; d++)
        {
            var pool = candidates[d];
            candidateCount += pool.Length;
            foreach (var c in pool)
            {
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

        int edgeRowCount = edgeList.Count;
        int assignmentRowCount = demandCount;
        int latencyRowCount = options.IncludeLatencyConstraint ? demandCount : 0;
        int constraintRowCount = assignmentRowCount + edgeRowCount + latencyRowCount;
        long nonZero = 0;

        writer.WriteLine("NAME          NETGRAPH");
        writer.WriteLine("ROWS");
        writer.WriteLine(" N  OBJ");
        foreach (int e in edgeList)
            writer.WriteLine($" L  L_{e}");
        for (int d = 0; d < demandCount; d++)
            writer.WriteLine($" E  C_{d}");
        if (options.IncludeLatencyConstraint)
            for (int d = 0; d < demandCount; d++)
                writer.WriteLine($" L  LAT_{d}");

        writer.WriteLine("COLUMNS");
        writer.WriteLine("    MARKER                 'MARKER'                 'INTORG'");

        for (int d = 0; d < demandCount; d++)
        {
            var pool = candidates[d];
            for (int p = 0; p < pool.Length; p++)
            {
                var c = pool[p];
                string variable = $"y_{d}_{p}";

                WriteCoefficient(writer, variable, $"C_{d}", 1d);
                nonZero++;

                var edgeCoefficients = new Dictionary<int, double>();
                double pathLatency = 0d;
                foreach (int e in c.Edges)
                {
                    var link = graph.GetLink(e);
                    if (!float.IsFinite(link.Bandwidth) || link.Bandwidth <= 0f)
                        throw new ArgumentException(
                            $"Ребро {e}: Bandwidth={link.Bandwidth} (ожидается > 0).", nameof(instance));

                    double load = (double)demands[d].RequiredBandwidth / link.Bandwidth;
                    edgeCoefficients[e] = edgeCoefficients.TryGetValue(e, out double existing)
                        ? existing + load
                        : load;
                    pathLatency += link.Latency;
                }

                foreach (int e in edgeList)
                {
                    if (!edgeCoefficients.TryGetValue(e, out double load)) continue;
                    WriteCoefficient(writer, variable, $"L_{e}", load);
                    nonZero++;
                }

                if (options.IncludeLatencyConstraint)
                {
                    WriteCoefficient(writer, variable, $"LAT_{d}", pathLatency);
                    nonZero++;
                }
            }
        }

        writer.WriteLine("    MARKER                 'MARKER'                 'INTEND'");

        WriteCoefficient(writer, "z", "OBJ", 1d);
        nonZero++;
        foreach (int e in edgeList)
        {
            WriteCoefficient(writer, "z", $"L_{e}", -1d);
            nonZero++;
        }

        writer.WriteLine("RHS");
        for (int d = 0; d < demandCount; d++)
            WriteCoefficient(writer, "RHS", $"C_{d}", 1d);
        if (options.IncludeLatencyConstraint)
            for (int d = 0; d < demandCount; d++)
                WriteCoefficient(writer, "RHS", $"LAT_{d}", demands[d].MaxLatency);

        writer.WriteLine("BOUNDS");
        for (int d = 0; d < demandCount; d++)
        {
            var pool = candidates[d];
            for (int p = 0; p < pool.Length; p++)
                writer.WriteLine($" BV BND       y_{d}_{p}");
        }
        writer.WriteLine(" LO BND       z         0");
        if (upperBound.HasValue)
            writer.WriteLine($" UP BND       z         {Format(upperBound.Value)}");

        writer.WriteLine("ENDATA");

        return new MpsModelStats(
            demandCount,
            candidateCount,
            candidateCount + 1,
            constraintRowCount,
            assignmentRowCount,
            edgeRowCount,
            latencyRowCount,
            nonZero);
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

    private static void WriteCoefficient(TextWriter writer, string variable, string row, double value)
        => writer.WriteLine($"    {variable,-14} {row,-10} {Format(value)}");

    private static string Format(double value)
        => value.ToString("G17", CultureInfo.InvariantCulture);
}


