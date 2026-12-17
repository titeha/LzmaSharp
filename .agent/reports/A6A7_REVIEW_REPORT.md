# A6A7-R — независимое ревью диффа M7 (ревьюер: deepseek-v4-pro)

## 1. VERDICT: APPROVE

Дифф A6 (RED-тест + расширение fake) + A7 (production-фикс M7) соответствует утверждённому
владельцем контракту M7 (M7-Q1…Q6, §9.1 `M7_DESIGN_REPORT.md`) по всем пунктам. BLOCKING
и MAJOR находок нет. Независимый прогон воспроизвёл заявленные тимлидом числа: build 0 ошибок,
`Lzma.Ui.Tests` 222/0, `StagedVolumeSetTests` 24/0, `Lzma.Core.Tests` 1699/0, `git diff --check`
пусто (только CRLF-warning), состояние рабочей копии не изменилось (4 M до и после).

## 2. Независимое воспроизведение: фактические выводы команд

### 2.1 `git status --short` (НАЧАЛО)

```text
 M docs/TESTS_PLAN.md
 M docs/plans/CURRENT_WORK_STATE.md
 M src/Lzma.Ui/Services/StagedVolumeSet.cs
 M tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
```

Ветка `fix/sec002-multivolume-transaction`, HEAD `47f24f92f6dfe6c426be4d1a6446a8f183506a3c`
(= `47f24f9` из пакета). Рабочая копия грязная, коммитов нет.

### 2.2 `git diff --stat`

```text
 docs/TESTS_PLAN.md                          |  11 +++
 docs/plans/CURRENT_WORK_STATE.md            |  40 +++++++-
 src/Lzma.Ui/Services/StagedVolumeSet.cs     |  51 ++++++----
 tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs | 144 ++++++++++++++++++++++++++--
 4 files changed, 217 insertions(+), 29 deletions(-)
```

> Расхождение с пакетом (§2: «CURRENT_WORK_STATE.md | 29 +-», «206 insertions») — пакет
> содержит чуть устаревший снимок stat doc-tail; фактически 40 строк в `CURRENT_WORK_STATE.md`
> и 217 вставок. Это не дефект диффа (см. находку NIT-1).

### 2.3 `dotnet build LzmaSharp.sln -c Release`

```text
Сборка успешно завершена.
    Предупреждений: 0
    Ошибок: 0
```

(инкрементальная сборка; новых предупреждений в изменённых файлах нет).

### 2.4 `dotnet test tests/Lzma.Ui.Tests -c Release --no-build`

```text
Пройден! : не пройдено 0, пройдено 222, пропущено 0, всего 222
```

### 2.5 `dotnet test tests/Lzma.Core.Tests -c Release --no-build`

```text
Пройден! : не пройдено 0, пройдено 1699, пропущено 0, всего 1699
```

### 2.6 Фильтры (дополнительно)

```text
--filter FullyQualifiedName~StagedVolumeSetTests  → 24 passed / 0 failed
--filter ...~Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups → 1 passed / 0 failed
```

### 2.7 `git diff --check`

```text
warning: in the working copy of 'src/Lzma.Ui/Services/StagedVolumeSet.cs',
LF will be replaced by CRLF the next time Git touches it
EXIT=0
```

Единственный вывод — LF→CRLF warning (не ошибка, не trailing whitespace). Пусто по существу.

### 2.8 `git diff --name-only`

```text
docs/TESTS_PLAN.md
docs/plans/CURRENT_WORK_STATE.md
src/Lzma.Ui/Services/StagedVolumeSet.cs
tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
```

Ровно 4 файла — совпадает с allowlist.

### 2.9 `git status --short` (КОНЕЦ) — идентичен началу

```text
 M docs/TESTS_PLAN.md
 M docs/plans/CURRENT_WORK_STATE.md
 M src/Lzma.Ui/Services/StagedVolumeSet.cs
 M tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
```

## 3. Проверка по 16 пунктам пакета

Каждый пункт подтверждён собственной командой (не по отчётам исполнителей).

