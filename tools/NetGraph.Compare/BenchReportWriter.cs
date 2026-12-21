using System.Globalization;
using System.Text;
using NetGraph.Compare.Common;

namespace NetGraph.Compare;

/// <summary>Агрегация повторов и выгрузка Markdown (median/spread) и CSV (все прогоны).</summary>
internal static class BenchReportWriter
{
    public static string RenderMarkdown(IReadOnlyList<MipBenchMeasurement> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# MIP backend benchmark results (4.3)");
        sb.AppendLine();
        sb.AppendLine($"Rows: {rows.Count} (включая skipped/errors). Время — миллисекунды, RSS — MiB процесса worker.");
        sb.AppendLine();

        var groups = rows
            .GroupBy(m => (m.Backend, m.ScenarioId, m.TimeLimitSeconds, m.Threads, m.WarmStartRequested))
            .OrderBy(g => g.Key.Backend, StringComparer.Ordinal)
            .ThenBy(g => g.Key.ScenarioId, StringComparer.Ordinal)
            .ThenBy(g => g.Key.TimeLimitSeconds)
            .ThenBy(g => g.Key.Threads)
            .ThenBy(g => g.Key.WarmStartRequested);

        sb.AppendLine("| Backend | Version | Scenario | time_limit_s | threads | warm_start | runs | ok | proven_opt | statuses | vars | rows | median_solve_ms | solve_min_ms | solve_max_ms | median_e2e_ms | median_first_ms | median_proof_ms | incumbent_mlu | LB | median_model_build_ms | median_rss_mib | valid | notes |");
        sb.AppendLine("|---|---|---|---:|---:|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---|");

        foreach (var group in groups)
        {
            var all = group.ToList();
            var valid = all.Where(m => m.Error is null && !m.Skipped).ToList();
            var skipped = all.Where(m => m.Skipped).ToList();
            var errors = all.Where(m => m.Error is not null).ToList();
            string statuses = string.Join(",", valid.Select(m => m.Status).Where(s => s.Length > 0).Distinct());
            string version = valid.Select(m => m.Version).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
            double? solveMin = Min(valid.Select(m => m.SolveMs));
            double? solveMax = Max(valid.Select(m => m.SolveMs));
            double? medianRssMib = Median(valid.Select(m => m.PeakWorkingSetBytes is long b ? b / 1048576d : (double?)null));

            var notes = new List<string>();
            if (skipped.Count > 0) notes.Add($"skipped={skipped.Count}: {FirstReasons(skipped.Select(m => m.SkipReason))}");
            if (errors.Count > 0) notes.Add($"errors={errors.Count}: {FirstReasons(errors.Select(m => m.Error))}");

            sb.AppendLine(string.Join(" | ", new[]
            {
                "| " + Md(group.Key.Backend),
                Md(version),
                Md(group.Key.ScenarioId),
                Md(Format(group.Key.TimeLimitSeconds)),
                group.Key.Threads.ToString(CultureInfo.InvariantCulture),
                group.Key.WarmStartRequested ? "beam" : "no",
                all.Count.ToString(CultureInfo.InvariantCulture),
                valid.Count.ToString(CultureInfo.InvariantCulture),
                valid.Count(m => m.ProvenOptimal).ToString(CultureInfo.InvariantCulture),
                Md(statuses),
                Md(FirstInt(valid.Select(m => m.ModelVariables))),
                Md(FirstInt(valid.Select(m => m.ModelRows))),
                Md(Format(Median(valid.Select(m => m.SolveMs)))),
                Md(Format(solveMin)),
                Md(Format(solveMax)),
                Md(Format(Median(valid.Select(m => m.EndToEndMs)))),
                Md(Format(Median(valid.Select(m => m.TimeToFirstIncumbentMs)))),
                Md(Format(Median(valid.Select(m => m.TimeToProofMs)))),
                Md(Format(Median(valid.Select(m => m.MluEvaluated)))),
                Md(Format(Median(valid.Select(m => m.LowerBound)))),
                Md(Format(Median(valid.Select(m => m.ModelBuildMs)))),
                Md(Format(medianRssMib)),
                Md($"{valid.Count(m => m.ValidationOk)}/{valid.Count}"),
                Md(string.Join("; ", notes))
            }) + " |");
        }

        return sb.ToString();
    }

