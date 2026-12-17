# Пакет для кросс-семейного ревью диффа A2+A3 (F3 / AUD-005, frozen path identity)

> Сформирован тимлидом (`qwen3.8-max`) 2026-10-13.
> **Кросс-семейность обязательна**: RED-тест (A2) написан тимлидом `qwen3.8-max`, фикс (A3) —
> мидлом `qwen3.7-plus`. Допустимые ревьюеры: `deepseek/deepseek-v4-pro` (сеньор соседнего
> отдела) или аутсорс-сеньоры `claudehub/claude-opus-5-5`, `claudehub/claude-opus-5`,
> `claudehub/gpt-6-sol`, `claudehub/gpt-5.6-sol`. Ревьюер из семьи `qwen*` — недопустим.
> Ревьюер не пишет код и не правит файлы; результат — VERDICT + находки.
>
> Примечание по конфигурации: агент `reviewer` в этой сессии не имеет инструментов `write`/`shell`,
> поэтому запускать ревью нужно агентом `worker`/`delegate` (с правом записи одного файла отчёта)
> либо вернуть текст отчёта — тимлид персистирует его сам. Git-проверки ниже уже выполнены тимлидом.

## 1. Состояние репозитория

```text
Путь:            W:\Projects\Windows\LzmaSharp
Ветка:           fix/sec002-multivolume-transaction
HEAD:            0690945 «Док: зафиксировать дизайн F3 (frozen path identity) и обновить
                 контрольную точку» (предыдущий: 042ffeb)
Рабочая копия:   ГРЯЗНАЯ — незакоммиченные изменения шагов A2 и A3 + их doc-tail.
                 Коммит НЕ создан (коммит делает только владелец).
Production-фикс: внесён (A3). Тест A2 зелёный. F3 НЕ закрыт — ждёт APPROVE этого ревью.
```

## 2. Состав диффа и команды для его получения

```bash
git log --oneline -3
git status --short
git diff --stat
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs          # A3 — production-фикс (+24/−4)
git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs      # A2 — RED-тест + 3 helper (+211)
git diff src/Lzma.Ui/Lzma.Ui.csproj                       # A2 — ровно одна строка InternalsVisibleTo
git diff LzmaSharp.sln                                    # A2 — подключение проекта пробы
cat tests/Lzma.Ui.CwdProbe/Lzma.Ui.CwdProbe.csproj tests/Lzma.Ui.CwdProbe/Program.cs   # A2 — новые файлы
git diff docs/TESTS_PLAN.md docs/plans/CURRENT_WORK_STATE.md docs/plans/F3_PATH_IDENTITY_DESIGN.md
```

Фактический состав (проверено тимлидом):

```text
 LzmaSharp.sln                               |  15 ++   (A2: проект пробы + конфигурации)
 docs/TESTS_PLAN.md                          |  15 ++   (doc-tail A2: раздел CWD-сценариев)
 docs/plans/CURRENT_WORK_STATE.md            |  41 ++-  (doc-tail A2+A3: статус F3, числа прогона)
 docs/plans/F3_PATH_IDENTITY_DESIGN.md       |  12 +-   (doc-tail A3: статус реализации)
 src/Lzma.Ui/Lzma.Ui.csproj                  |   1 +    (A2: InternalsVisibleTo для пробы)
 src/Lzma.Ui/Services/StagedVolumeSet.cs     |  28 +++-  (A3: фикс, +24/−4)
 tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs | 211 +++   (A2: тест + helper'ы)
 7 files changed, 309 insertions(+), 14 deletions(-)
Новые файлы: tests/Lzma.Ui.CwdProbe/Lzma.Ui.CwdProbe.csproj (23 строки),
             tests/Lzma.Ui.CwdProbe/Program.cs (55 строк)
```

## 3. Нормативная база (что считать контрактом)

- `docs/plans/F3_PATH_IDENTITY_DESIGN.md` — утверждённый дизайн (tracked): вариант B, границы
  гарантии, решения владельца F3-Q1…F3-Q8 и F3-Q4a.
