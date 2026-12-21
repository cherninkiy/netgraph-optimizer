# Сравнение MIP-бэкендов OR-Tools и HiGHS для оракула

## Цель

Сравниваются MIP-бэкенды **OR-Tools** и **HiGHS**, выбранные для оракула
проекта, именно на **path-based MIP-формулировке unsplittable Multi-Commodity
Flow**: для каждого спроса выбирается ровно один путь из фиксированного пула
кандидатов (`y[d,p] ∈ {0,1}`), утилизация каждого ребра ограничена общей
переменной `z` (MLU), цель — минимизировать `z`. Оба бэкенда получают одну и
ту же модель, одни и те же инстансы и одинаковые настройки решателя; сравнение
не подменяется другими постановками (splittable MCF, LP-релаксация, эвристики
Beam/B&B) и не смешивается с ними.

Сравнение отвечает на вопросы: какой бэкенд корректно решает эту MIP-модель и
совпадает с эталонным полным перебором на малых инстансах; на каких размерах
каждый доказывает оптимальность в заданном лимите времени; сколько времени
уходит до первого допустимого решения и до доказательства; какие `LB`
получаются при исчерпании лимита; каковы требования к памяти, платформам,
лицензии и интеграции в тесты/CI. Результат сравнения фиксируется в этом
документе и определяет бэкенд по умолчанию для оракула (`MipOracleSolver`) и
для отчёта [optimality-gap-bench.md](optimality-gap-bench.md). Сам измеритель качества решений
относительно оптимума и единый контур сравнения решателей описаны в
[optimality-gap-bench.md](optimality-gap-bench.md) и в плане реализации.

## Формулировка модели

Модель строится один раз из `McfInstance` (`Graph`, `Demands`,
`PathCandidate[][]`) и для обоих бэкендов использует одни и те же
коэффициенты в `double`.

Переменные:

- `y[d,p] ∈ {0,1}` — спрос `d` использует путь `p` из своего пула;
- `z ≥ 0` — MLU (максимальная утилизация линка).

Ограничения:

- `∑_p y[d,p] = 1` для каждого спроса `d`;
- для каждого ребра `e`:
  `∑_{d,p: e∈p} load(d,p,e) · y[d,p] − z ≤ 0`,
  где `load(d,p,e) = RequiredBandwidth_d / Bandwidth_e` — доля утилизации
  ребра (при повторном прохождении ребра в пути учитываются все вхождения);
- задержка: пул уже отфильтрован по `MaxLatency` при корректной семантике
  `Link.Latency` (см. [model.md](model.md)); ограничение по задержке в
  базовую модель не добавляется;
- `z ≤ 1` в базовую модель не добавляется: целевая функция — безусловная
  минимизация MLU, `Feasible = (MLU ≤ 1)`; constrained-вариант с `z ≤ 1`
  сравнивается отдельно, если он нужен для B&B.

Целевая функция: `min z`.

Модель, размерность (`#vars`, `#rows`), коэффициенты и RHS должны быть
идентичными для обоих бэкендов (см. «Условия честного сравнения»). Оракул по
построению решает задачу по пулу и даёт `OPT_pool`, а не оптимум по всей сети.

## Сравниваемые бэкенды

| Бэкенд | Вариант | Как подключается | Статус проверки (2026-12-18) |
|---|---|---|---|
| OR-Tools | SCIP | `Google.OrTools` 9.15.6755 (net8.0/net462, совместим с net10.0), in-process; runtime-пакеты win-x64/linux-x64/linux-arm64/osx-* | **Проверено:** restore на net10.0/win-x64, тестовая MIP решена: `OPTIMAL`, obj=0.2; доступны `SetTimeLimit`, `SetSolverSpecificParametersAsString`, `SetHint`, `Objective.BestBound`, `NumVariables/NumConstraints` |
| OR-Tools | CBC | то же (`Google.OrTools` 9.15.6755) | **Проверено:** тестовая MIP решена: `OPTIMAL`, obj=0.2; тот же C#-интерфейс |
| HiGHS | standalone .NET | `Highs.Native` 1.16.1 (ERGO-Code, MIT, .NET Standard 2.0, 23.18 MiB; runtimes win-x64/linux-x64/linux-arm64/arm/win-arm64/win-x86/osx-*) | **Проверено:** restore на net10.0/win-x64, `readModel(MPS)` → `kOptimal`, obj=0.2, dual=0.2, MipGap=0; API `setOptionValue`, `run`, `GetModelStatus`, `getInfo`, `getSolution`, `setSolution` |
| HiGHS | standalone CLI | официальный релиз HiGHS v1.16.1 (GitHub): `highs-1.16.1-x86_64-windows-mit.zip` (6.2 MB), `highs-1.16.1-x86_64-linux-gnu-static-mit.tar.gz` (8.5 MB); MIT | **Проверено (win-x64):** `highs.exe --version` → 1.16.1, MPS решён: `Status Optimal`, primal/dual 0.2, solution file; CLI-опции `--model_file`, `--time_limit`, `--threads`, `--solution_file`, `--options_file`; `mip_rel_gap` — через options file. Linux-бинарник не запускался (наличие релиза проверено) |
| HiGHS | через OR-Tools | — | **Недоступно в OR-Tools 9.15.6755:** C#-обёртка `LinearSolver` экспортирует `SCIP_MIXED_INTEGER_PROGRAMMING`, `CBC_MIXED_INTEGER_PROGRAMMING`, `SAT_INTEGER_PROGRAMMING`; `HIGHS` в enum отсутствует — строка снимается |

Версии бэкендов и библиотек фиксируются до прогона и указываются в разделе
«Окружение». Если бэкенд недоступен на стенде, это фиксируется как отдельный
результат с причиной, а не скрывается.

### Проверка доступности бэкендов (2026-12-18)

Условия: Windows x64, .NET SDK 10.0.404, target `net10.0`; временные проекты
вне репозитория; одинаковый минимальный MPS (2 binary `y`, continuous `z`,
assignment + link-ограничение, оптимум 0.2 — проверка `ExhaustiveSolver`-стиля).

**OR-Tools 9.15.6755** (последняя стабильная на NuGet; 10.0.0-rc.1 — prerelease):
- лицензия Apache-2.0; core-пакет ~1.4 MB, но зависимости тянут runtime-пакеты
  для всех платформ (`win-x64` ~20.0 MB, `linux-x64` ~25.2 MB, а также
  linux-arm64/osx-arm64/osx-x64) и `Google.Protobuf` 3.33.1;
- `Solver.CreateSolver("SCIP")` и `"CBC"` возвращают рабочие солверы, тестовая
  MIP решается `OPTIMAL` с obj=0.2;
- для оракула доступны статус, objective, `BestBound` (dual bound), time limit,
  hint (`SetHint`), solver-specific parameters; статусы/списки переменных;
- HiGHS в C#-обёртке 9.15 отсутствует.

**HiGHS 1.16.1** (релиз GitHub от 2026-12-02; MIT):
- `Highs.Native` 1.16.1 (ERGO-Code, .NET Standard 2.0, MIT): `.NET`-сборка
  ~27 KB + нативные `highs.dll` (~13.3 MB win-x64), `highs.so` (~7.3 MB
  linux-x64) и др.; NuGet-пакет ~23.18 MiB;
- C# API: `HighsLpSolver` + `readModel` (MPS), `setOptionValue`/`setStringOptionValue`,
  `run`, `GetModelStatus` (`kOptimal`, `kTimeLimit`, `kInfeasible`, ...),
  `getInfo` (`ObjectiveValue`, `DualBound`, `MipGap`, `NodeCount`,
  `PrimalSolutionStatus`), `getSolution`, `setSolution` (warm start);
  поддерживаются `time_limit`, `mip_rel_gap`, `mip_abs_gap`, `threads`,
  `presolve`, `output_flag`; замечено deprecation-предупреждение для
  `setOptionValue(string,string)` (предлагается `setStringOptionValue`);
