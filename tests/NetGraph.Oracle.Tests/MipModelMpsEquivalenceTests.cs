using System.Globalization;
using System.Text;
using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.Tests;

/// <summary>
/// Проверка 4.2: MipModelBuilder и MPS-экспорт из одного McfInstance/options
/// дают эквивалентную модель (переменные, границы, integrality, objective,
/// строки, коэффициенты и RHS); это же MPS используется внешним CLI-путём.
/// </summary>
[Trait("Category", "Oracle")]
public class MipModelMpsEquivalenceTests
{
    [Theory]
    [InlineData("tiny-1", false, null)]
    [InlineData("tiny-2", true, null)]
    [InlineData("tiny-3", false, 1.5d)]
    public void MipModel_And_MpsExport_HaveEquivalentCanonicalModel(
        string instanceId, bool includeLatency, double? upperBoundOnZ)
    {
        var instance = InstanceCatalog.Get(instanceId).Instance;
        int[] warmStart = instance.Candidates.Select(pool => 0).ToArray();
        var options = new MpsModelOptions
        {
            IncludeLatencyConstraint = includeLatency,
            UpperBoundOnZ = upperBoundOnZ,
            WarmStartAssignment = warmStart
        };

        var model = MipModelBuilder.Build(instance, options);
        var writer = new StringWriter(new StringBuilder(), CultureInfo.InvariantCulture);
        MpsModelWriter.Write(writer, instance, options);
        var parsed = ParseMps(writer.ToString());

        Assert.Equal(model.Variables.Count, parsed.VariableNames.Count);
        Assert.Equal(model.Rows.Count, parsed.RowTypes.Count - 1); // без N OBJ
        Assert.Equal(
            model.Variables.Select(v => v.Name).OrderBy(n => n, StringComparer.Ordinal),
            parsed.VariableNames.OrderBy(n => n, StringComparer.Ordinal));

        // Границы и integrality.
        for (int i = 0; i < model.Variables.Count; i++)
        {
            var variable = model.Variables[i];
            Assert.True(parsed.Bounds.TryGetValue(variable.Name, out var bounds),
                $"В MPS нет границ для переменной {variable.Name}.");
            Assert.Equal(variable.LowerBound, bounds.LowerBound);
            if (double.IsPositiveInfinity(variable.UpperBound))
                Assert.True(double.IsPositiveInfinity(bounds.UpperBound), variable.Name);
            else
                Assert.Equal(variable.UpperBound, bounds.UpperBound);
            Assert.Equal(variable.IsInteger, bounds.IsInteger);

            double expectedObjective = model.ObjectiveCoefficients[i];
            double actualObjective = parsed.ObjectiveCoefficients.TryGetValue(variable.Name, out double c) ? c : 0d;
            Assert.Equal(expectedObjective, actualObjective);
        }

        // Строки, коэффициенты, sense и RHS.
        foreach (var row in model.Rows)
        {
            Assert.True(parsed.RowTypes.TryGetValue(row.Name, out char type), $"В MPS нет строки {row.Name}.");
            char expectedType = row.Sense switch
            {
                MipRowSense.LessOrEqual => 'L',
                MipRowSense.Equal => 'E',
                MipRowSense.GreaterOrEqual => 'G',
                _ => throw new ArgumentOutOfRangeException()
            };
            Assert.Equal(expectedType, type);

            double actualRhs = parsed.Rhs.TryGetValue(row.Name, out double rhs) ? rhs : 0d;
            Assert.Equal(row.Rhs, actualRhs);

            var expectedTerms = row.Terms
                .GroupBy(t => model.Variables[t.VariableIndex].Name)
                .ToDictionary(g => g.Key, g => g.Sum(t => t.Coefficient));
            var actualTerms = parsed.RowCoefficients.TryGetValue(row.Name, out var terms)
                ? terms
                : new Dictionary<string, double>();

            Assert.Equal(
                expectedTerms.Where(kv => kv.Value != 0d).OrderBy(kv => kv.Key, StringComparer.Ordinal),
                actualTerms.Where(kv => kv.Value != 0d).OrderBy(kv => kv.Key, StringComparer.Ordinal));
        }
    }

