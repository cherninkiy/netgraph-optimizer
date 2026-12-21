# Environment и pinned dependencies

Фиксирует окружение, в котором получены результаты `v1.0.0`, и версии
зависимостей. Абсолютные времена из отчётов переносимы только на аналогичное
окружение.

## Основное окружение

| Компонент | Значение |
|---|---|
| ОС / платформа | Windows x64 |
| CPU | AMD Ryzen 7 4800H |
| RAM | 15.4 GiB |
| .NET SDK / TFM | 10.0.404 / `net10.0` |
| Конфигурация сборки | `Release` |
| Primary MIP backend | `Highs.Native` 1.16.1 |
| Cross-check MIP backend | `Google.OrTools` 9.15.6755 (SCIP/CBC) |
| BenchmarkDotNet | 0.14.0 |
| HiGHS CLI (опционально) | 1.16.1 — только для внешнего MPS CLI-теста |

## Оговорки

- В таблице микробенчмарков `README.md` сохранён исторический прогон
  BenchmarkDotNet на `.NET 10.0.11`; он не пересчитывался после добавления
  MIP-оракула и `optimality-gap` harness.
- Фактические результаты `optimality-gap` и `mip-backends` получены в
  окружении выше (2026-12-20/2026-12-21); см.
  [optimality-gap-bench.md](optimality-gap-bench.md) и
  [mip-backend-bench.md](mip-backend-bench.md).
- Версии пакетов закреплены в `.csproj`:
  `Highs.Native` `1.16.1`, `Google.OrTools` `9.15.6755`,
  `BenchmarkDotNet` `0.14.0`.
