# M7 — recovery-контракт двойного отказа `StagedVolumeSet.RestoreBackups` (design)

> Шаг A5 (read-only). Роль: сеньор (design security-поведения). HEAD проверки:
> `47f24f9` «Док: отразить фикс F3 …» (код — `c789515`). Ветка
> `fix/sec002-multivolume-transaction`. Код и тесты не меняются.

## 0. СТАТУС

**DONE** — все 10 разделов записаны, 9 вопросов (§5) отвечены. Read-only: код/тесты/документация не изменены.

Выжимка решения:

- Дефект: `RestoreBackups` (`src/Lzma.Ui/Services/StagedVolumeSet.cs:452–459`) fail-fast —
  первая ошибка `Move` прерывает цикл, остальные независимые backup не получают попытку
  восстановления. Образец уже есть в `RollbackPublish` (`:372`): per-item
  `try/catch ... when (IsControlledFailure(ex))` + `errors.Add(ex)`, цикл не прерывается.
- Инвариант M7: каждый успешно созданный backup получает ровно одну попытку восстановления;
  ошибки restore собираются без проброса; primary-исключение backup-фазы сохраняется первым;
  единственная уцелевшая копия не уничтожается; retry после attempted commit запрещён
  (M6 `finally` → `Failed`, повторный `Commit` отклоняется до файловых операций).
- Форма исключения: `AggregateException("Ошибка backup-фазы с последующим сбоем отката
  резервных копий.", backupFailure, restore1, restore2, …)` — primary первым, secondary в
  порядке обратного цикла restore (как в `RollbackPublish`).
- Сигнатура `RestoreBackups` меняется на `(backups, List<Exception> errors)` — зеркалит
  `RollbackPublish`, устраняет широкий `catch (Exception ex)` (`:288`) и исключает вложенные
  `AggregateException`.
- Non-controlled restore-отказ пробрасывается как есть (per-item `when IsControlledFailure`),
  сохраняя границу M6.4B для restore-фазы.
- Fake расширяется аддитивно: несколько точек отказа `Move` по глобальному 0-based индексу,
  обратная совместимость конструктора, делегирование реальному `File.Move` для остальных
  вызовов, журналирование до отказа и до реального переноса.
- RED-тест: 3 существующих final, отказ backup-Move #2 и restore-Move #3 → до фикса `final001`
  не восстановлен (нет restore-попытки backupA), после фикса восстановлен байт-в-байт.

---

## 1. Текущий control flow и дефект (file:line)

Все ссылки ниже сверены grep/чтением на HEAD `47f24f9` (файл 585 строк).

### 1.1 `Commit()` — backup-фаза и controlled rollback

```text
:221  public void Commit()
:239  _state = State.Committing;                    (lifecycle: one-shot)
:248  foreach (string stagedPath in _operationalPaths)   (M6.3B precheck Exists)
:252  throw new FileNotFoundException(...)               (до первой мутации)
:261  string firstAdditional = ...VolumePath(...)        (M5.2 conflict probe)
:262  if (_fileOperations.Exists(firstAdditional))
:264  throw new StagedVolumeConflictException(firstAdditional);
:269  var backups = new List<(string FinalPath, string BackupPath)>();
:272  BackupFinalVolumes(backups);
:274  catch (Exception backupFailure) when (IsControlledFailure(backupFailure))
:283    Exception? restoreFailure = null;
:284    try
:286      RestoreBackups(backups);
:288    catch (Exception ex)                          ← БЕЗ фильтра; ловит и non-controlled
:290      restoreFailure = ex;
:293    if (restoreFailure is not null)
:295      throw new AggregateException(
:296        "Ошибка backup-фазы с последующим сбоем отката резервных копий.",
:297        backupFailure,
:298        restoreFailure);
:301    throw;                                        ← primary (rethrow backupFailure)
```

Примечание по нумерации (расхождение с spec-pack §4, факт важнее): `throw;` (rethrow primary)
находится на `:301`, а не на `:302`; блок `AggregateException` — фактически `:293`–`:299`
(`:300` пустая), а не `:293`–`:300`. Существенные факты (дефект, fail-fast, состав catch) не
затронуты.

### 1.2 Публикация и её rollback (для сравнения)

```text
:313  _fileOperations.Move(_operationalPaths[i], finalPath, overwrite: false);  (publish)
:317  catch (Exception publishFailure) when (IsControlledFailure(publishFailure))
:323  RollbackPublish(published, backups, rollbackErrors);
:330  throw new AggregateException(..., [publishFailure, .. rollbackErrors]);
:337  _state = State.Committed;                     (M4B commit point, до backup cleanup)
:342  foreach (...) _fileOperations.Delete(backupPath);   (best-effort cleanup)
:348  catch (Exception ex) when (IsControlledFailure(ex)) { /* swallowed */ }
:354  finally
:361    _state = State.Failed;                       (любой нештатный выход запрещает retry)
```

