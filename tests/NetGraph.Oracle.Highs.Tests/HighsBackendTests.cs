using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.Highs.Tests;

[Trait("Category", "Oracle")]
public class HighsBackendTests
{
    public static IEnumerable<object[]> Cases()
    {
        yield return new object[] { "tiny-1" };
        yield return new object[] { "tiny-2" };
        yield return new object[] { "tiny-3" };
        yield return new object[] { "tiny-4" };
        yield return new object[] { "small-1" };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Solve_MatchesExhaustive_AndPassesValidator(string instanceId)
    {
        var instance = InstanceCatalog.Get(instanceId).Instance;
        var backend = new HighsMipBackend();
        var solver = new MipOracleSolver(backend);

        var expected = new ExhaustiveSolver().Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });
        var result = solver.Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromSeconds(60)
        });

        var report = SolutionValidator.Validate(instance, result);
        Assert.True(report.IsValid, report.ToString());

        Assert.Equal("mip-highs-native", solver.Name);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.Equal(expected.Feasible, result.Feasible);
        Assert.NotNull(result.PathIndices);
        Assert.True(
            ModelTolerances.ApproximatelyEqual(expected.Mlu, result.Mlu),
            $"Ожидался MLU={expected.Mlu}, получено {result.Mlu} ({instanceId}).");

        Assert.NotNull(result.LowerBound);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.LowerBound.Value, result.Mlu));
        Assert.NotNull(result.MluModel);
        Assert.True(
            ModelTolerances.ApproximatelyEqual(result.MluModel.Value, result.Mlu),
            $"MluModel={result.MluModel}, MluEvaluator={result.Mlu} ({instanceId}).");
        Assert.NotNull(result.Stats);
        Assert.Equal(BranchAndBoundMode.Unconstrained, result.Stats.Mode);
        Assert.NotNull(result.RunInfo);
        var run = result.RunInfo;
        Assert.Equal(backend.Name, run.Backend);
        Assert.StartsWith("1.16.1", run.Version);
        Assert.Equal(1, run.Threads);
        Assert.Equal(TimeSpan.FromSeconds(60), run.TimeLimit);
        Assert.Equal(0d, run.RelativeGap);
        Assert.Equal(ModelTolerances.EpsAbs, run.EpsAbs);
        Assert.Equal(ModelTolerances.EpsRel, run.EpsRel);
        Assert.Equal(instance.Candidates.Sum(pool => pool.Length) + 1, run.ModelVariables);
        Assert.True(run.ModelRows > 0);
        Assert.Equal("kOptimal", run.TerminationReason);
        Assert.False(run.WarmStartHintProvided);
    }

    [Fact]
    public void Solve_WithWarmStartHint_MatchesExhaustive()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        int[] initial = instance.Candidates.Select(pool => 0).ToArray();
        var options = new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            InitialAssignment = initial,
            TimeLimit = TimeSpan.FromSeconds(60)
        };

        var expected = new ExhaustiveSolver().Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            InitialAssignment = initial
        });
        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, options);

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.True(ModelTolerances.ApproximatelyEqual(expected.Mlu, result.Mlu));
        Assert.NotNull(result.RunInfo);
        Assert.True(result.RunInfo.WarmStartHintProvided);
        Assert.Equal("kOptimal", result.RunInfo.TerminationReason);
    }
}
