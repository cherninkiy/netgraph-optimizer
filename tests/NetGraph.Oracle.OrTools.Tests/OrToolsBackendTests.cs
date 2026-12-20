using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.OrTools.Tests;

[Trait("Category", "Oracle")]
public class OrToolsBackendTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (string solverType in new[] { "SCIP", "CBC" })
        {
            yield return new object[] { solverType, "tiny-1" };
            yield return new object[] { solverType, "tiny-2" };
            yield return new object[] { solverType, "tiny-3" };
            yield return new object[] { solverType, "tiny-4" };
            yield return new object[] { solverType, "small-1" };
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Solve_MatchesExhaustive_AndPassesValidator(string solverType, string instanceId)
    {
        var instance = InstanceCatalog.Get(instanceId).Instance;
        var backend = new OrToolsMipBackend(solverType);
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

        Assert.Equal($"mip-ortools-{solverType.ToLowerInvariant()}", solver.Name);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.Equal(expected.Feasible, result.Feasible);
        Assert.NotNull(result.PathIndices);
        Assert.True(
            ModelTolerances.ApproximatelyEqual(expected.Mlu, result.Mlu),
            $"Ожидался MLU={expected.Mlu}, получено {result.Mlu} ({solverType}, {instanceId}).");

        Assert.NotNull(result.LowerBound);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.LowerBound.Value, result.Mlu));
        Assert.NotNull(result.MluModel);
        Assert.True(
            ModelTolerances.ApproximatelyEqual(result.MluModel.Value, result.Mlu),
            $"MluModel={result.MluModel}, MluEvaluator={result.Mlu} ({solverType}, {instanceId}).");
        Assert.NotNull(result.Stats);
        Assert.Equal(BranchAndBoundMode.Unconstrained, result.Stats.Mode);
        Assert.NotNull(result.RunInfo);
        var run = result.RunInfo;
        Assert.Equal(backend.Name, run.Backend);
        Assert.StartsWith("9.15.6755", run.Version);
        Assert.Equal(1, run.Threads);
        Assert.Equal(TimeSpan.FromSeconds(60), run.TimeLimit);
        Assert.Equal(0d, run.RelativeGap);
        Assert.Equal(ModelTolerances.EpsAbs, run.EpsAbs);
        Assert.Equal(ModelTolerances.EpsRel, run.EpsRel);
        Assert.Equal(instance.Candidates.Sum(pool => pool.Length) + 1, run.ModelVariables);
        Assert.True(run.ModelRows > 0);
        Assert.Equal("OPTIMAL", run.TerminationReason);
        Assert.False(run.WarmStartHintProvided);
    }

    [Theory]
    [InlineData("SCIP")]
    [InlineData("CBC")]
    public void Solve_WithWarmStartHint_MatchesExhaustive(string solverType)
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
        var result = new MipOracleSolver(new OrToolsMipBackend(solverType)).Solve(instance, options);

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.True(ModelTolerances.ApproximatelyEqual(expected.Mlu, result.Mlu));
        Assert.NotNull(result.RunInfo);
        Assert.True(result.RunInfo.WarmStartHintProvided);
        Assert.Equal("OPTIMAL", result.RunInfo.TerminationReason);
    }
}
