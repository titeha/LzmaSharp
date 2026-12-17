# SPEC-PACK A5 — M7 design: recovery-контракт двойного отказа (read-only)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **сеньор соседнего отдела**
> (`deepseek/deepseek-v4-pro`). Шаг design-only: код и тесты не меняются.
> Все `file:line` ниже проверены тимлидом grep/sed на HEAD `47f24f9` (2026-10-13).
> При любом расхождении факт важнее spec-pack: остановиться и вернуть `BLOCKED`.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      47f24f9 «Док: отразить фикс F3 …» (код F3 — c789515)
Worktree:  CLEAN. Шаг read-only ⇒ после шага `git status --short` обязан остаться пустым.
Карта строк StagedVolumeSet.cs: .agent/reports/STAGEDVOLUMESET_LINE_MAP_c789515.md
```

## 2. Цель шага

Спроектировать recovery-контракт M7 для `StagedVolumeSet.RestoreBackups`: при отказе
восстановления одного backup остальные независимые backup обязаны получить попытку
восстановления, ошибки агрегируются, primary-исключение backup-фазы сохраняется первым,
единственная уцелевшая резервная копия не уничтожается, retry после attempted commit запрещён.

Это **design**: результат — письменный контракт и план проверки, а не код.

## 3. Deliverable

Единственный файл для записи: `.agent/reports/M7_DESIGN_REPORT.md`.
Писать **инкрементально**, раздел «СТАТУС» — первым (в этой сессии два шага погибли по
таймауту, отложив запись на конец).

Обязательные разделы (по `tasks/A5_M7_design.md` + расширение тимлида):

```text
0. СТАТУС (PENDING → DONE/BLOCKED) и краткая выжимка решения (10–15 строк)
1. Текущий control flow и дефект (file:line)
2. Инвариант M7: что достижимо и что принципиально недостижимо
3. Форма исключения и порядок primary/secondary
4. Требуемое расширение тестового fake (две точки отказа) — контракт, не код
5. Минимальный RED-тест (описание, не код) + почему он не может быть ложно-зелёным
6. Матрица сценариев M7 (backup-fail + restore-fail; delete-fail; staged-cleanup-fail;
   non-controlled; несколько backup; единственный backup)
7. Ответы на 7 обязательных вопросов (§5)
8. Границы честности и чего дизайн НЕ обещает
9. Влияние на существующие тесты (какие могут потребовать обновления и почему)
10. Открытые вопросы для владельца
```

## 4. Факты кода (проверены на HEAD `47f24f9`)

`src/Lzma.Ui/Services/StagedVolumeSet.cs` (585 строк):

```text
:42   PathComparer (OS-aware) — не трогать
:55   _manifest (исходные строки, observable Manifest :110)
:66   _operationalPaths (frozen, добавлено фиксом F3)
:221  Commit()
:248  precheck Exists по _operationalPaths → FileNotFoundException
:264  StagedVolumeConflictException(firstAdditional) — M5.2 conflict policy
:269  var backups = new List<(string FinalPath, string BackupPath)>();
:272  BackupFinalVolumes(backups);
:274  catch (Exception backupFailure) when (IsControlledFailure(backupFailure))
:283  Exception? restoreFailure = null;
:284  try { RestoreBackups(backups); } catch (Exception ex) { restoreFailure = ex; }   ← БЕЗ per-item
:293  if (restoreFailure is not null) throw new AggregateException(
          "Ошибка backup-фазы с последующим сбоем отката резервных копий.",
          backupFailure, restoreFailure);
:301  throw;   (primary, если откат прошёл)
:337  _state = State.Committed;   — M4B commit point
:372  RollbackPublish(published, backups, errors)   ← ОБРАЗЕЦ best-effort + агрегация:
        1) TryDelete(published[i]) в обратном порядке
        2) restore всех backup в обратном порядке, catch (Exception ex) when
           (IsControlledFailure(ex)) → errors.Add(ex)  — цикл НЕ прерывается
        3) best-effort cleanup staged: foreach (_operationalPaths) TryDelete(staged, errors)
:431  BackupFinalVolumes(...) — регистрирует backup в списке сразу после каждого Move
:452  RestoreBackups(...) — ЦЕЛЬ ШАГА:
        for (int i = backups.Count - 1; i >= 0; i--)
        {
          (string finalPath, string backupPath) = backups[i];
          _fileOperations.Move(backupPath, finalPath, overwrite: false);   ← без try/catch
        }
