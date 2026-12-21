using System.Collections.Concurrent;
using NetGraph.Core;
using NetGraph.Oracle;

namespace NetGraph.Oracle.OrTools.Tests;

/// <summary>
/// Проверяет доступность native runtime OR-Tools до выполнения теста; если
/// нативная библиотека не загружается, тест выполняет условный возврат с
/// диагностикой в выводе, а не падает. Проверка кэшируется на solver type.
/// </summary>
internal static class BackendAvailability
{
    private static readonly ConcurrentDictionary<string, string?> Cache = new(StringComparer.Ordinal);

    public static bool Require(string solverType)
    {
        string? reason = Cache.GetOrAdd(solverType, Probe);
        if (reason is not null)
        {
            Console.WriteLine($"SKIPPED: {reason}");
            return false;
        }
        return true;
    }

    private static string? Probe(string solverType)
    {
        try
        {
            var backend = new OrToolsMipBackend(solverType);
            var model = MipModelBuilder.Build(InstanceCatalog.Get("tiny-1").Instance);
            _ = backend.Solve(model, MipNumericalPolicy.CreateTestOptions(TimeSpan.FromSeconds(30)));
            return null;
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            return $"OR-Tools native runtime для {solverType} недоступен: {ex.GetType().Name}: {ex.Message}";
        }
    }

    internal static bool IsLoadFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DllNotFoundException
                or TypeInitializationException
                or BadImageFormatException
                or FileNotFoundException
                or EntryPointNotFoundException)
            {
                return true;
            }
        }
        return exception.Message.Contains("недоступен", StringComparison.OrdinalIgnoreCase);
    }
}
