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
        if (!BackendAvailability.Require()) return;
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
        if (!BackendAvailability.Require()) return;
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

    [Theory]
    [InlineData("small-2")]
    [InlineData("small-3")]
    public void Solve_SmallScenarios_ReturnsValidOptimalResult(string instanceId)
    {
        if (!BackendAvailability.Require()) return;
        var instance = InstanceCatalog.Get(instanceId).Instance;
        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromSeconds(60)
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.Equal(result.Mlu <= 1f, result.Feasible);
        Assert.NotNull(result.LowerBound);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.LowerBound.Value, result.Mlu));
        Assert.NotNull(result.MluModel);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.MluModel.Value, result.Mlu));
    }

    [Fact]
    public void Solve_OverloadConstrained_ReturnsInfeasible()
    {
        if (!BackendAvailability.Require()) return;
        var instance = InstanceCatalog.Get("overload").Instance;
        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Constrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromSeconds(60)
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Infeasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.False(result.Feasible);
        Assert.Null(result.PathIndices);
        Assert.Null(result.Utilization);
        Assert.True(float.IsPositiveInfinity(result.Mlu));
        Assert.NotNull(result.RunInfo);
        Assert.NotNull(result.RunInfo.TerminationReason);
    }

    [Fact]
    public void Solve_WarmStartFromBeam_NotWorseThanBeam()
    {
        if (!BackendAvailability.Require()) return;
        var instance = InstanceCatalog.Get("small-1").Instance;
        var beam = new SequentialBeamSolver().Solve(instance, new McfSolverOptions { BeamWidth = 8 });
        Assert.NotNull(beam.PathIndices);

        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromSeconds(60),
            InitialAssignment = beam.PathIndices
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.True(result.RunInfo!.WarmStartHintProvided);
        Assert.True(result.Mlu <= beam.Mlu + ModelTolerances.EpsAbs + ModelTolerances.EpsRel * Math.Max(result.Mlu, beam.Mlu));
    }

    [Fact]
    public void Solve_Control_WithinBeamAndBnbBounds()
    {
        if (!BackendAvailability.Require()) return;
        var instance = InstanceCatalog.Get("control").Instance;

        var beam = new SequentialBeamSolver().Solve(instance, new McfSolverOptions { BeamWidth = 8 });
        Assert.NotNull(beam.PathIndices);
        Assert.True(SolutionValidator.Validate(instance, beam).IsValid);

        var bnb = new ParallelBranchAndBoundSolver().Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            NodeBudget = 10_000,
            InitialUpperBound = beam.Mlu,
            InitialAssignment = beam.PathIndices
        });
        Assert.True(SolutionValidator.Validate(instance, bnb).IsValid);
        Assert.NotNull(bnb.PathIndices);

        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromSeconds(60)
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.True(result.Mlu <= beam.Mlu + ModelTolerances.EpsAbs + ModelTolerances.EpsRel * Math.Max(result.Mlu, beam.Mlu));
        Assert.True(result.Mlu <= bnb.Mlu + ModelTolerances.EpsAbs + ModelTolerances.EpsRel * Math.Max(result.Mlu, bnb.Mlu));
        Assert.NotNull(result.MluModel);
        Assert.True(ModelTolerances.ApproximatelyEqual(result.MluModel.Value, result.LowerBound!.Value));
    }

    [Fact]
    public void Solve_Control_TinyTimeLimit_ReturnsNonOptimalResultOrUnknown()
    {
        if (!BackendAvailability.Require()) return;
        var instance = InstanceCatalog.Get("control").Instance;
        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromMilliseconds(1)
        });

        Assert.True(result.Status is SolverStatus.Feasible or SolverStatus.Unknown);
        Assert.False(result.ProvenOptimal);
        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.NotNull(result.RunInfo);
        Assert.Equal(TimeSpan.FromMilliseconds(1), result.RunInfo.TimeLimit);
        if (result.PathIndices is not null && result.LowerBound is double lowerBound)
            Assert.True(lowerBound <= result.Mlu + ModelTolerances.EpsAbs + ModelTolerances.EpsRel * Math.Max(Math.Abs(lowerBound), result.Mlu));
    }

    [Fact]
    public void Solve_EmptyPool_ReturnsInfeasible()
    {
        if (!BackendAvailability.Require()) return;
        var graph = new NetworkGraph(new List<Link> { new(0, 1, 100f, 1f, 1f) });
        var demands = new[] { new TrafficDemand(0, 1, 10f, 10f) };
        var instance = new McfInstance(graph, demands, new[] { Array.Empty<PathCandidate>() });

        var result = new MipOracleSolver(new HighsMipBackend()).Solve(instance, new McfSolverOptions
        {
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            MaxDegreeOfParallelism = 1,
            TimeLimit = TimeSpan.FromSeconds(60)
        });

        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        Assert.Equal(SolverStatus.Infeasible, result.Status);
        Assert.False(result.ProvenOptimal);
        Assert.False(result.Feasible);
        Assert.Null(result.PathIndices);
        Assert.Null(result.Utilization);
        Assert.True(float.IsPositiveInfinity(result.Mlu));
    }
}