:482  Dispose()  :500 victims = new List<string>(_operationalPaths)
:531  ProbeStagedVolumes()   :553 BuildStagedBasePath()
IsControlledFailure(Exception ex) => ex is IOException or UnauthorizedAccessException;
```

Ключевая асимметрия (суть M7): `RollbackPublish` (`:372`) собирает ошибки по элементам и
продолжает, а `RestoreBackups` (`:452`) — fail-fast: первая ошибка `Move` прерывает цикл, и
остальные независимые backup не восстанавливаются. При этом `RestoreBackups` вызывается из
controlled backup-catch (`:274`), где уже есть обёртка `try/catch` (`:284`) и агрегация
`AggregateException` (`:293`).

Граница M6.4B (не ломать): non-controlled исключение backup-фазы **не** попадает в controlled
rollback — оно пробрасывается как есть, а `finally` фиксирует `Failed` (запрет повторного
`Commit`). Подтверждено тестом `Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry`.

## 5. Семь обязательных вопросов (ответить письменно по каждому)

1. Каков точный инвариант при double fault (отказ backup-фазы + отказ restore)?
2. Как выполнить best-effort restore **всех** уже созданных backup без потери primary-исключения?
3. Как агрегировать несколько restore-ошибок: тип (`AggregateException` vs иное), порядок
   (primary первым), дедупликация, вложенность, сообщение.
4. Что делать с единственной уцелевшей резервной копией, если restore не удался
   (уничтожать / оставлять для диагностики / как сообщить о ней пользователю)?
5. Как запретить retry после attempted commit, не ломая M6 (State machine, `finally`, one-shot)?
6. Какую форму исключения возвращать наружу при: одном restore-отказе; нескольких; отказе
   cleanup staged; отказе delete?
7. Что происходит со staged-файлами после частичного recovery (кто и когда их чистит;
   что делать при отказе cleanup)?

Дополнительно (требование тимлида):
8. Изменять ли сигнатуру `RestoreBackups` (например, принимать `List<Exception> errors` по образцу
   `RollbackPublish`) или оставить сигнатуру и агрегировать внутри? Обосновать выбором
   минимального диффа и согласованности с существующим образцом.
9. Нужен ли per-item `when (IsControlledFailure(ex))` в restore-цикле (симметрия с
   `RollbackPublish`) и что делать с non-controlled restore-отказом (проброс? агрегация?).
   Ответ обязан сохранять границу M6.4B.

## 6. Факты о тестовом harness (проверены)

`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (после шага A2 нумерация +1 относительно
HEAD `042ffeb`):

```text
:22   Commit_MoveFailureAfterFirstPublishedVolume_RestoresOriginalSet
:122  Commit_BackupFailureOnFirstMove_PreservesOriginalSet
:196  Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet
:279  Commit_MoveFailureBeforeFirstPublishedVolume_RestoresOriginalSet
:370  Commit_MoveFailureOnLastPublish_RestoresOriginalSet
:467  Commit_Success_DeletesAllOperationBackups
:557  Commit_BackupCleanupDeleteFailure_DoesNotRollbackPublishedSet
:1267 Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry
pin-тесты контракта Manifest: :1388, :1482, :1489, :1505–:1518, :1560, :1570
```

`StagedFileOperationsFake` (вложенный класс в том же файле):

```text
поля:      _failMoveIndex, _failDeleteIndex, _moveFailure
конструктор: (int failMoveIndex = -1, int failDeleteIndex = -1, Exception? moveFailure = null)
журналы:   MoveCalls: List<(string Source, string Destination)>, DeleteCalls: List<string>
Exists:    делегирует File.Exists (реальная ФС)
Move:      journal → если номер вызова == _failMoveIndex, бросает _moveFailure ?? IOException;
           иначе реальный File.Move(source, dest, overwrite)
Delete:    journal → отказ на _failDeleteIndex; иначе реальный File.Delete
```

**Ограничение fake (TST-003):** одна точка отказа `Move` (один `_failMoveIndex`, сквозная
нумерация вызовов с 0). Для double-fault (отказ backup-Move **и** отказ restore-Move) нужно
расширение до двух независимых точек отказа. Design обязан задать контракт расширения
(не код): как задаются две точки, сохраняется ли сквозная нумерация, как отличить backup-Move
от restore-Move и publish-Move, не «подделывает» ли fake реальный `File.Move` для остальных
вызовов (не должен), как журнал позволяет проверить порядок primary/secondary.

## 7. Нормативная база и критерии (читать обязательно)

- `.agent/plans/security-remediation-2026-09-30/tasks/A5_M7_design.md` — исходное задание шага
  (вопросы, deliverable, критерии приёмки).
- `.agent/plans/security-remediation-2026-09-30/review/REVIEWER_M7.md` — 9 критериев будущего
  ревью диффа: проектировать так, чтобы фикс им удовлетворял.
- `.agent/plans/security-remediation-2026-09-30/03_TEST_QUALITY.md` — правила качества тестов
  (запрет assert-only, self-referential, ложно-зелёных; требование наблюдаемого инварианта).
- `docs/plans/CURRENT_WORK_STATE.md` — текущий статус и остаточные ограничения.
- `docs/plans/F3_PATH_IDENTITY_DESIGN.md` — что уже сделано для F3 и какие границы остались.

## 8. Запреты (нарушение = REJECT шага)

