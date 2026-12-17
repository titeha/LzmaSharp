# Отчёт B3 — Staged-запись + публикация + откат в ZIP-маршруте (SEC-001)

## 0. СТАТУС

**DONE.** Все RED-тесты (TX-EX-01, TX-EX-02) стали зелёными. 1701/0/0 в Lzma.Core.Tests, 226/0/0 в Lzma.Ui.Tests. Сборка 0 ошибок / 67 предупреждений (baseline). Публичный API не изменён.

## 1. Что изменено по файлам

### `src/Lzma.Core/StagedExtractionJournal.cs` (НОВЫЙ)

- `internal enum StagedEntryKind { CreatedNew, Replaced, CreatedDir, AttributesChanged }`.
- `internal sealed class StagedExtractionJournal` — механика стадии/журнала/публикации/отката.
- Члены: `CreateStagedPath`, `TrackCreatedDirectory`, `RegisterTarget`, `Publish`, `Commit`, `CleanupAfterCommit`, `Rollback`, `TrackUnpublishedStaged`, `RemoveUnpublishedStaged`, `TrackAttributeChange`.
- Формат имён: `{fullPath}.{16 hex}.tmp` / `{fullPath}.{16 hex}.bak` (тот же каталог ⇒ тот же том).

### `src/Lzma.Core/Zip/ZipExtractor.cs`

- `createdDirs` → `journal.TrackCreatedDirectory` (строки ~106–110, ~112–127).
- `createdFiles` удалён полностью (был :102, :172).
- Удалён вызов `TryPrepareExistingFileForOverwrite` (был :163–164).
- Добавлена staged-логика: `CreateStagedPath` → `TrackUnpublishedStaged` → `writeAt(i, stagedPath)` → `Publish` → `RemoveUnpublishedStaged`.
- `finally` при `!committed` вызывает `journal.Rollback()`.
- После успешной публикации всех элементов: `Commit()` + best-effort `CleanupAfterCommit()`.
- Граница ошибок (:202–213) сохранена дословно.
- Предварительная валидация (:89–100) и проверки конфликтов (:135–155) остались строго до первой мутации.
- Поведение при `overwrite: false` не изменилось.

### `src/Lzma.Core/Zip/ZipStreamExtractor.cs`

- Параметр `fullPath` → `stagedPath` в `WriteEntry` (сигнатура :68–70 и тело :97).
- `FileStream` открывается на staged-пути (`FileMode.Create` сохранён).
- Проверки и маппинг результатов (:99–113) НЕ изменены.

## 2. Контракт StagedExtractionJournal и порядок операций

### Порядок операций при извлечении одного файла

1. `CreateStagedPath(fullPath)` — генерирует `{fullPath}.{16 hex}.tmp` в том же каталоге.
2. `TrackUnpublishedStaged(stagedPath)` — регистрирует для отката, если запись не удастся.
3. `writeAt(i, stagedPath)` — делегат пишет данные (поток закрывается внутри делегата).
4. Если `written != Ok` — немедленный выход, откат в `finally`.
5. `Publish(stagedPath, fullPath)`:
   - `RegisterTarget` определяет вид (CreatedNew/Replaced).
   - Если Replaced: `File.Move(final → bak)` (атрибуты переносятся с файлом).
   - `File.Move(staged → final)`.
   - Запись добавляется в журнал как опубликованная.
6. `RemoveUnpublishedStaged(stagedPath)` — убирает из списка неопубликованных.

### После всех элементов

7. `Commit()` — точка фиксации.
8. `CleanupAfterCommit()` — best-effort удаление .bak (отказ не отменяет успех).

### Откат (при любом отказе до Commit)

- `Rollback()` в обратном порядке:
  - Опубликованные CreatedNew → удалить.
  - Опубликованные Replaced → удалить новый, `File.Move(bak → final)`.
  - Неопубликованные staged → удалить tmp.
  - CreatedDir → удалить в обратном порядке (только пустые).
  - AttributesChanged → восстановить исходные атрибуты.
