# 00. Окружение исполнителя

> **Актуализация: 2026-10-12.** Этот файл — единый источник окружения для всех шагов.
> Исполнитель обязан прочитать его перед любым шагом и не менять окружение без явного
> указания владельца. Если фактическое состояние не совпадает с §1 — шаг не начинать,
> вернуть `BLOCKED`.

## 1. Репозиторий и контрольная точка

```text
Repository: titeha/LzmaSharp (локальный клон; remotes: origin, gitflic)
Path:       W:\Projects\Windows\LzmaSharp   (bash: /w/Projects/Windows/LzmaSharp)
Branch:     fix/sec002-multivolume-transaction
HEAD:       042ffebebe8e7fb6d26a7fe1b493d1691adf698e
Worktree:   один (git worktree list), дерево чистое
OS:         Windows (bash-подобный shell доступен: git bash)
```

Проверка перед началом **каждого** шага (обязательно, вывод приложить к отчёту):

```bash
cd /w/Projects/Windows/LzmaSharp 2>/dev/null || cd "W:/Projects/Windows/LzmaSharp"
git status --short
git branch --show-current
git rev-parse HEAD
```

Ожидание: `git status --short` пуст, ветка `fix/sec002-multivolume-transaction`
(для фаз B–G — ветка, указанная в задании фазы), HEAD совпадает с checkpoint в
`02_ROADMAP.md` §7.

Если дерево не чистое, HEAD другой или ветка не та — **остановиться и вернуть `BLOCKED`**,
ничего не меняя и не «приводя в порядок» (`reset`, `clean`, `checkout`, `stash` запрещены).

Веточная политика (решение владельца Q6 = а, Q15 = в):

```text
фаза A    → текущая ветка fix/sec002-multivolume-transaction
merge A   → только вручную владельцем (агент merge/push не выполняет)
G1/G2     → отдельная ветка (ci/os-matrix, tests/interop-truth); разрешено параллельно с A
            (пересечения по файлам нет: 02_ROADMAP.md §2, §5)
фазы B–G  → отдельные ветки от main после merge A
```

## 2. SDK, сборка, baseline

```text
dotnet --version:      10.0.112
global.json:           10.0.101 (roll-forward latestPatch → работает 10.0.112)
установленные SDK:     10.0.112, 10.0.401
Directory.Build.props: net10.0, Nullable=enable, ImplicitUsings=enable, LangVersion=latest,
                       AnalysisLevel=latest, Deterministic=true, UseArtifactsOutput=true,
                       ArtifactsPath=<repo>/artifacts
Исключение:            src/Lzma.Core/Lzma.Core.csproj задаёт net8.0 явно (CFG-001 — см. G7)
CheckForOverflowUnderflow: НЕ включён (не включать «заодно»: codec-арифметика может
                       намеренно использовать unchecked-семантику)
```

**Baseline, проверенный 2026-10-12 на HEAD `042ffeb…` (обязателен к сравнению):**

```text
dotnet build -c Release --no-incremental   →  0 ошибок / 67 предупреждений
dotnet test  -c Release --no-build         →  1919 passed, 0 failed, 0 skipped
                                              (Lzma.Core.Tests 1699 + Lzma.Ui.Tests 220)
```

Распределение предупреждений baseline (нельзя увеличивать; исправлять только в шаге G6):

```text
62 CS1573, 52 CS1570, 8 CS1734 (XML-doc), 2 CA2014 (Ppmd7Model.cs:732),
2 AVLN5001 (MainWindow.axaml), 8 xUnit1031 (tests/Lzma.Ui.Tests)
```

Внешние инструменты: `C:\Program Files\7-Zip\7z.exe` **установлен локально**; в CI
(`ubuntu-latest`) его нет — см. TST-001 в `03_TEST_QUALITY.md`.

## 3. Проекты и где что находится