### 1.3 `RollbackPublish` — существующий образец best-effort + агрегация

```text
:372  private void RollbackPublish(published, backups, errors)
:378    for (published.Count - 1 → 0) TryDelete(published[i], errors);   (1)
:384    for (backups.Count - 1 → 0)                                    (2) restore всех backup
:389      _fileOperations.Move(backupPath, finalPath, overwrite: false);
:391      catch (Exception ex) when (IsControlledFailure(ex))
:393        errors.Add(ex);                              ← цикл НЕ прерывается
:398    foreach (string staged in _operationalPaths) TryDelete(staged, errors);   (3)
```

### 1.4 `RestoreBackups` — цель шага (дефект M7)

```text
:452  private void RestoreBackups(List<(string FinalPath, string BackupPath)> backups)
:454    for (int i = backups.Count - 1; i >= 0; i--)
:456      (string finalPath, string backupPath) = backups[i];
:457      _fileOperations.Move(backupPath, finalPath, overwrite: false);   ← без try/catch
```

Дефект: при отказе `Move` на `:457` исключение покидает цикл немедленно. Остальные элементы
`backups` (независимые backup, созданные до сбоя backup-фазы) не получают попытку
восстановления. Асимметрия с `RollbackPublish` (`:384`–`:395`) очевидна: один и тот же
смысл «восстановить все созданные backup» реализован по-разному.

### 1.5 Вспомогательные факты

```text
:407  private void TryDelete(string path, List<Exception> errors)   (collect, no throw)
:413  catch (Exception ex) when (IsControlledFailure(ex)) → :415 errors.Add(ex)
:423  private static bool IsControlledFailure(Exception ex)
:424    => ex is IOException or UnauthorizedAccessException;
:431  private void BackupFinalVolumes(backups)
:442    _fileOperations.Move(finalPath, backupPath, overwrite: false);
:443    backups.Add((finalPath, backupPath));          ← регистрация сразу после Move
:482  public void Dispose()
:500  var victims = new List<string>(_operationalPaths);   ← только staged, НЕ .bak
:501  foreach (string path in ProbeStagedVolumes()) ...
:509  foreach (string path in victims) _fileOperations.Delete(path);
:515/519  catch (IOException)/(UnauthorizedAccessException) → swallowed
```

Ключевое для §4/§7: `Dispose` удаляет только staged-пути (`_operationalPaths` + пробу
`ProbeStagedVolumes`), но НЕ удаляет `*.bak` backup-файлы. Следовательно, уцелевшая backup-копия
после неудачного restore переживает и `Dispose`.

---

## 2. Инвариант M7: что достижимо и что принципиально недостижимо

### 2.1 Достижимо (проверяемый контракт)

**M7-И1 (попытка для каждого backup).** Для каждого элемента, зарегистрированного в `backups`
(`:443`, т.е. для каждого backup, чей `Move` уже успешно завершился), `RestoreBackups` выполняет
ровно один вызов `_fileOperations.Move(backupPath, finalPath, overwrite: false)`. Отказ одного
`Move` не отменяет попытки для остальных элементов.

**M7-И2 (primary первым).** Первичное исключение backup-фазы (`backupFailure` из `:274`) остаётся
единственным `InnerException[0]` итогового исключения; ни один restore-отказ его не вытесняет и
не оборачивает.

**M7-И3 (агрегация без потери).** Каждый контролируемый restore-отказ (`IOException` /
`UnauthorizedAccessException`) попадает в итоговое исключение как отдельный inner-элемент; ни одна
ошибка restore не глотается молча и не заменяется другой.

**M7-И4 (уцелевшая копия не уничтожается).** Если restore конкретного backup завершился
контролируемым отказом, файл по его backup-пути (`{final}.{Guid:N}.bak`) НЕ удаляется: ни в цикле
restore, ни в `Dispose` (см. §1.5), ни в post-commit cleanup (не достигается — commit point не
пройден). Копия остаётся на диске для ручной диагностики/восстановления.

**M7-И5 (retry запрещён).** После любого выхода из `Commit`, включая итоговый
`AggregateException`, `finally` (`:354`–`:363`) фиксирует `_state = State.Failed`, и повторный
`Commit` отклоняется `InvalidOperationException` до любых файловых операций (`:231`–`:236`).

**M7-И6 (граница M6.4B).** Non-controlled исключение backup-фазы (`:274`, фильтр `when
IsControlledFailure` НЕ меняется) по-прежнему не входит в controlled rollback и пробрасывается как
есть. Аналогично non-controlled restore-отказ пробрасывается как есть и НЕ заворачивается в
`AggregateException` (см. §7 Q9).

### 2.2 Принципиально недостижимо (честные границы)