- standalone CLI v1.16.1 также решает MPS (`--model_file`, `--time_limit`,
  `--threads`, `--solution_file`, `--options_file`) и пишет solution/status;
  Windows-архив проверен фактически, Linux-архив — по наличию релиза
  (запуск Linux-бинарника — задача CI-job/стенда).

**Вывод:** оба бэкенда доступны и работоспособны на `net10.0/win-x64`.
Для HiGHS основной путь для адаптера — `Highs.Native` (in-process: нет
процесса/парсинга MPS, есть dual bound и `setSolution`), CLI оставить
запасным/внешним runner'ом для MPS-воспроизводимости. Для OR-Tools —
`Google.OrTools` с SCIP/CBC. Основной CI не должен требовать нативных
MIP-библиотек; проверка на linux-x64 (`Highs.Native`/CLI и OR-Tools) —
отдельная CI-job этапа 5.

**Ограничение совместного использования (обнаружено при 3.3):**
`Google.OrTools.runtime.win-x64` и `Highs.Native` оба содержат
`runtimes/win-x64/native/highs.dll` с разными версиями/ABI (8.5 MiB vs
13.3 MiB). Если оба пакета попадают в один output/процесс, один
перезаписывает другой, и OR-Tools падает при загрузке
`google-ortools-native.dll`: `DllNotFoundException` / `0x8007007F`
(«procedure not found»). Поэтому адаптеры вынесены в отдельные проекты
`NetGraph.Oracle.OrTools` и `NetGraph.Oracle.Highs`; общие контракты,
`MipModelBuilder` и `MipOracleSolver` — в `NetGraph.Oracle`. Прогоны
сравнения бэкендов следует выполнять в изолированных процессах/приложениях
(один native-пакет на процесс). Для HiGHS-адаптера используется `passMip`
(`passLp` игнорирует integrality и решает LP-релаксацию) и
`setStringOptionValue`.

### Участники и версии (этап 4.1, зафиксировано 2026-12-20)

Участники сравнения и фактические параметры подключения (проверено на
`net10.0`/win-x64; размеры — фактические `.nupkg` и извлечённых файлов из
локального NuGet cache, а не оценки):

| Участник | Версия | Подключение / проект | Лицензия | Платформы (runtime-пакеты) | Размер (факт) | Статус проверки |
|---|---|---|---|---|---|---|
| OR-Tools / SCIP | `Google.OrTools` 9.15.6755 | `src/NetGraph.Oracle.OrTools`, `OrToolsMipBackend("SCIP")`, in-process MIP через C# `LinearSolver` | Apache-2.0 | win-x64, linux-x64, linux-arm64, osx-x64, osx-arm64 (пакеты `Google.OrTools.runtime.*`) | core `.nupkg` 1.4 MiB (extracted 5.95 MiB); `runtime.win-x64` `.nupkg` 20.02 MiB (extracted 70.68 MiB); `runtime.linux-x64` `.nupkg` 25.22 MiB (extracted 68.07 MiB); зависимость `Google.Protobuf` 3.33.1 (BSD-3-Clause, `.nupkg` 1.35 MiB) | **Проверено:** Oracle-тесты SCIP 4/4 (tiny/small), `OPT_pool` совпадает с `ExhaustiveSolver`, warm start, `RunInfo`; linux-x64 runtime присутствует, запуск — CI-job этапа 5 |
| OR-Tools / CBC | то же (`Google.OrTools` 9.15.6755) | тот же проект, `OrToolsMipBackend("CBC")`, in-process | Apache-2.0 | те же runtime-пакеты | те же пакеты/размеры, что для SCIP | **Проверено:** Oracle-тесты CBC 4/4 (tiny/small), паритет с `ExhaustiveSolver`, warm start, `RunInfo`; linux-запуск — этап 5 |
| HiGHS / `Highs.Native` | `Highs.Native` 1.16.1 (ERGO-Code/HiGHS 1.16.1) | `src/NetGraph.Oracle.Highs`, `HighsMipBackend`, in-process через `passMip` (hint — `setSolution`); **основной путь HiGHS** | MIT | win-x64, linux-x64, linux-arm64, linux-arm, win-arm64, win-x86, osx-x64, osx-arm64 | NuGet `.nupkg` 23.18 MiB (extracted 64.28 MiB); native `win-x64/highs.dll` 12.7 MiB, `linux-x64/highs.so` 6.9 MiB | **Проверено:** Oracle-тесты HiGHS 4/4 (tiny/small), `passMip` даёт integer-решения, паритет с `ExhaustiveSolver`, warm start, `RunInfo`; linux-запуск — этап 5 |
| HiGHS / CLI | HiGHS v1.16.1 (официальный релиз GitHub) | внешний `highs`/`highs.exe` через MPS; запасной/внешний runner, **не основной адаптер** | MIT | win-x64 (zip 6.2 MB), linux-x64 static-mit (tar.gz 8.5 MB) | архив win-x64 6.2 MB; архив linux-x64 8.5 MB; бинарник в репозиторий не входит | **Проверено (win-x64):** `highs.exe --version` → 1.16.1, MPS решён (`Status Optimal`, primal/dual 0.2); Linux-бинарник не запускался; в текущем `HighsMipBackend` не используется |
| HiGHS через OR-Tools | — | `Google.OrTools` 9.15.6755 | — | — | — | **Недоступно:** в C#-обёртке `LinearSolver` 9.15.6755 нет solver id `HIGHS` (есть SCIP/CBC/SAT); строка снята, HiGHS им не подменяется |

Оба рабочих участника (`OR-Tools` SCIP/CBC и `HiGHS.Native`) доступны на
`net10.0`/win-x64; других исключённых участников нет. Из-за конфликта native
`highs.dll` (см. ниже) `NetGraph.Oracle.OrTools` и `NetGraph.Oracle.Highs`
собираются в отдельных проектах; прогоны сравнения должны выполняться в
изолированных процессах/приложениях (один native-пакет на процесс). Версии
пакетов фиксированы на момент 4.1 и не меняются во время прогонов этапа 4;
проверка linux-x64 остаётся задачей CI-job этапа 5.

## Условия честного сравнения

- Один и тот же `McfInstance` (граф, спросы, пул кандидатов), одни и те же
  seed'ы и параметры генерации для всех строк.
- Одна и та же MIP-модель: коэффициенты, строки, границы, integrality и
  целевая функция строятся из общего `MipModel`/`MipModelBuilder`; для
  CLI-варианта это тот же MPS-файл, полученный из того же `MipModel`. Перед
  прогоном проверяется совпадение размерности и коэффициентов (хэш/побайтовое
  сравнение или тест эквивалентности моделей).
- Одинаковые настройки решателя по умолчанию: `time_limit`, `relative_gap`,
  `threads` (основной прогон — `threads = 1`, отдельно — многопоточный),
  presolve — по умолчанию бэкенда, без специального отключения; warm start в
  основном прогоне не используется, отдельные строки — с `InitialAssignment`.
- Для внешнего CLI отдельно учитываются и публикуются: время записи MPS,
  время чтения/загрузки модели решателем, время собственно решения. Для
  in-process бэкенда — время сборки модели в API, время решения. Сравнение
  «solver time» и «end-to-end time» не смешивается.
- Процессы/строки запускаются изолированно; перед замером — прогрев JIT/CLR
  (где применимо), сброс GC для managed-части; порядок бэкендов чередуется
  между повторами, чтобы снизить влияние нагрева/фоновых задач.
- Повторы: не менее 5 (для неустойчивых/долгих — по возможности 3), в отчёте
  указываются median, min/max (или mean/stddev), а также число таймаутов и
  ошибок. Единичный прогон не является основанием для вывода.
- Генерация графа, спросов и кандидатов не входит в измеряемое время; она
  выполняется один раз на сценарий и переиспользуется.