1. **Best-effort restore.** `RestoreBackups` (`:452`) имеет per-item
   `catch (Exception ex) when (IsControlledFailure(ex)) { errors.Add(ex); }`, цикл
   `for (i = backups.Count - 1; i >= 0; i--)` не прерывается. EVIDENCE: чтение файла,
   строки `:455–:466`. Соблюдено.

2. **M7-Q2 = б.** `RestoreBackups` возвращает `List<Exception>` (`:452`), метод private.
   Широкий `catch (Exception ex)` (был `:288` на HEAD) удалён — `grep "catch (Exception"`
   показывает только строки с `when (IsControlledFailure(...))`. EVIDENCE: grep + diff.
   Соблюдено.

3. **M7-Q1 = а.** Итоговое исключение `AggregateException` с сообщением
   «Ошибка backup-фазы с последующим сбоем отката резервных копий.» дословно;
   `InnerExceptions = [backupFailure, .. restoreErrors, .. cleanupErrors]` (без дедупликации,
   без вложенности); при `N = M = 0` → `throw;` (rethrow primary). EVIDENCE:
   `git show HEAD:... | grep -n "Ошибка backup-фазы"` → `:296` (HEAD) / `:294` (текущий),
   текст идентичен; строки `:283`, `:291–:298` текущего файла. Соблюдено.

4. **M7-Q3 = а.** Фильтр backup-фазы `:274` `when (IsControlledFailure(backupFailure))` не
   изменён (строка не входит в diff — контекстная). Non-controlled исключение не агрегируется:
   `IsControlledFailure` = `ex is IOException or UnauthorizedAccessException` (`:420–:421`),
   ни одного широкого `catch (Exception)` нет. EVIDENCE: grep. Соблюдено.

5. **M7-Q6 = б.** staged-cleanup в backup-catch идёт ПОСЛЕ `RestoreBackups`, по frozen-путям
   `_operationalPaths` (`:286`), через существующий `TryDelete(staged, cleanupErrors)`
   (`:286–:289`). Ошибки cleanup попадают в агрегат ПОСЛЕ restore-ошибок
   (`[backupFailure, .. restoreErrors, .. cleanupErrors]`, `:295`). EVIDENCE: чтение файла.
   Соблюдено.

6. **M7-Q5 = а.** Уцелевшие `.bak` не удаляются: restore-цикл делает только
   `_fileOperations.Move` (`:459`); cleanup вызывает `TryDelete` только по `_operationalPaths`
   (staged), `.bak` там не фигурируют; `Dispose` (`:491`) тоже не трогает `.bak`.
   EVIDENCE: чтение + diff. Соблюдено.

7. **Не затронуты.** `RollbackPublish` (`:369`), `TryDelete` (`:404`), `IsControlledFailure`
   (`:420`), commit point (`:334`), `finally` (`:351`), `ProbeStagedVolumes` (`:540`),
   `BuildStagedBasePath` (`:562`), `PathComparer` (`:42`), `Manifest` (`:110`),
   `_manifest`/`_operationalPaths` (`:55`/`:66`), `AddRange` (`:189`/`:190`), destination-сторона
   (`finalPath`, `firstAdditional`), lifecycle/API. EVIDENCE: production-diff содержит ровно два
   хунка (`@@ -274,28 +274,25 @@` и `@@ -445,17 +442,29 @@`) — только backup-catch и
   `RestoreBackups`; все перечисленные строки вне diff. Соблюдено.

8. **Минимальность диффа.** Нет попутного рефакторинга, правок незатронутых строк, новых типов
   исключений, symlink/TOCTOU-митигаций, бюджетов ресурсов, новых широких `catch (Exception)`.
   EVIDENCE: diff двух файлов; grep `catch (Exception` — только с фильтром. Соблюдено.

9. **Retry запрещён.** `finally` (`:351–:361`) переводит `Committing → Failed`; повторный
   `Commit` отклоняется `InvalidOperationException` на lifecycle-guard (`:226–:236`) до файловых
   операций. EVIDENCE: чтение; новый тест ассертит `Assert.Throws<InvalidOperationException>`
   при втором `Commit` с неизменными журналами. Соблюдено.

