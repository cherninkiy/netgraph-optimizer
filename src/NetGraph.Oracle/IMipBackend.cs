namespace NetGraph.Oracle;

/// <summary>Единый интерфейс MIP-бэкенда (OR-Tools SCIP/CBC, HiGHS и т.д.).</summary>
public interface IMipBackend
{
    string Name { get; }

    MipSolution Solve(MipModel model, MipSolveOptions options);
}