- `Mlu` результата всегда пересчитывается через `MluEvaluator` (источник
  истины) по `PathCandidate.Edges` из `graph` (`RequiredBandwidth /
  link.Bandwidth`), а не суммированием `PathCandidate.Loads`; `Loads` — только
  `float`-кэш для солверов. `z` модели сохраняется отдельно как `MluModel`.

### Фиксация численной политики в результате

`SolverResult.RunInfo` (`SolverRunInfo`) сохраняет для каждого прогона:
`Backend`, `Version`, `Threads`, `TimeLimit`, `RelativeGap`, `EpsAbs`,
`EpsRel`, `ModelVariables`, `ModelRows`, `TerminationReason`,
`WarmStartHintProvided`. `MipNumericalPolicy` задаёт тестовый профиль
(`Threads = 1`, `RelativeGap = 0`), валидирует опции (`Threads >= 1`,
конечный `RelativeGap >= 0`, положительные лимиты) и проверяет gap по
каноническим `ModelTolerances`. `ProvenOptimal = true` выставляется только
при `Status = Optimal`, `RelativeGap = 0` и `|objective - best_bound|` в
пределах `EpsAbs`/`EpsRel`; иначе результат помечается `Feasible`, а
`LowerBound` берётся из `best_bound`. `MluModel` (`z`) не участвует в
сравнении качества — только диагностика и `LowerBound`.

## Сценарии

Параметры и seed'ы фиксируются до прогона; набор не меняется после просмотра
результатов.

| Сценарий | Назначение | Параметры |
|---|---|---|
| `tiny-*` | Совпадение с `ExhaustiveSolver`, проверка статусов/оптимума | 4–8 узлов, 2–5 спросов, `k` 2–4, произведение пулов ≤ 100 000 |
| `small-*` | Доказуемый оптимум за секунды, сравнение времени | малые/средние инстансы с ограниченным произведением пулов |
| `control` | Контрольный сценарий проекта | 50 узлов, 120 доп. рёбер, 60 потоков, `k=5`, seed графа 42, seed трафика 42 |
| `competition` | Высокая конкуренция за общие линки | 6 узлов `0..5`: цепочка `0-1-2-3-4`, рёбра `1-2` и `2-3` с `Bandwidth = 150` (остальные линки цепочки — 300), обход `0-5-4` с `Bandwidth = 300`, `Latency = 1`, `Cost = Latency`; 4 потока `RequiredBandwidth = 60`, `MaxLatency = 1000`: `0→4`, `1→4`, `0→3`, `2→4`; `k = 3` |
| `k8` | Влияние размера пула | граф/трафик `control`, `k=8` |
| `overload` | Поведение при `MLU > 1` | точная копия `control` (seed 42), у всех спросов `RequiredBandwidth *= 3`, `MaxLatency` не меняется |
| `scaling-*` | Граница применимости по размеру | серия заранее заданных размеров (узлы/потоки/`k`) до целевых и выше |

Лимиты времени: не менее двух значений (например, `5s` и `60s`) для одного и
того же сценария, чтобы увидеть и incumbent/LB при лимите, и доказательство
оптимума там, где оно достижимо.

## Матрица прогонов

| Бэкенд | Вариант | Сценарий | `time_limit` | `threads` | Warm start | Повторы |
|---|---|---|---:|---:|---|---:|
| OR-Tools | SCIP | все из набора | 5s / 60s | 1 | нет | ≥5 |
| OR-Tools | SCIP | `control`, `scaling-*` | 5s / 60s | auto | нет | ≥3 |
| OR-Tools | CBC | все из набора | 5s / 60s | 1 | нет | ≥5 |
| HiGHS | standalone | все из набора | 5s / 60s | 1 | нет | ≥5 |
| HiGHS | standalone | `control`, `scaling-*` | 5s / 60s | auto | нет | ≥3 |
| OR-Tools | SCIP | `control` | 60s | 1 | Beam incumbent | ≥3 |
| HiGHS | standalone | `control` | 60s | 1 | Beam incumbent | ≥3 |

Строки с warm start и многопоточностью помечаются как дополнительные и не
заменяют основной воспроизводимый прогон. Если отдельные сценарии слишком
велики для доказательства оптимума за 60s, они всё равно входят в отчёт как
результат с `feasible`/`LB`, а не исключаются.

### Запуск harness (этап 4.3)

`tools/NetGraph.Compare` — CLI-оркестратор; каждый замер выполняется в
изолированном worker-процессе (`tools/NetGraph.Compare.OrTools` — только
OR-Tools; `tools/NetGraph.Compare.Highs` — только `Highs.Native`), поэтому native
`highs.dll` не конфликтуют в одном процессе. Порядок конфигураций/бэкендов
чередуется между повторами; worker выполняет лёгкий прогрев JIT/backend на
`tiny-1` (можно отключить `--no-warmup`), затем один измеряемый прогон.

```bash
# Smoke (быстро, один сценарий/повтор)
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite mip-backends --scenario tiny-1 --time-limit 5s --repeats 1 --no-warmup

# Основной прогон с выгрузкой CSV/Markdown
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite mip-backends --all --time-limit 5s,60s --threads 1 --repeats 5 \
  --export artifacts/oracle-compare/mip-backends

# Дополнительные строки: warm start от Beam и многопоточность
dotnet run --project tools/NetGraph.Compare -c Release -- \
  --suite mip-backends --scenario control --time-limit 60s --threads auto \
  --warm-start --repeats 3 --export artifacts/oracle-compare/mip-backends-extra
```

Артефакты `mip-backends.md` (агрегированные median/min/max по конфигурации) и
`mip-backends.csv` (все прогоны, включая skipped/errors) не коммитятся.
Сохраняются: `#vars`/`#rows`, `status`, `proven_optimal`, `feasible`,
`mlu_evaluated`/`mlu_model`/`lower_bound`, `termination_reason`, `validation`,
`model_build_ms`, `solve_ms` (backend wall из `SolverRunInfo.SolveWallTimeMs`),
`end_to_end_ms`, `time_to_first_incumbent_ms`, `time_to_proof_ms`,
`peak_working_set_bytes` (процесс worker), `managed_memory_bytes`, warm-start
метаданные (`warm_start_hint_provided`, `warm_start_compute_ms`,
`warm_start_beam_mlu`). Поля `mps_write_ms`/`mps_read_ms`/`model_load_ms`
оставляются пустыми для in-process backend и предназначены для будущего
CLI-runner по MPS. При недоступном worker/бэкенде строка помечается
`skipped=true` с `skip_reason`; ошибки worker — `error`, а не молчаливое
исключение.

> **Почему основной прогон не на BenchmarkDotNet.**
> `BenchmarkDotNet` 0.14 уже используется в проекте и может быть полезен как
> дополнительный микробенчмарк для `MipModelBuilder` и коротких in-process
> запусков `MipOracleSolver` на `tiny-*`/`small-*` — отдельными проектами
> `NetGraph.Oracle.Benchmarks.OrTools` и `NetGraph.Oracle.Benchmarks.Highs`
> (по одному native-пакету на проект, иначе конфликтует `highs.dll`).
> Для основного сравнения этапа 4 он не используется как замена harness:
> BDN ориентирован на повторяемые короткие операции в одном процессе, а здесь
> нужна матрица `backend × scenario × time_limit × threads × warm start ×
> repeats`, изолированные worker-процессы (один native-пакет на процесс),
> чередование порядка backend'ов, обработка time-limit как censored-измерений
> (`Feasible/Unknown + incumbent + LB + TerminationReason`), пиковый RSS
> процесса и custom-метрики (`MluEvaluated`/`MluModel`, `LowerBound`,
> `ValidationOk`, `OPT_pool`). `MemoryDiagnoser` BDN не заменяет RSS/working
> set, а для статусов/bounds/валидации всё равно нужны отдельные exporter'ы.
> Поэтому `tools/NetGraph.Compare` остаётся основным воспроизводимым harness
> и источником CSV/Markdown для этого отчёта; BDN — только опциональное
> дополнение с отдельными микробенчмарками.

