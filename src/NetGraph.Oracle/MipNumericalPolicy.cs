using NetGraph.Core;

namespace NetGraph.Oracle;

/// <summary>
/// Численная политика MIP-оракула и тестовых прогонов:
/// тестовый профиль — threads=1, relative_gap=0; допуски берутся только из
/// ModelTolerances (EpsAbs/EpsRel), локальные eps не вводятся.
/// </summary>
public static class MipNumericalPolicy
{
    public const int TestThreads = 1;
    public const double TestRelativeGap = 0d;

    public static MipSolveOptions CreateTestOptions(TimeSpan? timeLimit = null, long? nodeLimit = null)
        => new()
        {
            TimeLimit = timeLimit,
            RelativeGap = TestRelativeGap,
            Threads = TestThreads,
            NodeLimit = nodeLimit
        };

    public static void Validate(MipSolveOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Threads < 1)
            throw new ArgumentOutOfRangeException(
                nameof(options), $"Threads должен быть >= 1, получено {options.Threads}.");
        if (!double.IsFinite(options.RelativeGap) || options.RelativeGap < 0d)
            throw new ArgumentOutOfRangeException(
                nameof(options), $"RelativeGap должен быть конечным >= 0, получено {options.RelativeGap}.");
        if (options.TimeLimit is TimeSpan timeLimit && timeLimit <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(
                nameof(options), $"TimeLimit должен быть > 0, получено {timeLimit}.");
        if (options.NodeLimit is long nodeLimit && nodeLimit <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(options), $"NodeLimit должен быть > 0, получено {nodeLimit}.");
    }

    /// <summary>
    /// True, если разрыв между incumbent (ObjectiveValue/z) и best_bound
    /// укладывается в канонический допуск ModelTolerances.ApproximatelyEqual.
    /// Без best_bound доказательство оптимума не подтверждается.
    /// </summary>
    public static bool IsGapWithinTolerance(double? incumbent, double? bestBound)
    {
        if (incumbent is not double value || bestBound is not double bound)
            return false;
        if (!double.IsFinite(value) || !double.IsFinite(bound))
            return false;
        return ModelTolerances.ApproximatelyEqual(value, bound);
    }
}
