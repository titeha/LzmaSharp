# SPEC-PACK A6 — M7 RED-тест (double-fault) + аддитивное расширение fake

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` проверены тимлидом grep/sed на HEAD `47f24f9`. При расхождении факт важнее
> spec-pack: остановиться и вернуть `BLOCKED` с указанием расхождения.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      47f24f9 (worktree CLEAN)
Сборка:    UseArtifactsOutput=true (Directory.Build.props) → артефакты в artifacts/bin/<Project>/<config>/
Прогоны:   Lzma.Ui.Tests 221 passed / 0 failed; Lzma.Core.Tests 1699 passed / 0 failed
```

## 2. Цель шага

Написать **один красный тест** на дефект M7 и **аддитивно** расширить тестовый fake до
нескольких точек отказа `Move`. Production-код НЕ менять. После шага новый тест обязан
ПАДАТЬ по целевой причине, все остальные — оставаться зелёными.

Дефект M7 (факт): `RestoreBackups` (`src/Lzma.Ui/Services/StagedVolumeSet.cs:452`–`:459`)
не имеет per-item `try/catch`:

```csharp
for (int i = backups.Count - 1; i >= 0; i--)
{
  (string finalPath, string backupPath) = backups[i];
  _fileOperations.Move(backupPath, finalPath, overwrite: false);   // отказ прерывает весь цикл
}
```

⇒ при отказе восстановления одного backup остальные независимые backup не получают попытку
восстановления. Для сравнения: `RollbackPublish` (`:372`) уже реализует best-effort с агрегацией
ошибок (restore-цикл `:384`–`:395` с `catch … when (IsControlledFailure(ex))` → `errors.Add(ex)`).

## 3. Allowlist (строго)

```text
tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs   — новый тест + расширение вложенного fake
.agent/reports/A6_M7_RED_REPORT.md            — отчёт (инкрементально)
```

