using System.Globalization;
using System.Text;
using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.Tests;

[Trait("Category", "Oracle")]
public class MipModelBuilderTests
{
    private static McfInstance Tiny(string id = "tiny-1") => InstanceCatalog.Get(id).Instance;

    [Fact]
    public void Build_MatchesMpsSizesAndNonZeroCount()
    {
        var instance = Tiny("tiny-2");
        int[] warmStart = instance.Candidates.Select(pool => 0).ToArray();
        var options = new MpsModelOptions
        {
            IncludeLatencyConstraint = true,
            UpperBoundOnZ = 1.5,
            WarmStartAssignment = warmStart
        };

        var model = MipModelBuilder.Build(instance, options);
        var writer = new StringWriter(new StringBuilder(), CultureInfo.InvariantCulture);
        var mpsStats = MpsModelWriter.Write(writer, instance, options);

        Assert.Equal(mpsStats.VariableCount, model.Variables.Count);
        Assert.Equal(mpsStats.ConstraintRowCount, model.Rows.Count);
        Assert.Equal(mpsStats.DemandCount, model.DemandCount);
        Assert.Equal(mpsStats.CandidateCount, model.CandidateCount);

        long modelNonZero = model.Rows.Sum(row => row.Terms.LongCount(t => t.Coefficient != 0d))
            + model.ObjectiveCoefficients.LongCount(c => c != 0d);
        Assert.Equal(mpsStats.NonZeroCount, modelNonZero);
    }

    [Fact]
    public void Build_CreatesBinaryPathVariablesAndContinuousZ()
    {
        var instance = Tiny("tiny-1");
        var model = MipModelBuilder.Build(instance);

        Assert.Equal(model.CandidateCount + 1, model.Variables.Count);
        Assert.Equal(model.CandidateCount, model.ZVariableIndex);
        Assert.Equal(0, model.DemandOffsets[0]);
        for (int d = 1; d < model.DemandCount; d++)
            Assert.Equal(model.DemandOffsets[d - 1] + instance.Candidates[d - 1].Length, model.DemandOffsets[d]);

        for (int d = 0; d < instance.Candidates.Length; d++)
        {
            Assert.Equal($"y_{d}_0", model.Variables[model.DemandOffsets[d]].Name);
            for (int p = 0; p < instance.Candidates[d].Length; p++)
            {
                var v = model.Variables[model.DemandOffsets[d] + p];
                Assert.Equal(0d, v.LowerBound);
                Assert.Equal(1d, v.UpperBound);
                Assert.True(v.IsInteger);
            }
        }

        var z = model.Variables[model.ZVariableIndex];
        Assert.Equal("z", z.Name);
        Assert.Equal(0d, z.LowerBound);
        Assert.True(double.IsPositiveInfinity(z.UpperBound));
        Assert.False(z.IsInteger);
        Assert.Equal(1d, model.ObjectiveCoefficients[model.ZVariableIndex]);
        Assert.All(model.ObjectiveCoefficients.Take(model.CandidateCount), c => Assert.Equal(0d, c));
        Assert.True(model.IsMinimization);
        Assert.Null(model.SolutionHint);
    }

    [Fact]
    public void Build_AssignmentAndLinkRowsUseModelCoefficients()
    {
        var instance = Tiny("tiny-1");
        var model = MipModelBuilder.Build(instance);
        var rows = model.Rows.ToDictionary(row => row.Name);

        for (int d = 0; d < model.DemandCount; d++)
        {
            var row = rows[$"C_{d}"];
            Assert.Equal(MipRowSense.Equal, row.Sense);
            Assert.Equal(1d, row.Rhs);
            Assert.Equal(instance.Candidates[d].Length, row.Terms.Count);
            Assert.All(row.Terms, term =>
            {
                Assert.Equal(1d, term.Coefficient);
                int p = term.VariableIndex - model.DemandOffsets[d];
                Assert.InRange(p, 0, instance.Candidates[d].Length - 1);
            });
        }

        bool[] used = new bool[instance.Graph.LinksCount];
        foreach (var pool in instance.Candidates)
            foreach (var candidate in pool)
                foreach (int e in candidate.Edges)
                    used[e] = true;

        for (int e = 0; e < used.Length; e++)
        {
            if (!used[e]) continue;
            var row = rows[$"L_{e}"];
            Assert.Equal(MipRowSense.LessOrEqual, row.Sense);
            Assert.Equal(0d, row.Rhs);
            Assert.Contains(row.Terms, t => t.VariableIndex == model.ZVariableIndex && t.Coefficient == -1d);

            double expectedLoad = 0d;
            for (int d = 0; d < model.DemandCount; d++)
                for (int p = 0; p < instance.Candidates[d].Length; p++)
                    if (instance.Candidates[d][p].Edges.Contains(e))
                        expectedLoad += (double)instance.Demands[d].RequiredBandwidth / instance.Graph.GetLink(e).Bandwidth;

            double actualLoad = row.Terms
                .Where(t => t.VariableIndex != model.ZVariableIndex)
                .Sum(t => t.Coefficient);
            Assert.True(ModelTolerances.ApproximatelyEqual(expectedLoad, actualLoad),
                $"L_{e}: expected={expectedLoad}, actual={actualLoad}");
        }
    }