10. **Тест проверяет наблюдаемые инварианты.** `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups`
    (`:281`) проверяет байты (`File.ReadAllBytes(final001) == old001`), состав ФС
    (`final002` отсутствует, `backupB` существует с `old002`, `final003 == old003`), отсутствие
    публикации (нет `new-`), журнал (`MoveCalls.Count == 5`), неудаление `backupB`
    (`DoesNotContain(backupB, DeleteCalls)`), запрет retry. EVIDENCE: чтение теста `:281–:378`.
    Не assert-only, не self-referential. Соблюдено.

11. **RED по целевой причине.** На HEAD `RestoreBackups` был fail-fast (проверено:
    `git show HEAD:... | sed -n '452,460p'` — `_fileOperations.Move(...)` без try/catch), поэтому
    до фикса `Move #4` не выполнялся → `MoveCalls.Count == 4`, `final001` отсутствовал. Форма
    исключения (`AggregateException` 2 inner) на HEAD уже совпадала, поэтому RED строился на
    best-effort-инвариантах (счётчик/байты), а не на форме. EVIDENCE: `git show HEAD` + отчёт A6.
    Соблюдено (RED-state напрямую не воспроизводим после фикса, но причина подтверждена кодом HEAD).

12. **M7-Q4 = а (fake).** Расширение аддитивное: словарь `Dictionary<int, Exception>`
    `_failMoveIndices`; отказ бросается ДО реального `File.Move` (`:1959–:1964`), `MoveCalls.Add`
    ДО проверки отказа (`:1955`); для неотказавших — реальный `File.Move` (`:1966`); дубль
    индекса → `ArgumentException` (`TryAdd`, `:1937–:1940`); старый конструктор
    `(failMoveIndex, failDeleteIndex, moveFailure)` сохранён и эквивалентен одной точке
    (`:1913–:1925`); типы `MoveCalls`/`DeleteCalls` не изменены; fake не знает имён фаз.
    EVIDENCE: чтение `:1906–:1971` + diff. Соблюдено.

13. **Существующие тесты не правились.** 8 backup/rollback-тестов и pin-тесты `Manifest` не
    изменены. EVIDENCE: diff тестового файла содержит ровно 3 хунка
    (`@@ -271,6 +271,109 @@` — чистая вставка нового теста; `@@ -1795,23 +1898,52 @@` и
    `@@ -1827,9 +1959,9 @@` — только fake). Строки `:122` и `:196` (`Assert.Throws<IOException>`)
    остаются нетронутыми; в их сценариях `N = M = 0` ⇒ `throw;`. Соблюдено.

14. **Doc-tail честный.** Числа из фактического прогона (222/0, 1699/0); M7/SEC-002 «не закрыт»;
    запрещённых формулировок нет; остаток `*.bak` описан как известное поведение. EVIDENCE:
    scan doc-diff на запрещённые фразы — только отрицания («не закрыт», «никаких гарантий
    атомарности … не добавляет»). Соблюдено.

15. **Allowlist соблюдён.** Изменены только 4 файла из §2 пакета. EVIDENCE: `git diff --name-only`
    (см. §2.8) — ровно 4 файла, ничего лишнего. Соблюдено.

16. **Решения владельца не переопределены.** См. §4 ниже — все Q1…Q6 соблюдены. Соблюдено.

## 4. Соответствие решениям владельца M7-Q1…Q6

- **M7-Q1 = а** — соблюдено. `AggregateException`, сообщение `:294` дословно совпадает с `:296`
  на HEAD, порядок `[backupFailure, restoreErr_1…N, cleanupErr_1…M]`, без дедупликации и
  вложенности, `N = M = 0` → `throw;` (`:298`).
- **M7-Q2 = б** — соблюдено. `private List<Exception> RestoreBackups(...)` (`:452`); широкий
  `catch (Exception ex)` (был `:288`) удалён.
- **M7-Q3 = а** — соблюдено. per-item `catch ... when (IsControlledFailure(ex))` (`:462`);
  non-controlled пробрасывается как есть, не агрегируется.