## Метрики

### Корректность

- статус завершения (`optimal`, `feasible`/time limit, `infeasible`,
  `unknown`/ошибка) и `ProvenOptimal`;
- согласие бэкендов между собой и с `ExhaustiveSolver` на `tiny-*`/`small-*`
  по `OPT_pool` в пределах `eps`;
- `MluEvaluated` (через `MluEvaluator`) и `MluModel` (`z`), их расхождение;
- `LowerBound` (dual bound) при лимите и его согласованность:
  `LowerBound ≤ incumbent + eps`;
- валидность назначения через `SolutionValidator`;
- в базовой модели (без `z ≤ 1`) статус `infeasible` допустим только при
  пустом пуле хотя бы у одного спроса; `infeasible` при непустом пуле —
  ошибка модели/бэкенда, фиксируется явно, а не как обычный результат.

### Производительность

- время сборки/загрузки модели, записи/чтения MPS (где применимо);
- время решения (wall-clock) и, если бэкенд отдаёт, solver-reported time;
- время до первого допустимого решения (incumbent) и до доказательства
  оптимальности;
- end-to-end время (сборка модели + решение);
- число раскрытых узлов/B&B-итераций, если доступно через API;
- поведение на `time_limit`: успел ли бэкенд вернуть incumbent и/или bound.

### Память и ресурсы

- пиковый RSS/working set процесса (для CLI — процесс решателя, для
  in-process — процесс теста/бенчмарка; указывать, что именно измерялось);
- размер нативных библиотек/пакета и время restore/загрузки;
- `Allocated` BenchmarkDotNet для managed-части не путать с памятью
  нативного решателя и не подменять им RSS.

### Надёжность и применимость

- доля таймаутов, ошибок, падений, невалидных/недоказанных результатов;
- детерминизм: одинаковый `OPT_pool`/статус при повторных запусках с
  `threads = 1`; для многопоточных прогонов — пометка о возможной
  недетерминированности;
- поддержка warm start/подсказок, лимитов по времени/узлам, извлечения dual
  bound;
- лицензия, поддерживаемые платформы (win-x64, linux-x64), совместимость с
  `net10.0`, размер и сложность интеграции в CI.

## Критерии выбора

Бэкенд для оракула выбирается по данным, без заранее назначенного победителя:

1. **Корректность обязательна:** совпадение с `ExhaustiveSolver` на малых
   инстансах, валидность результатов, корректные статусы и bounds.
2. **Способность доказывать оптимум** на целевых сценариях в разумном лимите
   времени (доля доказанных `OPT_pool`).
3. **Время до первого решения и до доказательства**, устойчивость на
   повторах; при лимите — качество `LB` и incumbent.
4. **Надёжность и воспроизводимость** (таймауты, падения, детерминизм).
5. **Применимость:** платформа/CI, лицензия, размер зависимости, наличие
   warm start и dual bound.

Если бэкенды близки по времени и качеству в пределах шума, это фиксируется как
отсутствие значимого различия; выбор тогда определяется применимостью
(интеграция, лицензия, платформы). Результат выбора и запасной вариант
(например, MPS + внешний CLI) записываются в выводе.

## Результаты

Фактические результаты основного прогона harness 4.3 (артефакты
`artifacts/oracle-compare/mip-backends/mip-backends.{csv,md}`, 2026-12-20):
**480 строк** = 16 сценариев × 3 backend × 2 `time_limit` × 5 повторов;
`threads = 1`, `relative_gap = 0`, `warm_start = no`.
Все 480 прогонов: `Status = Optimal`, `ProvenOptimal = true`,
`ValidationOk = true`, `Feasible = (MLU <= 1)`; ошибок/таймаутов/скипов нет.
`OPT_pool` совпадает между backend во всех 16 сценариях (разброс `MluEvaluated`
= 0), `LowerBound = MluEvaluated`, `Gap = 0`; максимальное расхождение
`|MluEvaluated - MluModel|` — `1.00e-06` (`tiny-1`), в пределах eps.

Ограничение экспорта: `time_limit` 5s/60s **не был активен** (максимальный
`solve_ms` 129.03 ms), поэтому поведение реального time-limit (incumbent/LB при
обрыве) этим прогоном не наблюдается (маппинг проверен unit-тестами); строки с
warm start/`threads = auto` в этот экспорт не входили и остаются
дополнительными прогонами.

### Сводка по бэкендам

| Бэкенд | Вариант | Версия | Сценарии | Доказано `OPT_pool` | Median solve, ms | Median time-to-proof, ms | Peak RSS | Ошибки/таймауты | Лицензия/платформы |
|---|---|---|---:|---:|---:|---:|---:|---:|---|
| OR-Tools | SCIP | 9.15.6755 | 16 | 160/160 | 10.546 | 5.097 | 46.09 MiB | 0 | Apache-2.0; win-x64/linux-x64/... |
| OR-Tools | CBC | 9.15.6755 | 16 | 160/160 | 20.001 | 19.798 | 42.258 MiB | 0 | Apache-2.0; win-x64/linux-x64/... |
| HiGHS | standalone .NET (`Highs.Native`) | 1.16.1 | 16 | 160/160 | 11.744 | 11.465 | 36.07 MiB | 0 | MIT; win-x64/linux-x64/... |

Медианы solve/время до доказательства — по 160 прогонам backend (16 сценариев ×
2 limits × 5 repeats); `Peak RSS` — медиана процесса worker. Разброс solve:
SCIP 5.44–129.03 ms, CBC 4.34–63.00 ms, HiGHS 1.09–44.92 ms; среднее solve:
SCIP 18.14 ms, CBC 23.42 ms, HiGHS 13.14 ms. HiGHS быстрее всех в 9/16 сценариев
(включая `control`, `k8`, `scaling-25/50/75/100`), SCIP — в 3/16 (`tiny-4`,
`small-3`, `scaling-10`), CBC — в 4/16 (`tiny-1..3`, `competition`).

### Модель и проверка эквивалентности

| Проверка | OR-Tools | HiGHS | Результат |
|---|---|---|---|
| Совпадение `#vars`/`#rows` и коэффициентов | общая `MipModel` (`MipModelBuilder`) | `MipModelBuilder` + MPS-экспорт из `MpsModelWriter` (тот же `McfInstance`/options) | **Предпроверка 4.2 выполнена:** точное совпадение переменных, границ, integrality, objective, строк, коэффициентов и RHS в `MipModelMpsEquivalenceTests` (3 конфигурации, вкл. latency/UP z/warm start) |
| `tiny-*` == `ExhaustiveSolver` | SCIP 5/5, CBC 5/5 (`tiny-1..4`, `small-1`) | 5/5 (`tiny-1..4`, `small-1`) | **Предпроверка 4.2 выполнена:** `OPT_pool` совпадает в пределах eps, назначение валидно (`SolutionValidator`), warm start/`RunInfo` проверены |
| `control`: `OPT_pool`/incumbent и `LB` | SCIP 10.01 ms, CBC 24.30 ms (median, 10 runs) | 9.77 ms (median, 10 runs) | **Выполнено 4.3:** все 3 backend × 5s/60s × 5 повторов — `Optimal`, `OPT_pool=LB=0.450015`, `Gap=0`, валидация 100% |
| `time_limit`: статус, incumbent, `LB` | unit-маппинг + прогон 5s/60s | unit-маппинг + прогон 5s/60s | все 480 прогонов `Optimal`; лимиты не сработали (max solve 129.03 ms); маппинг `Feasible/BestBound` проверен unit-тестом; жёсткий timeout-прогон не выполнялся |

