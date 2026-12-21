namespace NetGraph.Compare;

/// <summary>Одна строка матрицы сравнения: сценарий × решатель × вариант/бюджет × повтор.</summary>
internal sealed record ComparisonRow
{
    public string ScenarioId { get; init; } = string.Empty;
    public int RepeatIndex { get; init; }
    public string Solver { get; init; } = string.Empty;
    public string Variant { get; init; } = string.Empty;
    public string? Role { get; init; }
    public string? Backend { get; init; }
    public string? Version { get; init; }
    public string? Mode { get; init; }
    public long? Budget { get; init; }
    public int? Threads { get; init; }
    public double? TimeLimitSeconds { get; init; }
    public double? RelativeGap { get; init; }

    public string Status { get; init; } = string.Empty;
    public bool Feasible { get; init; }
    public bool ProvenOptimal { get; init; }
    public double? Mlu { get; init; }
    public double? MluModel { get; init; }
    public double? IncumbentMlu { get; init; }
    public double? LowerBound { get; init; }
    public double? OptPool { get; init; }
    public string? OptPoolSource { get; init; }
    public double? GapToOptPool { get; init; }
    public double? GapToLowerBound { get; init; }
    public int? ModelVariables { get; init; }
    public int? ModelRows { get; init; }

    public double? ElapsedMs { get; init; }
    public double? TimeToFirstIncumbentMs { get; init; }
    public double? TimeToProofMs { get; init; }
    public long? ExploredNodes { get; init; }
    public bool? BudgetExhausted { get; init; }
    public bool GapEligible { get; init; } = true;
    public string Allocations { get; init; } = "n/a";

    public string Validation { get; init; } = string.Empty;
    public string? Notes { get; init; }
    public bool Skipped { get; init; }
    public string? SkipReason { get; init; }
    public string? Error { get; init; }
}