- `.agent/tasks/A3_SPEC_PACK.md` — задание исполнителю A3: карта всех использований `_manifest`
  с пометками «менять/не менять», запреты, DoD.
- `.agent/plans/security-remediation-2026-09-30/tasks/A2_F3_red.md` — задание A2 (allowlist под H2,
  раздел «Фактическая реализация» объясняет абсолютный `destinationBasePath`).
- `.agent/plans/security-remediation-2026-09-30/review/REVIEWER_F3.md` — критерии ревью
  («Проверить обязательно» 1–8 + секция Design-review для контекста решений).
- `.agent/plans/security-remediation-2026-09-30/acceptance/ACCEPTANCE_A.md` §A2, §A3 — чек-листы.
- `.agent/reports/A1R_F3_DESIGN_REVIEW.md` — ревью дизайна (APPROVE_WITH_COMMENTS).
- `.agent/reports/A3_FIX_REPORT.md` — отчёт исполнителя A3.

## 4. Проверить обязательно

По фиксации (A3, `src/Lzma.Ui/Services/StagedVolumeSet.cs`):

1. `Manifest` возвращает исходные строки и не возвращает mutable backing list (M6.2 и F2 не сломаны);
   `_manifest.AddRange(stagedVolumePaths)` сохранён; pin-тесты
   `StagedVolumeSetTests.cs:1387`, `:1481`, `:1488`, `:1504–1517`, `:1559`, `:1569` зелёные.
2. Валидация в `SetVolumes` и поздний I/O используют одну и ту же frozen path identity:
   поле `_operationalPaths` заполняется из того же `normalized = Path.GetFullPath(path)` (`:160`),
   который применялся в проверках, и записывается **только после** успешного завершения всех
   проверок (`:189–190`); при отказе валидации поле остаётся пустым (нет частичных состояний).
3. Замены выполнены ровно в четырёх точках позднего I/O: precheck `Exists` + `FileNotFoundException`
   (`:248`), источник `Move` (`:313`), cleanup staged в `RollbackPublish` (`:398`),
   `victims` в `Dispose` (`:500`).
4. Destination-сторона **не** заморожена (решение F3-Q3): `finalPath` из `_destinationBasePath`
   (`:312`, `:435`), `firstAdditional` (`:261`), `ProbeStagedVolumes`, `BuildStagedBasePath` —
   без изменений. Исполнитель не вышел за scope.
5. `PathComparer` (`:42–43`), lifecycle/`State`, one-shot `Commit`, M4B commit point (`:337`),
   M5.2 conflict policy — не затронуты.
6. Не добавлено разрешение symlink/reparse (`ResolveLinkTarget` и подобное), проверки ownership,
   TOCTOU-митигации; публичный и internal API не изменены; новых типов исключений нет.
7. F3-Q2 выполнен: `FileNotFoundException.FileName` содержит frozen (канонический) путь,
   и это явно зафиксировано в XML-доке `Commit` (`<exception cref="FileNotFoundException">`).
8. Дифф минимальный: нет попутного рефакторинга, чистки предупреждений, правок форматирования
   незатронутых строк.

По тесту (A2):

9. CWD меняется **только** в процессе пробы (`tests/Lzma.Ui.CwdProbe/Program.cs`), а не в
   тест-раннере: `grep -rn "CurrentDirectory" tests/Lzma.Ui.Tests/ src/Lzma.Ui/`.
10. Инварианты проверяются по фактической ФС (байты опубликованного тома, наличие и байты
    sentinel, отсутствие staged-тома после переноса, отсутствие `*.bak`, отсутствие публикации
    в непроверенном каталоге) — тест не assert-only и не self-referential.
11. Тест различает base и future поведение: до фикса падал с
    `Assert.Equal() Failure: Expected: "A1", Actual: "B1"` (том из sentinel непроверенного
    каталога), после фикса зелёный.
12. Production-изменений в A2 нет, кроме одной строки `<InternalsVisibleTo
    Include="Lzma.Ui.CwdProbe" />`; `OutputType`/`TargetFramework`/пакеты не менялись.