    private static string Md(string? value)
        => (value ?? string.Empty)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string FirstInt(IEnumerable<int?> values)
        => values.FirstOrDefault(v => v.HasValue)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string FirstReasons(IEnumerable<string?> values)
    {
        var reasons = values
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Replace("\r", " ").Replace("\n", " "))
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToList();
        string text = reasons.Count == 0 ? "no reason" : string.Join("; ", reasons);
        return text.Length <= 180 ? text : text[..180] + "…";
    }

    private static string Format(double? value)
        => value is double v && double.IsFinite(v)
            ? v.ToString("0.####", CultureInfo.InvariantCulture)
            : string.Empty;

    private static double? Median(IEnumerable<double?> values)
    {
        double[] sorted = values
            .Where(v => v is double d && double.IsFinite(d))
            .Select(v => v!.Value)
            .OrderBy(v => v)
            .ToArray();
        if (sorted.Length == 0) return null;
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? (sorted[mid - 1] + sorted[mid]) / 2d
            : sorted[mid];
    }

    private static double? Min(IEnumerable<double?> values)
    {
        double[] finite = values
            .Where(v => v is double d && double.IsFinite(d))
            .Select(v => v!.Value)
            .ToArray();
        return finite.Length == 0 ? null : finite.Min();
    }

    private static double? Max(IEnumerable<double?> values)
    {
        double[] finite = values
            .Where(v => v is double d && double.IsFinite(d))
            .Select(v => v!.Value)
            .ToArray();
        return finite.Length == 0 ? null : finite.Max();
    }

    public static string RenderCsv(IReadOnlyList<MipBenchMeasurement> rows)
    {
        string[] header =
        [
            "backend", "version", "scenario", "repeat", "time_limit_s", "threads",
            "relative_gap", "node_limit", "warm_start_requested", "warm_start_hint_provided",
            "warm_start_beam_width", "warm_start_beam_mlu", "warm_start_compute_ms",
            "model_build_ms", "solve_ms", "end_to_end_ms", "time_to_first_incumbent_ms",
            "time_to_proof_ms", "mps_write_ms", "mps_read_ms", "model_load_ms",
            "peak_working_set_bytes", "managed_memory_bytes", "model_variables", "model_rows",
            "status", "proven_optimal", "feasible", "mlu_evaluated", "mlu_model",
            "lower_bound", "termination_reason", "message", "validation_ok",
            "validation_report", "skipped", "skip_reason", "error"
        ];

        var sb = new StringBuilder();
        sb.AppendLine(CsvLine(header));
        foreach (var m in rows)
        {
            sb.AppendLine(CsvLine(
            [
                CsvText(m.Backend),
                CsvText(m.Version),
                CsvText(m.ScenarioId),
                CsvInt(m.RepeatIndex),
                CsvDouble(m.TimeLimitSeconds),
                CsvInt(m.Threads),
                CsvDouble(m.RelativeGap),
                CsvLong(m.NodeLimit),
                CsvBool(m.WarmStartRequested),
                CsvBool(m.WarmStartHintProvided),
                CsvInt(m.WarmStartBeamWidth),
                CsvFloat(m.WarmStartBeamMlu),
                CsvDouble(m.WarmStartComputeMs),
                CsvDouble(m.ModelBuildMs),
                CsvDouble(m.SolveMs),
                CsvDouble(m.EndToEndMs),
                CsvDouble(m.TimeToFirstIncumbentMs),
                CsvDouble(m.TimeToProofMs),
                CsvDouble(m.MpsWriteMs),
                CsvDouble(m.MpsReadMs),
                CsvDouble(m.ModelLoadMs),
                CsvLong(m.PeakWorkingSetBytes),
                CsvLong(m.ManagedMemoryBytes),
                CsvInt(m.ModelVariables),
                CsvInt(m.ModelRows),
                CsvText(m.Status),
                CsvBool(m.ProvenOptimal),
                CsvBool(m.Feasible),
                CsvDouble(m.MluEvaluated),
                CsvDouble(m.MluModel),
                CsvDouble(m.LowerBound),
                CsvText(m.TerminationReason),
                CsvText(m.Message),
                CsvBool(m.ValidationOk),
                CsvText(m.ValidationReport),
                CsvBool(m.Skipped),
                CsvText(m.SkipReason),
                CsvText(m.Error)
            ]));
        }
        return sb.ToString();
    }

    private static string CsvLine(IEnumerable<string> values)
        => string.Join(",", values.Select(EscapeCsv));

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string CsvText(string? value) => value ?? string.Empty;
    private static string CsvBool(bool value) => value ? "true" : "false";
    private static string CsvInt(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    private static string CsvInt(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string CsvLong(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    private static string CsvDouble(double? value)
        => value is double v && double.IsFinite(v) ? v.ToString("G17", CultureInfo.InvariantCulture) : string.Empty;
    private static string CsvDouble(double value)
        => double.IsFinite(value) ? value.ToString("G17", CultureInfo.InvariantCulture) : string.Empty;
    private static string CsvFloat(float? value)
        => value is float v && float.IsFinite(v) ? ((double)v).ToString("G17", CultureInfo.InvariantCulture) : string.Empty;
}
