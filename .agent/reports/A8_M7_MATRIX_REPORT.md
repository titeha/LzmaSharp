# A8 — матрица сценариев M7: строки 2, 7, 8 (characterization-тесты)

## 0. СТАТУС

```text
STATUS: DONE (ожидает верификации тимлида)
Этап: три characterization-теста добавлены в tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs
      (строки 2, 7, 8 матрицы M7) сразу за A6-тестом
      Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups — группа M7-сценариев.
Прогоны (фактические числа, см. §2): 3 новых — 3/0; StagedVolumeSetTests — 27/0;
      Lzma.Ui.Tests — 225/0; Lzma.Core.Tests — 1699/0;
      dotnet build LzmaSharp.sln -c Release — 0 ошибок; полная пересборка (-t:Rebuild) — 67
      предупреждений (= baseline), новых нет.
Production-код: НЕ изменён (src/** не трогался, в том числе временно).
Worktree: незакоммиченные изменения G1 (.github/workflows/ci.yml, docs/plans/CURRENT_WORK_STATE.md)
          не тронуты; коммит не создан (HEAD 318f91b); индекс пуст.
Осталось за тимлидом: верификация, мутационная проверка регрессионной чувствительности (§3),
      doc-tail в docs/plans/CURRENT_WORK_STATE.md.
```

---

## 1. Покрытие матрицы M7

Трассы отказов взяты из spec-pack §4–§6 и сверены с фактическим кодом
`src/Lzma.Ui/Services/StagedVolumeSet.cs` на HEAD `318f91b`:
backup-фаза `BackupFinalVolumes` (перенос существующих final в уникальные `.bak`,
копия регистрируется в `backups` сразу после успешного `Move`), отказ backup
перехватывается `catch (Exception backupFailure) when (IsControlledFailure(backupFailure))`,
далее `RestoreBackups(backups)` с per-item `catch when IsControlledFailure` и обратным
циклом `for (int i = backups.Count - 1; i >= 0; i--)`, затем staged-cleanup
`foreach (string staged in _operationalPaths) TryDelete(...)`, затем
`throw new AggregateException("Ошибка backup-фазы…", [backupFailure, ..restoreErrors, ..cleanupErrors])`.

| Строка матрицы M7 | Сценарий | Тест, его закрывающий | Статус |
|---|---|---|---|
| 1 | backup-fail + ОДИН restore-fail | `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups` (шаг A6) | покрыто ДО шага A8 |
| 2 | backup-fail + НЕСКОЛЬКО restore-fail, порядок secondary = обратный цикл | **`Commit_BackupFailureThenTwoRestoreFailures_AggregatesAllInReverseOrder`** (новый) | закрыт этим шагом |
| 3 | delete-fail опубликованного final (publish-rollback) | `:22` / `:473` область, вне scope M7 | не трогать |
| 4 | staged-cleanup-fail в publish-rollback | `:382`/`:473` область, вне scope M7 | не трогать |
| 5 | staged-cleanup-fail в backup-фазе | вне scope M7 (`:570`/`:660` группа) | не трогать |
| 6 | non-controlled backup-fail | `Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry` | покрыто ДО шага A8 |
| 7 | non-controlled restore-fail, без AggregateException | **`Commit_RestoreNonControlledFailure_EscapesWithoutAggregation`** (новый) | закрыт этим шагом |
| 8 | единственный backup + отказ его restore | **`Commit_SingleBackupRestoreFailure_KeepsSurvivingBackupCopy`** (новый) | закрыт этим шагом |
| 9 | единственный backup, restore успех | `Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet` | покрыто ДО шага A8 |

Итого после шага A8 строки 1, 2, 6, 7, 8, 9 матрицы M7 (backup-фаза и её откат)
закрыты именованными тестами; строки 3–5 остаются вне scope M7 и существующими
тестами не изменяются.

Инженерные детали новых тестов:

- Отказ задаётся существующим расширенным конструктором fake
  `StagedFileOperationsFake(IEnumerable<(int Index, Exception? Failure)>, int)`;
  fake и существующие тесты не изменены.
- Нумерация точек отказа сквозная по всем вызовам `Move` одного `Commit`.
- Пути backup-файлов берутся только из `fake.MoveCalls[i].Destination` (в них `Guid`).
- Перед чтением байтов отсутствующего файла — `Assert.True(File.Exists(path), …)`;
  в сообщения assert включены фактические журналы `MoveCalls`/`DeleteCalls`.
