using System.Globalization;

namespace NetGraph.Compare;

/// <summary>Добавляет timestamp-суффикс к каталогу экспорта, чтобы прогоны не перезаписывали друг друга.</summary>
internal static class ExportPath
{
    public static string WithTimestamp(string directory)
    {
        string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0) trimmed = "export";

        string? parent = Path.GetDirectoryName(trimmed);
        string name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(name)) name = "export";

        string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string candidate = Combine(parent, $"{name}-{timestamp}");
        int suffix = 1;
        while (Directory.Exists(candidate) || File.Exists(candidate))
        {
            candidate = Combine(parent, $"{name}-{timestamp}-{suffix}");
            suffix++;
        }
        return candidate;
    }

    private static string Combine(string? parent, string name)
        => string.IsNullOrEmpty(parent) ? name : Path.Combine(parent, name);
}