- **Нет гарантии полного восстановления набора.** Если ФС недоступна для части restore-операций,
  часть `final` останется отсутствующей (их данные — в уцелевших `.bak`).
- **Нет crash/power-loss recovery.** Контракт действует только в пределах процесса и только для
  контролируемых отказов ФС. После краха процесса журнал `backups` в памяти теряется, и
  автоматическое восстановление `.bak` не гарантируется.
- **Нет атомарности набора томов.** Восстановление нескольких файлов не является атомарной
  операцией ОС; между двумя успешными restore может наблюдаться частично восстановленный набор.
- **Нет обязательной очистки.** Staged-файлы и уцелевшие `.bak` могут остаться на диске при отказе
  cleanup или после non-controlled выхода.
- **Нет структурированного публичного пути к уцелевшей копии.** Диагностика — по оставшемуся на
  диске `*.bak` в каталоге назначения; публичный API и форма исключения не меняются (см. §8).

---

## 3. Форма исключения и порядок primary/secondary

### 3.1 Тип

`System.AggregateException`. Иное не требуется: в проекте уже есть два использования
(`:295`, `:330`), и `.NET` даёт упорядоченный `InnerExceptions` + `InnerException` = первый
элемент. Отдельный кастомный тип не вводится (запрет на изменение public/internal API, принцип
минимального диффа).

### 3.2 Сообщение

Сохраняется дословно существующее: `"Ошибка backup-фазы с последующим сбоем отката резервных копий."`
(`:296`). Ни один текущий тест не ассертит текст, поэтому сохранение — минимальный дифф и отсутствие
ложных зависимостей от строки.

### 3.3 Порядок inner exceptions

```text
AggregateException.InnerExceptions == [ backupFailure, restoreErr_1, restoreErr_2, ... ]
AggregateException.InnerException == backupFailure   (первый элемент)
```

- `backupFailure` — всегда первый (`InnerExceptions[0]`).
- `restoreErr_*` — в порядке возникновения в обратном цикле restore (`backups.Count-1 → 0`),
  то есть: первый добавленный restore-отказ относится к backup с наибольшим индексом, последний —
  к наименьшему. Это дословно повторяет порядок `RollbackPublish` (`:384`–`:395`).
- Дедупликация НЕ выполняется: один отказ = один inner-элемент (как в `RollbackPublish`).
- Вложенность запрещена: inner-элементами являются исходные `IOException`/
  `UnauthorizedAccessException` из `Move`, а не вложенные `AggregateException`.

### 3.4 Поведение по числу restore-отказов

- **0 restore-отказов** → `throw;` (rethrow `backupFailure` как есть, `:301`). Поведение
  существующих тестов `Commit_BackupFailureOnFirstMove_…` и `Commit_BackupFailureAfterFirstBackup_…`
  сохраняется.
- **1 restore-отказ** → `AggregateException(msg, backupFailure, restoreErr)` — ровно 2 inner.
- **несколько restore-отказов** → `AggregateException(msg, backupFailure, restoreErr_1, …)` —
  `1 + N` inner.

Конструкция в коде зеркалит `:330`:

```text
if (restoreErrors.Count == 0) throw;                       // rethrow primary
throw new AggregateException(msg, [backupFailure, .. restoreErrors]);
```

### 3.5 Что НЕ меняется в форме для delete/staged-cleanup

Отказ `Delete` опубликованного final и отказ staged-cleanup относятся к публикационному rollback
(`RollbackPublish`, `:372`), а не к M7. Их форма уже задана `:330`
(`[publishFailure, .. rollbackErrors]`) и M7 не изменяет. В backup-фазе M7 `Delete` не используется
вообще; staged-очистка в backup-фазе не выполняется (см. §7 Q7).

---

## 4. Требуемое расширение тестового fake (две точки отказа) — контракт, не код

Текущий fake: `StagedFileOperationsFake` (`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:1799`).
Поля `_failMoveIndex` (`:1801`), `_failDeleteIndex` (`:1802`), `_moveFailure` (`:1803`); счётчики
`_moveCallCount`/`_deleteCallCount` (`:1804`–`:1805`); конструктор `(failMoveIndex=-1,
failDeleteIndex=-1, moveFailure=null)` (`:1807`–`:1815`); журналы `MoveCalls`/`DeleteCalls`
(`:1817`, `:1819`); `Exists` делегирует `File.Exists` (`:1821`); `Move` журналирует → при
`current == _failMoveIndex` бросает `_moveFailure ?? IOException` → иначе реальный
`File.Move(source, dest, overwrite)` (`:1823`–`:1836`); `Delete` аналогично (`:1838`–`:1851`).

Ограничение TST-003: одна точка отказа `Move`. Для double-fault нужны две независимые точки.
Контракт расширения (без кода):

