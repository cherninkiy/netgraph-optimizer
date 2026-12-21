using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetGraph.Compare.Common;

/// <summary>Запрос worker-процессу на один замер MIP-бэкенда (4.3).</summary>
public sealed record MipBenchRequest
{
    public string Backend { get; init; } = string.Empty;
    public string ScenarioId { get; init; } = string.Empty;
    public double? TimeLimitSeconds { get; init; }
    public int Threads { get; init; } = 1;
    public double RelativeGap { get; init; }
    public long? NodeLimit { get; init; }
    public bool WarmStart { get; init; }
    public int WarmStartBeamWidth { get; init; } = 8;
    public bool Warmup { get; init; } = true;
    public int RepeatIndex { get; init; }
}

/// <summary>Один измеренный/пропущенный/ошибочный прогон для CSV/Markdown.</summary>
public sealed record MipBenchMeasurement
{
    public string Backend { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string ScenarioId { get; init; } = string.Empty;
    public int RepeatIndex { get; init; }
    public double? TimeLimitSeconds { get; init; }
    public int Threads { get; init; }
    public double RelativeGap { get; init; }
    public long? NodeLimit { get; init; }
    public bool WarmStartRequested { get; init; }
    public bool WarmStartHintProvided { get; init; }
    public int? WarmStartBeamWidth { get; init; }
    public float? WarmStartBeamMlu { get; init; }
    public double? WarmStartComputeMs { get; init; }

    public double? ModelBuildMs { get; init; }
    public double? SolveMs { get; init; }
    public double? EndToEndMs { get; init; }
    public double? TimeToFirstIncumbentMs { get; init; }
    public double? TimeToProofMs { get; init; }
    public double? MpsWriteMs { get; init; }
    public double? MpsReadMs { get; init; }
    public double? ModelLoadMs { get; init; }
    public long? PeakWorkingSetBytes { get; init; }
    public long? ManagedMemoryBytes { get; init; }

    public int? ModelVariables { get; init; }
    public int? ModelRows { get; init; }
    public string Status { get; init; } = string.Empty;
    public bool ProvenOptimal { get; init; }
    public bool Feasible { get; init; }
    public double? MluEvaluated { get; init; }
    public double? MluModel { get; init; }
    public double? LowerBound { get; init; }
    public string? TerminationReason { get; init; }
    public string? Message { get; init; }
    public bool ValidationOk { get; init; }
    public string? ValidationReport { get; init; }

    public bool Skipped { get; init; }
    public string? SkipReason { get; init; }
    public string? Error { get; init; }
}

public sealed record MipBenchResponse
{
    public MipBenchMeasurement? Measurement { get; init; }
    public string? Error { get; init; }
}

public static class MipBenchJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