- XML-док каждого теста указывает строку матрицы M7 и ловимую регрессию.
- Временный каталог создаётся по `Path.GetTempPath()` + `Guid` и удаляется в `finally`
  (`Directory.Delete(dir, recursive: true)` в try/catch `IOException`/`UnauthorizedAccessException`);
  глобальный CWD не меняется, `Thread.Sleep` нет.

---

## 2. Результаты прогонов

Все числа — из фактического вывода команд (локаль вывода — русская, MSBuild/VSTest).
Финальный круг: сначала полная пересборка решения, затем все прогоны повторены на
пересобранных сборках с `--no-build`. Первый круг (до финальной пересборки) дал те же
количества: 3/0, 27/0, 225/0, 1699/0. Финальный круг был повторён дважды подряд —
числа совпали (только длительность прогона отличается).

```text
$ dotnet build LzmaSharp.sln -c Release -t:Rebuild     # полная пересборка, сверка baseline
    Предупреждений: 67
    Ошибок: 0

$ dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build --filter
    «Commit_BackupFailureThenTwoRestoreFailures_AggregatesAllInReverseOrder
     | Commit_RestoreNonControlledFailure_EscapesWithoutAggregation
     | Commit_SingleBackupRestoreFailure_KeepsSurvivingBackupCopy»
Пройден! : не пройдено 0, пройдено 3, пропущено 0, всего 3, длительность 107 ms.

$ dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
    --filter "FullyQualifiedName~StagedVolumeSetTests"
Пройден! : не пройдено 0, пройдено 27, пропущено 0, всего 27, длительность 687 ms.

$ dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
Пройден! : не пройдено 0, пройдено 225, пропущено 0, всего 225, длительность 1 s.

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
Пройден! : не пройдено 0, пройдено 1699, пропущено 0, всего 1699, длительность 2 s.

$ dotnet build LzmaSharp.sln -c Release                # инкрементально после прогонов
    Предупреждений: 0
    Ошибок: 0
```

Ни одно предупреждение полной пересборки не указывает на `StagedVolumeSetTests.cs`
(`grep -n "StagedVolumeSetTests"` по логу `-t:Rebuild` — пусто); количество предупреждений
совпадает с baseline (67), новых нет. Первый круг (`dotnet build tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release`)
тоже дал 67 предупреждений / 0 ошибок.

Остатки временных каталогов:

```text
$ cmd.exe //c "dir /b %TEMP%" | grep -i "lzmasharp"   →  LzmaSharpTests
$ cmd.exe //c "dir /b %TEMP%" | grep -ci "lzmasharp-m7"  →  0
```

`%TEMP%\LzmaSharpTests` — предсуществующий каталог фикстур `Lzma.Core.Tests`
(даты внутри 14.10.2026, создан до этого шага), тесты A8 его не создают.
Каталогов `lzmasharp-m7-row2-* / row7-* / row8-*` после прогона нет — cleanup в `finally` работает.

---

## 3. Обоснование регрессионной чувствительности

Номера строк — `src/Lzma.Ui/Services/StagedVolumeSet.cs` на HEAD `318f91b` (файл не изменялся).
Механика, которую фиксируют тесты: `catch (Exception backupFailure) when (IsControlledFailure(…))` `:274`
→ `RestoreBackups(backups)` `:283` (метод `:452`, обратный цикл `:455`, per-item
`catch (Exception ex) when (IsControlledFailure(ex))` `:462` → `errors.Add(ex)` `:464`)
→ staged-cleanup `foreach (string staged in _operationalPaths) TryDelete(…)` `:286`
→ `throw new AggregateException(…, [backupFailure, ..restoreErrors, ..cleanupErrors])` `:293`
либо `throw;` `:298` (если ни restore, ни cleanup не упали).

### 3.1 `Commit_BackupFailureThenTwoRestoreFailures_AggregatesAllInReverseOrder` (строка 2)

- Возврат fail-fast в `RestoreBackups` (снять per-item `catch` `:462` либо прерывать цикл
  после первой ошибки): отказ `#3` либо пройдёт наверх (тогда `Commit` бросит
  `IOException`, а не `AggregateException` — падает инвариант 1), либо соберёт только
  одну restore-ошибку (тогда `InnerExceptions.Count == 2` — снова падает инвариант 1,
  а инвариант 2 не увидит inner с `#4`). В обоих вариантах вызов `#4` не выполняется ⇒
  падает инвариант 3 (`MoveCalls.Count == 5` и `MoveCalls[4].Source == backupA`).
