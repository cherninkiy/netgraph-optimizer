using System.Globalization;

namespace NetGraph.Compare;

/// <summary>CLI-опции harness сравнения эвристик и MIP (этап 6).</summary>
internal sealed record ComparisonCliOptions
{
    public const string SuiteName = "optimality-gap";

    public string Suite { get; init; } = SuiteName;
    public IReadOnlyList<string> Scenarios { get; init; } = Array.Empty<string>();
    public int Repeats { get; init; } = 1;
    public string MipBackend { get; init; } = "highs-native";
    public string MipCrossCheckBackend { get; init; } = "auto";
    public double MipTimeLimitSeconds { get; init; } = 60d;
    public int MipThreads { get; init; } = 1;
    public double RelativeGap { get; init; }
    public string? ExportDirectory { get; init; }
    public bool ShowHelp { get; init; }

    public static ComparisonCliOptions Parse(string[] args)
    {
        string? suite = null;
        bool all = false;
        var scenarios = new List<string>();
        int repeats = 1;
        string mipBackend = "highs-native";
        string mipCrossCheckBackend = "auto";
        double mipTimeLimit = 60d;
        int mipThreads = 1;
        double relativeGap = 0d;
        string? exportDirectory = null;
        bool showHelp = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string NextValue()
            {
                if (i + 1 >= args.Length)
                    throw new ArgumentException($"Опция '{arg}' требует значение.");
                return args[++i];
            }

            switch (arg)
            {
                case "--suite":
                    suite = NextValue();
                    break;
                case "--all":
                    all = true;
                    break;
                case "--scenario":
                    scenarios.AddRange(SplitValues(NextValue()));
                    break;
                case "--repeats":
                    repeats = ParsePositiveInt(NextValue(), "--repeats");
                    break;
                case "--mip-backend":
                    mipBackend = NextValue().Trim();
                    break;
                case "--mip-cross-backend":
                    mipCrossCheckBackend = NextValue().Trim();
                    break;
                case "--mip-time-limit":
                    mipTimeLimit = ParseSeconds(NextValue());
                    break;
                case "--mip-threads":
                    mipThreads = ParsePositiveInt(NextValue(), "--mip-threads");
                    break;
                case "--relative-gap":
                    relativeGap = ParseNonNegativeDouble(NextValue(), "--relative-gap");
                    break;
                case "--export":
                case "--export-dir":
                    exportDirectory = NextValue();
                    break;
                case "--help":
                case "-h":
                    showHelp = true;
                    break;
                default:
                    throw new ArgumentException($"Неизвестная опция '{arg}'.");
            }
        }

        if (showHelp)
            return new ComparisonCliOptions { ShowHelp = true };

        if (string.IsNullOrWhiteSpace(suite)
            || (!string.Equals(suite, SuiteName, StringComparison.Ordinal)
                && !string.Equals(suite, "comparison", StringComparison.Ordinal)
                && !string.Equals(suite, "solver-matrix", StringComparison.Ordinal)))
        {
            throw new ArgumentException($"Ожидается --suite {SuiteName}.");
        }

        if (!all && scenarios.Count == 0)
            throw new ArgumentException("Укажите --all или хотя бы один --scenario <id>.");

        if (!MipBenchCliOptions.SupportedBackends.Contains(mipBackend, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Неизвестный backend '{mipBackend}'. Поддерживаются: {string.Join(", ", MipBenchCliOptions.SupportedBackends)}.");
        }

        bool crossValid = string.Equals(mipCrossCheckBackend, "auto", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mipCrossCheckBackend, "none", StringComparison.OrdinalIgnoreCase)
            || MipBenchCliOptions.SupportedBackends.Contains(mipCrossCheckBackend, StringComparer.Ordinal);
        if (!crossValid)
        {
            throw new ArgumentException(
                $"Неизвестный cross-check backend '{mipCrossCheckBackend}'. Поддерживаются: auto, none, {string.Join(", ", MipBenchCliOptions.SupportedBackends)}.");
        }

        return new ComparisonCliOptions
        {
            Suite = SuiteName,
            Scenarios = all ? Array.Empty<string>() : scenarios.Distinct(StringComparer.Ordinal).ToArray(),
            Repeats = repeats,
            MipBackend = mipBackend,
            MipCrossCheckBackend = mipCrossCheckBackend.ToLowerInvariant(),
            MipTimeLimitSeconds = mipTimeLimit,
            MipThreads = mipThreads,
            RelativeGap = relativeGap,
            ExportDirectory = exportDirectory
        };
    }

    public static string HelpText =>
        """
        NetGraph.Compare --suite optimality-gap [опции]

        Сравнение эвристик (Beam, B&B) и точных решателей (Exhaustive, MIP) на
        фиксированных сценариях InstanceCatalog. MIP и B&B с лимитами измеряются
        Stopwatch + фиксированными прогонами; MIP выполняется в изолированном
        worker-процессе выбранного backend'а.

        Опции:
          --suite optimality-gap     набор сценариев этапа 6
          --all                      все сценарии InstanceCatalog
          --scenario <id[,id]>       выбранные сценарии (можно повторять)
          --repeats N                число повторов (по умолчанию 1)
          --mip-backend <name>       backend MIP (по умолчанию highs-native)
          --mip-cross-backend <name> второй backend для tiny-*/small-* (auto/none/имя; по умолчанию auto)
          --mip-time-limit <v>       лимит MIP (60s/число/ms; по умолчанию 60s; 5s LB-кривая добавляется отдельно)
          --mip-threads N            потоков MIP (по умолчанию 1)
          --relative-gap G           относительный gap MIP (по умолчанию 0)
          --export <dir>             записать optimality-gap.csv и .md в <dir>-<timestamp>/
          --help, -h                 эта справка
        """;

    private static IEnumerable<string> SplitValues(string value)
        => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static double ParseSeconds(string token)
    {
        string normalized = token.Trim();
        double scale = 1d;
        if (normalized.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^2];
            scale = 1d / 1000d;
        }
        else if (normalized.EndsWith("s", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^1];
        }

        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value) || value <= 0d)
            throw new ArgumentException($"Некорректный time limit '{token}'.");
        return value * scale;
    }

    private static int ParsePositiveInt(string value, string option)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1)
            throw new ArgumentException($"Опция {option} требует целое >= 1, получено '{value}'.");
        return parsed;
    }

    private static double ParseNonNegativeDouble(string value, string option)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            || !double.IsFinite(parsed) || parsed < 0d)
            throw new ArgumentException($"Опция {option} требует конечное число >= 0, получено '{value}'.");
        return parsed;
    }
}
