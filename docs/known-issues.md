# Known issues и границы применимости v1.0.0

Документ фиксирует сознательные ограничения замороженного reference
implementation `netgraph-optimizer` v1.0.0. Наличие этого списка — часть
контракта: `v1.0.0` не означает «всё реализовано», он означает, что границы
известны и зафиксированы.

## Семантика и scope

- Поддерживается только **статический unsplittable MCF** на фиксированном пуле
  кандидатов (`PathCandidate[][]`); динамика/timeline и миграции — предмет
  отдельного проекта `netgraph-rebalance` ([roadmap.md](roadmap.md)).
- `splittable flows`, segment routing, MPLS и протокольные детали — вне scope.
- `Feasible = (MLU <= 1)` — классификатор результата, а не жёсткое ограничение
  целевой функции; `MLU > 1` допустимо и означает перегрузку.
- Constrained-режим B&B (`MLU <= 1`) — отдельный явный режим; он не является
  значением по умолчанию в harness сравнения (там режим задаётся явно) и
  помечается `GapEligible=false`.
- `time_limit` 5s/60s в первых прогонах MIP не был активен: все сценарии
  решались быстрее 5s. Жёсткий time-limit стресс требует более крупных или
  искусственно затруднённых инстансов.

## Алгоритмы

- **Parallel B&B не гарантирует оптимум при исчерпании `nodeBudget`**:
  `ProvenOptimal=true` только при полном обходе без исчерпания бюджета.
- Параллельный B&B недетерминирован (порядок обхода/обновления incumbent);
  воспроизводимые тесты и базовые строки используют
  `MaxDegreeOfParallelism = 1`.
- Обновление `_best` в `ParallelBranchAndBoundSolver` выполняется под
  `lock (_gate)`, чтение — через `Volatile.Read(ref _best)`; отдельная гонка
  при обновлении incumbent не обнаружена (аудит v1.0.0), но недетерминизм
  параллельного порядка сохраняется.
- `Beam` — эвристика без доказательства оптимальности; `width=1/8/32` могут
  давать gap до 6.11% на `control`/`overload` и до 56.08% на `scaling-75`.
- `docs/solver-algorithms-bench.md` не заполнен фактическими результатами:
  Bounded Best-First не реализован, а BenchmarkDotNet-метрики
  (`Mean/Allocated/пик фронта`) для матрицы решателей не снимались.

## MIP-оракул и backend'ы

- `NetGraph.Oracle` намеренно не содержит дефолтного backend'а: `MipOracleSolver`
  принимает `IMipBackend` явно. Основной backend по результатам сравнения —
  HiGHS (`highs-native`); это default в harness (`ComparisonCliOptions`) и
  отчётах. OR-Tools SCIP/CBC остаётся для кросс-проверок/fallback.
- `Google.OrTools` и `Highs.Native` поставляют несовместимые native
  `highs.dll`, поэтому адаптеры и worker-процессы разделены по проектам;
  загружать оба native-пакета в один процесс нельзя.
- MIP-оракул зависит от внешних native-пакетов; основной CI job `build`
  тестирует только managed-тесты, а job `oracle` (`Category=Oracle`) пока
  оставлен `continue-on-error: true` и загружает лог артефактом.
- Внешний HiGHS CLI-тест MPS пропускается с диагностикой, если бинарник
  `highs`/`highs.exe` недоступен.

## Harness и метрики

- `tools/NetGraph.Compare` не измеряет аллокации памяти (`Allocations = n/a`);
  микробенчмарки аллокаций — только через BenchmarkDotNet.
- Пик размера фронта Beam/поиска в `SolverStats` не отслеживается; для B&B
  сохраняется `ExploredNodes`.
- Полные CSV-результаты прогонов лежат в gitignored `artifacts/`; в
  репозитории зафиксированы сводные таблицы в `docs/*-bench.md`.
- Времена в таблицах `docs/optimality-gap-bench.md` — `Stopwatch`-прогоны;
  `--repeats 3` подтвердил совпадение MLU/статусов/LB, но не является
  статистическим BenchmarkDotNet-отчётом.
- `docs/optimality-gap-bench.md` и `docs/mip-backend-bench.md` содержат
  фактические результаты только для зафиксированных сценариев/окружения;
  переносить абсолютные времена на другой CPU/ОС нельзя.

## Совместимость и заморозка

- `v1.0.0` — frozen reference implementation: новые фичи не добавляются,
  багфиксы выпускаются patch-релизами.
- Изменение семантики `docs/model.md` требует новой `Semantics version` и новых
  отчётов; старые результаты не пересчитываются.
- Публичный контракт: семантика `model.md`, API `NetGraph.Core`, CLI-аргументы
  и формат отчётов; внутренние детали адаптеров/worker'ов могут меняться в
  patch-релизах без изменения семантики.