- Перехват без сборки ошибки (глотание) — inner не будет содержать `#4` ⇒ инвариант 2.
- Замена обратного цикла на прямой (`for i = 0..`) ⇒ `MoveCalls[3].Source == backupA`,
  а не `backupB` ⇒ падают `Assert.Equal(backupB, fake.MoveCalls[3].Source)` и
  `Assert.Equal(backupA, fake.MoveCalls[4].Source)` (инвариант 3), а также порядок
  inner `#3`/`#4` (инвариант 2).
- Уничтожение уцелевших копий при cleanup (нарушение M7-Q5) ⇒ инварианты 5
  (`File.Exists(backupA/backupB)` и байты `old-001`/`old-002`) и 7
  (`DoesNotContain(backup*, DeleteCalls)`).
- Удаление staged-cleanup из backup-фазы (регрессия `:286`) ⇒ инвариант 8
  (staged-файлы остались на диске и их нет в `DeleteCalls`).
- Ослабление one-shot lifecycle (инвариант 10) ⇒ `Assert.Throws<InvalidOperationException>`
  на повторном `Commit` плюс снимок журналов.

### 3.2 `Commit_RestoreNonControlledFailure_EscapesWithoutAggregation` (строка 7)

- Возврат широкого `catch (Exception ex)` вокруг restore (состояние до `d8c43e7`,
  без фильтра `when (IsControlledFailure(ex))` `:462`): инжектированный
  `InvalidOperationException` попал бы в `restoreErrors`, цикл продолжился бы до
  `backupA`, и `Commit` бросил бы `AggregateException`. Падает инвариант 1 —
  проверяется тремя независимыми assert: `Assert.False(thrown is AggregateException, …)`
  (в сообщение выводится фактический `GetType().FullName`), `Assert.IsType<InvalidOperationException>(thrown)`
  и `Assert.Same(injected, thrown)` (доказательство проброса ровно того же экземпляра без обёртки).
  Дополнительно падает инвариант 2: `MoveCalls.Count` стал бы 5, а
  `Assert.DoesNotContain(backupA, fake.MoveCalls.Select(m => m.Source))` зафиксировал бы
  несанкционированную попытку restore после не-контролируемого отказа.
- Если бы не-контролируемый отказ начали «превращать» в `IOException`-подобный фильтр
  (сдвиг границы M6.4B), инвариант 3 (`backupA` и `backupB` целы) всё равно остался бы
  зелёным, но инвариант 1 и 2 упали бы первыми — то есть тест ловит именно нарушение
  контракта проброса, а не побочные эффекты.
- Инвариант 6 (`retry` → `InvalidOperationException` с сообщением «Повторный Commit запрещён»,
  `Assert.NotSame(injected, retry)`) отделяет lifecycle-отказ от инжектированного и ловит
  регрессию «non-controlled выход не фиксирует Failed» (снятие `finally` `:351` с
  `_state = State.Failed` `:358`).

### 3.3 `Commit_SingleBackupRestoreFailure_KeepsSurvivingBackupCopy` (строка 8)

- Здесь один зарегистрированный backup, поэтому возврат fail-fast совпадает по длине
  журнала (`MoveCalls.Count == 3`) — на это прямо указано в spec-pack §6, и тест на это
  не опирается. Защитное ядро — другие инварианты:
  1. `AggregateException` с ровно двумя inner и порядком `#1` → `#2` (инвариант 1):
     при снятии per-item `catch` `:462` исключение restore ушло бы наверх как
     «сырой» `IOException` (агрегата нет — инвариант 1 падает); при проглатывании
     restore-ошибки inner было бы один (`Count == 1` — тоже падает).
  2. Инвариант 3 + 5: единственный `backupA` обязан остаться на диске с байтами
     `old-001` и не попасть в `DeleteCalls`. Это регрессия «cleanup удаляет все
     backup-пути независимо от исхода restore» (прямое нарушение M7-Q5: при удалении
     последней копии данные `final001` были бы безвозвратно потеряны).
  3. Инвариант 6: staged-cleanup backup-фазы (удалены оба staged-файла, их пути в
     `DeleteCalls`) — регрессия снятия `:286`.
  4. Инвариант 4: `final002` не тронут (`old-002`), `final001` отсутствует — регрессия
     «restore/rollback трогает тома, для которых backup не создавался».