- Все файловые операции — per-item try/catch.
- Файл, существовавший до операции и НЕ имеющий backup, не удаляется НИКОГДА.

## 3. Обеспечение R1 и R6

### R1: Dispose → публикация

Поток стадии (`using var file` в `WriteEntry`) закрывается при возврате из делегата `writeAt`. Вызов `Publish` выполняется ТОЛЬКО после успешного возврата `writeAt`, т.е. после Dispose потока. На Windows нельзя перенести открытый файл — это обеспечено.

### R6: tmp/bak в том же каталоге

`CreateStagedPath` и `RegisterTarget` генерируют суффиксы в том же каталоге, что и `fullPath`:
```csharp
string dir = Path.GetDirectoryName(fullPath) ?? string.Empty;
string candidate = fullPath + "." + suffix + ".tmp";
```
Тот же каталог ⇒ тот же том ⇒ rename без копирования (атомарный на NTFS/ext4).

## 4. Результаты прогонов

```
dotnet build LzmaSharp.sln -c Release --no-incremental
  → 0 ошибок, 67 предупреждений (baseline)

dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
  → 1701 passed / 0 failed / 0 skipped

dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
  → 226 passed / 0 failed / 0 skipped

dotnet test ... --filter "FullyQualifiedName~ZipStreamExtractorTransactional"
  → 2 passed

dotnet test ... --filter "FullyQualifiedName~Zip"
  → 1318 passed
```

## 5. Доказательства по DoD

### Публичный API не изменён

```
git diff -U0 -- src/Lzma.Core/Zip/ZipExtractor.cs src/Lzma.Core/Zip/ZipStreamExtractor.cs | grep -E "^\+.*(public |internal |enum )"
→ (пусто)
```

Новый файл `StagedExtractionJournal.cs` содержит только `internal`-типы (enum и sealed class). Методы `public` внутри `internal` класса недоступны извне сборки.

### Git-состояние

```
git diff --name-only
  → src/Lzma.Core/Zip/ZipExtractor.cs
  → src/Lzma.Core/Zip/ZipStreamExtractor.cs

git status --short
  → M src/Lzma.Core/Zip/ZipExtractor.cs
  → M src/Lzma.Core/Zip/ZipStreamExtractor.cs
  → ?? src/Lzma.Core/StagedExtractionJournal.cs

git diff --check
  → (пусто)
```

Три production-файла из allowlist. Коммит НЕ создан, push НЕ выполнен.

### Отсутствие *.tmp/*.bak после успешного извлечения

RED-тесты проверяют:
```csharp
Assert.Empty(Directory.GetFiles(dest, "*.tmp", SearchOption.AllDirectories));
Assert.Empty(Directory.GetFiles(dest, "*.bak", SearchOption.AllDirectories));
```
Оба теста зелёные → очистка работает.

### overwrite: false поведение сохранено

Все 1318 ZIP-тестов зелёные, включая `ZipExtractor.Tests.cs:65` и `ZipStreamExtractor.Tests.cs:96` (zip-slip).

## 6. Отклонения от spec-pack

Нет отклонений. Реализация соответствует spec-pack дословно.

Дополнительные члены `TrackUnpublishedStaged`, `RemoveUnpublishedStaged`, `TrackAttributeChange` добавлены для полноты контракта (§5.1) — они покрывают случай, когда staged-файл создан, но запись завершилась сбоем до `Publish`.

## 7. Остаточные ограничения и неясности

1. **7z-маршрут не покрыт** — это шаги B5/B6 (отдельный allowlist).
2. **AttributesChanged** — вид журнала существует, но в текущем ZIP-маршруте не применяется (backup-first rename переносит атрибуты). Платформенная проверка — шаг B6.
3. **Коллизия суффиксов** — при 16 попытках генерации (64 бита случайности) вероятность коллизии пренебрежимо мала, но не нулевая. В крайнем случае возвращается последний кандидат.
4. **Многопоточность** — журнал one-shot, не thread-safe (как и указано в spec-pack).