    private sealed record BoundInfo(double LowerBound, double UpperBound, bool IsInteger);

    private sealed class ParsedMps
    {
        public List<string> VariableNames { get; } = new();
        public Dictionary<string, char> RowTypes { get; } = new();
        public Dictionary<string, Dictionary<string, double>> RowCoefficients { get; } = new();
        public Dictionary<string, double> ObjectiveCoefficients { get; } = new();
        public Dictionary<string, double> Rhs { get; } = new();
        public Dictionary<string, BoundInfo> Bounds { get; } = new();
    }

    private static ParsedMps ParseMps(string text)
    {
        var result = new ParsedMps();
        var bounds = new Dictionary<string, (double Lower, double Upper, bool Integer)>();
        var variableSet = new HashSet<string>(StringComparer.Ordinal);
        string section = string.Empty;
        bool inInteger = false;
        string? objectiveRow = null;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line is "ROWS" or "COLUMNS" or "RHS" or "BOUNDS" or "ENDATA")
            {
                section = line;
                if (line == "ENDATA") break;
                continue;
            }

            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            switch (section)
            {
                case "ROWS":
                    if (parts.Length < 2) continue;
                    char type = parts[0][0];
                    string rowName = parts[1];
                    result.RowTypes[rowName] = type;
                    if (type == 'N') objectiveRow = rowName;
                    break;

                case "COLUMNS":
                    if (line.Contains("'MARKER'", StringComparison.Ordinal))
                    {
                        if (line.Contains("'INTORG'", StringComparison.Ordinal)) inInteger = true;
                        else if (line.Contains("'INTEND'", StringComparison.Ordinal)) inInteger = false;
                        continue;
                    }
                    if (parts.Length < 3) continue;
                    string varName = parts[0];
                    string columnRow = parts[1];
                    double value = double.Parse(parts[2], CultureInfo.InvariantCulture);
                    if (variableSet.Add(varName))
                    {
                        result.VariableNames.Add(varName);
                        bounds[varName] = (0d, double.PositiveInfinity, inInteger);
                    }
                    else if (inInteger)
                    {
                        var current = bounds[varName];
                        bounds[varName] = (current.Lower, current.Upper, true);
                    }

                    if (objectiveRow is not null && columnRow == objectiveRow)
                    {
                        result.ObjectiveCoefficients[varName] = value;
                    }
                    else
                    {
                        if (!result.RowCoefficients.TryGetValue(columnRow, out var rowTerms))
                        {
                            rowTerms = new Dictionary<string, double>(StringComparer.Ordinal);
                            result.RowCoefficients[columnRow] = rowTerms;
                        }
                        rowTerms[varName] = rowTerms.TryGetValue(varName, out double existing)
                            ? existing + value
                            : value;
                    }
                    break;

                case "RHS":
                    if (parts.Length < 3) continue;
                    result.Rhs[parts[1]] = double.Parse(parts[2], CultureInfo.InvariantCulture);
                    break;

                case "BOUNDS":
                    if (parts.Length < 3) continue;
                    string boundType = parts[0];
                    string boundVar = parts[2];
                    if (!bounds.TryGetValue(boundVar, out var b))
                        b = (0d, double.PositiveInfinity, false);

                    double boundValue = parts.Length >= 4
                        ? double.Parse(parts[3], CultureInfo.InvariantCulture)
                        : 0d;
                    b = boundType switch
                    {
                        "BV" => (0d, 1d, true),
                        "LO" => (boundValue, b.Upper, b.Integer),
                        "UP" => (b.Lower, boundValue, b.Integer),
                        "FR" => (double.NegativeInfinity, double.PositiveInfinity, b.Integer),
                        _ => throw new InvalidOperationException($"Неизвестный тип границы MPS: {boundType}.")
                    };
                    bounds[boundVar] = b;
                    break;
            }
        }

        foreach (var (name, b) in bounds)
            result.Bounds[name] = new BoundInfo(b.Lower, b.Upper, b.Integer);
        return result;
    }
}