Статус предпроверок 4.2 и прогона 4.3 (2026-12-20): этап 3.5 завершён,
подключение обоих бэкендов рабочее; модель/MPS эквивалентны; на `tiny-*` оба
бэкенда дают `OPT_pool`, совпадающий с `ExhaustiveSolver`, и проходят валидатор;
извлечение статуса/incumbent/`best_bound`/`threads`/`time_limit`/`relative_gap`,
наличие и отсутствие warm start проверены тестами; основной прогон 4.3
выполнен (480 строк, все Optimal/valid), дополнительный стресс по time limit и
warm start/auto threads — отдельные строки.

### Сравнение solve по сценариям

| Сценарий | OR-Tools SCIP, ms | OR-Tools CBC, ms | HiGHS Native, ms | Быстрейший |
|---|---:|---:|---:|---|
| tiny-1 | 5.574 | 4.628 | 13.901 | OR-Tools CBC |
| tiny-2 | 15.44 | 5.9 | 13.901 | OR-Tools CBC |
| tiny-3 | 6.46 | 5.794 | 13.282 | OR-Tools CBC |
| tiny-4 | 6.833 | 7.556 | 11.72 | OR-Tools SCIP |
| small-1 | 12.231 | 15.507 | 10.614 | HiGHS Native |
| small-2 | 6.354 | 5.387 | 1.187 | HiGHS Native |
| small-3 | 8.64 | 28.985 | 14.218 | OR-Tools SCIP |
| control | 10.005 | 24.303 | 9.772 | HiGHS Native |
| k8 | 14.164 | 44.732 | 10.276 | HiGHS Native |
| competition | 6.383 | 5.204 | 10.52 | OR-Tools CBC |
| overload | 9.84 | 39.81 | 9.642 | HiGHS Native |
| scaling-10 | 10.76 | 11.661 | 11.244 | OR-Tools SCIP |
| scaling-25 | 17.466 | 24.5 | 11.818 | HiGHS Native |
| scaling-50 | 123.142 | 61.402 | 43.479 | HiGHS Native |
| scaling-75 | 15.395 | 33.842 | 12.239 | HiGHS Native |
| scaling-100 | 19.989 | 53.997 | 14.006 | HiGHS Native |

Медиана по 10 прогонам сценария (2 `time_limit` × 5 повторов); абсолютные
различия на `tiny-*`/`competition` — единицы–десятки ms, на `k8`/`scaling-50`
разрыв существеннее.

### Детально по сценариям

