using NetGraph.Core;
using Xunit;

namespace NetGraph.Tests;

public class TinyInstanceTests
{
    private static (IMcfSolver Solver, McfSolverOptions Options)[] Solvers() =>
    [
        (new SequentialBeamSolver(), new McfSolverOptions { BeamWidth = 4 }),
        (new ParallelBranchAndBoundSolver(), new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 1_000_000,
            BranchAndBoundMode = BranchAndBoundMode.Unconstrained
        }),
        (new ParallelBranchAndBoundSolver(), new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = 1_000_000,
            BranchAndBoundMode = BranchAndBoundMode.Constrained
        })
    ];

    private static void AssertValidResult(McfInstance instance, IMcfSolver solver, SolverResult result)
    {
        var report = SolutionValidator.Validate(instance, result);
        Assert.True(report.IsValid, $"{solver.Name}: {report}");

        Assert.Equal(result.Mlu <= 1f, result.Feasible);

        if (result.PathIndices is null)
            return;

        Assert.Equal(instance.Demands.Count, result.PathIndices.Length);
        for (int i = 0; i < result.PathIndices.Length; i++)
            Assert.InRange(result.PathIndices[i], 0, instance.Candidates[i].Length - 1);
    }

    private static McfInstance BuildLightInstance(int seed, int nodes, int extraEdges, int flows, int k)
    {
        var graph = GraphGenerator.CreateRandom(nodes, extraEdges, new Random(seed));
        var demands = new TrafficGenerator().Generate(graph, flows, new Random(seed))
            .Select(d => d with { RequiredBandwidth = Math.Min(d.RequiredBandwidth, 10f) })
            .ToArray();
        var candidates = CandidateBuilder.Build(graph, demands, k);
        return new McfInstance(graph, demands, candidates);
    }

    [Fact]
    public void TinyCatalog_AllSolvers_ProduceValidResults()
    {
        var tiny = InstanceCatalog.All
            .Where(s => s.Id.StartsWith("tiny-", StringComparison.Ordinal))
            .ToArray();

        foreach (var scenario in tiny)
        {
            var instance = scenario.Instance;
            foreach (var (solver, options) in Solvers())
            {
                var result = solver.Solve(instance, options);
                try
                {
                    AssertValidResult(instance, solver, result);
                }
                catch (Exception ex)
                {
                    throw new Xunit.Sdk.XunitException(
                        $"{scenario.Id}/{solver.Name}: {ex.Message}");
                }
            }
        }
    }

    [Fact]
    public void SeededSmallInstances_AllSolvers_ProduceValidFeasibleResults()
    {
        for (int seed = 1; seed <= 5; seed++)
        {
            var instance = BuildLightInstance(seed, nodes: 7, extraEdges: 6, flows: 3, k: 3);

            foreach (var (solver, options) in Solvers())
            {
                var result = solver.Solve(instance, options);

                AssertValidResult(instance, solver, result);
                Assert.NotNull(result.PathIndices);
                Assert.True(result.Feasible, $"{solver.Name}, seed={seed}: MLU={result.Mlu}");
                Assert.True(result.Status is SolverStatus.Feasible or SolverStatus.Optimal);
            }
        }
    }

    [Fact]
    public void EmptyInstance_AllSolversViaInterface_ReturnConsistentResult()
    {
        var graph = new NetworkGraph(new List<Link> { new(0, 1, 100f, 1f, 1f) });
        var instance = new McfInstance(
            graph, Array.Empty<TrafficDemand>(), Array.Empty<PathCandidate[]>());

        foreach (var (solver, options) in Solvers())
        {
            var result = solver.Solve(instance, options);

            Assert.True(result.Feasible);
            Assert.Equal(0f, result.Mlu, 3);
            Assert.NotNull(result.PathIndices);
            Assert.Empty(result.PathIndices!);
            Assert.Equal(SolverStatus.Optimal, result.Status);
            Assert.True(result.ProvenOptimal);
            Assert.Equal(0d, result.LowerBound);
            Assert.True(SolutionValidator.Validate(instance, result).IsValid);
        }
    }

    [Fact]
    public void BranchAndBound_InterfaceAndLegacy_ProduceSameResult()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        const int nodeBudget = 1_000_000;
        const BranchAndBoundMode mode = BranchAndBoundMode.Unconstrained;

        IMcfSolver solver = new ParallelBranchAndBoundSolver();
        var viaInterface = solver.Solve(instance, new McfSolverOptions
        {
            MaxDegreeOfParallelism = 1,
            NodeBudget = nodeBudget,
            BranchAndBoundMode = mode
        });
        var legacy = new ParallelBranchAndBoundSolver().Solve(
            instance.Graph,
            instance.Candidates,
            maxDegreeOfParallelism: 1,
            nodeBudget: nodeBudget,
            mode: mode);

        Assert.Equal(legacy.PathIndices!, viaInterface.PathIndices!);
        Assert.Equal(legacy.Mlu, viaInterface.Mlu, 3);
        Assert.Equal(legacy.Feasible, viaInterface.Feasible);
        Assert.Equal(legacy.Status, viaInterface.Status);
        Assert.Equal(legacy.ProvenOptimal, viaInterface.ProvenOptimal);
        Assert.Equal(legacy.LowerBound, viaInterface.LowerBound);
        Assert.Equal(legacy.Stats!.BudgetExhausted, viaInterface.Stats!.BudgetExhausted);
        Assert.Equal(legacy.Stats!.ExploredNodes, viaInterface.Stats!.ExploredNodes);
        Assert.True(SolutionValidator.Validate(instance, viaInterface).IsValid);
    }
}