1. **Множество точек отказа `Move`.** Вместо одного `_failMoveIndex` fake принимает коллекцию
   спецификаций `{ глобальный 0-based индекс вызова Move → Exception }`. Индексы — сквозная
   нумерация ВСЕХ вызовов `Move` от 0 (как сейчас, `:1827`–`:1828`), независимо от фазы
   (backup/publish/restore).
2. **Исключение на точку.** Каждая точка имеет собственное исключение; если не задано —
   `IOException` с сообщением, содержащим индекс (`Injected failure on Move #{i}.`). Это позволяет
   одной точке задать `IOException` (controlled), другой — `InvalidOperationException`
   (non-controlled) для Q9/матрицы.
3. **Различение фаз без «фазовых» флагов.** Fake НЕ должен знать имена фаз. Backup/publish/restore
   различаются детерминированным порядком вызовов, который тест вычисляет и дополнительно
   подтверждает через журнал `MoveCalls`: backup идёт первыми (`#0..#K-1`), publish —
   (`#K..#K+M-1`), restore — в обратном порядке после них. Точки отказа задаются индексами,
   вычисленными из этой последовательности.
4. **Без «подделки» реального `File.Move`.** Для любого вызова, чей индекс НЕ входит в множество
   отказов, fake обязан выполнить реальный `File.Move(sourcePath, destinationPath, overwrite)`
   (`:1835`). Никакой имитации переноса не вводится.
5. **Журналирование до отказа.** `MoveCalls.Add(...)` выполняется ДО проверки отказа и ДО
   реального `File.Move` (`:1825`, `:1835`). Отказавший вызов тоже попадает в журнал — это даёт
   наблюдаемое доказательство того, что restore-попытка для других backup состоялась, а также
   порядок primary/secondary по индексам.
6. **Семантика «отказ до реального переноса».** Точка отказа бросает до вызова реального
   `File.Move`, то есть файл НЕ переносится. Эта семантика уже есть (`:1830`–`:1835`) и сохраняется
   для всех точек.
7. **Обратная совместимость.** Существующий конструктор `(failMoveIndex, failDeleteIndex,
   moveFailure)` обязан остаться и вести себя идентично (эквивалент коллекции из одной точки
   `{failMoveIndex → moveFailure ?? IOException}`). Существующие call sites не меняются.
8. **Неоднозначность запрещена.** Один и тот же индекс в двух спецификациях — ошибка
   конфигурации fake (`ArgumentException`/`ArgumentOutOfRangeException`), а не «last wins».
   `-1` сохраняет значение «нет отказа».

Вне scope M7 (закрывается отдельным шагом TST-003, если понадобится): журнал и инъекция `Exists`,
а также признак «failure before call vs failure after success». Для double-fault M7 ни то, ни
другое не требуется: `Exists` в сценарии только возвращает `true`/`false` для существующих
final/staged, а точки отказа всегда «до реального переноса».

---

## 5. Минимальный RED-тест (описание, не код)

Имя (рекомендуемое): `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups`.

### 5.1 Сценарий

- Каталог с 3 существующими final (`archive.001/002/003` = `old-001/old-002/old-003`) и 3 staged
  (`archive.staged.001/002/003` = `new-001/new-002/new-003`).
- Fake с двумя точками отказа `Move` (по контракту §4):
  - `Move #2` → `IOException` (отказ backup-фазы: перенос `final003` в `.bak`);
  - `Move #3` → `IOException` (отказ restore: перенос backupB → `final002`).

Детерминированная трасса:

```text
#0  backup final001 → backupA   успех
#1  backup final002 → backupB   успех
#2  backup final003 → backupC   ОТКАЗ (backups зарегистрировано: 2)
#3  restore backupB → final002  ОТКАЗ (collect)
#4  restore backupA → final001  успех (best-effort продолжает после отказа)
```

### 5.2 Наблюдаемые инварианты (не assert-only)

1. `Assert.Throws<AggregateException>(() => set.Commit())`; затем:
   - `ae.InnerExceptions.Count == 2`;
   - `ae.InnerExceptions[0]` — тот же `IOException` от backup-фазы (`Move #2`);
   - `ae.InnerExceptions[1]` — тот же `IOException` от restore (`Move #3`);
   - порядок primary/secondary по `InnerExceptions` и `InnerException`.
2. **Байты**: `File.ReadAllBytes(final001) == old001` (backupA восстановлен — это и есть
   best-effort после отказа restore).
3. **Состав ФС**: `final002` отсутствует (restore не удался); `backupB == MoveCalls[1].Destination`
   существует (уцелевшая копия); `final003 == old003` (не был затронут); staged-файлы не
   опубликованы.
4. **Журнал**: `fake.MoveCalls.Count == 5`, причём `MoveCalls[4] == (backupA → final001)` —
   прямое доказательство того, что restore-попытка для `backupA` состоялась несмотря на отказ
   `Move #3`.