    [Fact]
    public void Build_WithLatencyAndUpperBound_AddsConstraints()
    {
        var instance = Tiny("tiny-1");
        var options = new MpsModelOptions { IncludeLatencyConstraint = true, UpperBoundOnZ = 1d };
        var model = MipModelBuilder.Build(instance, options);
        var rows = model.Rows.ToDictionary(row => row.Name);

        Assert.Equal(1d, model.Variables[model.ZVariableIndex].UpperBound);
        for (int d = 0; d < model.DemandCount; d++)
        {
            var row = rows[$"LAT_{d}"];
            Assert.Equal(MipRowSense.LessOrEqual, row.Sense);
            Assert.Equal(instance.Demands[d].MaxLatency, row.Rhs);
            for (int p = 0; p < instance.Candidates[d].Length; p++)
            {
                double expectedLatency = instance.Candidates[d][p].Edges
                    .Sum(e => (double)instance.Graph.GetLink(e).Latency);
                var term = Assert.Single(row.Terms, t => t.VariableIndex == model.DemandOffsets[d] + p);
                Assert.True(ModelTolerances.ApproximatelyEqual(expectedLatency, term.Coefficient));
            }
        }
    }

    [Fact]
    public void Build_WarmStart_FillsHintAndZValue()
    {
        var instance = Tiny("tiny-2");
        int[] warmStart = instance.Candidates.Select(pool => pool.Length - 1).ToArray();
        var model = MipModelBuilder.Build(instance, new MpsModelOptions { WarmStartAssignment = warmStart });

        var hint = Assert.IsType<double[]>(model.SolutionHint);
        Assert.Equal(model.Variables.Count, hint.Length);

        for (int d = 0; d < model.DemandCount; d++)
        {
            int chosenIndex = model.DemandOffsets[d] + warmStart[d];
            Assert.Equal(1d, hint[chosenIndex]);
            for (int p = 0; p < instance.Candidates[d].Length; p++)
                if (p != warmStart[d])
                    Assert.Equal(0d, hint[model.DemandOffsets[d] + p]);
        }

        var utilization = new float[instance.Graph.LinksCount];
        float evaluated = MluEvaluator.Evaluate(instance.Graph, instance.Candidates, warmStart, utilization);
        Assert.True(ModelTolerances.ApproximatelyEqual(evaluated, hint[model.ZVariableIndex]),
            $"hint z={hint[model.ZVariableIndex]}, evaluated={evaluated}");
    }

    [Fact]
    public void Build_InvalidWarmStartAndUpperBound_Throws()
    {
        var instance = Tiny("tiny-1");
        int n = instance.Demands.Count;

        Assert.Throws<ArgumentException>(() => MipModelBuilder.Build(
            instance, new MpsModelOptions { WarmStartAssignment = new int[n + 1] }));

        var badRange = new int[n];
        badRange[0] = instance.Candidates[0].Length;
        Assert.Throws<ArgumentException>(() => MipModelBuilder.Build(
            instance, new MpsModelOptions { WarmStartAssignment = badRange }));

        Assert.Throws<ArgumentOutOfRangeException>(() => MipModelBuilder.Build(
            instance, new MpsModelOptions { UpperBoundOnZ = -1d }));
        Assert.Throws<ArgumentOutOfRangeException>(() => MipModelBuilder.Build(
            instance, new MpsModelOptions { UpperBoundOnZ = double.NaN }));
    }

    [Fact]
    public void Build_EmptyPool_Throws()
    {
        var instance = Tiny("tiny-1");
        var pools = instance.Candidates.Select(pool => pool.ToArray()).ToArray();
        pools[0] = Array.Empty<PathCandidate>();
        var withEmpty = new McfInstance(instance.Graph, instance.Demands, pools);
        Assert.Throws<ArgumentException>(() => MipModelBuilder.Build(withEmpty));
    }
}
