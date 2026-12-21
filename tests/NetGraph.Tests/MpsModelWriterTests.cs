using System.Globalization;
using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class MpsModelWriterTests
{
    private static McfInstance SimpleInstance()
    {
        var graph = new NetworkGraph(new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(1, 2, 100f, 3f, 3f)
        });
        var demands = new[] { new TrafficDemand(0, 2, 50f, 10f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 1);
        return new McfInstance(graph, demands, candidates);
    }

    private static List<string[]> ParseColumns(string text)
    {
        var result = new List<string[]>();
        bool inColumns = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line == "COLUMNS") { inColumns = true; continue; }
            if (inColumns && (line == "RHS" || line == "BOUNDS" || line == "ENDATA")) break;
            if (!inColumns) continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && parts[0] != "MARKER")
                result.Add(parts);
        }
        return result;
    }

    private static double Coefficient(List<string[]> columns, string variable, string row)
    {
        var entry = Assert.Single(columns, c => c[0] == variable && c[1] == row);
        return double.Parse(entry[2], CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Write_ProducesExpectedMpsStructureAndCoefficients()
    {
        var instance = SimpleInstance();
        using var sw = new StringWriter();

        var stats = MpsModelWriter.Write(sw, instance);
        string text = sw.ToString();

        Assert.Equal(1, stats.DemandCount);
        Assert.Equal(1, stats.CandidateCount);
        Assert.Equal(2, stats.VariableCount);
        Assert.Equal(3, stats.ConstraintRowCount);
        Assert.Equal(1, stats.AssignmentRowCount);
        Assert.Equal(2, stats.EdgeRowCount);
        Assert.Equal(0, stats.LatencyRowCount);
        Assert.Equal(6, stats.NonZeroCount);

        Assert.Contains("NAME          NETGRAPH", text);
        Assert.Contains("ROWS", text);
        Assert.Contains(" N  OBJ", text);
        Assert.Contains(" L  L_0", text);
        Assert.Contains(" L  L_1", text);
        Assert.Contains(" E  C_0", text);
        Assert.Contains("'INTORG'", text);
        Assert.Contains("'INTEND'", text);
        Assert.Contains("ENDATA", text);
        Assert.Contains("BV BND       y_0_0", text);
        Assert.Contains("LO BND       z", text);

        var columns = ParseColumns(text);
        Assert.Equal(stats.NonZeroCount, columns.Count);
        Assert.Equal(1d, Coefficient(columns, "y_0_0", "C_0"), 12);
        Assert.Equal(0.5d, Coefficient(columns, "y_0_0", "L_0"), 12);
        Assert.Equal(0.5d, Coefficient(columns, "y_0_0", "L_1"), 12);
        Assert.Equal(1d, Coefficient(columns, "z", "OBJ"), 12);
        Assert.Equal(-1d, Coefficient(columns, "z", "L_0"), 12);
        Assert.Equal(-1d, Coefficient(columns, "z", "L_1"), 12);
    }

    [Fact]
    public void Write_IncludeLatencyAndUpperBound_AddsRowsAndBounds()
    {
        var instance = SimpleInstance();
        using var sw = new StringWriter();

        var stats = MpsModelWriter.Write(sw, instance, new MpsModelOptions
        {
            IncludeLatencyConstraint = true,
            UpperBoundOnZ = 1.0
        });
        string text = sw.ToString();

        Assert.Equal(4, stats.ConstraintRowCount);
        Assert.Equal(1, stats.LatencyRowCount);
        Assert.Equal(7, stats.NonZeroCount);
        Assert.Contains(" L  LAT_0", text);
        var columns = ParseColumns(text);
        Assert.Equal(4d, Coefficient(columns, "y_0_0", "LAT_0"), 12);
        Assert.Contains("UP BND       z         1", text);
    }

    [Fact]
    public void Write_WarmStart_ValidatesAssignmentOnly()
    {
        var instance = SimpleInstance();
        using var sw = new StringWriter();
        var stats = MpsModelWriter.Write(sw, instance, new MpsModelOptions
        {
            WarmStartAssignment = new[] { 0 }
        });
        Assert.Equal(1, stats.CandidateCount);

        Assert.Throws<ArgumentException>(() => MpsModelWriter.Write(
            sw, instance, new MpsModelOptions { WarmStartAssignment = new[] { 5 } }));
        Assert.Throws<ArgumentException>(() => MpsModelWriter.Write(
            sw, instance, new MpsModelOptions { WarmStartAssignment = Array.Empty<int>() }));
    }

    [Fact]
    public void Write_InvalidOptionsAndEmptyPool_Throw()
    {
        var instance = SimpleInstance();
        using var sw = new StringWriter();

        Assert.Throws<ArgumentOutOfRangeException>(() => MpsModelWriter.Write(
            sw, instance, new MpsModelOptions { UpperBoundOnZ = -1 }));

        var graph = instance.Graph;
        var demands = new[] { new TrafficDemand(0, 2, 10f, 10f) };
        var emptyPool = new McfInstance(graph, demands, new[] { Array.Empty<PathCandidate>() });
        Assert.Throws<ArgumentException>(() => MpsModelWriter.Write(sw, emptyPool));
    }

    [Fact]
    public void WriteFile_MatchesWriteToTextWriter()
    {
        var instance = SimpleInstance();
        using var sw = new StringWriter();
        MpsModelWriter.Write(sw, instance, new MpsModelOptions { IncludeLatencyConstraint = true });

        string path = Path.Combine(Path.GetTempPath(), $"netgraph-{Guid.NewGuid():N}.mps");
        try
        {
            var stats = MpsModelWriter.WriteFile(path, instance, new MpsModelOptions { IncludeLatencyConstraint = true });
            Assert.Equal(1, stats.DemandCount);
            Assert.Equal(sw.ToString(), File.ReadAllText(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Write_TinyCatalog_StatsAndColumnsAreConsistent()
    {
        foreach (var scenario in InstanceCatalog.All.Where(s => s.Id.StartsWith("tiny-", StringComparison.Ordinal)))
        {
            var instance = scenario.Instance;
            using var sw = new StringWriter();
            var stats = MpsModelWriter.Write(sw, instance);
            string text = sw.ToString();

            int candidateCount = instance.Candidates.Sum(p => p.Length);
            Assert.Equal(instance.Demands.Count, stats.DemandCount);
            Assert.Equal(candidateCount, stats.CandidateCount);
            Assert.Equal(candidateCount + 1, stats.VariableCount);
            Assert.Equal(instance.Demands.Count, stats.AssignmentRowCount);
            Assert.Equal(ParseColumns(text).Count, stats.NonZeroCount);
            Assert.Contains("ENDATA", text);
        }
    }
}