- менять любой production-код, тесты, csproj, sln, docs/**, план-файлы; единственный файл для
  записи — `.agent/reports/M7_DESIGN_REPORT.md`;
- создавать коммиты, менять git-состояние (add/reset/checkout/stash/branch);
- запускать `dotnet build` / `dotnet test` (шаг design-only; факты кода читать grep/чтением);
- обещать crash/power-loss recovery, «complete recovery при любой недоступной ФС»,
  атомарность, сохранение существующего архива как гарантию, обязательную очистку;
- предлагать широкий `catch (Exception)` в backup-фазе (сломает границу M6.4B);
- расширять scope: destination-сторона (freeze путей), SEC-001 (транзакционное извлечение),
  SEC-003 (symlink/TOCTOU), бюджеты ресурсов — другие фазы;
- менять публичный/internal API, сигнатуру `Commit`/`Dispose`/`Manifest`, lifecycle-машину;
- выдавать непроверенные `file:line` (каждая ссылка — результат grep/чтения).

## 9. Критерии приёмки (DoD)

- [ ] Отчёт покрывает все 10 разделов §3 и все 9 вопросов §5.
- [ ] Инвариант M7 сформулирован проверяемо (что именно гарантирует restore, что — нет).
- [ ] Форма исключения и порядок primary/secondary заданы однозначно (тип, сообщение,
      порядок inner exceptions, поведение при одном и при нескольких отказах).
- [ ] Явно: единственная уцелевшая backup-копия не уничтожается и остаётся диагностируемой.
- [ ] Явно: non-controlled backup exception не попадает в controlled rollback (M6.4B сохранена).
- [ ] Явно: retry после attempted commit запрещён (State/`finally`/one-shot не сломаны).
- [ ] Контракт расширения fake задан без кода и не допускает «подделки» реального `File.Move`.
- [ ] RED-тест описан так, что он красный до фикса и зелёный после, не assert-only и не
      self-referential; указано, какие наблюдаемые инварианты проверяются (байты, журнал
      MoveCalls, порядок primary/secondary, состав каталога).
- [ ] Матрица сценариев покрывает: backup-fail + restore-fail (1 и несколько), delete-fail,
      staged-cleanup-fail, non-controlled, единственный backup.
- [ ] Влияние на 8 существующих backup/rollback-тестов оценено поимённо.
- [ ] `git status --short` пуст после шага (кроме нового отчёта внутри gitignored `.agent/`).

## 10. Финальный ответ (текстом, на русском)

```text
1. STATUS: DONE | BLOCKED
2. TASK: A5 — M7 design (recovery-контракт двойного отказа)
3. CHANGED FILES: (только .agent/reports/M7_DESIGN_REPORT.md)
4. VERIFICATION: (вывод git status --short, git branch --show-current, git log --oneline -1;
   фактически выполненные команды)
5. SELF REVIEW: (что проверено по §9; какие утверждения опираются на file:line; что осталось неясным)
6. DOC SYNC: не выполняется (design-шаг; checkpoint и doc-tail делает тимлид после верификации)
7. NEXT ACTION: (ожидание решения владельца по контракту M7 и ревью дизайна; A6/A7 не начинать)
8. Выжимка решения: инвариант, форма исключения, расширение fake, RED-тест — 15–25 строк
```

## 11. Errata (внесена тимлидом 2026-10-13 по итогам верификации отчёта A5)

Исполнитель A5 (`deepseek-v4-pro`) при сверке фактов нашёл неточность в §4 этого spec-pack;
тимлид перепроверил её grep/sed на HEAD `47f24f9` — расхождение подтвердилось:

```text
было в spec-pack          факт на HEAD 47f24f9
:293–:300 AggregateException   :293 if (restoreFailure is not null) { :295 throw new AggregateException(
                               :296 сообщение; :297–:298 backupFailure, restoreFailure); :299 }
:302 throw;                    :301 throw;
:284 try { RestoreBackups… }   :284 try { :286 RestoreBackups(backups); :288 catch (Exception ex)
                               :290 restoreFailure = ex; :291 }   ← широкий catch, БЕЗ per-item
```

Дополнительно уточнено исполнителем и подтверждено тимлидом:
- диапазон reject-retry (`_state != State.Ready` → `InvalidOperationException`) — `:231`–`:236`;
- `finally`, фиксирующий `Failed` (M6.1B) — `:354`–`:363`;
- регистрация backup сразу после успешного Move (`backups.Add((finalPath, backupPath))`) — `:443`;
- второй образец `AggregateException` (publish-rollback) — `:330`;
- fake `StagedFileOperationsFake` — `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1799`–`:1851`
  (поля `:1801`–`:1805`, конструктор `:1807`–`:1815`, журналы `:1817`/`:1819`, `Exists` `:1821`,
  `Move` `:1823`–`:1836` с журналированием до отказа, `Delete` `:1838`–`:1851`).

Правило подтверждено практикой: ссылки в spec-pack тоже требуют grep-проверки, а расхождение
«факт важнее документа» — корректное поведение исполнителя, а не нарушение задания.
Источник истины по строкам `StagedVolumeSet.cs`:
`.agent/reports/STAGEDVOLUMESET_LINE_MAP_c789515.md` (перепроверять перед каждым шагом).
