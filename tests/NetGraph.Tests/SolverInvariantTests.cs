using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

/// <summary>
/// Инварианты managed-солверов (Beam/B&amp;B/Exhaustive) без внешних MIP-зависимостей.
/// </summary>
public class SolverInvariantTests
{
    private static IEnumerable<(IMcfSolver Solver, McfSolverOptions Options)> ManagedSolvers()
    {
        yield return (new SequentialBeamSolver(), new McfSolverOptions { BeamWidth = 4 });
        yield return (new ParallelBranchAndBoundSolver(), new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 1_000_000,
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        });
        yield return (new ParallelBranchAndBoundSolver(), new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 1_000_000,
            BranchAndBoundMode = BranchAndBoundMode.Constrained
        });
    }

    internal static void AssertValid(McfInstance instance, SolverResult result, string context)
    {
        var report = SolutionValidator.Validate(instance, result);
        Assert.True(report.IsValid, $"{context}: {report}");
        Assert.Equal(result.Mlu <= 1f, result.Feasible);
        if (result.PathIndices is null) return;
        Assert.Equal(instance.Demands.Count, result.PathIndices.Length);
        for (int i = 0; i < result.PathIndices.Length; i++)
            Assert.InRange(result.PathIndices[i], 0, instance.Candidates[i].Length - 1);
    }

    private static double MluTolerance(double a, double b)
        => ModelTolerances.EpsAbs + ModelTolerances.EpsRel * Math.Max(Math.Abs(a), Math.Abs(b));

    [Fact]
    public void Tiny_Beam_IsNotBetterThanOptimum_AndFullWidthMatchesOptimum()
    {
        var tiny = InstanceCatalog.All
            .Where(s => s.Id.StartsWith("tiny-", StringComparison.Ordinal))
            .ToArray();

        foreach (var scenario in tiny)
        {
            var instance = scenario.Instance;
            var opt = new ExhaustiveSolver().Solve(instance);
            AssertValid(instance, opt, $"{scenario.Id}/exhaustive");

            var beam = new SequentialBeamSolver().Solve(instance, new McfSolverOptions { BeamWidth = 8 });
            AssertValid(instance, beam, $"{scenario.Id}/beam");
            Assert.NotNull(beam.PathIndices);
            Assert.True(
                beam.Mlu + MluTolerance(beam.Mlu, opt.Mlu) >= opt.Mlu,
                $"{scenario.Id}: beam={beam.Mlu} лучше OPT_pool={opt.Mlu}");
        }

        var fullInstance = InstanceCatalog.Get("tiny-1").Instance;
        int fullWidth = fullInstance.Candidates.Aggregate(1, (product, pool) => product * pool.Length);
        var fullBeam = new SequentialBeamSolver().Solve(fullInstance, new McfSolverOptions { BeamWidth = fullWidth });
        var fullOpt = new ExhaustiveSolver().Solve(fullInstance);
        AssertValid(fullInstance, fullBeam, "tiny-1/full-width-beam");
        Assert.True(
            ModelTolerances.ApproximatelyEqual(fullBeam.Mlu, fullOpt.Mlu),
            $"full-width beam={fullBeam.Mlu}, opt={fullOpt.Mlu}");
    }

    [Fact]
    public void Tiny_BranchAndBound_SmallBudget_NeverBeatsOptimum_AndIsNotProven()
    {
        foreach (var scenario in InstanceCatalog.All.Where(s => s.Id.StartsWith("tiny-", StringComparison.Ordinal)))
        {
            var instance = scenario.Instance;
            var opt = new ExhaustiveSolver().Solve(instance);
            var bnb = new ParallelBranchAndBoundSolver().Solve(instance, new McfSolverOptions
            {
                MaxDegreeOfParallelism = 1,
                NodeBudget = 1,
                BranchAndBoundMode = BranchAndBoundMode.Unconstrained
            });

            AssertValid(instance, bnb, $"{scenario.Id}/bnb-budget-1");
            Assert.False(bnb.ProvenOptimal, scenario.Id);
            if (bnb.PathIndices is not null && float.IsFinite(bnb.Mlu))
            {
                Assert.True(
                    bnb.Mlu + MluTolerance(bnb.Mlu, opt.Mlu) >= opt.Mlu,
                    $"{scenario.Id}: bnb={bnb.Mlu} лучше OPT_pool={opt.Mlu}");
            }
        }
    }

    [Fact]
    public void Control_ManagedSolvers_ProduceValidResults()
    {
        var instance = InstanceCatalog.Get("control").Instance;

        var beam = new SequentialBeamSolver().Solve(instance, new McfSolverOptions { BeamWidth = 8 });
        AssertValid(instance, beam, "control/beam");
        Assert.NotNull(beam.PathIndices);

        var bnb = new ParallelBranchAndBoundSolver().Solve(instance, new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 10_000,
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained,
            InitialUpperBound = beam.Mlu,
            InitialAssignment = beam.PathIndices
        });
        AssertValid(instance, bnb, "control/bnb");
        Assert.NotNull(bnb.PathIndices);

        var bnbConstrained = new ParallelBranchAndBoundSolver().Solve(instance, new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 10_000,
            BranchAndBoundMode = BranchAndBoundMode.Constrained
        });
        AssertValid(instance, bnbConstrained, "control/bnb-constrained");
    }

    [Fact]
    public void SeededGeneratedInstances_AllSolvers_ReturnValidResultsAndFeasibleConsistency()
    {
        var configurations = new (int Nodes, int ExtraEdges, int Flows, int K)[]
        {
            (6, 4, 2, 2),
            (8, 6, 3, 3),
            (10, 10, 4, 3),
            (12, 12, 5, 4)
        };

        for (int seed = 1; seed <= 10; seed++)
        {
            foreach (var config in configurations)
            {
                var graph = GraphGenerator.CreateRandom(config.Nodes, config.ExtraEdges, new Random(seed));
                var demands = new TrafficGenerator()
                    .Generate(graph, config.Flows, new Random(seed * 31 + 7))
                    .Select(d => d with { RequiredBandwidth = Math.Min(d.RequiredBandwidth, 10f) })
                    .ToArray();
                var candidates = CandidateBuilder.Build(graph, demands, config.K);
                var instance = new McfInstance(graph, demands, candidates);
                long combinations = candidates.Aggregate(1L, (product, pool) => product * Math.Max(1, pool.Length));
                Assert.True(combinations <= 50_000, $"seed={seed}, k={config.K}: combinations={combinations}");

                bool hasEmptyPool = candidates.Any(pool => pool.Length == 0);
                foreach (var (solver, options) in ManagedSolvers())
                {
                    var result = solver.Solve(instance, options);
                    AssertValid(instance, result, $"seed={seed}, {config}, {solver.Name}");
                    if (hasEmptyPool)
                    {
                        Assert.Equal(SolverStatus.Infeasible, result.Status);
                        Assert.False(result.ProvenOptimal);
                        Assert.Null(result.PathIndices);
                    }
                }
            }
        }
    }

    [Fact]
    public void EmptyPool_InterfaceSolvers_ReturnInfeasibleSentinel()
    {
        var graph = new NetworkGraph(new List<Link> { new(0, 1, 100f, 1f, 1f) });
        var demands = new[] { new TrafficDemand(0, 1, 10f, 10f) };
        var instance = new McfInstance(graph, demands, new[] { Array.Empty<PathCandidate>() });

        foreach (var (solver, options) in ManagedSolvers())
        {
            var result = solver.Solve(instance, options);
            AssertValid(instance, result, $"{solver.Name}/empty-pool");
            Assert.Equal(SolverStatus.Infeasible, result.Status);
            Assert.False(result.ProvenOptimal);
            Assert.False(result.Feasible);
            Assert.Null(result.PathIndices);
            Assert.Null(result.Utilization);
            Assert.True(float.IsPositiveInfinity(result.Mlu));
        }
    }

    [Fact]
    public void BranchAndBound_SingleThread_IsDeterministic()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        var options = new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 1_000_000,
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        };

        var first = new ParallelBranchAndBoundSolver().Solve(instance, options);
        var second = new ParallelBranchAndBoundSolver().Solve(instance, options);

        AssertValid(instance, first, "bnb/first");
        AssertValid(instance, second, "bnb/second");
        Assert.Equal(first.Mlu, second.Mlu);
        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.ProvenOptimal, second.ProvenOptimal);
        Assert.Equal(first.PathIndices, second.PathIndices);
        Assert.Equal(first.Stats!.ExploredNodes, second.Stats!.ExploredNodes);
        Assert.Equal(first.Stats!.BudgetExhausted, second.Stats!.BudgetExhausted);
    }
}