5. **Уцелевшая копия не уничтожена**: `backupB` НЕ входит в `fake.DeleteCalls`.
6. **Retry запрещён**: второй `Commit()` → `InvalidOperationException`, число `MoveCalls`/
   `DeleteCalls` не растёт.

### 5.3 Почему красный до фикса и по нужной причине

Текущий `RestoreBackups` fail-fast: `Move #3` бросает, цикл прерывается, `Move #4` НЕ выполняется.
Итог текущего кода: `AggregateException` с двумя inner (та же форма), но `final001` отсутствует
(backupA не восстановлен), `MoveCalls.Count == 4`.

Тест падает на инвариантах 2 и 4 (байты `final001` и отсутствие `MoveCalls[4]`), а не на
`Assert.Throws` и не на compile/setup. Следовательно, красный — строго про дефект M7
(best-effort restore), а не про форму исключения.

### 5.4 Почему зелёный после фикса и не может быть ложно-зелёным

После фикса цикл собирает отказ `Move #3` в `errors` и продолжает → `Move #4` восстанавливает
backupA → инварианты 2–6 выполняются. Тест не может быть зелёным до фикса: он проверяет байты
реального файла (`old001`) и реальный журнал переноса, а не сообщение исключения и не внутреннее
состояние. Нет self-reference: fixture — реальная ФС и реальный `File.Move` через fake для
неотказавших вызовов.

---

## 6. Матрица сценариев M7

Обозначения: `B` = backup-Move, `R` = restore-Move, `P` = publish-Move, `D` = Delete,
`S` = staged-cleanup. «Controlled» = `IOException`/`UnauthorizedAccessException`.

| # | Сценарий | Фаза/точка отказа | Итоговое исключение | Ключевые наблюдаемые инварианты | Статус по M7 |
|---|---|---|---|---|---|
| 1 | backup-fail + ОДИН restore-fail | B#k отказ, R#j отказ (j — единственный) | `AggregateException` (2 inner: backupFailure, restoreErr) | остальные backup получили попытку restore; уцелевшая копия `.bak` не удалена | фиксируется M7 (RED §5) |
| 2 | backup-fail + НЕСКОЛЬКО restore-fail | B#k отказ, R#j1 и R#j2 отказ | `AggregateException` (1 + N inner) | порядок secondary = порядок обратного цикла; все `.bak` с отказом уцелели | фиксируется M7 |
| 3 | delete-fail опубликованного final | D (в `RollbackPublish` шаг 1) | существующий `AggregateException` `:330` (`[publishFailure, .. rollbackErrors]`) | M7 не меняет; форма уже есть | вне scope M7, не регрессирует |
| 4 | staged-cleanup-fail (publish rollback) | S (в `RollbackPublish` шаг 3) | тот же `:330` | M7 не меняет | вне scope M7, не регрессирует |
| 5 | staged-cleanup-fail (backup-фаза) | нет S в backup-фазе | N/A: backup-фаза не чистит staged | staged остаются до `Dispose` (best-effort) | фиксируется в §7 Q7 (без нового исключения) |
| 6 | non-controlled backup-fail | B#k → `InvalidOperationException` | проброс как есть, БЕЗ rollback и БЕЗ обёртки | `MoveCalls` без restore; `final001` отсутствует; retry запрещён | уже покрыто `:1267`, M7 не меняет фильтр `:274` |
| 7 | non-controlled restore-fail | R#j → `InvalidOperationException` | проброс как есть, БЕЗ `AggregateException` | `finally` → `Failed`, retry запрещён | фиксируется M7 (Q9); закрывает латентный широкий `catch (Exception ex)` `:288` |
| 8 | единственный backup, restore-fail | B#0 успех (1 backup), R (его) отказ | `AggregateException` (2 inner) | уцелевшая копия = единственный `.bak`; не удалена | фиксируется M7 (частный случай №1) |
| 9 | единственный backup, restore-успех | B#0 успех, R успех | `throw;` (rethrow backupFailure) | исходный final восстановлен байт-в-байт | существующее поведение, сохраняется |

Примечание к строкам 3–5: M7 касается только backup-фазы и её отката. Delete/staged-cleanup
публикационного rollback уже реализованы и агрегируются `:330`; их форма M7 не изменяет.

---

## 7. Ответы на обязательные вопросы (§5)

### Q1. Точный инвариант при double fault (отказ backup-фазы + отказ restore)

См. §2.1 M7-И1…M7-И6. Сжато: каждый зарегистрированный backup получает ровно одну попытку
restore; отказ одного restore не отменяет попытки остальных; `backupFailure` остаётся первым;
уцелевшая `.bak` не уничтожается; retry запрещён; non-controlled отказы не заворачиваются.

