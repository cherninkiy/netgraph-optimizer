namespace NetGraph.Oracle;

/// <summary>Единый интерфейс MIP-бэкенда (OR-Tools SCIP/CBC, HiGHS и т.д.).</summary>
public interface IMipBackend
{
    string Name { get; }

    /// <summary>Версия пакета/библиотеки бэкенда для отчёта (например, 9.15.6755 или 1.16.1).</summary>
    string Version { get; }

    MipSolution Solve(MipModel model, MipSolveOptions options);
}