13. Отсутствие тихого skip: если сборка пробы не найдена, тест падает с явным сообщением
    и перечнем проверенных путей. Это **отклонение** от F3-Q4a (там был «capability-skip»):
    в `xUnit 2.9.3` нет `Assert.Skip` (появился в v3), а `Xunit.SkippableFact` — новая зависимость
    и правка вне allowlist. Оценить приемлемость: fail-fast строже skip (ложно-зелёный невозможен).
14. Cleanup: временные каталоги удаляются в `finally`; остатков в `%TEMP%` нет.

По документации (doc-tail):

15. `docs/plans/CURRENT_WORK_STATE.md` и `docs/plans/F3_PATH_IDENTITY_DESIGN.md` соответствуют
    фактическому состоянию; числа взяты из фактического прогона; **закрытие F3/SEC-002 не заявлено**;
    запрещённых формулировок нет (атомарность, symlink-safe, «без риска», «любого размера»,
    «SEC-001/SEC-002 закрыт», «mobile supported»).
16. Allowlist соблюдён: изменены только файлы из §2; ничего лишнего.

## 5. Evidence тимлида (фактические прогоны после A3)

```text
dotnet build LzmaSharp.sln -c Release                     → 0 ошибок
целевой тест SetVolumes_RelativePaths_UseFrozenValidatedPathIdentity → PASS (1/1)
dotnet test tests/Lzma.Ui.Tests   -c Release --no-build    → 221 passed / 0 failed / 0 skipped
dotnet test tests/Lzma.Core.Tests -c Release --no-build    → 1699 passed / 0 failed / 0 skipped
git diff --check                                           → пусто (только LF→CRLF warning)
git status --short                                         → 7 M + 1 ?? (состав §2)
полная пересборка Lzma.Ui.Tests                            → 67 уникальных предупреждений (baseline:
  CS1570/CS1573/CS1734/CA2014/AVLN5001/xUnit1031), в изменённых файлах новых нет
```

## 6. Как воспроизвести

```bash
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
```

Решение собирается с `UseArtifactsOutput=true` (`Directory.Build.props`) → артефакты в
`artifacts/bin/<Project>/<configuration>/`. Тест A2 запускает пробу через `dotnet <dll>`,
поэтому требуется собранный `Lzma.Ui.CwdProbe` (входит в решение).

## 7. Известные остаточные ограничения (НЕ являются дефектами этого диффа)

- Freeze лексический (`Path.GetFullPath`): symlink/reparse не разрешаются, ownership не
  проверяется, TOCTOU не устраняется — это SEC-003 (фаза D).
- Класс не стал полностью CWD-независимым: destination-сторона остаётся зависимой от CWD (F3-Q3).
- Окно «CWD меняется во время записи томов» (`LzmaArchiveService.cs:225–247`,
  `VolumeSpanningWriteStream.cs:129`) — отдельное известное ограничение (F3-Q8).
- При не-rooted destination возможна повторная попытка удаления одного и того же staged-файла
  в `Dispose` (best-effort, `File.Delete` для несуществующего файла не бросает) — описано
  в дизайне §6.4; comparer намеренно не менялся.
- Никаких гарантий атомарности, сохранения существующего архива или обязательной очистки
  временных файлов этот дифф не добавляет (SEC-001/SEC-002 остаются открытыми).

## 8. Формат ответа ревьюера

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REJECT
Находки: BLOCKING / MAJOR / MINOR / NIT — по каждой: файл:строка, суть, доказательство
EVIDENCE: фактически выполненные команды и ключевые строки вывода
Вывод по отклонению F3-Q4a (§4.13): fail-fast приемлем / требуется именно skip
Готовность к коммиту: да / нет (что исправить до коммита)
```

Блокирующими считаются: изменение observable `Manifest` или поломка pin-тестов; расхождение
frozen identity между валидацией и I/O; заморозка destination-стороны (выход за F3-Q3);
добавление symlink/reparse/TOCTOU-митигаций; смена CWD в процессе тест-раннера; assert-only
или self-referential тест; тихий skip; выход за allowlist; заявленное закрытие F3/SEC-002
в документации без основания.