```text
src/Lzma.Core/                          библиотека (NuGet: Ti-Soft.LzmaSharp), net8.0
  Zip/                                  ZIP: reader/writer/stream-пути, WinZip-AES
  SevenZip/Reading/                     парсеры заголовка 7z (PackInfo/UnpackInfo/SubStreams/FilesInfo)
  SevenZip/Decoding/                    декодер архива/folder-а, извлечение на диск, SafeExtraction
  SevenZip/Writing/                     писатели 7z, VolumeSpanningWriteStream
  SevenZip/Crypto/                      7zAES, экспериментальный GOST, KDF
  Lzma1/ Lzma2/ Ppmd/ Deflate/ BZip2/   кодеки
  Crypto/Gost/                          Кузнечик/Магма/Стрибог (RFC-векторы)
src/Lzma.Ui/                            Avalonia-приложение, net10.0
  Services/                             LzmaArchiveService, StagedDestination, StagedVolumeSet,
                                        StagedVolumeFileOperations (seam), pickers
  ViewModels/MainViewModel.cs           ~2431 строка, основная логика UI
tests/Lzma.Core.Tests/                  1699 тестов; TestData/Real/*.7z — fixture реального 7-Zip
tests/Lzma.Ui.Tests/                    220 тестов; StagedVolumeSetTests.cs (22), preservation-тесты
bench/Lzma.Core.Benchmarks/             бенчмарки (в этом пакете не трогать)
vendor/lzma-sdk/                        замороженный эталон (не менять, не удалять)
docs/, docs/plans/                      документы и исторические планы
.agent/plans/security-remediation-2026-09-30/   этот пакет плана (каталог в .git/info/exclude —
                                        изменения не попадают в git status)
```

Обязательные к прочтению документы проекта (иерархия — в `AGENTS.md` §3):

```text
AGENTS.md                                       правила агента (приоритет 2)
docs/plans/SECURITY_REMEDIATION_PLAN.md         процесс security-работы (приоритет 3)
docs/plans/04_DOCUMENTATION_AUDIT.md            запрещённые формулировки, doc lint
docs/plans/CURRENT_WORK_STATE.md                исторический рабочий план SEC-002
docs/plans/SEC-002_CHARACTERIZATION.md          характеризация транзакции
docs/SDL.md                                     заявленные практики (содержит DOC-001..003)
```

При противоречии: явная команда владельца → `AGENTS.md` → `SECURITY_REMEDIATION_PLAN.md` →
фактический код и блокирующие тесты на текущем commit → прочая документация.

## 4. Обязательный порядок проверки шага

До изменения:

```bash
git status --short
git branch --show-current
git rev-parse HEAD
```

После изменения (минимальный набор):

```bash
git diff --check
git diff --name-only
dotnet build <affected-project> -c Release
dotnet test <test-project> -c Release --no-build --filter "<target>" --logger trx
```

Перед завершением любого production-шага (полный gate):

```bash
dotnet build -c Release --no-incremental
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build --logger trx
dotnet test -c Release --no-build --logger "trx;LogFileName=full.trx"
```

Дополнительно сравнить число предупреждений с baseline (67) и число тестов с ожидаемым
(1919 + добавленные шагом). `--no-build` допустим только после успешной сборки того же кода.

Для documentation-only шага достаточно:

```bash
git status --short
git diff --check
git diff --name-only
# при изменении внутренних ссылок — проверить существование целей:
grep -oE "\]\([^)]+\)" <changed.md>
```

**Обязательный doc-tail после каждого шага** (решение владельца 2026-10-12):
норматив, карта документов, чек-лист и проверки — `06_DOC_SYNC_RULE.md`.
Документация (`docs/**`, `README.md`, `src/Lzma.Core/README.md`, `<Description>` в
`src/Lzma.Core/Lzma.Core.csproj`, XML-комментарии затронутых членов API) приводится в
соответствие с фактическим состоянием **в том же шаге**, отдельным коммитом.
Шаг без doc-tail не принимается, `APPROVE` ревьюера недействителен.

## 5. Запреты (нарушение = блокировка шага)

- Не создавать коммиты автоматически. **Решение владельца Q7 = в:** commit выполняется
  отдельным commit-шагом после `APPROVE` ревьюера (как было в F2C); исполнитель фикса
  commit не создаёт. `push` — только по явной команде владельца.
- Не выполнять `push`, `force-push`, `reset --hard`, `git clean`, `stash`, `checkout --`,
  переписывание истории, merge в `main`.
- Не менять файлы вне allowlist текущего шага. Нужен другой файл → остановиться, объяснить,
  вернуть `BLOCKED`.
- Не менять публичный API (добавление/удаление/сигнатуры public-членов `Lzma.Core`) без
  отдельного решения владельца, зафиксированного в `02_ROADMAP.md`.
- Не смешивать в одном **коммите**: security fix + refactor; path work + rollback work;
  UI + core; код + документацию; код + warnings/style cleanup; новую абстракцию + миграцию
  call sites. При этом документация **обязательно** синхронизируется в том же шаге —
  отдельным doc-tail-коммитом (`06_DOC_SYNC_RULE.md` §1).