- **M7-Q4 = а** — соблюдено. Контракт расширения fake реализован аддитивно (см. пункт 12).
- **M7-Q5 = а** — соблюдено. `.bak` не удаляется ни в restore, ни в cleanup; структурированного
  свойства/типа в исключении не добавлено.
- **M7-Q6 = б** — соблюдено. staged-cleanup в backup-фазе ПОСЛЕ restore, best-effort, по
  frozen-путям `_operationalPaths` через `TryDelete`; ошибки cleanup в агрегате ПОСЛЕ
  restore-ошибок; успешный cleanup не добавляет inner-элементов.

Уточнения тимлида (5 шт., §9.1): все соблюдены — (1) порядок inner и `throw;` при N=M=0
(п. 3/§4); (2) cleanup по `_operationalPaths` (`:286`); (3) `.bak` не участвует в cleanup;
(4) повторный cleanup в `Dispose` безопасен и журнал `DeleteCalls` растёт, но тесты `:122`/`:196`
его не ассертят — подтверждено зелёным прогоном 24/24; (5) фильтр `:274` не изменён.

## 5. Дополнительный анализ

### 5.1 Порядок inner-исключений

```csharp
throw new AggregateException(
    "Ошибка backup-фазы с последующим сбоем отката резервных копий.",
    [backupFailure, .. restoreErrors, .. cleanupErrors]);
```

Коллекционное выражение с spread даёт плоский список `[backupFailure, restoreErr…, cleanupErr…]`
без вложенности. `AggregateException.InnerException` == `InnerExceptions[0]` == `backupFailure`.
Порядок restore-ошибок — обратный цикл (убывание индекса backup), как в `RollbackPublish`.
Совпадает с контрактом M7-Q1/§3.3 дизайна.

### 5.2 Путь non-controlled исключения

Фильтр `when (IsControlledFailure(...))` на `:274` не изменён, поэтому non-controlled
backup-исключение не попадает в catch и не агрегируется (граница M6.4B). Аналогично в
`RestoreBackups` per-item `when (IsControlledFailure(ex))` (`:462`) пропускает non-controlled
restore-исключение — оно выходит из `RestoreBackups` → из backup-catch → через `finally`
(`_state = Failed`) наружу без обёртки. Покрыто существующим тестом
`Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry` (`:1370`), зелёный.

### 5.3 Обратная совместимость fake

Старый конструктор `(int failMoveIndex = -1, int failDeleteIndex = -1, Exception? moveFailure = null)`
при `failMoveIndex >= 0` кладёт в словарь одну запись с `moveFailure ?? IOException(...)`; при
`failMoveIndex < 0` словарь пуст — `TryGetValue` никогда не срабатывает. Это биективно
соответствует старому `current == _failMoveIndex` (где `-1` = «нет отказа»). Поведение
идентично. Подтверждено зелёным прогоном всех существующих тестов (включая 8 backup/rollback
и pin-тесты), использующих старый конструктор. В `Move` порядок операций сохранён:
`MoveCalls.Add` → проверка отказа → реальный `File.Move`. Дубль индекса в расширенном
конструкторе → `ArgumentException` через `TryAdd`; `index < 0` пропускается (`continue`).

### 5.4 Влияние staged-cleanup на Dispose и журнал DeleteCalls

В backup-catch cleanup удаляет 3 staged-файла (журнал `DeleteCalls` растёт на 3). `Dispose`
(состояние Failed) затем повторно перебирает `_operationalPaths` (уже удалённые) — `File.Delete`
для отсутствующего файла не бросает, поэтому двойная попытка безопасна. Тест A6 проверяет
retry (`DeleteCalls` не растёт при втором `Commit`) ДО `Dispose`, а `Assert.DoesNotContain(backupB,
DeleteCalls)` выполняется, когда в журнале только staged-пути — `.bak` не удаляется. Существующие
тесты `:122`/`:196` не ассертят точное число `DeleteCalls`, поэтому рост журнала на staged-удаления
не ломает их (подтверждено прогоном 24/24).

