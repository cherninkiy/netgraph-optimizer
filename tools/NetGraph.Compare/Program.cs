using NetGraph.Compare;

try
{
    var options = MipBenchCliOptions.Parse(args);
    return await MipBackendBenchRunner.RunAsync(options, Console.Out);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"Ошибка аргументов: {ex.Message}");
    Console.Error.WriteLine();
    Console.Error.WriteLine(MipBenchCliOptions.HelpText);
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Ошибка: {ex.GetType().Name}: {ex.Message}");
    return 1;
}