- Не «чинить попутно» предупреждения, форматирование, комментарии, имена.
- Не удалять `vendor/`, не переписывать исторический commit `bf0a14b`.
- Не переписывать зелёные тесты без утверждённого изменения контракта; не ослаблять assert,
  чтобы тест «прошёл».
- Не менять `Environment.CurrentDirectory` в процессе тест-раннера (CWD-сценарии — только в
  отдельном дочернем процессе).
- Не добавлять в тесты гигабайтные аллокации и wall-clock утверждения.
- Не использовать в `[Fact]` тихий `return;` как способ пропуска (TST-001).
- Не заявлять в отчёте/документации: «атомарно», «полностью безопасно», «сохраняет существующий
  архив», «гарантированная очистка», «любой размер», «> 2 ГиБ» (без точного scope),
  «mobile поддерживается», «SEC-00N закрыт» — без блокирующих production-тестов.
- Не выдумывать числа тестов: только из фактического прогона.

## 6. Правило allowlist

В каждом шаге (секция `Allowlist` файла задания) указан точный перечень файлов. Всё остальное
— read-only. Если правка кажется необходимой вне списка:

1. остановиться, не сохраняя изменений;
2. в отчёте описать причину и конкретный файл;
3. вернуть `BLOCKED` и ждать решения.

## 7. Формат отчёта исполнителя (после каждого шага)

```text
1. STATUS: DONE | BLOCKED
2. TASK:   (фаза + id шага + заголовок)
3. CHANGED FILES: (полный список из git diff --name-only)
4. VERIFICATION:  (реально выполненные команды + их вывод/числа: found/passed/failed/skipped,
                   build errors/warnings, exit codes, путь к TRX)
5. SELF REVIEW:   (соответствует ли diff цели; нет попутных изменений; что НЕ сделано)
6. EVIDENCE:      (head, branch, dirty_before, dirty_after, sdk, os, primary_invariant,
                   deferred_scope — см. 03_TEST_QUALITY.md §7)
7. DOC SYNC:      (какие файлы документации обновлены и почему; что именно в них изменилось;
                   вывод grep по запрещённым формулировкам; обновлён ли
                   docs/plans/CURRENT_WORK_STATE.md; см. 06_DOC_SYNC_RULE.md §3–§6)
8. NEXT ACTION:   (следующий шаг или ожидание ревью)
```

При `BLOCKED`:

```text
1. STATUS: BLOCKED
2. TASK:
3. REASON:
4. MISSING INPUT:
```

Отчёт — текст в ответе; артефакты (TRX, логи, diff-снимки) не коммитить.

**Evidence-каталог (решение владельца Q8 = в):**

```text
.agent/evidence/<YYYY-MM-DD>_<шаг>/    например .agent/evidence/2026-10-13_A1/
  REPORT_<шаг>.md       отчёт исполнителя по форме §7
  *.trx                 результаты прогонов
  build.log, test.log   выводы команд
  diff.patch            git diff шага (для ревьюера)
  notes.md              заметки ревьюера/оркестратора (при необходимости)
```

