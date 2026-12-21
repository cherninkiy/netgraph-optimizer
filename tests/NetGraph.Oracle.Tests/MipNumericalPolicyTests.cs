using NetGraph.Core;
using NetGraph.Oracle;
using Xunit;

namespace NetGraph.Oracle.Tests;

[Trait("Category", "Oracle")]
public class MipNumericalPolicyTests
{
    [Fact]
    public void CreateTestOptions_UsesSingleThreadAndZeroRelativeGap()
    {
        var options = MipNumericalPolicy.CreateTestOptions(
            timeLimit: TimeSpan.FromSeconds(5),
            nodeLimit: 100);

        Assert.Equal(1, options.Threads);
        Assert.Equal(0d, options.RelativeGap);
        Assert.Equal(TimeSpan.FromSeconds(5), options.TimeLimit);
        Assert.Equal(100L, options.NodeLimit);
        MipNumericalPolicy.Validate(options);
    }

    [Fact]
    public void Validate_RejectsInvalidThreadsAndRelativeGap()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { Threads = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { RelativeGap = -0.01d }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { RelativeGap = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { RelativeGap = double.PositiveInfinity }));
    }

    [Fact]
    public void Validate_RejectsInvalidLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { TimeLimit = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { TimeLimit = TimeSpan.FromSeconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { NodeLimit = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            MipNumericalPolicy.Validate(new MipSolveOptions { NodeLimit = -5 }));
    }

    [Theory]
    [InlineData(1d, 1d, true)]
    [InlineData(1d, 0.999999d, true)]
    [InlineData(1d, 0.99d, false)]
    [InlineData(0d, 0d, true)]
    [InlineData(0d, 0.001d, false)]
    public void IsGapWithinTolerance_UsesCanonicalModelTolerances(double incumbent, double bound, bool expected)
    {
        Assert.Equal(expected, MipNumericalPolicy.IsGapWithinTolerance(incumbent, bound));
    }

    [Fact]
    public void IsGapWithinTolerance_RequiresFiniteBound()
    {
        Assert.False(MipNumericalPolicy.IsGapWithinTolerance(1d, null));
        Assert.False(MipNumericalPolicy.IsGapWithinTolerance(null, 1d));
        Assert.False(MipNumericalPolicy.IsGapWithinTolerance(double.NaN, 1d));
        Assert.False(MipNumericalPolicy.IsGapWithinTolerance(1d, double.PositiveInfinity));
    }

    [Fact]
    public void OracleConstructor_RejectsInvalidRelativeGap()
    {
        var stub = new StubBackend();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MipOracleSolver(stub, relativeGap: -0.1d));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MipOracleSolver(stub, relativeGap: double.NaN));
    }

    private sealed class StubBackend : IMipBackend
    {
        public string Name => "stub";
        public string Version => "stub-1";
        public MipSolution Solve(MipModel model, MipSolveOptions options)
            => new(MipStatus.Unknown, null, null, null);
    }
}