Запрещено: менять production-код (`src/**`), csproj/sln, docs/**, другие тестовые файлы,
план-файлы; добавлять пакеты/зависимости; создавать коммиты; `git add/reset/checkout/stash`.

## 4. Контракт M7 (утверждён; реализация — шаг A7, НЕ этот шаг)

```text
M7-И1  каждый зарегистрированный backup получает ровно одну попытку Move(backup → final);
       отказ одного не отменяет попытки остальных
M7-И2  primary (исключение backup-фазы) остаётся InnerExceptions[0]
M7-И3  каждый контролируемый restore-отказ попадает в итоговое исключение отдельным inner
M7-И4  уцелевшая резервная копия (.bak) НЕ удаляется — остаётся для диагностики
M7-И5  retry запрещён: после выхода из Commit состояние Failed, повторный Commit →
       InvalidOperationException до любых файловых операций
M7-И6  non-controlled исключения не агрегируются (граница M6.4B) — в этом шаге не проверяется
Форма: 0 restore-отказов → rethrow primary (:301); ≥1 → AggregateException(сообщение :296
       дословно, [backupFailure, restoreErr…]) — на текущем HEAD форма уже такая же,
       поэтому RED обязан падать НЕ на форме исключения, а на best-effort-инвариантах
```

## 5. Требуемый RED-тест

Имя (из дизайна M7 §5.1): `Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups`.
Стиль — как у существующего `Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet`
(`tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs:196`–`:278`): временный каталог через
`Path.GetTempPath()` + `Guid`, `StagedVolumeSet(destinationBase, fake)`, абсолютные пути,
проверки байтов и журнала, cleanup в `finally`.

Сценарий (3 финальных тома + 3 staged, две точки отказа `Move`):

```text
final001 = <dir>\archive.001 = "old-001"     staged001 = <dir>\archive.staged.001 = "new-001"
final002 = <dir>\archive.002 = "old-002"     staged002 = <dir>\archive.staged.002 = "new-002"
final003 = <dir>\archive.003 = "old-003"     staged003 = <dir>\archive.staged.003 = "new-003"
Точки отказа Move (сквозная 0-based нумерация ВСЕХ вызовов Move):
  #2 → IOException  (backup final003 → backupC)
  #3 → IOException  (restore backupB → final002)
```

Детерминированная трасса вызовов `Move` (проверена тимлидом по коду `Commit`):

```text
#0  backup  final001 → backupA   успех      (BackupFinalVolumes :431, регистрация :443)
#1  backup  final002 → backupB   успех      ⇒ backups = [backupA, backupB]
#2  backup  final003 → backupC   ОТКАЗ      ⇒ catch :274 (IsControlledFailure)
#3  restore backupB  → final002  ОТКАЗ      (обратный порядок :454)
#4  restore backupA  → final001  успех      ← ЭТОГО ВЫЗОВА НЕТ на текущем HEAD (fail-fast)
```

Инварианты, которые тест обязан проверять (после фикса A7 все они выполняются):

1. `Commit()` бросает `AggregateException`; `InnerExceptions.Count == 2`;
   `InnerExceptions[0]` — исключение backup-фазы (точка #2), `InnerExceptions[1]` — исключение
   restore (точка #3); `InnerException` == `InnerExceptions[0]`.
2. **Байты**: `final001` существует и равен `old-001` (best-effort восстановил backupA).
3. **Состав ФС**: `final002` отсутствует (его restore отказал); `final003` существует и равен
   `old-003` (не был затронут — backup не состоялся); уцелевший backup-файл для `final002`
   (путь взять из `fake.MoveCalls[1].Destination`) существует и содержит `old-002`.
4. **Публикации не было**: ни один `final*` не содержит байтов `new-*`.
5. **Журнал**: `fake.MoveCalls.Count == 5` и `MoveCalls[4] == (backupA → final001)` —
   прямое доказательство, что restore-попытка для другого backup состоялась несмотря на отказ #3.
6. **Уцелевшая копия не уничтожена**: `fake.MoveCalls[1].Destination` НЕ входит в `fake.DeleteCalls`.
7. **Retry запрещён**: второй `set.Commit()` → `InvalidOperationException`, при этом
   `MoveCalls.Count` и `DeleteCalls.Count` не увеличились.

Требования к качеству RED (обязательно):

- Перед чтением байт `final001` использовать `Assert.True(File.Exists(final001), "<понятное сообщение>")`,
  чтобы падение было assert-ом с внятной причиной, а не `FileNotFoundException`.
- Пути backup-файлов НЕ конструировать вручную (они содержат `Guid`, `BuildBackupPath`) —
  брать из `fake.MoveCalls[i].Destination`.
- В сообщении каждого assert указывать, какой инвариант проверяется, и прикладывать фактический
  журнал `MoveCalls` (это evidence для ревью).
- Тест НЕ должен менять глобальный CWD процесса и не должен зависеть от порядка выполнения тестов.
- Cleanup временного каталога в `finally` (`Directory.Delete(dir, recursive: true)` в try/catch
  `IOException`/`UnauthorizedAccessException`) — как в существующих тестах.

**Почему тест красный до фикса (обязательно проверить фактическим прогоном и приложить вывод):**
на текущем HEAD вызов #4 не происходит ⇒ `MoveCalls.Count == 4`, а `final001` ОТСУТСТВУЕТ
(его содержимое осталось в `backupA`). Падение должно произойти на инварианте 2 и/или 5.
Форма исключения при этом уже сейчас `AggregateException` с двумя inner — поэтому падение
на форме исключения означало бы, что тест написан неправильно (ложно-RED).

## 6. Расширение fake (аддитивно, в том же файле)

Текущий fake: `StagedFileOperationsFake` (`:1799`–`:1851`); поля `_failMoveIndex` (`:1801`),
_failDeleteIndex (`:1802`), `_moveFailure` (`:1803`), счётчики (`:1804`–`:1805`);
конструктор `(int failMoveIndex = -1, int failDeleteIndex = -1, Exception? moveFailure = null)`
(`:1807`–`:1815`); журналы `MoveCalls` (`:1817`) и `DeleteCalls` (`:1819`); `Exists` делегирует
`File.Exists` (`:1821`); `Move` (`:1823`–`:1836`): журнал → отказ на `_failMoveIndex` → иначе
реальный `File.Move`; `Delete` (`:1838`–`:1851`) аналогично.

Контракт расширения (design M7 §4, утверждён):

1. Поддержать **множество** точек отказа `Move`: сопоставление «глобальный 0-based сквозной
   индекс вызова `Move` → исключение». Нумерация сквозная для всех фаз (backup/publish/restore),
   как сейчас (`:1827`–`:1828`).
2. Каждая точка имеет собственное исключение; если не задано — `IOException` с сообщением,
   содержащим индекс (сохранить существующий текст-образец `Injected failure on Move #{i}.`).
3. Fake НЕ знает имён фаз: фазы различаются только порядком вызовов (тест сам вычисляет нужные
   индексы и подтверждает их через `MoveCalls`).
4. Для вызовов, не входящих в множество отказов, выполняется **реальный** `File.Move(source,
   destination, overwrite)` (`:1835`). Никакой имитации переноса.
5. `MoveCalls.Add(...)` выполняется ДО проверки отказа и ДО реального переноса (`:1825`) —
   отказавший вызов тоже попадает в журнал. Это поведение сохранить.
6. Отказ бросается ДО реального `File.Move` (файл не переносится) — семантику сохранить.
7. **Обратная совместимость обязательна**: существующий конструктор
   `(failMoveIndex = -1, failDeleteIndex = -1, moveFailure = null)` остаётся и ведёт себя
   идентично (эквивалент множества из одной точки `{failMoveIndex → moveFailure ?? IOException}`).
   Существующие call sites (8+ тестов) не меняются. Типы `MoveCalls`/`DeleteCalls` не менять.
8. Дублирующийся индекс в двух спецификациях — ошибка конфигурации fake (`ArgumentException`),
   а не «last wins». `-1` / пустое множество = «нет отказа».

Рекомендуемая форма (не обязательная, главное — контракт): дополнительный параметр/конструктор
с `IReadOnlyDictionary<int, Exception>` или коллекцией кортежей `(int Index, Exception? Failure)`.

## 7. Критерии приёмки (DoD) — проверить фактическими командами

- [ ] Новый тест компилируется и **падает** на текущем HEAD; причина падения — инвариант
      best-effort (байты `final001` и/или `MoveCalls.Count`), НЕ форма исключения.
      Вывод прогона с сообщением assert приложен к отчёту.
- [ ] Все остальные тесты `StagedVolumeSetTests` зелёные, включая 8 backup/rollback
      (`:22`, `:122`, `:196`, `:279`, `:370`, `:467`, `:557`, `:1267`) и pin-тесты `Manifest`
      (`:1388`, `:1482`, `:1489`, `:1505`–`:1518`, `:1560`, `:1570`).
- [ ] Полный прогон `Lzma.Ui.Tests`: **222 total → 221 passed / 1 failed** (единственное падение —
      новый тест). Числа брать из фактического вывода, не выдумывать.
- [ ] `Lzma.Core.Tests`: 1699 passed / 0 failed (не затронуты).
- [ ] `dotnet build LzmaSharp.sln -c Release` → 0 ошибок; новых предупреждений нет
      (baseline полной пересборки — 67 уникальных: CS1570/CS1573/CS1734/CA2014/AVLN5001/xUnit1031).
- [ ] `git diff --name-only` → только `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`.
- [ ] `git diff --check` → пусто. `git status --short` → только этот файл. Коммита нет.
- [ ] Временные каталоги не остаются (проверить отсутствие `lzmasharp-*` по маске нового теста).

## 8. Команды (приложить фактический вывод)

```bash
git status --short
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StagedVolumeSetTests"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff --name-only
git diff --check
```

## 9. Ловушки (на них уже горели в этой сессии)

- **Форма исключения не меняется** между HEAD и фиксом — не строить RED на `Assert.Throws<AggregateException>`
  как единственном доказательстве: такой тест будет зелёным до фикса (ложно-RED).
- Backup-имена содержат `Guid` — только через `MoveCalls`, не вручную.
- Не менять 8 существующих backup/rollback-тестов. Если какой-то из них требует правки —
  это признак нарушения обратной совместимости fake: вернуться к §6.7, а не править тест.
  Если после этого правка всё же необходима — вернуть `BLOCKED` с обоснованием.
- `Assert.Equal(old003, File.ReadAllBytes(final003))` — `final003` не должен быть затронут:
  его backup не состоялся (отказ #2), поэтому файл остаётся на месте.
- Не добавлять `Thread.Sleep`/таймауты; тест детерминированный.
- Не запускать `git add`/`commit`.
- Отчёт писать инкрементально (в этой сессии два шага погибли по таймауту, отложив запись на конец).

## 10. Отчёт и финальный ответ

Отчёт: `.agent/reports/A6_M7_RED_REPORT.md` — разделы: 0) СТАТУС (обновлять первым),
1) что добавлено (тест + расширение fake), 2) фактическая трасса `MoveCalls` из прогона,
3) причина RED (вывод), 4) результаты всех прогонов, 5) самопроверка по §7, 6) неясности.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: A6 — M7 RED-тест + расширение fake
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов, причина RED, git diff --name-only, git diff --check)
5. SELF REVIEW: (почему RED именно по целевой причине; как обеспечена обратная совместимость fake;
   какие инварианты проверяются; что осталось неясным)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (ожидание верификации тимлида; A7 — минимальный фикс RestoreBackups)
```
