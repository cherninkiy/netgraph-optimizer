namespace NetGraph.Core;

/// <summary>Канонические допуски из docs/model.md (раздел 6).</summary>
public static class ModelTolerances
{
    /// <summary>Абсолютная часть допуска сравнения MLU/LB/gap.</summary>
    public const double EpsAbs = 1e-6;

    /// <summary>Относительная часть допуска сравнения MLU/LB/gap.</summary>
    public const double EpsRel = 1e-5;

    /// <summary>Допуск сравнения Latency пути с MaxLatency (float-арифметика).</summary>
    public const float LatencyEpsilon = 1e-5f;

    /// <summary>
    /// Симметричное непрерывное правило сравнения:
    /// |a - b| &lt;= EpsAbs + EpsRel * max(|a|, |b|).
    /// </summary>
    public static bool ApproximatelyEqual(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b))
            return false;
        if (double.IsInfinity(a) || double.IsInfinity(b))
            return a.Equals(b);

        return Math.Abs(a - b) <= EpsAbs + EpsRel * Math.Max(Math.Abs(a), Math.Abs(b));
    }

    public static bool ApproximatelyEqual(float a, float b)
        => ApproximatelyEqual((double)a, (double)b);
}
