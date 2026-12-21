using NetGraph.Compare;

const string RootHelpText =
    """
    NetGraph.Compare — сравнение решателей и MIP backend'ов (net10.0)

    Suites:
      --suite mip-backends       сравнение OR-Tools SCIP/CBC и HiGHS (этап 4)
      --suite optimality-gap     матрица Beam/B&B/Exhaustive/MIP (этап 6)

    Для справки по suite: --suite <name> --help
    """;

try
{
    if (args.Any(a => a is "--help" or "-h") && FindSuite(args) is null)
    {
        Console.Out.WriteLine(RootHelpText);
        return 0;
    }

    string? suite = FindSuite(args);
    return suite switch
    {
        "mip-backends" => await MipBackendBenchRunner.RunAsync(MipBenchCliOptions.Parse(args), Console.Out),
        "optimality-gap" or "comparison" or "solver-matrix" =>
            await ComparisonRunner.RunAsync(ComparisonCliOptions.Parse(args), Console.Out),
        null => throw new ArgumentException("Укажите --suite mip-backends или --suite optimality-gap."),
        _ => throw new ArgumentException(
            $"Неизвестный suite '{suite}'. Поддерживаются: mip-backends, optimality-gap.")
    };
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"Ошибка аргументов: {ex.Message}");
    Console.Error.WriteLine();
    Console.Error.WriteLine(SuiteHelp(args));
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Ошибка: {ex.GetType().Name}: {ex.Message}");
    return 1;
}

static string? FindSuite(string[] args)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], "--suite", StringComparison.Ordinal))
            return args[i + 1];
    }
    return null;
}

static string SuiteHelp(string[] args)
{
    string? suite = FindSuite(args);
    return suite switch
    {
        "mip-backends" => MipBenchCliOptions.HelpText,
        "optimality-gap" or "comparison" or "solver-matrix" => ComparisonCliOptions.HelpText,
        _ => RootHelpText
    };
}
