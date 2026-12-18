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

/// <summary>Статистика прогона решателя.</summary>
public sealed record SolverStats(
    long ExploredNodes,
    bool BudgetExhausted,
    TimeSpan Elapsed,
    BranchAndBoundMode? Mode = null,
    double? TimeToFirstIncumbentMs = null,
    double? TimeToProofMs = null);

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
}
