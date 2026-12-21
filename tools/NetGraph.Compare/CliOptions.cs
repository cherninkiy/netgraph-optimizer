using System.Globalization;

namespace NetGraph.Compare;

internal sealed record MipBenchCliOptions
{
    public static readonly string[] SupportedBackends = ["ortools-scip", "ortools-cbc", "highs-native"];

    public string Suite { get; init; } = string.Empty;
    public IReadOnlyList<string> Scenarios { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Backends { get; init; } = SupportedBackends;
    public IReadOnlyList<double> TimeLimitSeconds { get; init; } = [5d, 60d];
    public IReadOnlyList<int> Threads { get; init; } = [1];
    public bool IncludeWarmStart { get; init; }
    public int Repeats { get; init; } = 5;
    public bool Warmup { get; init; } = true;
    public int WarmStartBeamWidth { get; init; } = 8;
    public double RelativeGap { get; init; }
    public long? NodeLimit { get; init; }
    public string? ExportDirectory { get; init; }
    public bool ShowHelp { get; init; }

    public static MipBenchCliOptions Parse(string[] args)
    {
        string? suite = null;
        bool all = false;
        bool includeWarmStart = false;
        bool warmup = true;
        var scenarios = new List<string>();
        var backends = new List<string>();
        var timeLimits = new List<double>();
        var threads = new List<int>();
        int repeats = 5;
        int beamWidth = 8;
        double relativeGap = 0d;
        long? nodeLimit = null;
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
                case "--backend":
                case "--backends":
                    backends.AddRange(SplitValues(NextValue()));
                    break;
                case "--time-limit":
                    foreach (string token in SplitValues(NextValue()))
                        timeLimits.Add(ParseSeconds(token));
                    break;
                case "--threads":
                    foreach (string token in SplitValues(NextValue()))
                        threads.Add(ParseThreads(token));
                    break;
                case "--warm-start":
                    includeWarmStart = true;
                    break;
                case "--warmup":
                    warmup = true;
                    break;
                case "--no-warmup":
                    warmup = false;
                    break;
                case "--repeats":
                    repeats = ParsePositiveInt(NextValue(), "--repeats");
                    break;
                case "--warm-start-beam-width":
                    beamWidth = ParsePositiveInt(NextValue(), "--warm-start-beam-width");
                    break;
                case "--relative-gap":
                    relativeGap = ParseNonNegativeDouble(NextValue(), "--relative-gap");
                    break;
                case "--node-limit":
                    nodeLimit = ParsePositiveLong(NextValue(), "--node-limit");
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
            return new MipBenchCliOptions { ShowHelp = true };

        if (string.IsNullOrWhiteSpace(suite) || !string.Equals(suite, "mip-backends", StringComparison.Ordinal))
            throw new ArgumentException("Ожидается --suite mip-backends.");
        if (!all && scenarios.Count == 0)
            throw new ArgumentException("Укажите --all или хотя бы один --scenario <id>.");

        var selectedBackends = (backends.Count > 0 ? backends : SupportedBackends.ToList())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (string backend in selectedBackends)
        {
            if (!SupportedBackends.Contains(backend, StringComparer.Ordinal))
                throw new ArgumentException(
                    $"Неизвестный backend '{backend}'. Поддерживаются: {string.Join(", ", SupportedBackends)}.");
        }

        if (timeLimits.Count == 0) timeLimits.AddRange([5d, 60d]);
        if (threads.Count == 0) threads.Add(1);
        timeLimits = timeLimits.Distinct().ToList();
        threads = threads.Distinct().ToList();

        return new MipBenchCliOptions
        {
            Suite = "mip-backends",
            Scenarios = all ? Array.Empty<string>() : scenarios.Distinct(StringComparer.Ordinal).ToArray(),
            Backends = selectedBackends,
            TimeLimitSeconds = timeLimits,
            Threads = threads,
            IncludeWarmStart = includeWarmStart,
            Repeats = repeats,
            Warmup = warmup,
            WarmStartBeamWidth = beamWidth,
            RelativeGap = relativeGap,
            NodeLimit = nodeLimit,
            ExportDirectory = exportDirectory
        };
    }

    public static string HelpText =>
        """
        NetGraph.Compare --suite mip-backends [опции]

        Прогон OR-Tools (SCIP/CBC) и HiGHS через изолированные worker-процессы
        (по одному native-пакету на процесс). Основные прогоны: threads=1,
        relative_gap=0, без warm start. Дополнительные строки: --warm-start
        (incumbent из SequentialBeamSolver), --threads auto.

        Опции:
          --suite mip-backends       обязательный набор сценариев этапа 4
          --all                      все сценарии InstanceCatalog
          --scenario <id[,id]>       выбранные сценарии (можно повторять)
          --backends <names>         ortools-scip,ortools-cbc,highs-native (по умолчанию все)
          --time-limit <v[,v]>       секунды (5s/60s/число; можно повторять); по умолчанию 5,60
          --threads <v[,v]>          1 или auto (можно повторять); по умолчанию 1
          --warm-start               добавить строки с incumbent из Beam
          --warm-start-beam-width N  ширина Beam для warm start (по умолчанию 8)
          --repeats N                число повторов (по умолчанию 5)
          --warmup / --no-warmup     лёгкий прогрев JIT/backend на tiny-1 (по умолчанию включён)
          --relative-gap G           относительный gap (по умолчанию 0)
          --node-limit N             лимит узлов (опционально)
          --export <dir>             записать mip-backends.csv и mip-backends.md в <dir>-<timestamp>/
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

    private static int ParseThreads(string token)
    {
        string normalized = token.Trim();
        if (string.Equals(normalized, "auto", StringComparison.OrdinalIgnoreCase))
            return Math.Max(1, Environment.ProcessorCount);
        if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < 1)
            throw new ArgumentException($"Некорректное значение threads '{token}' (ожидается >=1 или auto).");
        return value;
    }

    private static int ParsePositiveInt(string value, string option)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1)
            throw new ArgumentException($"Опция {option} требует целое >= 1, получено '{value}'.");
        return parsed;
    }

    private static long ParsePositiveLong(string value, string option)
    {
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) || parsed < 1)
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
