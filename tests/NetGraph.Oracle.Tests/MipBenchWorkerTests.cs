using NetGraph.Compare.Common;
using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.Tests;

[Trait("Category", "Oracle")]
public class MipBenchWorkerTests
{
    [Fact]
    public void Execute_NoWarmStart_ProducesMeasuredFieldsAndValidation()
    {
        var instance = InstanceCatalog.Get("tiny-1").Instance;
        var backend = new TestBackend(instance);
        var request = new MipBenchRequest
        {
            Backend = "test-backend",
            ScenarioId = "tiny-1",
            TimeLimitSeconds = 5d,
            Threads = 1,
            RelativeGap = 0d,
            WarmStart = false,
            Warmup = false,
            RepeatIndex = 3
        };

        var response = MipBenchWorker.Execute(request, _ => backend);

        Assert.Null(response.Error);
        var m = Assert.IsType<MipBenchMeasurement>(response.Measurement);
        Assert.Equal("test-backend", m.Backend);
        Assert.Equal("1.2.3", m.Version);
        Assert.Equal("tiny-1", m.ScenarioId);
        Assert.Equal(3, m.RepeatIndex);
        Assert.Equal(5d, m.TimeLimitSeconds);
        Assert.Equal(1, m.Threads);
        Assert.Equal(0d, m.RelativeGap);
        Assert.False(m.WarmStartRequested);
        Assert.False(m.WarmStartHintProvided);
        Assert.Equal("Optimal", m.Status);
        Assert.True(m.ProvenOptimal);
        Assert.True(m.Feasible);
        Assert.True(m.ValidationOk);
        Assert.Null(m.ValidationReport);
        Assert.NotNull(m.ModelVariables);
        Assert.NotNull(m.ModelRows);
        Assert.NotNull(m.MluEvaluated);
        Assert.NotNull(m.MluModel);
        Assert.NotNull(m.LowerBound);
        Assert.True(ModelTolerances.ApproximatelyEqual(m.MluEvaluated.Value, m.MluModel!.Value));
        Assert.NotNull(m.SolveMs);
        Assert.True(m.SolveMs >= 0d);
        Assert.NotNull(m.EndToEndMs);
        Assert.True(m.EndToEndMs >= 0d);
        Assert.NotNull(m.ModelBuildMs);
        Assert.True(m.ModelBuildMs >= 0d);
        Assert.NotNull(m.PeakWorkingSetBytes);
        Assert.True(m.PeakWorkingSetBytes > 0);
        Assert.False(m.Skipped);
        Assert.Null(m.SkipReason);
        Assert.Null(m.Error);
        Assert.Equal("OPTIMAL", m.TerminationReason);
    }

    [Fact]
    public void Execute_WarmStartBeam_ProvidesHintAndBeamMetadata()
    {
        var instance = InstanceCatalog.Get("tiny-2").Instance;
        var backend = new TestBackend(instance);
        var request = new MipBenchRequest
        {
            Backend = "test-backend",
            ScenarioId = "tiny-2",
            TimeLimitSeconds = 5d,
            Threads = 1,
            RelativeGap = 0d,
            WarmStart = true,
            WarmStartBeamWidth = 8,
            Warmup = false,
            RepeatIndex = 0
        };

        var response = MipBenchWorker.Execute(request, _ => backend);

        Assert.Null(response.Error);
        var m = Assert.IsType<MipBenchMeasurement>(response.Measurement);
        Assert.True(m.WarmStartRequested);
        Assert.True(m.WarmStartHintProvided);
        Assert.Equal(8, m.WarmStartBeamWidth);
        Assert.NotNull(m.WarmStartBeamMlu);
        Assert.NotNull(m.WarmStartComputeMs);
        Assert.True(m.WarmStartComputeMs >= 0d);
        Assert.NotNull(backend.LastModel?.SolutionHint);
        Assert.True(m.ValidationOk);
    }

    [Fact]
    public void Execute_BackendFailure_ReturnsErrorResponse()
    {
        var request = new MipBenchRequest
        {
            Backend = "broken",
            ScenarioId = "tiny-1",
            TimeLimitSeconds = 5d,
            Threads = 1,
            Warmup = false
        };

        var response = MipBenchWorker.Execute(
            request, _ => throw new InvalidOperationException("backend unavailable"));

        Assert.NotNull(response.Error);
        Assert.Contains("backend unavailable", response.Error);
        Assert.Null(response.Measurement);
    }

    [Fact]
    public void Execute_UnknownScenario_ReturnsErrorResponse()
    {
        var response = MipBenchWorker.Execute(
            new MipBenchRequest { Backend = "test-backend", ScenarioId = "no-such-scenario", Warmup = false },
            _ => new TestBackend(InstanceCatalog.Get("tiny-1").Instance));

        Assert.NotNull(response.Error);
        Assert.Null(response.Measurement);
    }

    private sealed class TestBackend : IMipBackend
    {
        private readonly McfInstance _instance;

        public TestBackend(McfInstance instance) => _instance = instance;

        public string Name => "test-backend";

        public string Version => "1.2.3";

        public MipModel? LastModel { get; private set; }

        public MipSolution Solve(MipModel model, MipSolveOptions options)
        {
            MipNumericalPolicy.Validate(options);
            LastModel = model;

            int demandCount = _instance.Demands.Count;
            var values = new double[model.Variables.Count];
            var assignment = new int[demandCount];
            for (int d = 0; d < demandCount; d++)
            {
                assignment[d] = 0;
                values[model.DemandOffsets[d]] = 1d;
            }

            var utilization = new float[_instance.Graph.LinksCount];
            float mlu = MluEvaluator.Evaluate(_instance.Graph, _instance.Candidates, assignment, utilization);
            values[model.ZVariableIndex] = mlu;
            return new MipSolution(
                MipStatus.Optimal,
                values,
                ObjectiveValue: mlu,
                BestBound: mlu,
                Message: "ok",
                TerminationReason: "OPTIMAL");
        }
    }
}
