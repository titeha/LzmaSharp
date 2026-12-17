# C9a: Q6 против Q8 — сравнение

**Задача:** C9a, LzmaSharp. База `4dbfcaf`, оба прогона 64k, `.agent` скопирован.
**Итог:** оба PASS; **финальный вариант — hybrid** (`W:\bench\lzma-c9a-hybrid`): Q6-код/тесты + null-guard из Q8.
**Артефакт:** `W:\bench\c9a-hybrid.patch` — diff финального варианта, без коммита (C9a запрещает commit/push).
Q6-вариант оставлен эталоном: `W:\bench\lzma-c9a-q6`, patch `W:\bench\c9a-q6.patch`.

## Сессии

| Метрика | Q6 | Q8 |
|---|---:|---:|
| Сессия | `01a24dd7…` | `01a24e00…` |
| Ходов | 63 | 74 |
| Tool calls | 69 | 73 |
| Ошибки `isError` | 4 | 7 |
| Сжатия | 4 | 4 |
| Output-токены | 48 362 | 48 537 |
| Время ответов | 1 744 с (29 мин) | 2 170 с (36 мин) |
| Пик контекста | 49 076 | 51 564 |
| Build | 0 errors / 5 warnings | 0 errors / 64 pre-existing warnings |
| Core tests | 1912 / 5 skip / 1917 | 1912 / 5 skip / 1917 |
| UI tests | 239 / 0 | 239 / 0 (проверено; в отчёте было 238/1) |
| Writer tests | 18/18 | 18/18 |

Q6-b — рабочий прогон; Q6-a был коротким абортированным стартом (8 ходов, 2 ошибки).
В таблице Q6 — только Q6-b.

## Логи llama

| | Q6 | Q8 |
|---|---:|---:|
| Задач в логе | 67 | 78 |
| Prompt-токены | 223 114 | 235 988 |
| Gen-токены | 57 635 | 64 749 |
| Взвешенный prefill | **481.96 t/s** | 320.98 t/s |
| Взвешенный generation | **36.92 t/s** | 31.57 t/s |
| Время | 2 024 с | 2 786 с |

Q6 быстрее и по prefill, и по generation; Q8 делает больше запросов/токенов.

## Код

Оба варианта реализуют R1–R5/R7 и 9 новых T0-тестов; `SevenZipArchiveDecoder.cs` не тронут.
Q6 выбран потому что:

- меньше ходов и tool calls, меньше ошибок, короче время при том же объёме output;
- комментарии в production-коде чище по-русски; у Q8 есть `never disposed`, «владемой»,
  «ирации», «передаать» — та же порча языка, из-за которой Q6/Q8 вообще сравниваем;
- full suite и UI зелёные одинаково; Q6-отчёт не содержит устаревшего UI-счётчика.

Q8-код короче (369 против 433 вставок) и добавляет `ArgumentNullException` в factory-ctor,
но это не перевешивает качество текста и эксплуатацию.

## Hybrid

Q6-база + единственное улучшение из Q8 — `ArgumentNullException.ThrowIfNull(open)` в factory-ctor.
Плюс исправлены опечатки Q6 («в том нулевой» → «в том числе нулевой», «нолевой» → «нулевой»).

- Core: **1912 passed / 5 skipped / 1917**, 0 failures.
- UI: **238 passed / 1 skipped / 239**; skip — платформенный `StagedVolumeSetTests.SetVolumes_RelativePaths...`, не падение.
- Writer: 18/18.
- Patch применяется к чистому `4dbfcaf`: `git apply --check` exit 0.

**Перенос в рабочую ветку:** patch применён в `W:\Projects\Windows\LzmaSharp`
(`fix/sec004-codec-limits`) **без коммита**. Там же: build 0 ошибок / 63 пре-существующих
предупреждения, core **1912/5/1917**, UI **239/0**. Коммит и публикация — за лидом.

## Куда смотреть

- Hybrid (финал): `W:\bench\lzma-c9a-hybrid`
- Patch hybrid: `W:\bench\c9a-hybrid.patch`
- Q6-эталон: `W:\bench\lzma-c9a-q6`, patch `W:\bench\c9a-q6.patch`
- Q8: `W:\bench\lzma-c9a-q8` (оставлен для сравнения)
- Логи: `W:\bench\llama-q6-log.log`, `W:\bench\llama-q8-log.log`