### Q2. Best-effort restore всех backup без потери primary

Цикл `RestoreBackups` оборачивает каждый `Move` в
`try { Move } catch (Exception ex) when (IsControlledFailure(ex)) { errors.Add(ex); }` (как
`:389`–`:393` в `RollbackPublish`) и продолжает итерацию. `backupFailure` не затрагивается циклом:
он хранится вне `errors` и подставляется первым при построении итогового исключения (§3.3).

### Q3. Агрегация нескольких restore-ошибок: тип, порядок, дедупликация, вложенность, сообщение

Тип `AggregateException`. Порядок `[backupFailure, restoreErr_1, …, restoreErr_N]`, где
`restoreErr_*` — в порядке обратного цикла restore (убывание индекса backup). Дедупликации нет
(один отказ = один inner). Вложенности нет (inner — исходные `IOException`/
`UnauthorizedAccessException`, не `AggregateException`). Сообщение — существующее `:296` дословно.

### Q4. Единственная уцелевшая резервная копия при неудачном restore

Не уничтожать. Копия остаётся по уникальному backup-пути `{final}.{Guid:N}.bak` в каталоге
назначения. Её не трогают ни цикл restore (нет `Delete`), ни `Dispose` (`:500`–`:509` удаляют
только staged), ни post-commit cleanup (commit point не достигнут). Диагностика: файл остаётся на
диске и обнаруживается по маске `*.bak`; в тесте — по `MoveCalls[i].Destination`. Публичное
исключение НЕ получает структурированного свойства с путём (запрет на изменение API); сообщение
`IOException` от `File.Move` может упоминать путь, но это не контракт, а best-effort ОС/.NET.

### Q5. Запрет retry после attempted commit без поломки M6

Ничего нового не требуется. `Commit` уже one-shot: `_state = State.Committing` (`:239`) до любых
файловых операций, а `finally` (`:354`–`:363`) переводит `Committing → Failed` при любом
нештатном выходе, включая итоговый `AggregateException`. Повторный `Commit` отклоняется
`InvalidOperationException` на `:231`–`:236` до файловых операций. M7 лишь добавляет новый путь
выхода (AggregateException), который проходит через тот же `finally`; state-machine, `finally` и
one-shot не меняются.

### Q6. Форма исключения наружу по каждому случаю

- один restore-отказ → `AggregateException(msg, backupFailure, restoreErr)` (2 inner);
- несколько restore-отказов → `AggregateException(msg, backupFailure, restoreErr_1, …)` (1+N inner);
- отказ cleanup staged: в backup-фазе cleanup staged НЕ выполняется (см. Q7), нового исключения нет;
  в publish-фазе это существующий `:330` (`[publishFailure, .. rollbackErrors]`), M7 не меняет;
- отказ delete: в backup-фазе `Delete` не используется; в publish-фазе — существующий `:330`;
  post-commit cleanup — best-effort проглатывается (`:348`–`:350`), M7 не меняет.

### Q7. Что происходит со staged-файлами после частичного recovery

После отказа backup-фазы publish-фаза не начиналась, поэтому staged-файлы (новые тома) остаются
по своим staged-путям. `RestoreBackups` их НЕ чистит (только restore `.bak`). Очистку выполняет
`Dispose` (`:482`–`:529`): `victims = _operationalPaths` + `ProbeStagedVolumes()`; `File.Delete`
best-effort с проглатыванием `IOException`/`UnauthorizedAccessException` (`:515`/`:519`). При
отказе cleanup staged-файлы могут остаться на диске — это честное ограничение, а не гарантия.
Уцелевшие `.bak` `Dispose` не удаляет.

### Q8. Менять ли сигнатуру `RestoreBackups`

Да — на `RestoreBackups(List<(string FinalPath, string BackupPath)> backups,
List<Exception> errors)`, зеркаля `RollbackPublish` (`:372`). Обоснование:

1. **Минимальный дифф и согласованность**: вызов и конструкция агрегации повторяют уже
   существующий образец `:323` + `:330` (`if (errors.Count == 0) throw; throw new
   AggregateException(msg, [primary, .. errors]);`).
2. **Нет вложенных `AggregateException`**: вариант «оставить сигнатуру и агрегировать внутри»
   заставил бы `RestoreBackups` бросать `AggregateException`, который текущий широкий
   `catch (Exception ex)` (`:288`) поймал бы и завернул повторно.
3. **Устраняет латентный дефект M6.4B в restore-фазе**: текущий `catch (Exception ex)` (`:288`)
   ловит и non-controlled restore-исключение и заворачивает его в `AggregateException`; переход на
   `errors`-список + per-item `when IsControlledFailure` оставляет non-controlled пробрасываться
   как есть (см. Q9).

### Q9. Per-item `when (IsControlledFailure(ex))` в restore-цикле и non-controlled restore-отказ