### 5.5 Контроль line-ссылок пакета

Карта строк пакета §3 проверена grep-ом по текущему файлу: `PathComparer :42`, `_manifest :55`,
`_operationalPaths :66`, `Manifest :110`, `SetVolumes :123`, `GetFullPath :162`, `AddRange :189/:190`,
`Commit :221`, precheck `:248`, conflict `:264`, `backups :269`, `BackupFinalVolumes(backups) :272`,
catch `:274`, `restoreErrors :283`, cleanup-цикл `:286`, условие агрегата `:291`, `throw; :298`,
commit point `:334`, `finally :351`, `RollbackPublish :369`, `TryDelete :404`,
`BackupFinalVolumes def :428`, `RestoreBackups def :452`, `Dispose :491`, `victims :509`,
`ProbeStagedVolumes :540`, `BuildStagedBasePath :562`. Все значения совпали (файл 594 строки).
Ложных file:line-ссылок в пакете не обнаружено.

## 6. Новое, не покрытое диффом и дизайном

Ничего существенного. Сценарий с отказом cleanup (`cleanupErr_1…M`) в backup-фазе не имеет
отдельного теста в этом шаге — он относится к матрице A8 и вне scope A6/A7 (дизайн §6, строка 5).
Это не дефект диффа.

## 7. Итоговый перечень находок

- **BLOCKING**: нет.
- **MAJOR**: нет.
- **MINOR**: нет.
- **NIT**:
  - NIT-1: в пакете `A6A7_REVIEW_PACKET.md` §2 устаревший снимок `git diff --stat` для doc-tail:
    заявлено `CURRENT_WORK_STATE.md | 29 +-` и «206 insertions», факт — `40 +++++++-` и
    `217 insertions`. Сам дифф корректный, расхождение — только в метаданных пакета (doc-tail
    дополнялся после формирования §2). На вердикт не влияет.

## 8. Готовность к коммиту: да

Коммит может быть создан владельцем по явной команде. Исправлений до коммита не требуется.
Напоминание (не дефект): коммит не создаётся ревьюером; `git status --short` остаётся 4 M.

## 9. Выполненные команды

```bash
git status --short                                # 4 M (начало)
git branch --show-current                          # fix/sec002-multivolume-transaction
git rev-parse HEAD                                 # 47f24f9...
git diff --stat                                    # 217 insertions(+), 29 deletions(-)
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs   # 2 хунка (backup-catch + RestoreBackups)
git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs # 3 хунка (вставка теста + fake)
git diff docs/plans/CURRENT_WORK_STATE.md docs/TESTS_PLAN.md
git show HEAD:src/Lzma.Ui/Services/StagedVolumeSet.cs | sed -n '452,460p'   # RED-причина
git show HEAD:src/Lzma.Ui/Services/StagedVolumeSet.cs | sed -n '274,302p'   # широкий catch был
git show HEAD:src/Lzma.Ui/Services/StagedVolumeSet.cs | grep -n "Ошибка backup-фазы"  # :296
grep -n "catch (Exception" src/Lzma.Ui/Services/StagedVolumeSet.cs          # только с фильтром
grep -n "Ошибка backup-фазы" src/Lzma.Ui/Services/StagedVolumeSet.cs        # :294
grep -n "public void Commit_.*()" tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
wc -l src/Lzma.Ui/Services/StagedVolumeSet.cs      # 594
git diff ... | grep -E "^@@"                        # хунки обоих файлов
git diff docs/... | grep -inE "запрещённые фразы"   # только отрицания
dotnet build LzmaSharp.sln -c Release              # 0 ошибок, 0 предупреждений (incr)
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build   # 222/0
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build # 1699/0
dotnet test ... --filter FullyQualifiedName~StagedVolumeSetTests             # 24/0
dotnet test ... --filter ...~Commit_BackupFailureThenRestoreFailure_...      # 1/0
git diff --check                                   # пусто (только CRLF warning), EXIT=0
git diff --name-only                               # 4 файла
git status --short                                 # 4 M (конец, идентично началу)
```
