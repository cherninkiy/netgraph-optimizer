# Changelog

Формат основан на Keep a Changelog; версии следуют SemVer. Для замороженного
`v1.0.0` новые фичи не добавляются, только patch-багфиксы.

## [1.0.0] — 2026-12-21

Frozen reference implementation статического unsplittable MCF с минимизацией
MLU (`Semantics version: 1`).

### Added

- Нормативная семантика задачи `docs/model.md` (`Semantics version: 1`),
  раздельные `Cost`/`Latency`, `Feasible = (MLU <= 1)`, ограничения модели.
- CSR-граф, k-shortest paths (Йена + Дейкстра), `PathPool`, `MluEvaluator`,
  `SolutionValidator`, `ModelTolerances`.
- Контракты `McfInstance`, `McfSolverOptions`, `IMcfSolver`, `SolverStatus`,
  `SolverStats`, `SolverResult`, `SolverRunInfo`.
- `SequentialBeamSolver` и `ParallelBranchAndBoundSolver` с явными режимами
  `Unconstrained`/`Constrained`, бюджетами узлов и статусами доказательства.
- Точный оракул: `ExhaustiveSolver` и path-based MIP (`NetGraph.Oracle`,
  `MipModelBuilder`, `MpsModelWriter`, `MipOracleSolver`,
  `MipNumericalPolicy`).
- Адаптеры MIP: `NetGraph.Oracle.Highs` (`Highs.Native` 1.16.1, основной) и
  `NetGraph.Oracle.OrTools` (`Google.OrTools` 9.15.6755, SCIP/CBC —
  кросс-проверка/fallback).
- Harness `tools/NetGraph.Compare` с suite `mip-backends` и `optimality-gap`,
  изолированными worker-процессами и timestamp-каталогами экспорта.
- `InstanceCatalog` со сценариями `tiny-*`, `small-*`, `control`, `k8`,
  `competition`, `overload`, `scaling-*`.
- Отчёты `docs/mip-backend-bench.md` (480 строк, выбран HiGHS) и
  `docs/optimality-gap-bench.md` (197/283/591 строк, `OPT_pool`, `GapToOpt_pool`,
  `GapToLB`, решения).
- `docs/roadmap.md` — концептуальный план отдельного проекта
  `netgraph-rebalance`.
- `docs/known-issues.md` и `docs/environment.md` — границы применимости и
  pinned-окружение.

### Changed

- `Cost` и `Latency` разведены в поиске путей и `CandidateBuilder`.
- CLI печатает `Status`/`Feasible`/`ProvenOptimal`/`ExploredNodes`/
  `BudgetExhausted` и поддерживает `[seed]`.
- CI разделён на `build` (managed-тесты) и `oracle` (`Category=Oracle`,
  `continue-on-error: true`).

### Fixed

- Исходный порядок `PathIndices` в B&B; обработка пустого пула/`n=0`;
  детерминированный tie-break Beam; nullable-bool вывод CSV harness.