- Почему это не «тест ради теста»: все проверки над реальными байтами реальных файлов
  (`File.ReadAllBytes`) и над реальным журналом переносов; пути backup не конструируются
  вручную, а читаются из `fake.MoveCalls[i].Destination`, поэтому тест не может
  «подогнаться» под внутренности реализации.

Фактическую мутационную проверку (временный возврат fail-fast и широкого `catch`)
выполняет тимлид; production-файл `src/Lzma.Ui/Services/StagedVolumeSet.cs`
исполнителем не изменялся — ни временно.

---

## 4. Самопроверка по DoD

```text
[+] Три новых теста добавлены и зелёные — 3/0 (целевой прогон на пересобранных сборках;
    первый запуск сразу после добавления тоже дал 3/0).
[+] StagedVolumeSetTests целиком: 27 пройдено / 0 падений (было 24).
[+] Lzma.Ui.Tests: 225 пройдено / 0 падений (было 222).
[+] Lzma.Core.Tests: 1699 / 0 (не затронуты).
[+] dotnet build LzmaSharp.sln -c Release: 0 ошибок; полная пересборка (-t:Rebuild)
    даёт 67 предупреждений = baseline, новых нет.
[+] git diff --name-only: .github/workflows/ci.yml, docs/plans/CURRENT_WORK_STATE.md (G1,
    не тронуты) + tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs — единственный новый tracked-файл.
[+] git diff --check: пусто.
[+] Коммит не создан: HEAD = 318f91b; git diff --cached --name-only пуст (staged файлов нет).
[+] Временных каталогов A8 после прогона не осталось (lzmasharp-m7-* — 0).
[+] git status --short: ровно три modified-файла (два — G1, один — тесты A8).
[+] Отчёт .agent/reports/A8_M7_MATRIX_REPORT.md не попадает в git status: каталог .agent/
    исключён локально (.git/info/exclude:8), то есть tracked-изменений он не добавляет.
[+] Diff теста строго аддитивный: git diff --numstat → 380 добавлено / 0 удалено;
    ни одна существующая строка файла не изменена — вложенный fake
    StagedFileOperationsFake и все прежние тесты остались байт-в-байт прежними.
```

---

## 5. Неясности

1. Spec-pack §4 (инвариант 8) требует, чтобы пути staged-файлов присутствовали в
   `DeleteCalls` как значения `_operationalPaths` (frozen). В тесте используется литерал
   `staged001/…`, построенный от `Path.GetTempPath() + Guid`, — `Path.GetFullPath` от него
   совпадает с самим путём (абсолютный, нормализованный), что подтверждено существующим
   зелёным тестом `:22` (`Assert.Equal(staged001, fake.MoveCalls[3].Source)`). Риск
   расхождения из-за 8.3-имени TMP теоретически возможен, но на текущей машине прогон зелёный.
2. Для строки 7 в spec-pack нет инварианта о staged-файлах (cleanup при не-контролируемом
   выходе не выполняется), поэтому он намеренно НЕ заявлялся — чтобы не закреплять
   непроверенный контрактом эффект.
3. Строки матрицы 3–5 (delete / staged-cleanup в publish-rollback) оставлены как есть —
   вне scope M7 по spec-pack §2.
4. Примечание по процессу (для прозрачности диффа): при технической правке текста
   исключений часть стрелок была временно записана escape-последовательностью `\u2192`,
   что дало 7 ошибок CS1009 при сборке. Перед финальным кругом прогонов файл приведён в
   корректное состояние: стрелки записаны символом «→» (как в существующих тестах),
   сборка 0 ошибок / 67 предупреждений, все прогоны зелёные. Итоговый diff аддитивный
   (380/0), посторонних изменений в файле нет.
5. Часть ссылочных номеров строк в spec-pack не совпадает с фактическим состоянием файла на
   HEAD `318f91b` (проверено `git show HEAD:tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`):
   для `Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry` spec-pack
   указывает `:1267`, фактически `:1370`; для `Commit_MoveFailureBeforeFirstPublishedVolume…`
   `:370` против фактического `:382`; `:557` против `:570`
   (`Commit_Success_DeletesAllOperationBackups`) / `:660` (`Commit_BackupCleanupDeleteFailure…`).
   Образец `Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet` подтверждён ровно по
   spec-pack — `:196`–`:278`. Имена тестов, трассы и инварианты при этом совпадают,
   функциональных расхождений не обнаружено; новые тесты добавлены аддитивно
   (git diff: 380 строк добавлено, 0 удалено).
