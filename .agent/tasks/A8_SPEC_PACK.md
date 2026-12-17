# SPEC-PACK A8 — матрица сценариев M7 (characterization-тесты)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **джун** (`qwen-token-plan-individual/qwen3.8-flash`).
> Трассы вызовов и инварианты рассчитаны тимлидом по коду на HEAD `318f91b` — исполнителю
> НЕ нужно выводить их самостоятельно, но при любом расхождении факт важнее spec-pack → `BLOCKED`.
> Production-код на этом шаге НЕ меняется. Если тест вскроет дефект — вернуть `BLOCKED` с фактами,
> фикс оформляется отдельным шагом (правило: не смешивать тест и production-изменение).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      318f91b
Worktree:  ГРЯЗНЫЙ — незакоммиченные изменения шага G1 (.github/workflows/ci.yml) и его doc-tail
           (docs/plans/CURRENT_WORK_STATE.md). НЕ трогать, не откатывать, не коммитить.
Прогоны:   Lzma.Ui.Tests 222/0, Lzma.Core.Tests 1699/0, build 0 ошибок
```

## 2. Цель шага

Закрыть строки матрицы M7, которые ещё не покрыты тестами. Это **characterization-тесты**:
production-фикс уже внесён (коммит `d8c43e7`), поэтому тесты обязаны быть ЗЕЛЁНЫМИ сразу.
Каждый тест должен быть написан так, чтобы он **упал при регрессии** (возврат к fail-fast
или к широкому `catch`) — это и есть защита от «тестов ради тестов».

Покрытие до шага (проверено тимлидом):

```text
строка 1 матрицы (backup-fail + один restore-fail)  → уже покрыта
   Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups (шаг A6)
строка 6 (non-controlled backup-fail)               → уже покрыта
   Commit_BackupNonControlledFailure_EscapesWithoutRestoreAndForbidsRetry (:1267)
строка 9 (единственный backup, restore-успех)       → уже покрыта
   Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet (:196)
строки 3, 4, 5 (delete/staged-cleanup в publish-rollback) → вне scope M7, покрыты
   :22, :279, :370, :557 — НЕ трогать
