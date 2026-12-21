namespace NetGraph.Oracle;

public enum MipRowSense
{
    LessOrEqual,
    Equal,
    GreaterOrEqual
}

/// <summary>Переменная MIP-модели: имя, границы и целочисленность.</summary>
public sealed record MipVariable(string Name, double LowerBound, double UpperBound, bool IsInteger);

/// <summary>Одно слагаемое строки MIP-модели.</summary>
public sealed record MipTerm(int VariableIndex, double Coefficient);

/// <summary>Строка ограничения MIP-модели.</summary>
public sealed record MipRow(
    string Name,
    MipRowSense Sense,
    double Rhs,
    IReadOnlyList<MipTerm> Terms);

/// <summary>
/// Универсальная path-based MIP-модель для адаптеров OR-Tools и HiGHS.
/// Переменные: y_{d,p} (binary) в порядке спросов/кандидатов, затем z (continuous).
/// </summary>
public sealed class MipModel
{
    public IReadOnlyList<MipVariable> Variables { get; }

    public IReadOnlyList<MipRow> Rows { get; }

    public IReadOnlyList<double> ObjectiveCoefficients { get; }

    public bool IsMinimization { get; }

    public double[]? SolutionHint { get; }

    public IReadOnlyList<int> DemandOffsets { get; }

    public int DemandCount { get; }

    public int CandidateCount { get; }

    public int ZVariableIndex { get; }

    public MipModel(
        IReadOnlyList<MipVariable> variables,
        IReadOnlyList<MipRow> rows,
        IReadOnlyList<double> objectiveCoefficients,
        bool isMinimization,
        double[]? solutionHint,
        IReadOnlyList<int> demandOffsets,
        int demandCount,
        int candidateCount)
    {
        Variables = variables;
        Rows = rows;
        ObjectiveCoefficients = objectiveCoefficients;
        IsMinimization = isMinimization;
        SolutionHint = solutionHint;
        DemandOffsets = demandOffsets;
        DemandCount = demandCount;
        CandidateCount = candidateCount;
        ZVariableIndex = variables.Count - 1;
    }
}