Да, per-item фильтр обязателен — это одновременно симметрия с `RollbackPublish` (`:391`) и
сохранение границы M6.4B. Non-controlled restore-отказ (`InvalidOperationException`, OOM и т.п.)
**пробрасывается как есть**: фильтр `when` не срабатывает, исключение выходит из
`RestoreBackups` через `Commit` в `finally` (`:354`), который фиксирует `Failed`, и наружу без
обёртки. Он НЕ агрегируется и НЕ заворачивается в `AggregateException`. Это же правило уже
действует для non-controlled отказов в `RollbackPublish` (`:391`).

---

## 8. Границы честности и чего дизайн НЕ обещает

- **Нет crash/power-loss recovery.** Внутренний `backups` — в памяти; после краха процесса
  автоматического восстановления `.bak` нет.
- **Нет «complete recovery при любой недоступной ФС».** Если restore конкретной копии не удался,
  соответствующий `final` отсутствует, а данные остаются в `.bak`.
- **Нет атомарности.** Многотомное восстановление — серия независимых `File.Move`, не атомарная
  операция ОС.
- **Нет обязательной очистки.** Staged-файлы и уцелевшие `.bak` могут остаться на диске.
- **Нет структурированного пути к уцелевшей копии в публичном исключении.** Диагностика — по
  оставшемуся `*.bak` на диске; публичный/internal API и lifecycle-машина не меняются.
- **Нет широкого `catch (Exception)` в backup-фазе.** Фильтр `:274` `when IsControlledFailure`
  остаётся нетронутым; добавляется только симметричный per-item фильтр в restore-цикле.
- **Scope не расширяется.** destination-freeze (F3), SEC-001, SEC-003, бюджеты ресурсов — вне
  шага.

---

## 9. Влияние на существующие тесты (поимённо, 8 backup/rollback-тестов)

Номера — фактическая нумерация на HEAD `47f24f9`. M7 меняет только `RestoreBackups` и его
вызов в backup-catch (`:283`–`:301`); `RollbackPublish`, `TryDelete`, `IsControlledFailure`,
backup-фильтр `:274`, commit point и cleanup — не меняются.

| Тест (file:line) | Затрагивается? | Почему |
|---|---|---|
| `Commit_MoveFailureAfterFirstPublishedVolume_RestoresOriginalSet` (`:22`) | нет | publish-rollback идёт через `RollbackPublish` (не через `RestoreBackups`) |
| `Commit_BackupFailureOnFirstMove_PreservesOriginalSet` (`:122`) | нет | `backups` пуст → `restoreErrors.Count == 0` → `throw;` rethrow `IOException`; `Assert.Single(MoveCalls)` сохраняется |
| `Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet` (`:196`) | нет | 1 backup, restore успешен → `restoreErrors` пуст → `throw;`; `MoveCalls.Count == 3` сохраняется |
| `Commit_MoveFailureBeforeFirstPublishedVolume_RestoresOriginalSet` (`:279`) | нет | publish-rollback через `RollbackPublish` |
| `Commit_MoveFailureOnLastPublish_RestoresOriginalSet` (`:370`) | нет | publish-rollback через `RollbackPublish` |
| `Commit_Success_DeletesAllOperationBackups` (`:467`) | нет | успешный путь без отказов |
| `Commit_BackupCleanupDeleteFailure_DoesNotRollbackPublishedSet` (`:557`) | нет | post-commit cleanup best-effort, commit point не меняется |
| `Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry` (`:1267`) | нет | фильтр `:274` `when IsControlledFailure` не меняется → non-controlled backup-исключение по-прежнему не входит в catch, `RestoreBackups` не вызывается |

Вывод: ни один из 8 тестов не требует обновления. Риски регрессии (обязательно проверить в A6/A7):

1. Если фикс случайно изменит фильтр `:274` или семантику пустого `backups` (rethrow primary),
   сломаются `:122` и `:1267`.
2. Если фикс затронет `RollbackPublish`, сломаются `:22`, `:279`, `:370`, `:557`.

Новый тест M7 (§5) добавляется отдельным шагом A6 и не конфликтует ни с одним из перечисленных.

---

## 9.1 Решения владельца (2026-10-13) — контракт M7 УТВЕРЖДЁН с двумя отклонениями

