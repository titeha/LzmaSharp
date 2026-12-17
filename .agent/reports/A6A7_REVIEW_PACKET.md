# Пакет для кросс-семейного ревью диффа A6+A7 (M7: best-effort restore + staged-cleanup)

> Сформирован тимлидом (`qwen3.8-max`) 2026-10-13.
> **Кросс-семейность соблюдена**: исполнители A6 и A7 — `qwen-token-plan-individual/qwen3.7-plus`
> (мидл); ревьюер — `deepseek/deepseek-v4-pro` (сеньор соседнего отдела). Аутсорс `claudehub/*`
> по решению владельца (P5) прибережён для реально сложных участков и полной критики.
> Ревьюер не пишет код и не правит файлы; результат — VERDICT + находки.
>
> Примечание по конфигурации: запускать ревью нужно агентом `worker`/`delegate` (агент `reviewer`
> в этой сессии не имеет инструментов `write`/`shell`); git-проверки ниже уже выполнены тимлидом.

## 1. Состояние репозитория

```text
Путь:          W:\Projects\Windows\LzmaSharp
Ветка:         fix/sec002-multivolume-transaction
HEAD:          47f24f9 «Док: отразить фикс F3 (frozen path identity), итог ревью и CWD-сценарии тестов»
               (код F3 — c789515)
Рабочая копия: ГРЯЗНАЯ — незакоммиченные изменения шагов A6 (RED-тест + расширение fake),
               A7 (production-фикс M7) и их doc-tail. Коммит НЕ создан: владелец решил
               коммитировать A6 вместе с A7 (P3) и только по явной команде.
Production-фикс: внесён (A7). Все тесты зелёные. M7 НЕ закрыт — ждёт APPROVE этого ревью.
```

## 2. Состав диффа и команды для его получения

```bash
git log --oneline -3
git status --short
git diff --stat
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs        # A7 — production-фикс M7 (+51/−29)
git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs    # A6 — RED-тест + расширение fake (+138/−6)
git diff docs/plans/CURRENT_WORK_STATE.md docs/TESTS_PLAN.md   # doc-tail A6+A7
```

Фактический состав (проверено тимлидом):

```text
 docs/TESTS_PLAN.md                          |  11 +   (doc-tail A6: контракт fake)
 docs/plans/CURRENT_WORK_STATE.md            |  29 +-   (doc-tail A6+A7: секция M7, числа прогона)
 src/Lzma.Ui/Services/StagedVolumeSet.cs     |  51 +++--  (A7: фикс M7)
 tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs | 144 ++++-   (A6: тест + расширение fake)
 4 files changed, 206 insertions(+), 29 deletions(-)
Новых файлов в tracked-области нет (отчёты шагов — внутри gitignored .agent/).
```

## 3. Нормативная база (что считать контрактом)

- **Решения владельца по контракту M7** (обязательны, переопределять нельзя):
  `.agent/reports/M7_DESIGN_REPORT.md` §9.1 —
  `M7-Q1 = а`, `M7-Q2 = б`, `M7-Q3 = а`, `M7-Q4 = а`, `M7-Q5 = а`, `M7-Q6 = б`
  (Q2 и Q6 приняты с отклонением от рекомендации тимлида) + 5 уточнений тимлида.
- `.agent/plans/security-remediation-2026-09-30/review/REVIEWER_M7.md` — 9 критериев ревью M7.
- `.agent/plans/security-remediation-2026-09-30/acceptance/ACCEPTANCE_A.md` §A6, §A7 — чек-листы.
- `.agent/tasks/A6_SPEC_PACK.md`, `.agent/tasks/A7_SPEC_PACK.md` — задания исполнителям
  (allowlist, запреты, DoD, ловушки).
- `.agent/reports/STAGEDVOLUMESET_LINE_MAP_c789515.md` — карта строк + блок
  «Обновление после шага A7» (актуальные номера после фикса).
- `.agent/reports/A6_M7_RED_REPORT.md`, `.agent/reports/A7_FIX_REPORT.md` — отчёты исполнителя.
- `docs/plans/F3_PATH_IDENTITY_DESIGN.md` — уже внесённый фикс F3 (frozen `_operationalPaths`),
  который M7 обязан использовать, а не ломать.

Актуальные line-ссылки после A7 (проверены тимлидом, файл — 594 строки):

