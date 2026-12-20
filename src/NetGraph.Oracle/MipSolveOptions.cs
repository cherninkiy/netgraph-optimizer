namespace NetGraph.Oracle;

/// <summary>Настройки запуска MIP-бэкенда.</summary>
public sealed record MipSolveOptions
{
    public TimeSpan? TimeLimit { get; init; }

    /// <summary>Относительный MIP gap; по умолчанию 0 (доказывать оптимум).</summary>
    public double RelativeGap { get; init; } = 0d;

    public int Threads { get; init; } = 1;

    public long? NodeLimit { get; init; }
}

/// <summary>Унифицированный статус MIP-бэкенда.</summary>
public enum MipStatus
{
    Optimal,
    Feasible,
    Infeasible,
    Unbounded,
    Unknown
}

/// <summary>Результат решения MIP-бэкенда в унифицированном виде.</summary>
public sealed record MipSolution(
    MipStatus Status,
    double[]? Values,
    double? ObjectiveValue,
    double? BestBound,
    long? NodeCount = null,
    double? WallTimeMs = null,
    double? TimeToFirstIncumbentMs = null,
    double? TimeToProofMs = null,
    string? Message = null,
    string? TerminationReason = null)
{
    public bool ProvenOptimal => Status == MipStatus.Optimal;
}
