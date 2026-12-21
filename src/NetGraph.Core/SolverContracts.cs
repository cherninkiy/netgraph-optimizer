namespace NetGraph.Core;

/// <summary>Статус прогона решателя (свойство прогона, не путать с SolverResult.Feasible).</summary>
public enum SolverStatus
{
    /// <summary>Оптимум по пулу доказан полным поиском.</summary>
    Optimal,

    /// <summary>Найдено валидное назначение, оптимальность не доказана (бюджет/лимит).</summary>
    Feasible,

    /// <summary>Решения нет: пустой пул или constrained-неразрешимость.</summary>
    Infeasible,

    /// <summary>Результат неопределён (например, исчерпан бюджет без incumbent).</summary>
    Unknown
}

/// <summary>Режим Branch &amp; Bound: базовый (без ограничения сверху) или constrained (MLU &lt;= 1).</summary>
public enum BranchAndBoundMode
{
    /// <summary>Ветви с утилизацией линка &gt; 1 отсекаются (MLU &lt;= 1 как жёсткое ограничение).</summary>
    Constrained,

    /// <summary>Отсечение только по текущему best; допустимы назначения с MLU &gt; 1.</summary>
    Unconstrained
}

/// <summary>
/// Зафиксированный инстанс задачи: граф, спросы и заранее построенные пулы
/// кандидатов (по одному пулу на спрос, в порядке Demands).
/// </summary>
public sealed record McfInstance
{
    public NetworkGraph Graph { get; }

    public IReadOnlyList<TrafficDemand> Demands { get; }

    public PathCandidate[][] Candidates { get; }

    public McfInstance(
        NetworkGraph graph,
        IReadOnlyList<TrafficDemand> demands,
        PathCandidate[][] candidates)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(demands);
        ArgumentNullException.ThrowIfNull(candidates);

        if (demands.Count != candidates.Length)
            throw new ArgumentException(
                $"Количество спросов ({demands.Count}) не совпадает с количеством пулов ({candidates.Length}).",
                nameof(candidates));

        Graph = graph;
        Demands = demands;
        Candidates = candidates;
    }
}

/// <summary>Единые настройки запуска решателя через IMcfSolver.</summary>
public sealed record McfSolverOptions
{
    public int? BeamWidth { get; init; }

    public long? NodeBudget { get; init; }

    public int? MaxDegreeOfParallelism { get; init; }

    public float? InitialUpperBound { get; init; }

    public int[]? InitialAssignment { get; init; }

    public TimeSpan? TimeLimit { get; init; }

    /// <summary>
    /// Режим B&amp;B. Null означает «не задан явно»; harness сравнения обязан
    /// требовать явного значения, чтобы не подменять его дефолтом API.
    /// </summary>
    public BranchAndBoundMode? BranchAndBoundMode { get; init; }
}

/// <summary>Единый интерфейс решателя, работающего на фиксированном McfInstance.</summary>
public interface IMcfSolver
{
    string Name { get; }

    SolverResult Solve(McfInstance instance, McfSolverOptions? options = null);
}

/// <summary>
/// Внутренняя обёртка для обратной совместимости legacy-перегрузок Solve(graph, candidates, ...).
/// Солверы Beam/B&amp;B не используют Demands (вся информация в PathCandidate), поэтому
/// синтетические спросы нужны только для выполнения контракта McfInstance.
/// </summary>
internal static class LegacyMcfInstance
{
    public static McfInstance FromCandidates(NetworkGraph graph, PathCandidate[][] candidates)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(candidates);

        var demands = new TrafficDemand[candidates.Length];
        for (int i = 0; i < candidates.Length; i++)
        {
            var pool = candidates[i];
            if (pool is { Length: > 0 } && pool[0] is { Nodes: { Length: > 0 } nodes } first)
                demands[i] = new TrafficDemand(nodes[0], nodes[^1], first.RequiredBandwidth, first.Latency);
            else
                demands[i] = default;
        }

        return new McfInstance(graph, demands, candidates);
    }
}

/// <summary>Статистика прогона решателя.</summary>
public sealed record SolverStats(
    long ExploredNodes,
    bool BudgetExhausted,
    TimeSpan Elapsed,
    BranchAndBoundMode? Mode = null,
    double? TimeToFirstIncumbentMs = null,
    double? TimeToProofMs = null);

/// <summary>
/// Метаданные прогона для отчёта сравнения и воспроизводимости:
/// backend/версия, численная политика, размерность модели и причина завершения.
/// Для solver'ов без MIP-модели RunInfo может быть null.
/// </summary>
public sealed record SolverRunInfo(
    string Backend,
    string Version,
    int Threads,
    TimeSpan? TimeLimit,
    double RelativeGap,
    double EpsAbs,
    double EpsRel,
    int ModelVariables,
    int ModelRows,
    string TerminationReason,
    bool WarmStartHintProvided = false,
    double? SolveWallTimeMs = null);

/// <summary>
/// Результат солвера: MLU, назначение путей по спросам (в исходном порядке Demands)
/// и вектор утилизации линков. Позиционный конструктор сохранён для четырёх
/// исходных полей; дополнительные поля задаются init-свойствами.
/// </summary>
public sealed record SolverResult(float Mlu, int[]? PathIndices, float[]? Utilization, bool Feasible)
{
    public double? LowerBound { get; init; }

    public bool ProvenOptimal { get; init; }

    public SolverStatus Status { get; init; } = SolverStatus.Unknown;

    public SolverStats? Stats { get; init; }

    /// <summary>
    /// Значение z MIP-модели (только для диагностики/отчёта о расхождении с MluEvaluator).
    /// Итоговый Mlu результата всегда пересчитывается через MluEvaluator.
    /// </summary>
    public double? MluModel { get; init; }

    /// <summary>Диагностическое сообщение бэкенда/адаптера (например, при Invalid/Unknown).</summary>
    public string? Message { get; init; }

    /// <summary>Метаданные прогона (backend/version/threads/time_limit/relative_gap/eps/#vars/#rows/reason).</summary>
    public SolverRunInfo? RunInfo { get; init; }
}