```text
PathComparer :42   _manifest :55   _operationalPaths :66   Manifest :110   SetVolumes :123
GetFullPath :162   _manifest.AddRange :189   _operationalPaths.AddRange :190   Commit :221
precheck Exists :248   StagedVolumeConflictException :264   var backups :269
BackupFinalVolumes(backups) :272   backup catch (фильтр) :274   var restoreErrors = RestoreBackups :283
staged-cleanup цикл :286   условие AggregateException :291   throw; (rethrow primary) :298
_state = State.Committed :334   finally :351   RollbackPublish :369   TryDelete :404
BackupFinalVolumes (def) :428   RestoreBackups (def) :452   Dispose :491   victims :509
ProbeStagedVolumes :540   BuildStagedBasePath :562
```

## 4. Проверить обязательно

По production-фиксу (A7):

1. **Best-effort restore**: `RestoreBackups` (`:452`) выполняет ровно одну попытку
   `Move(backup → final)` для каждого зарегистрированного backup; per-item
   `catch … when (IsControlledFailure(ex))` собирает ошибку и цикл продолжается
   (M7-И1, критерий 1 `REVIEWER_M7.md`).
2. **M7-Q2 = б**: `RestoreBackups` **возвращает** `List<Exception>`; широкий
   `catch (Exception ex)` в backup-catch удалён; метод private ⇒ публичный/internal API не изменён.
3. **M7-Q1 = а**: итоговое исключение — `AggregateException` с сообщением дословно
   «Ошибка backup-фазы с последующим сбоем отката резервных копий.»;
   `InnerExceptions = [backupFailure, restoreErr_1…N, cleanupErr_1…M]`; без дедупликации
   и без вложенности; при `N = M = 0` → `throw;` (rethrow primary, `:298`).
4. **M7-Q3 = а**: non-controlled исключение (не `IOException`/`UnauthorizedAccessException`)
   пробрасывается как есть и НЕ агрегируется; фильтр backup-фазы `:274` не изменён
   (граница M6.4B).
5. **M7-Q6 = б**: staged-cleanup выполняется в backup-фазе ПОСЛЕ restore, best-effort,
   через существующий `TryDelete(path, errors)`, и **по frozen-путям `_operationalPaths`**
   (`:286`), а не по исходным строкам `_manifest` — это требование уже внесённого фикса F3.
   Ошибки cleanup попадают в агрегат ПОСЛЕ restore-ошибок.
6. **M7-Q5 = а**: уцелевшие `.bak` не удаляются — ни в restore, ни в cleanup;
   cleanup удаляет только staged-файлы.
7. **Не затронуты**: `RollbackPublish` (`:369`), `TryDelete` (`:404`), `IsControlledFailure`,
   commit point (`:334`), `finally` (`:351`), `ProbeStagedVolumes`, `BuildStagedBasePath`,
   `PathComparer` (`:42`), observable `Manifest` (`:110`) и `_manifest`/`AddRange` (`:55`/`:189`),
   destination-сторона (`finalPath`, `firstAdditional`), lifecycle/one-shot, API.
8. **Минимальность диффа**: нет попутного рефакторинга, чистки предупреждений, правок
   форматирования незатронутых строк; новых типов исключений, symlink/reparse/TOCTOU-митигаций,
   бюджетов ресурсов не добавлено; новых широких `catch (Exception)` нет.
9. **Retry запрещён**: после выхода из `Commit` состояние `Failed`, повторный `Commit` →
   `InvalidOperationException` до любых файловых операций (критерий 5 `REVIEWER_M7.md`).

По тесту (A6):

10. Тест `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups` проверяет наблюдаемые
    инварианты: байты (`final001 == old-001`), состав ФС (`final002` отсутствует, уцелевший
    `.bak` существует с `old-002`, `final003 == old-003`), отсутствие публикации
    (ни один final не содержит `new-`), журнал (`MoveCalls.Count == 5`, `MoveCalls[4] ==
    backupA → final001`), неудаление уцелевшей копии (`backupB` ∉ `DeleteCalls`),
    запрет retry (второй `Commit` → `InvalidOperationException` без роста журналов).
    Тест НЕ assert-only и НЕ self-referential (критерий 8 `REVIEWER_M7.md`).