| Сценарий | Бэкенд | `time_limit` | `threads` | Статус | `OPT_pool`/incumbent | `LowerBound` | Gap к `OPT_pool` | Solve ms | Time-to-first ms | Time-to-proof ms | `MluEvaluated` vs `MluModel` | Валидация |
|---|---|---:|---:|---|---:|---:|---:|---:|---:|---:|---|---|
| tiny-1 | OR-Tools SCIP | 5s | 1 | Optimal | 0.331 | 0.331 | 0 | 5.479 | — | 0.742 | ok (max 2.01e-09) | 5/5 OK |
| tiny-1 | OR-Tools SCIP | 60s | 1 | Optimal | 0.331 | 0.331 | 0 | 5.67 | — | 0.773 | ok (max 2.01e-09) | 5/5 OK |
| tiny-1 | OR-Tools CBC | 5s | 1 | Optimal | 0.331 | 0.331 | 0 | 4.631 | — | 4.472 | ok (max 2.01e-09) | 5/5 OK |
| tiny-1 | OR-Tools CBC | 60s | 1 | Optimal | 0.331 | 0.331 | 0 | 4.625 | — | 4.44 | ok (max 2.01e-09) | 5/5 OK |
| tiny-1 | HiGHS Native | 5s | 1 | Optimal | 0.331 | 0.331 | 0 | 13.906 | — | 13.724 | ok (max 1.00e-06) | 5/5 OK |
| tiny-1 | HiGHS Native | 60s | 1 | Optimal | 0.331 | 0.331 | 0 | 13.895 | — | 13.726 | ok (max 1.00e-06) | 5/5 OK |
| tiny-2 | OR-Tools SCIP | 5s | 1 | Optimal | 0.152 | 0.152 | 0 | 15.756 | — | 10.617 | ok (max 2.10e-09) | 5/5 OK |
| tiny-2 | OR-Tools SCIP | 60s | 1 | Optimal | 0.152 | 0.152 | 0 | 15.124 | — | 10.112 | ok (max 2.10e-09) | 5/5 OK |
| tiny-2 | OR-Tools CBC | 5s | 1 | Optimal | 0.152 | 0.152 | 0 | 5.815 | — | 5.665 | ok (max 2.10e-09) | 5/5 OK |
| tiny-2 | OR-Tools CBC | 60s | 1 | Optimal | 0.152 | 0.152 | 0 | 5.942 | — | 5.79 | ok (max 2.10e-09) | 5/5 OK |
| tiny-2 | HiGHS Native | 5s | 1 | Optimal | 0.152 | 0.152 | 0 | 13.875 | — | 13.679 | ok (max 2.10e-09) | 5/5 OK |
| tiny-2 | HiGHS Native | 60s | 1 | Optimal | 0.152 | 0.152 | 0 | 13.928 | — | 13.714 | ok (max 2.10e-09) | 5/5 OK |
| tiny-3 | OR-Tools SCIP | 5s | 1 | Optimal | 0.057 | 0.057 | 0 | 6.367 | — | 1.418 | ok (max 1.72e-09) | 5/5 OK |
| tiny-3 | OR-Tools SCIP | 60s | 1 | Optimal | 0.057 | 0.057 | 0 | 6.553 | — | 1.473 | ok (max 1.72e-09) | 5/5 OK |
| tiny-3 | OR-Tools CBC | 5s | 1 | Optimal | 0.057 | 0.057 | 0 | 5.731 | — | 5.583 | ok (max 1.72e-09) | 5/5 OK |
| tiny-3 | OR-Tools CBC | 60s | 1 | Optimal | 0.057 | 0.057 | 0 | 5.912 | — | 5.771 | ok (max 1.72e-09) | 5/5 OK |
| tiny-3 | HiGHS Native | 5s | 1 | Optimal | 0.057 | 0.057 | 0 | 13.39 | — | 13.179 | ok (max 1.72e-09) | 5/5 OK |
| tiny-3 | HiGHS Native | 60s | 1 | Optimal | 0.057 | 0.057 | 0 | 13.254 | — | 13.069 | ok (max 1.72e-09) | 5/5 OK |
| tiny-4 | OR-Tools SCIP | 5s | 1 | Optimal | 0.091 | 0.091 | 0 | 6.815 | — | 1.711 | ok (max 3.46e-09) | 5/5 OK |
| tiny-4 | OR-Tools SCIP | 60s | 1 | Optimal | 0.091 | 0.091 | 0 | 6.85 | — | 1.733 | ok (max 3.46e-09) | 5/5 OK |
| tiny-4 | OR-Tools CBC | 5s | 1 | Optimal | 0.091 | 0.091 | 0 | 7.576 | — | 7.414 | ok (max 3.46e-09) | 5/5 OK |
| tiny-4 | OR-Tools CBC | 60s | 1 | Optimal | 0.091 | 0.091 | 0 | 7.537 | — | 7.383 | ok (max 3.46e-09) | 5/5 OK |
| tiny-4 | HiGHS Native | 5s | 1 | Optimal | 0.091 | 0.091 | 0 | 11.252 | — | 11.065 | ok (max 3.46e-09) | 5/5 OK |
| tiny-4 | HiGHS Native | 60s | 1 | Optimal | 0.091 | 0.091 | 0 | 12.217 | — | 11.999 | ok (max 3.46e-09) | 5/5 OK |
| small-1 | OR-Tools SCIP | 5s | 1 | Optimal | 0.218 | 0.218 | 0 | 12.226 | — | 6.859 | ok (max 3.95e-09) | 5/5 OK |
| small-1 | OR-Tools SCIP | 60s | 1 | Optimal | 0.218 | 0.218 | 0 | 12.357 | — | 6.98 | ok (max 3.95e-09) | 5/5 OK |
| small-1 | OR-Tools CBC | 5s | 1 | Optimal | 0.218 | 0.218 | 0 | 15.583 | — | 15.399 | ok (max 3.95e-09) | 5/5 OK |
| small-1 | OR-Tools CBC | 60s | 1 | Optimal | 0.218 | 0.218 | 0 | 15.435 | — | 15.267 | ok (max 3.95e-09) | 5/5 OK |
| small-1 | HiGHS Native | 5s | 1 | Optimal | 0.218 | 0.218 | 0 | 10.595 | — | 10.372 | ok (max 3.95e-09) | 5/5 OK |
| small-1 | HiGHS Native | 60s | 1 | Optimal | 0.218 | 0.218 | 0 | 10.633 | — | 10.416 | ok (max 3.95e-09) | 5/5 OK |
| small-2 | OR-Tools SCIP | 5s | 1 | Optimal | 0.39 | 0.39 | 0 | 6.346 | — | 1.295 | ok (max 2.07e-09) | 5/5 OK |
| small-2 | OR-Tools SCIP | 60s | 1 | Optimal | 0.39 | 0.39 | 0 | 6.362 | — | 1.257 | ok (max 2.07e-09) | 5/5 OK |
| small-2 | OR-Tools CBC | 5s | 1 | Optimal | 0.39 | 0.39 | 0 | 5.407 | — | 5.195 | ok (max 2.07e-09) | 5/5 OK |
| small-2 | OR-Tools CBC | 60s | 1 | Optimal | 0.39 | 0.39 | 0 | 5.366 | — | 5.198 | ok (max 2.07e-09) | 5/5 OK |
| small-2 | HiGHS Native | 5s | 1 | Optimal | 0.39 | 0.39 | 0 | 1.159 | — | 0.952 | ok (max 2.07e-09) | 5/5 OK |
| small-2 | HiGHS Native | 60s | 1 | Optimal | 0.39 | 0.39 | 0 | 1.194 | — | 0.975 | ok (max 2.07e-09) | 5/5 OK |
| small-3 | OR-Tools SCIP | 5s | 1 | Optimal | 0.509 | 0.509 | 0 | 8.586 | — | 3.39 | ok (max 2.41e-08) | 5/5 OK |
| small-3 | OR-Tools SCIP | 60s | 1 | Optimal | 0.509 | 0.509 | 0 | 8.657 | — | 3.377 | ok (max 2.41e-08) | 5/5 OK |
| small-3 | OR-Tools CBC | 5s | 1 | Optimal | 0.509 | 0.509 | 0 | 28.927 | — | 28.727 | ok (max 2.41e-08) | 5/5 OK |
| small-3 | OR-Tools CBC | 60s | 1 | Optimal | 0.509 | 0.509 | 0 | 29.043 | — | 28.84 | ok (max 2.41e-08) | 5/5 OK |
| small-3 | HiGHS Native | 5s | 1 | Optimal | 0.509 | 0.509 | 0 | 14.235 | — | 13.942 | ok (max 2.41e-08) | 5/5 OK |
| small-3 | HiGHS Native | 60s | 1 | Optimal | 0.509 | 0.509 | 0 | 14.201 | — | 13.895 | ok (max 2.41e-08) | 5/5 OK |
| control | OR-Tools SCIP | 5s | 1 | Optimal | 0.45 | 0.45 | 0 | 10.253 | — | 4.356 | ok (max 1.76e-08) | 5/5 OK |
| control | OR-Tools SCIP | 60s | 1 | Optimal | 0.45 | 0.45 | 0 | 9.757 | — | 4.337 | ok (max 1.76e-08) | 5/5 OK |
| control | OR-Tools CBC | 5s | 1 | Optimal | 0.45 | 0.45 | 0 | 24.244 | — | 24.007 | ok (max 1.76e-08) | 5/5 OK |
| control | OR-Tools CBC | 60s | 1 | Optimal | 0.45 | 0.45 | 0 | 24.346 | — | 24.057 | ok (max 1.76e-08) | 5/5 OK |
| control | HiGHS Native | 5s | 1 | Optimal | 0.45 | 0.45 | 0 | 9.613 | — | 9.251 | ok (max 1.76e-08) | 5/5 OK |
| control | HiGHS Native | 60s | 1 | Optimal | 0.45 | 0.45 | 0 | 9.872 | — | 9.532 | ok (max 1.76e-08) | 5/5 OK |
| k8 | OR-Tools SCIP | 5s | 1 | Optimal | 0.45 | 0.45 | 0 | 13.868 | — | 8.105 | ok (max 1.76e-08) | 5/5 OK |
| k8 | OR-Tools SCIP | 60s | 1 | Optimal | 0.45 | 0.45 | 0 | 14.377 | — | 8.181 | ok (max 1.76e-08) | 5/5 OK |
| k8 | OR-Tools CBC | 5s | 1 | Optimal | 0.45 | 0.45 | 0 | 44.73 | — | 44.358 | ok (max 1.76e-08) | 5/5 OK |
| k8 | OR-Tools CBC | 60s | 1 | Optimal | 0.45 | 0.45 | 0 | 45.034 | — | 44.674 | ok (max 1.76e-08) | 5/5 OK |
| k8 | HiGHS Native | 5s | 1 | Optimal | 0.45 | 0.45 | 0 | 10.246 | — | 9.798 | ok (max 1.76e-08) | 5/5 OK |
| k8 | HiGHS Native | 60s | 1 | Optimal | 0.45 | 0.45 | 0 | 10.364 | — | 9.9 | ok (max 1.76e-08) | 5/5 OK |
| competition | OR-Tools SCIP | 5s | 1 | Optimal | 0.6 | 0.6 | 0 | 6.38 | — | 1.491 | ok (max 2.38e-08) | 5/5 OK |
| competition | OR-Tools SCIP | 60s | 1 | Optimal | 0.6 | 0.6 | 0 | 6.434 | — | 1.489 | ok (max 2.38e-08) | 5/5 OK |
| competition | OR-Tools CBC | 5s | 1 | Optimal | 0.6 | 0.6 | 0 | 5.043 | — | 4.853 | ok (max 2.38e-08) | 5/5 OK |
| competition | OR-Tools CBC | 60s | 1 | Optimal | 0.6 | 0.6 | 0 | 5.209 | — | 5.053 | ok (max 2.38e-08) | 5/5 OK |
| competition | HiGHS Native | 5s | 1 | Optimal | 0.6 | 0.6 | 0 | 10.903 | — | 10.695 | ok (max 2.38e-08) | 5/5 OK |
| competition | HiGHS Native | 60s | 1 | Optimal | 0.6 | 0.6 | 0 | 10.1 | — | 9.895 | ok (max 2.38e-08) | 5/5 OK |
| overload | OR-Tools SCIP | 5s | 1 | Optimal | 1.35 | 1.35 | 0 | 9.942 | — | 4.332 | ok (max 5.27e-08) | 5/5 OK |
| overload | OR-Tools SCIP | 60s | 1 | Optimal | 1.35 | 1.35 | 0 | 9.739 | — | 4.389 | ok (max 5.27e-08) | 5/5 OK |
| overload | OR-Tools CBC | 5s | 1 | Optimal | 1.35 | 1.35 | 0 | 39.662 | — | 39.444 | ok (max 5.27e-08) | 5/5 OK |
| overload | OR-Tools CBC | 60s | 1 | Optimal | 1.35 | 1.35 | 0 | 39.983 | — | 39.71 | ok (max 5.27e-08) | 5/5 OK |
| overload | HiGHS Native | 5s | 1 | Optimal | 1.35 | 1.35 | 0 | 9.605 | — | 9.29 | ok (max 5.27e-08) | 5/5 OK |
| overload | HiGHS Native | 60s | 1 | Optimal | 1.35 | 1.35 | 0 | 9.725 | — | 9.403 | ok (max 5.27e-08) | 5/5 OK |
| scaling-10 | OR-Tools SCIP | 5s | 1 | Optimal | 0.278 | 0.278 | 0 | 10.891 | — | 5.596 | ok (max 6.63e-09) | 5/5 OK |
| scaling-10 | OR-Tools SCIP | 60s | 1 | Optimal | 0.278 | 0.278 | 0 | 10.546 | — | 5.587 | ok (max 6.63e-09) | 5/5 OK |
| scaling-10 | OR-Tools CBC | 5s | 1 | Optimal | 0.278 | 0.278 | 0 | 11.629 | — | 11.461 | ok (max 6.63e-09) | 5/5 OK |
| scaling-10 | OR-Tools CBC | 60s | 1 | Optimal | 0.278 | 0.278 | 0 | 11.693 | — | 11.513 | ok (max 6.63e-09) | 5/5 OK |
| scaling-10 | HiGHS Native | 5s | 1 | Optimal | 0.278 | 0.278 | 0 | 11.589 | — | 11.387 | ok (max 6.63e-09) | 5/5 OK |
| scaling-10 | HiGHS Native | 60s | 1 | Optimal | 0.278 | 0.278 | 0 | 10.764 | — | 10.573 | ok (max 6.63e-09) | 5/5 OK |
| scaling-25 | OR-Tools SCIP | 5s | 1 | Optimal | 0.592 | 0.592 | 0 | 17.165 | — | 11.767 | ok (max 1.18e-08) | 5/5 OK |
| scaling-25 | OR-Tools SCIP | 60s | 1 | Optimal | 0.592 | 0.592 | 0 | 17.566 | — | 11.907 | ok (max 1.18e-08) | 5/5 OK |
| scaling-25 | OR-Tools CBC | 5s | 1 | Optimal | 0.592 | 0.592 | 0 | 24.455 | — | 24.216 | ok (max 1.18e-08) | 5/5 OK |
| scaling-25 | OR-Tools CBC | 60s | 1 | Optimal | 0.592 | 0.592 | 0 | 24.5 | — | 24.315 | ok (max 1.18e-08) | 5/5 OK |
| scaling-25 | HiGHS Native | 5s | 1 | Optimal | 0.592 | 0.592 | 0 | 11.103 | — | 10.855 | ok (max 1.18e-08) | 5/5 OK |
| scaling-25 | HiGHS Native | 60s | 1 | Optimal | 0.592 | 0.592 | 0 | 11.868 | — | 11.61 | ok (max 1.18e-08) | 5/5 OK |
| scaling-50 | OR-Tools SCIP | 5s | 1 | Optimal | 0.359 | 0.359 | 0 | 123.498 | — | 116.444 | ok (max 1.32e-08) | 5/5 OK |
| scaling-50 | OR-Tools SCIP | 60s | 1 | Optimal | 0.359 | 0.359 | 0 | 122.556 | — | 115.353 | ok (max 1.32e-08) | 5/5 OK |
| scaling-50 | OR-Tools CBC | 5s | 1 | Optimal | 0.359 | 0.359 | 0 | 61.439 | — | 61.142 | ok (max 1.32e-08) | 5/5 OK |
| scaling-50 | OR-Tools CBC | 60s | 1 | Optimal | 0.359 | 0.359 | 0 | 61.273 | — | 60.976 | ok (max 1.32e-08) | 5/5 OK |
| scaling-50 | HiGHS Native | 5s | 1 | Optimal | 0.359 | 0.359 | 0 | 42.055 | — | 41.718 | ok (max 1.32e-08) | 5/5 OK |
| scaling-50 | HiGHS Native | 60s | 1 | Optimal | 0.359 | 0.359 | 0 | 43.499 | — | 43.16 | ok (max 1.32e-08) | 5/5 OK |
| scaling-75 | OR-Tools SCIP | 5s | 1 | Optimal | 0.536 | 0.536 | 0 | 15.305 | — | 9.651 | ok (max 2.26e-08) | 5/5 OK |
| scaling-75 | OR-Tools SCIP | 60s | 1 | Optimal | 0.536 | 0.536 | 0 | 15.646 | — | 9.568 | ok (max 2.26e-08) | 5/5 OK |
| scaling-75 | OR-Tools CBC | 5s | 1 | Optimal | 0.536 | 0.536 | 0 | 33.823 | — | 33.498 | ok (max 2.26e-08) | 5/5 OK |
| scaling-75 | OR-Tools CBC | 60s | 1 | Optimal | 0.536 | 0.536 | 0 | 33.956 | — | 33.57 | ok (max 2.26e-08) | 5/5 OK |
| scaling-75 | HiGHS Native | 5s | 1 | Optimal | 0.536 | 0.536 | 0 | 12.411 | — | 11.967 | ok (max 2.26e-08) | 5/5 OK |
| scaling-75 | HiGHS Native | 60s | 1 | Optimal | 0.536 | 0.536 | 0 | 12.12 | — | 11.637 | ok (max 2.26e-08) | 5/5 OK |
| scaling-100 | OR-Tools SCIP | 5s | 1 | Optimal | 0.916 | 0.916 | 0 | 19.981 | — | 13.854 | ok (max 5.44e-08) | 5/5 OK |
| scaling-100 | OR-Tools SCIP | 60s | 1 | Optimal | 0.916 | 0.916 | 0 | 19.997 | — | 13.923 | ok (max 5.44e-08) | 5/5 OK |
| scaling-100 | OR-Tools CBC | 5s | 1 | Optimal | 0.916 | 0.916 | 0 | 54.291 | — | 53.903 | ok (max 5.44e-08) | 5/5 OK |
| scaling-100 | OR-Tools CBC | 60s | 1 | Optimal | 0.916 | 0.916 | 0 | 53.898 | — | 53.485 | ok (max 5.44e-08) | 5/5 OK |
| scaling-100 | HiGHS Native | 5s | 1 | Optimal | 0.916 | 0.916 | 0 | 13.954 | — | 13.406 | ok (max 5.44e-08) | 5/5 OK |
| scaling-100 | HiGHS Native | 60s | 1 | Optimal | 0.916 | 0.916 | 0 | 14.009 | — | 13.481 | ok (max 5.44e-08) | 5/5 OK |

