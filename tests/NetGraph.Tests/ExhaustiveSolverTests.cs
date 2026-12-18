using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class ExhaustiveSolverTests
{
    private static NetworkGraph SampleGraph()
        => new(new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(0, 2, 100f, 2f, 2f),
            new(1, 3, 100f, 1f, 1f),
            new(2, 3, 100f, 1f, 1f),
            new(1, 0, 100f, 1f, 1f),
            new(2, 0, 100f, 2f, 2f),
            new(3, 1, 100f, 1f, 1f),
            new(3, 2, 100f, 1f, 1f)
        });

    private static (McfInstance Instance, float ExpectedMlu) SmallBruteForceCase()
    {
        var graph = SampleGraph();
        var demands = new[]
        {
            new TrafficDemand(0, 3, 40f, 100f),
            new TrafficDemand(0, 3, 30f, 100f),
            new TrafficDemand(1, 2, 20f, 100f)
        };
        var candidates = CandidateBuilder.Build(graph, demands, k: 3);
        var instance = new McfInstance(graph, demands, candidates);

        float expected = float.PositiveInfinity;
        var assignment = new int[demands.Length];
        var util = new float[graph.LinksCount];

        void Rec(int idx)
        {
            if (idx == demands.Length)
            {
                float mlu = MluEvaluator.Evaluate(graph, candidates, assignment, util);
                if (mlu < expected) expected = mlu;
                return;
            }

            for (int ci = 0; ci < candidates[idx].Length; ci++)
            {
                assignment[idx] = ci;
                Rec(idx + 1);
            }
        }

        Rec(0);
        return (instance, expected);
    }

    [Fact]
    public void Exhaustive_MatchesBruteForce_AndReturnsValidOptimalResult()
    {
        var (instance, expected) = SmallBruteForceCase();
        var solver = new ExhaustiveSolver();

        var result = solver.Solve(instance);

        Assert.Equal("exhaustive", solver.Name);
        Assert.Equal(SolverStatus.Optimal, result.Status);
        Assert.True(result.ProvenOptimal);
        Assert.NotNull(result.PathIndices);
        Assert.NotNull(result.Utilization);
        Assert.NotNull(result.LowerBound);
        Assert.Equal(result.Mlu, result.LowerBound!.Value, 3);
        Assert.Equal(expected, result.Mlu, 3);
        Assert.True(SolutionValidator.Validate(instance, result).IsValid);
    }

    [Fact]
    public void Exhaustive_MatchesBranchAndBound_OnTinyCatalog()
    {
        var tiny = InstanceCatalog.All
            .Where(s => s.Id.StartsWith("tiny-", StringComparison.Ordinal))
            .ToArray();

        foreach (var scenario in tiny)
        {
            var instance = scenario.Instance;
            var exhaustive = new ExhaustiveSolver().Solve(instance);
            Assert.True(SolutionValidator.Validate(instance, exhaustive).IsValid, scenario.Id);

            var bnbUnconstrained = new ParallelBranchAndBoundSolver().Solve(
                instance,
                new McfSolverOptions
                {
                    MaxDegreeOfParallelism = 1,
                    NodeBudget = 1_000_000,
                    BranchAndBoundMode = BranchAndBoundMode.Unconstrained
                });

            Assert.True(bnbUnconstrained.ProvenOptimal, $"{scenario.Id}: B&B unconstrained");
            Assert.True(
                ModelTolerances.ApproximatelyEqual(exhaustive.Mlu, bnbUnconstrained.Mlu),
                $"{scenario.Id}: exhaustive={exhaustive.Mlu}, bnb={bnbUnconstrained.Mlu}");
            Assert.True(SolutionValidator.Validate(instance, bnbUnconstrained).IsValid, scenario.Id);

            var bnbConstrained = new ParallelBranchAndBoundSolver().Solve(
                instance,
                new McfSolverOptions
                {
                    MaxDegreeOfParallelism = 1,
                    NodeBudget = 1_000_000,
                    BranchAndBoundMode = BranchAndBoundMode.Constrained
                });

            if (exhaustive.Feasible)
            {
                Assert.True(bnbConstrained.ProvenOptimal, $"{scenario.Id}: B&B constrained");
                Assert.True(bnbConstrained.Feasible, scenario.Id);
                Assert.True(
                    ModelTolerances.ApproximatelyEqual(exhaustive.Mlu, bnbConstrained.Mlu),
                    $"{scenario.Id}: exhaustive={exhaustive.Mlu}, constrained={bnbConstrained.Mlu}");
            }
            else
            {
                Assert.Equal(SolverStatus.Infeasible, bnbConstrained.Status);
                Assert.Null(bnbConstrained.PathIndices);
                Assert.False(bnbConstrained.ProvenOptimal);
            }

            Assert.True(SolutionValidator.Validate(instance, bnbConstrained).IsValid, scenario.Id);
        }
    }

    [Fact]
    public void Exhaustive_WithInitialAssignment_ReturnsSameOptimum()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        var beam = new SequentialBeamSolver().Solve(instance, new McfSolverOptions { BeamWidth = 4 });
        var withoutWarmStart = new ExhaustiveSolver().Solve(instance);

        var withWarmStart = new ExhaustiveSolver().Solve(instance, new McfSolverOptions
        {
            InitialAssignment = beam.PathIndices,
            InitialUpperBound = beam.Mlu
        });

        Assert.Equal(SolverStatus.Optimal, withWarmStart.Status);
        Assert.True(withWarmStart.ProvenOptimal);
        Assert.Equal(withoutWarmStart.Mlu, withWarmStart.Mlu, 3);
        Assert.True(SolutionValidator.Validate(instance, withWarmStart).IsValid);
    }

    [Fact]
    public void Exhaustive_ExceedingMaxCombinations_ReturnsUnknown()
    {
        var graph = new NetworkGraph(new List<Link>
        {
            new(0, 1, 100f, 1f, 1f),
            new(1, 3, 100f, 1f, 1f),
            new(0, 2, 100f, 1f, 1f),
            new(2, 3, 100f, 1f, 1f)
        });
        var demands = new[] { new TrafficDemand(0, 3, 10f, 100f) };
        var candidates = CandidateBuilder.Build(graph, demands, k: 2);
        var instance = new McfInstance(graph, demands, candidates);
        Assert.True(candidates[0].Length >= 2); // произведение пулов > 1

        var result = new ExhaustiveSolver(maxCombinations: 1).Solve(instance);

        Assert.Equal(SolverStatus.Unknown, result.Status);
        Assert.Null(result.PathIndices);
        Assert.False(result.Feasible);
        Assert.False(result.ProvenOptimal);
        Assert.NotNull(result.Stats);
        Assert.True(result.Stats!.BudgetExhausted);
    }

    [Fact]
    public void Exhaustive_HandlesEmptyDemandsAndEmptyPool()
    {
        var graph = SampleGraph();
        var emptyInstance = new McfInstance(
            graph, Array.Empty<TrafficDemand>(), Array.Empty<PathCandidate[]>());

        var empty = new ExhaustiveSolver().Solve(emptyInstance);
        Assert.True(empty.Feasible);
        Assert.Equal(0f, empty.Mlu, 3);
        Assert.Equal(SolverStatus.Optimal, empty.Status);
        Assert.True(SolutionValidator.Validate(emptyInstance, empty).IsValid);

        var demands = new[] { new TrafficDemand(0, 3, 10f, 100f) };
        var infeasibleInstance = new McfInstance(
            graph, demands, new[] { Array.Empty<PathCandidate>() });
        var infeasible = new ExhaustiveSolver().Solve(infeasibleInstance);
        Assert.Equal(SolverStatus.Infeasible, infeasible.Status);
        Assert.Null(infeasible.PathIndices);
        Assert.False(infeasible.Feasible);
        Assert.True(float.IsPositiveInfinity(infeasible.Mlu));
        Assert.True(SolutionValidator.Validate(infeasibleInstance, infeasible).IsValid);
    }
}

