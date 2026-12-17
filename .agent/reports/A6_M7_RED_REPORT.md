# Отчёт A6 — M7 RED-тест (double-fault) + расширение fake

## 0. СТАТУС

**DONE** — реализовано, все прогоны подтверждены.

---

## 1. Что добавлено

### 1.1 Расширение fake `StagedFileOperationsFake`

Добавлен второй конструктор с `IEnumerable<(int Index, Exception? Failure)>` для множества точек отказа Move. Внутреннее хранение — `Dictionary<int, Exception>` вместо одиночного `_failMoveIndex`.

Обратная совместимость: старый конструктор `(failMoveIndex = -1, failDeleteIndex = -1, moveFailure = null)` сохранён без изменений сигнатуры. При `failMoveIndex >= 0` он заполняет словарь одной записью — поведение идентично предыдущему.

Дополнительно: дублирующийся индекс в расширенном конструкторе → `ArgumentException`.

### 1.2 Новый тест

`Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups` — 3 final + 3 staged, две точки отказа Move (#2 backup final003, #3 restore backupB→final002). Проверяет 7 инвариантов контракта M7.

---

## 2. Фактическая трасса MoveCalls из прогона

```
#0 archive.001 → archive.001.<guid>.bak         (успех, backup final001→backupA)
#1 archive.002 → archive.002.<guid>.bak         (успех, backup final002→backupB)
#2 archive.003 → archive.003.<guid>.bak         (ОТКАЗ IOException, backup final003→backupC)
#3 archive.002.<guid>.bak → archive.002         (ОТКАЗ IOException, restore backupB→final002)
--- вызов #4 (restore backupA→final001) ОТСУТСТВУЕТ на текущем HEAD ---
```

`MoveCalls.Count == 4` (ожидалось 5 после фикса).

---

## 3. Причина RED

Тест падает на **инварианте 5** (best-effort):

```
Инвариант 5: MoveCalls.Count должен быть 5 (best-effort restore для backupA),
фактически 4. Журнал: #0 ...001→...001.<guid>.bak; #1 ...002→...002.<guid>.bak;
#2 ...003→...003.<guid>.bak; #3 ...002.<guid>.bak→...002
```

Это прямое доказательство дефекта M7: `RestoreBackups` (:452–:459) не имеет per-item try/catch,
поэтому отказ #3 прерывает цикл и backupA не получает попытку восстановления.

Форма исключения (`AggregateException` с 2 inner) уже корректна на текущем HEAD —
инвариант 1 проходит. RED именно по целевой причине (best-effort), а не по форме.

---

## 4. Результаты прогонов

### 4.1 Сборка

```
dotnet build LzmaSharp.sln -c Release
Предупреждений: 67 (baseline, без изменений)
Ошибок: 0
```

### 4.2 Новый тест (изолированно)

```
dotnet test ... --filter "FullyQualifiedName~Commit_BackupFailureThenRestoreFailure_RestoresRemainingBackups"
Всего тестов: 1, Не пройдено: 1
```

### 4.3 StagedVolumeSetTests

```
Всего: 24, Пройдено: 23, Не пройдено: 1 (новый тест)
```

### 4.4 Полный прогон Lzma.Ui.Tests

```
Всего: 222, Пройдено: 221, Не пройдено: 1 (новый тест)
```

### 4.5 Lzma.Core.Tests

```
Всего: 1699, Пройдено: 1699, Не пройдено: 0
```

---

## 5. Самопроверка по DoD

- [x] Новый тест компилируется и падает на текущем HEAD по целевой причине (инвариант 5: `MoveCalls.Count == 4`).
- [x] Все остальные тесты `StagedVolumeSetTests` зелёные (23/23).
- [x] Полный прогон `Lzma.Ui.Tests`: 222 total → 221 passed / 1 failed.
- [x] `Lzma.Core.Tests`: 1699 passed / 0 failed.
- [x] `dotnet build LzmaSharp.sln -c Release`: 0 ошибок, 67 предупреждений (baseline).
- [x] `git diff --name-only` → только `tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`.
- [x] `git diff --check` → пусто. `git status --short` → ` M tests/Lzma.Ui.Tests/StagedVolumeSetTests.cs`. Коммита нет.
- [x] Временные каталоги: cleanup в `finally` через `Directory.Delete(dir, recursive: true)` с try/catch.

---

## 6. Неясности

Нет. Все инварианты проверены, обратная совместимость fake подтверждена 23 зелёными тестами.