Медианы по 5 повторам внутри `(сценарий, backend, time_limit)`; Time-to-first —
`—`, т.к. API OR-Tools/HiGHS в текущем адаптере не отдаёт время первого
incumbent; `Gap к OPT_pool = 0` при `ProvenOptimal = true`; `MluEvaluated vs
MluModel` — максимальное расхождение по 5 повторам; `Валидация` — доля
`ValidationOk`.

### Масштабирование

| Сценарий | Размерность (`#vars`/`#rows`) | Бэкенд | `time_limit` | Статус | Solve ms | Доказано | `LowerBound` |
|---|---|---:|---:|---|---:|---|---:|
| scaling-10 | 24/26 | OR-Tools SCIP | 5s | Optimal | 10.891 | 5/5 | 0.278 |
| scaling-10 | 24/26 | OR-Tools SCIP | 60s | Optimal | 10.546 | 5/5 | 0.278 |
| scaling-10 | 24/26 | OR-Tools CBC | 5s | Optimal | 11.629 | 5/5 | 0.278 |
| scaling-10 | 24/26 | OR-Tools CBC | 60s | Optimal | 11.693 | 5/5 | 0.278 |
| scaling-10 | 24/26 | HiGHS Native | 5s | Optimal | 11.589 | 5/5 | 0.278 |
| scaling-10 | 24/26 | HiGHS Native | 60s | Optimal | 10.764 | 5/5 | 0.278 |
| scaling-25 | 97/97 | OR-Tools SCIP | 5s | Optimal | 17.165 | 5/5 | 0.592 |
| scaling-25 | 97/97 | OR-Tools SCIP | 60s | Optimal | 17.566 | 5/5 | 0.592 |
| scaling-25 | 97/97 | OR-Tools CBC | 5s | Optimal | 24.455 | 5/5 | 0.592 |
| scaling-25 | 97/97 | OR-Tools CBC | 60s | Optimal | 24.5 | 5/5 | 0.592 |
| scaling-25 | 97/97 | HiGHS Native | 5s | Optimal | 11.103 | 5/5 | 0.592 |
| scaling-25 | 97/97 | HiGHS Native | 60s | Optimal | 11.868 | 5/5 | 0.592 |
| scaling-50 | 278/262 | OR-Tools SCIP | 5s | Optimal | 123.498 | 5/5 | 0.359 |
| scaling-50 | 278/262 | OR-Tools SCIP | 60s | Optimal | 122.556 | 5/5 | 0.359 |
| scaling-50 | 278/262 | OR-Tools CBC | 5s | Optimal | 61.439 | 5/5 | 0.359 |
| scaling-50 | 278/262 | OR-Tools CBC | 60s | Optimal | 61.273 | 5/5 | 0.359 |
| scaling-50 | 278/262 | HiGHS Native | 5s | Optimal | 42.055 | 5/5 | 0.359 |
| scaling-50 | 278/262 | HiGHS Native | 60s | Optimal | 43.499 | 5/5 | 0.359 |
| scaling-75 | 427/387 | OR-Tools SCIP | 5s | Optimal | 15.305 | 5/5 | 0.536 |
| scaling-75 | 427/387 | OR-Tools SCIP | 60s | Optimal | 15.646 | 5/5 | 0.536 |
| scaling-75 | 427/387 | OR-Tools CBC | 5s | Optimal | 33.823 | 5/5 | 0.536 |
| scaling-75 | 427/387 | OR-Tools CBC | 60s | Optimal | 33.956 | 5/5 | 0.536 |
| scaling-75 | 427/387 | HiGHS Native | 5s | Optimal | 12.411 | 5/5 | 0.536 |
| scaling-75 | 427/387 | HiGHS Native | 60s | Optimal | 12.12 | 5/5 | 0.536 |
| scaling-100 | 575/531 | OR-Tools SCIP | 5s | Optimal | 19.981 | 5/5 | 0.916 |
| scaling-100 | 575/531 | OR-Tools SCIP | 60s | Optimal | 19.997 | 5/5 | 0.916 |
| scaling-100 | 575/531 | OR-Tools CBC | 5s | Optimal | 54.291 | 5/5 | 0.916 |
| scaling-100 | 575/531 | OR-Tools CBC | 60s | Optimal | 53.898 | 5/5 | 0.916 |
| scaling-100 | 575/531 | HiGHS Native | 5s | Optimal | 13.954 | 5/5 | 0.916 |
| scaling-100 | 575/531 | HiGHS Native | 60s | Optimal | 14.009 | 5/5 | 0.916 |

