using System.Collections.Concurrent;
using NetGraph.Core;
using NetGraph.Oracle;

namespace NetGraph.Oracle.Highs.Tests;

/// <summary>
/// Проверяет доступность native runtime Highs.Native до выполнения теста; если
/// библиотека не загружается, тест выполняет условный возврат с диагностикой в
/// выводе, а не падает.
/// </summary>
internal static class BackendAvailability
{
    private static readonly Lazy<string?> Availability = new(Probe, LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool Require()
    {
        string? reason = Availability.Value;
        if (reason is not null)
        {
            Console.WriteLine($"SKIPPED: {reason}");
            return false;
        }
        return true;
    }

    private static string? Probe()
    {
        try
        {
            var backend = new HighsMipBackend();
            var model = MipModelBuilder.Build(InstanceCatalog.Get("tiny-1").Instance);
            _ = backend.Solve(model, MipNumericalPolicy.CreateTestOptions(TimeSpan.FromSeconds(30)));
            return null;
        }
        catch (Exception ex) when (IsLoadFailure(ex))
        {
            return $"HiGHS native runtime недоступен: {ex.GetType().Name}: {ex.Message}";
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