Каталог `.agent/` исключён из git (`.git/info/exclude`), поэтому evidence не грязнит дерево.
Для сбора baseline допускается `tools/collect_baseline.py` из внешнего аудита
(`D:\!SURVIVE!\20260916\Temp\LzmaSharp\LzmaSharp_Audit_2026-09-23\tools\`): вывод — только в
каталог вне репозитория, флаг `--run-tests` — явно, destructive-операций скрипт не делает.

Файлы плана в `.agent/plans/` обновляет оркестратор/владелец, не исполнитель
(исключение — deliverable, явно названный в задании, например отчёт дизайна
`*_DESIGN_REPORT.md`).

## 8. Модели и допуск исполнителя (решения владельца внесены 2026-10-12)

Полная пошаговая таблица — `04_MODEL_ROUTING.md`. Каталог:
`.pi/skills/lzma-multi-model/models.json` (обновлён 2026-10-12: добавлены
`deepseek-v4.1-flash`, `local_models` (7 одобренных записей), `capacity`,
`external_manual_reviewers`; каталог в `.gitignore` → git-дерево не грязнится).

- **Облако:** flagship `qwen3.8-max`, `deepseek-v4-pro`; strong `qwen3.7-max`,
  `deepseek-v4.1-flash` (среднее между `deepseek-v4-flash` и `deepseek-v4-pro`), `glm-5.2`;
  medium `deepseek-v4-flash`, `qwen3.7-plus`; cheap `qwen3.8-flash`, `qwen3.7-flash`,
  `qwen3.6-flash`.
- **Локально (GGUF владельца):** корни **`G:\Models`** и **`W:\Models`** (проверено листингом
  2026-12-29; прежний корень `W:\LLStudio\Models` удалён). Ранее одобрены владельцем:
  `ornith-1.5-35b-a3b`, `ornith-1.5-9b`, `ornith-1.0-35b`, `ornith-1.5-122b` (аттестована
  2026-11-16: «работает хорошо, только медленно»). **Удалены из парка и не назначаются:**
  семейство CoderX (`ornith-1.5-27b-a3b-coderx`, `qwen3.6-27b-a3b-coderx`) и `qwen3-coder-next`.
  Владелец подтвердил 2026-12-29: все модели парка стартуют и работают на этом железе, некоторые
  не быстро; 35B-класс даёт 30–50 ток/с. Актуальный ростер — `04_MODEL_ROUTING.md` §2.1.
  Ёмкость: **1 слот** по умолчанию, 2 слота — только для routine/trivial-пар. Контекст и tool use
  новых записей — `UNVERIFIED` до пробного прогона; hardware fit подтверждён владельцем.
- **Внешние ручные ревьюеры (подключает владелец разово):** ChatGPT-5.6/6, Claude Opus 5/5.5,
  Claude Sonnet 5/5.5 — для B1/B5/B7, D1/D3/D4, E1–E3, A10.

**Правило Q3 = в (обязательно):** слабая/средняя модель (локальная либо
`deepseek-v4.1-flash`/`deepseek-v4-flash`) пишет **RED- и characterization-тесты**;
минимальный **production-fix в security-зоне делает сильная модель**
(`deepseek-v4-pro` / `qwen3.7-max`); design — `qwen3.8-max` (+ `deepseek-v4-pro` как второе
мнение). Это снимает прежнее противоречие с каталогом: cheap/medium-класс больше не
назначается на security-исполнение.

| Допуск | Что можно слабой/средней модели | Что нельзя |
|---|---|---|
| `WEAK_OK` | RED/characterization-тесты по готовой спецификации; routine-шаги (CI YAML, doc-only, async-перевод тестов, csproj-правка по утверждённому решению); read-only сбор фактов | принимать решения о семантике гарантии; писать production-fix в security-зоне |
| `WEAK_UNDER_REVIEW` | то же + fix в **standard**-зоне с обязательным кросс-модельным ревью | fix в security-зоне |
| `STRONG_ONLY` | — | design SEC-001/003/005/006/007, error model, bounded-memory decrypt, crash-consistency, module split, mobile heads; все production-fix в security-зоне |

Если шаг помечен `STRONG_ONLY`, слабая модель обязана вернуть `BLOCKED` с причиной
«требуется сильная модель по политике `.pi/skills/lzma-multi-model` и правилу Q3=в»,
а не выполнять его.

Локальная модель допускается к standard/security только после пробного прогона на
routine-шаге (`G6`-xUnit1031 или `A11`) с проверкой: держится ли allowlist, корректно ли
запускает `dotnet build`/`dotnet test`, читает ли вывод, заполняет ли отчёт по форме §7.

Переключение модели, запуск дочерних сессий и оркестрация — прерогатива владельца
(Q5 = а: ручные промпт-пакеты по умолчанию; б: subagent-запуск только по явной команде на
конкретный шаг с указанием модели). Этот пакет плана не запускает детей и не меняет модель
автоматически.

## 9. Что делать при неожиданном состоянии

- Тест, который был зелёным в baseline, стал красным → остановить шаг, не «чинить» чужой
  тест, сообщить в отчёте (возможная причина: незакоммиченные изменения другого процесса).
- Сборка не проходит по причине, не связанной с диффом шага → `BLOCKED`, приложить вывод.
- Обнаружен конфликтующий файл (кто-то ещё правит ветку) → `BLOCKED`, не продолжать.
- Нужен фикс outside allowlist → `BLOCKED` (§6).
- После двух неудачных циклов одной причины → `BLOCKED`, diff сохранить, задачу с нуля не
  перезапускать.