НУЖНО ДОБАВИТЬ: строки 2, 7, 8 — три теста (см. §4–§6)
```

## 3. Allowlist (строго)

```text
tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs   — только три новых теста
.agent/reports/A8_M7_MATRIX_REPORT.md         — отчёт (инкрементально)
```

Запрещено: менять production-код (`src/**`), существующие тесты и вложенный fake
`StagedFileOperationsFake` (он уже поддерживает множество точек отказа — шаг A6), csproj, sln,
`.github/**`, `docs/**`, план-файлы; создавать коммиты; запускать `git add/reset/checkout/stash`;
устанавливать пакеты.

## 4. Тест 1 — строка 2 матрицы: несколько restore-отказов

Имя: `Commit_BackupFailureThenTwoRestoreFailures_AggregatesAllInReverseOrder`

Fixture (как в образце `Commit_BackupFailureAfterFirstBackup_RestoresOriginalSet`, `:196`–`:278`):
временный каталог через `Path.GetTempPath()` + `Guid`; `archive.001/002/003` = `old-001/002/003`;
`archive.staged.001/002/003` = `new-001/002/003`; `StagedVolumeSet(destinationBase, fake)`;
`SetVolumes([staged001, staged002, staged003])`; cleanup в `finally`.

Точки отказа `Move` (сквозная 0-нумерация, обе — `IOException` с различимыми сообщениями):

```text
#0  backup final001 → bakA   успех
#1  backup final002 → bakB   успех
#2  backup final003 → bakC   ОТКАЗ  ⇒ backups = [bakA, bakB]
#3  restore bakB → final002  ОТКАЗ
#4  restore bakA → final001  ОТКАЗ
```

Инварианты (проверять в этом порядке, каждый — с внятным сообщением и фактическим журналом):

1. `AggregateException`; `InnerExceptions.Count == 3`;
2. порядок: `[0]` — backup-отказ (сообщение содержит `#2`), `[1]` — restore bakB (`#3`),
   `[2]` — restore bakA (`#4`) ⇒ порядок secondary соответствует обратному циклу restore;
3. `MoveCalls.Count == 5` и `MoveCalls[3].Source == bakB`, `MoveCalls[4].Source == bakA`
   (пути backup брать из `MoveCalls[0].Destination` / `MoveCalls[1].Destination`, не конструировать);
4. `final001` и `final002` ОТСУТСТВУЮТ (их restore не удался);
5. `bakA` существует и содержит `old-001`; `bakB` существует и содержит `old-002`
   (M7-Q5: уцелевшие копии не уничтожаются);
6. `final003` существует и содержит `old-003` (его backup не состоялся);
7. `bakA` и `bakB` НЕ входят в `DeleteCalls`;
8. staged-файлы удалены, а их пути ПРИСУТСТВУЮТ в `DeleteCalls` (M7-Q6 = б: staged-cleanup
   в backup-фазе по frozen-путям);
9. ни один `final*` не содержит байтов `new-*` (публикации не было);
10. повторный `Commit()` → `InvalidOperationException`, при этом `MoveCalls.Count` и
    `DeleteCalls.Count` не увеличились.

Почему тест упадёт при регрессии: возврат к fail-fast в `RestoreBackups` ⇒ не будет вызова `#4`
(`MoveCalls.Count == 4`) и `bakA` останется на диске вместо восстановления ⇒ падают пункты 3–5.

## 5. Тест 2 — строка 7 матрицы: non-controlled restore-отказ

Имя: `Commit_RestoreNonControlledFailure_EscapesWithoutAggregation`

Fixture: тот же (3 final + 3 staged). Точки отказа `Move`:

```text
#0  backup final001 → bakA        успех
#1  backup final002 → bakB        успех
#2  backup final003 → bakC        ОТКАЗ, IOException      ⇒ backups = [bakA, bakB]
#3  restore bakB → final002       ОТКАЗ, InvalidOperationException (NON-controlled)
```

Инварианты:

1. `Commit()` бросает **именно** `InvalidOperationException` (НЕ `AggregateException`):
   использовать `Assert.Throws<InvalidOperationException>` и дополнительно проверить,
   что перехваченное исключение не является `AggregateException`;
2. `MoveCalls.Count == 4` — цикл restore прерван пробросом, попытка для `bakA` не выполнялась;
3. `bakA` существует и содержит `old-001`; `bakB` существует и содержит `old-002`
   (обе копии уцелели, ничего не потеряно);
4. `final001` и `final002` отсутствуют; `final003` содержит `old-003`;
5. `bakA`/`bakB` не входят в `DeleteCalls`;
6. повторный `Commit()` → `InvalidOperationException` без роста `MoveCalls`/`DeleteCalls`
   (состояние `Failed` зафиксировано `finally`, retry запрещён).

Почему тест упадёт при регрессии: возврат широкого `catch (Exception ex)` вокруг restore
(как было до `d8c43e7`) ⇒ исключение будет обёрнуто в `AggregateException` ⇒ падает пункт 1.
Это прямая проверка решения M7-Q3 = а и границы M6.4B.

## 6. Тест 3 — строка 8 матрицы: единственный backup и его restore-отказ

Имя: `Commit_SingleBackupRestoreFailure_KeepsSurvivingBackupCopy`

Fixture: 2 final (`archive.001` = `old-001`, `archive.002` = `old-002`) + 2 staged
(`archive.staged.001/002` = `new-001/002`). Точки отказа `Move`:

```text
#0  backup final001 → bakA   успех        ⇒ зарегистрирован ЕДИНСТВЕННЫЙ backup
#1  backup final002 → bakB   ОТКАЗ, IOException   ⇒ backups = [bakA]
#2  restore bakA → final001  ОТКАЗ, IOException
```

Инварианты:

1. `AggregateException`; `InnerExceptions.Count == 2`; `[0]` — backup-отказ (`#1`),
   `[1]` — restore-отказ (`#2`);
2. `MoveCalls.Count == 3`;
3. `bakA` существует и содержит `old-001` — это **единственная** копия данных `final001`,
   она намеренно не уничтожается (M7-Q5);
4. `final001` ОТСУТСТВУЕТ (restore не удался); `final002` существует и содержит `old-002`
   (его backup не состоялся, файл не тронут);
5. `bakA` НЕ входит в `DeleteCalls`;
6. staged-файлы удалены и присутствуют в `DeleteCalls` (M7-Q6 = б);
7. повторный `Commit()` → `InvalidOperationException` без роста журналов.

Почему тест упадёт при регрессии: при возврате fail-fast поведение в этом сценарии совпадёт
по `MoveCalls.Count`, поэтому ключевой защитой являются пункты 3 и 5 (уцелевшая копия)
и пункт 6 (staged-cleanup) — не ослаблять их.

## 7. Технические требования ко всем трём тестам

- Отказ задаётся через существующий расширенный конструктор fake
  (коллекция точек `(int Index, Exception? Failure)`); fake НЕ менять.
- Пути backup-файлов брать только из `fake.MoveCalls[i].Destination` (они содержат `Guid`).
- Перед чтением байт отсутствующего файла использовать `Assert.True(File.Exists(path), "…")`
  с сообщением, а не `File.ReadAllBytes` вслепую.
- В сообщение каждого assert включать фактический журнал (`MoveCalls`/`DeleteCalls`) —
  это evidence для ревью и диагностика регрессии.
- Не менять глобальный CWD, не использовать `Thread.Sleep`, не зависеть от порядка тестов.
- Cleanup временного каталога в `finally` (`Directory.Delete(dir, recursive: true)` в
  try/catch `IOException`/`UnauthorizedAccessException`).
- XML-док каждого теста: какой строке матрицы M7 соответствует и какую регрессию ловит.

## 8. Критерии приёмки (DoD) — проверить фактическими командами

- [ ] Три новых теста добавлены и ЗЕЛЕНЫЕ (это characterization: фикс уже в `d8c43e7`).
- [ ] `StagedVolumeSetTests` целиком: **27 пройдено / 0 падений** (24 + 3 новых).
- [ ] `Lzma.Ui.Tests`: **225 пройдено / 0 падений** (222 + 3).
- [ ] `Lzma.Core.Tests`: 1699 / 0 (не затронуты).
- [ ] `dotnet build LzmaSharp.sln -c Release`: 0 ошибок; новых предупреждений нет
      (baseline полной пересборки — 67 уникальных).
- [ ] `git diff --name-only`: среди tracked-файлов добавлен только
      `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs` (файлы G1 остаются как были — не трогать).
- [ ] `git diff --check` пусто; коммит НЕ создан.
- [ ] Временных каталогов после прогона не осталось.
- [ ] **Проверку на регрессионную чувствительность выполняет ТИМЛИД после верификации**
      (временный возврат fail-fast в `RestoreBackups` и широкого `catch` вокруг restore,
      прогон, восстановление). Исполнителю production-файл `src/Lzma.Ui/Services/StagedVolumeSet.cs`
      трогать ЗАПРЕЩЕНО — в том числе временно и «для проверки».

## 9. Команды (приложить фактический вывод)

```bash
git status --short
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~StagedVolumeSetTests"
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
git diff --name-only
git diff --check
```

## 10. Ловушки

- Не «улучшать» существующие тесты и fake; не переименовывать их.
- Не добавлять тесты сверх трёх строк матрицы (scope creep запрещён).
- Индексы точек отказа — сквозные по ВСЕМ вызовам `Move` в рамках одного `Commit`
  (backup → publish → restore), а не по фазам.
- `Assert.Throws<AggregateException>` не проходит, если выброшено наследие другого типа;
  для теста 2 нужен именно `InvalidOperationException`.
- Числа тестов не выдумывать — только из фактического вывода.
- Отчёт писать инкрементально (в этой сессии несколько шагов погибли по таймауту,
  отложив запись на конец).

## 11. Отчёт и финальный ответ

Отчёт `.agent/reports/A8_M7_MATRIX_REPORT.md`: 0) СТАТУС (первым, обновлять по ходу);
1) какие строки матрицы покрыты и именами каких тестов; 2) результаты прогонов;
3) обоснование регрессионной чувствительности каждого теста (какой именно assert упадёт
при возврате fail-fast / широкого `catch`) — без изменения production-кода, только рассуждением
по коду; фактическую мутационную проверку делает тимлид; 4) самопроверка по DoD; 5) неясности.

Финальный ответ текстом — по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: A8 — матрица сценариев M7 (строки 2, 7, 8)
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; git diff --name-only; git diff --check;
   git status --short)
5. SELF REVIEW: (чем каждый тест ловит регрессию; почему это не «тест ради теста»)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (ожидание верификации тимлида; далее A10 global gate или G2 interop)
```