11. Тест действительно был красным до фикса по целевой причине (факт тимлида:
    «Инвариант 5: MoveCalls.Count должен быть 5 … фактически 4»,journal #0–#3 без #4)
    и не опирался на форму исключения (она одинакова до и после фикса).
12. **M7-Q4 = а (fake)**: расширение аддитивное — множество точек отказа
    `{сквозной 0-based индекс Move → Exception}`; отказ бросается ДО реального `File.Move`;
    `MoveCalls.Add` выполняется ДО проверки отказа; для неотказавших вызовов — настоящий
    `File.Move` (никакой имитации); дубль индекса → `ArgumentException`; старый конструктор
    `(failMoveIndex, failDeleteIndex, moveFailure)` сохранён и эквивалентен одной точке;
    типы `MoveCalls`/`DeleteCalls` не изменены; fake не знает имён фаз.
13. **Существующие тесты не правились**: 8 backup/rollback-тестов и pin-тесты `Manifest`
    не изменены (проверить диффом). Особо: `:122` и `:196` ожидают `Assert.Throws<IOException>` —
    они остаются зелёными, потому что в их сценариях `N = M = 0` ⇒ rethrow primary.

По документации и дисциплине:

14. Doc-tail честный: числа взяты из фактического прогона; закрытие M7/SEC-002 НЕ заявлено;
    запрещённых формулировок нет (атомарность, symlink-safe, «без риска», «любого размера»,
    «SEC-001/SEC-002 закрыт», «mobile supported»); остаток `*.bak` описан как известное поведение.
15. Allowlist соблюдён: изменены только 4 файла из §2; nothing else.
16. Соответствие решениям владельца: ни одно из решений §3 не переопределено исполнителем.

## 5. Evidence тимлида (фактические прогоны после A7)

```text
dotnet build LzmaSharp.sln -c Release                    → 0 ошибок
целевой тест Commit_BackupFailureThenRestoreFailure_…     → PASS (1/1)
StagedVolumeSetTests (фильтр)                            → 24 passed / 0 failed
dotnet test tests/Lzma.Ui.Tests   -c Release --no-build   → 222 passed / 0 failed / 0 skipped
dotnet test tests/Lzma.Core.Tests -c Release --no-build   → 1699 passed / 0 failed / 0 skipped
полная пересборка Lzma.Ui.Tests                          → 67 уникальных предупреждений (baseline:
  CS1570/CS1573/CS1734/CA2014/AVLN5001/xUnit1031), в изменённых файлах 0 новых
git diff --check                                          → пусто (только LF→CRLF warning)
git status --short                                        → 4 M (состав §2), коммитов нет
```

## 6. Как воспроизвести

```bash
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff src/Lzma.Ui/Services/StagedVolumeSet.cs
git diff tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
```

Решение собирается с `UseArtifactsOutput=true` (`Directory.Build.props`) → артефакты в
`artifacts/bin/<Project>/<configuration>/`.

## 7. Известные остаточные ограничения (НЕ являются дефектами этого диффа)

- Нет атомарности набора томов: восстановление нескольких файлов — серия независимых
  `File.Move`; между успешными restore наблюдаем частично восстановленный набор.
- Нет crash/power-loss recovery: журнал `backups` живёт в памяти процесса.
- Нет гарантии полного восстановления при недоступной файловой системе: часть `final`
  останется отсутствующей, их данные — в уцелевших `.bak`.
- Уцелевшая `.bak` остаётся в каталоге назначения (M7-Q5) — намеренно, как последняя копия данных.
- Нет обязательной очистки: staged-файлы и `.bak` могут остаться при отказе cleanup или
  после non-controlled выхода.
- Destination-сторона остаётся CWD-зависимой (F3-Q3); окно «CWD меняется во время записи томов»
  (`LzmaArchiveService.cs:225`–`:247`, `VolumeSpanningWriteStream.cs:129`) — отдельное
  известное ограничение (F3-Q8).
- SEC-001 (транзакционное извлечение) не реализован; SEC-002 остаётся открытым до A10/A11/A12.

## 8. Формат ответа ревьюера

```text
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REJECT
Находки: BLOCKING / MAJOR / MINOR / NIT — по каждой: файл:строка, суть, доказательство
EVIDENCE: фактически выполненные команды и ключевые строки вывода
Соответствие решениям владельца M7-Q1…Q6: по каждому пункту — соблюдено / нарушено
Готовность к коммиту: да / нет (что исправить до коммита)
```

Блокирующими считаются: restore не для всех backup; потеря или перестановка primary;
агрегация non-controlled исключений; изменение фильтра `:274`; удаление уцелевшей `.bak`;
cleanup по исходным строкам `_manifest` вместо frozen `_operationalPaths`; cleanup до restore;
изменение `Manifest`/`PathComparer`/commit point/`finally`/API; assert-only или
self-referential тест; имитация `File.Move` во fake; поломка обратной совместимости fake;
прав существующих тестов без обоснования намеренным изменением контракта; выход за allowlist;
заявленное закрытие M7/SEC-002 в документации без основания.