```text
M7-Q1 = а  AggregateException; сообщение :296 дословно; InnerExceptions = [backupFailure,
           restoreErr_1…restoreErr_N]; без дедупликации и без вложенности
M7-Q2 = б  ОТЛИЧИЕ ОТ РЕКОМЕНДАЦИИ: сигнатура RestoreBackups НЕ получает список ошибок
           параметром — метод ВОЗВРАЩАЕТ список ошибок как результат:
           `private List<Exception> RestoreBackups(List<(string FinalPath, string BackupPath)> backups)`
           Широкий `catch (Exception ex)` (:288) удаляется.
M7-Q3 = а  non-controlled restore-отказ пробрасывается как есть (per-item
           `when (IsControlledFailure(ex))`), НЕ агрегируется — граница M6.4B сохранена
M7-Q4 = а  контракт расширения fake ратифицирован (уже реализован в A6)
M7-Q5 = а  уцелевшая `.bak` не уничтожается, диагностируется по маске `*.bak`;
           нового свойства/типа в исключении не добавляем
M7-Q6 = б  ОТЛИЧИЕ ОТ РЕКОМЕНДАЦИИ: backup-фаза ВЫПОЛНЯЕТ staged-cleanup (симметрия с
           publish-rollback). Порядок: сначала best-effort restore всех backup, затем
           best-effort удаление staged-файлов. Ошибки cleanup идут в тот же агрегат
           ПОСЛЕ restore-ошибок. Успешный cleanup не добавляет inner-элементов.
```

Уточнение контракта тимлидом (следствия M7-Q6 = б, обязательны к проверке в A7):

1. Итоговое исключение: `[backupFailure, restoreErr_1…N, cleanupErr_1…M]`; при `N = M = 0` —
   `throw;` (rethrow primary, `:301`). Сообщение — `:296` дословно (M7-Q1).
2. Cleanup выполняется по frozen-путям `_operationalPaths` (не по исходным строкам manifest) —
   это требование F3 (коммит `c789515`), нарушать нельзя.
3. Уцелевшая `.bak` в cleanup НЕ участвует (M7-Q5): удаляются только staged-файлы.
4. Повторный cleanup в `Dispose` (состояние Failed) остаётся: `File.Delete` для отсутствующего
   файла не бросает, поэтому двойная попытка безопасна; журнал `DeleteCalls` при этом растёт —
   существующие тесты `:122` и `:196` его не ассертят, но это надо подтвердить прогоном.
5. Тест A6 не должен сломаться: `InnerExceptions.Count == 2` остаётся верным, так как в его
   сценарии cleanup проходит без ошибок; `Assert.DoesNotContain(backupB, fake.DeleteCalls)`
   тоже сохраняется (удаляются staged, не `.bak`). Если прогон покажет иное — это BLOCKING
   для A7: сначала доложить тимлиду, не «чинить» тест молча.

Процессные решения владельца (2026-10-13):

```text
P1 = владелец предложил обновить xUnit, чтобы получить динамический skip и закрыть отклонение
     F3-Q4a. Факт: Assert.Skip / SkipException.ForSkip существуют только в xUnit v3
     (подтверждено документацией api.xunit.net v3.3.0.1). Миграция v2.9.3 → v3 затрагивает все
     тестовые проекты (1920 тестов) и runner, поэтому вынесена в ОТДЕЛЬНУЮ задачу; смешивать
     её с security-фиксом M7 запрещено (micro-step protocol). До миграции действует fail-fast.
P2 = исполнитель A7 — мидл qwen3.7-plus (ревью диффа A6+A7 — кросс-семейно deepseek-v4-pro)
P3 = коммит A6 вместе с A7 (отдельный коммит с намеренно красным тестом не делаем)
P4 = G1 (CI OS matrix) разрешён к запуску, но технически возможен только после коммита A6+A7:
     изоляция worktree требует чистой рабочей копии
P5 = аутсорс claudehub/* приберечь для реально сложных участков и полной критики (услуги
     недешевы); текущие ревью закрывает deepseek-v4-pro
```

## 10. Открытые вопросы для владельца

1. Подтвердить форму исключения: `AggregateException`, сообщение `:296` дословно, primary первым,
   secondary в порядке обратного цикла restore, без дедупликации и без вложенности.
2. Подтвердить смену сигнатуры `RestoreBackups` на `(backups, List<Exception> errors)` (Q8) и,
   соответственно, удаление широкого `catch (Exception ex)` (`:288`).
3. Подтвердить решение Q9: non-controlled restore-отказ пробрасывается как есть (НЕ агрегируется),
   что закрывает латентную обёртку non-controlled в `AggregateException` на `:288`.
4. Подтвердить контракт расширения fake (§4): аддитивно, коллекция `{индекс → Exception}`,
   обратная совместимость, отказ до реального `File.Move`, журналирование до отказа, запрет
   дублирующихся индексов.
5. Подтвердить, что уцелевшая `.bak` не уничтожается и остаётся диагностируемой по маске `*.bak`
   без добавления структурированного свойства в исключение.
6. Подтвердить, что backup-фаза не выполняет staged-cleanup и не порождает нового исключения для
   этого случая (Q6/Q7).

После решения владельца: A6 — RED-тест (контракт §5 + расширение fake §4), A7 — минимальный fix.
A6/A7 не начинать до этого решения.