**Окружение (прогон 4.3, 2026-12-20):** ОС — Windows x64
(`Microsoft Windows NT 10.0.19045.0`); CPU — `AMD Ryzen 7 4800H with Radeon
Graphics`; .NET SDK — `10.0.404`, runtime — `Microsoft.NETCore.App 10.0.15`,
target — `net10.0`; OR-Tools — `Google.OrTools` 9.15.6755 (SCIP/CBC);
HiGHS — `Highs.Native` 1.16.1 (in-process, `passMip`), CLI v1.16.1 — запасной
внешний runner; параметры основного прогона: 16 сценариев × 3 backend ×
`time_limit` 5s/60s × `threads = 1` × 5 повторов, `relative_gap = 0`,
`warm_start = no`; артефакты: `artifacts/oracle-compare/mip-backends/mip-backends.csv`
и `...md`; дата прогона — 2026-12-20. Linux-проверка — задача CI-job этапа 5.

**Проверка доступности (зафиксировано до прогонов):** 2026-12-18, Windows x64,
.NET SDK 10.0.404, target `net10.0`; проверены OR-Tools 9.15.6755 (SCIP/CBC,
`Google.OrTools`, Apache-2.0) и HiGHS 1.16.1 (`Highs.Native` 1.16.1 MIT и CLI
`highs.exe` v1.16.1 MIT); подробности — в разделе Проверка доступности» выше.
Linux-проверка (`Highs.Native`/CLI, OR-Tools) остаётся задачей CI-job этапа 5.

**Правило допустимости и целевая функция:** path-based MIP unsplittable MCF,
безусловная минимизация MLU по пулу кандидатов, `Feasible = (MLU ≤ 1)`;
ссылка на [model.md](model.md).

**Вывод и выбранный бэкенд (4.4–4.6):** все три варианта корректны на всём
наборе: 480/480 `Optimal`, `ProvenOptimal`, валидны, `OPT_pool`/`LowerBound`
совпадают между backend, ошибок и таймаутов нет. По критериям выбора основным
бэкендом для `MipOracleSolver`/тестов выбирается **HiGHS (`Highs.Native`)**;
OR-Tools SCIP и CBC остаются для кросс-проверок/воспроизводимости (и как
запасной путь). Обоснование: HiGHS быстрее в 9/16 сценариев, включая средние и
крупные (`control` 9.77 ms, `k8` 10.28 ms, `scaling-50` 43.48 ms против
123.14 ms у SCIP, `scaling-100` 14.01 ms против 19.99/54.00 ms), ниже среднее
solve (13.14 ms против 18.14/23.42 ms), ниже максимум (44.92 ms против
129.03/63.00 ms) и медиана RSS (36.07 MiB против 46.09/42.26 MiB); лицензия MIT
и один in-process native-пакет. На `tiny-*`, `competition`, `small-3`,
`scaling-10` OR-Tools местами быстрее на единицы–десятки ms, но по правилу
«в пределах шума/применимости» это не меняет выбор; оба варианта остаются
доступными. Ограничения: `time_limit` 5s/60s не был активен (все решения
доказаны < 130 ms; в первом прогоне `optimality-gap` лимиты 5s/60s также не
были активны); строки warm start и `threads = auto` в этот экспорт не
входили; Linux-прогон выполняется в отдельной CI job `oracle`, жёсткий
time-limit стресс требует более крупных сценариев. Конфликт native `highs.dll` сохраняется,
поэтому сравнение и в дальнейшем запускается изолированными worker-процессами
(один native-пакет на процесс).

## Вывод

__Выбран основной бэкенд — HiGHS (`Highs.Native`)__; OR-Tools SCIP/CBC остаются для кросс-проверок/воспроизводимости.

Первый фактический прогон `optimality-gap` (этап 7: основной набор 11 сценариев/
197 строк, полный `--all` 16 сценариев/283 строки, ручной `--repeats 3` — 591
строка) подтверждает выбор: primary HiGHS доказал `OPT_pool` на всех 16
сценариях (`Optimal`/`ProvenOptimal`, ~15.7–59.1 ms после прогрева; первый
worker на `tiny-1` даёт выброс JIT), cross-check OR-Tools SCIP совпал на 7/7
`tiny-*`/`small-*`. Подробности и gap эвристик — в
[optimality-gap-bench.md](optimality-gap-bench.md); выбор backend не меняется.

## Связь с другими отчётами

- [model.md](model.md) — формальная постановка, семантика `Cost`/`Latency`,
  `MLU ≤ 1`, пул кандидатов.
- [optimality-gap-bench.md](optimality-gap-bench.md) — сравнение эвристик (Beam, B&B) и MIP с
  `gap` относительно `OPT_pool`; использует выбранный по этому отчёту бэкенд.
- [solver-algorithms-bench.md](solver-algorithms-bench.md),
  [shortest-path-bench.md](shortest-path-bench.md),
  [beam-scratch-bench.md](beam-scratch-bench.md) — отдельные эксперименты,
  результаты которых не смешиваются с данным сравнением.


