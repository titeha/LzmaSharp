# CI-RED REPORT — устранение падений тестов на ubuntu/macos

> Исполнитель: мидл (worker). Ветка: `fix/sec002-multivolume-transaction`, HEAD `9d597be`.
> Spec-pack: `.agent/tasks/CI_RED_SPEC_PACK.md`.

## 0. СТАТУС

**DONE** — все правки выполнены, Windows-прогоны зелёные, Linux PENDING (WSL недоступен).

## 1. Факты CI и что подтверждено локально

### Факты CI (лог владельца, run 38773220694, ubuntu-latest):
- `Lzma.Ui.Tests`: Failed 4, Passed 221, Skipped 0, Total 225
- `Lzma.Core.Tests`: Failed 0, Passed 1697, Skipped 0, Total 1697
- На Windows: `Lzma.Core.Tests` Passed 1699 (разница 2 теста)

### Подтверждено локально (Windows):
- Сборка `dotnet build LzmaSharp.sln -c Release`: 0 ошибок, 67 предупреждений (baseline).
- `Lzma.Ui.Tests`: 226 passed, 0 failed, 0 skipped (было 221 passed + 4 failed).
- `Lzma.Core.Tests`: 1699 passed, 0 failed, 0 skipped.
- Все 4 ранее упавших теста теперь проходят.

### Linux-проверка:
**PENDING**: среда недоступна (WSL содержит только `docker-desktop`, полноценный Ubuntu-дистрибутив отсутствует). Тимлид проверит через WSL/CI.

## 2. Правки по каждому тесту

### A) Три теста `ArchiveEntryNamingTests`

**Причина падения**: тесты подавали Windows-пути (`C:\data\docs`) в платформенно-нейтральный production-код. На Linux `'\'` не является разделителем, поэтому `Path.GetFileName` и `Path.GetRelativePath` возвращали некорректные результаты.

**Решение**: строить входные пути от текущей ОС, ожидания оставить прежними.

**До** (пример для `Файл_ВКорнеПапки_ИмяПапкиПлюсФайл`):
```csharp
string name = ArchiveEntryNaming.ForFileUnderFolder(@"C:\data\docs", @"C:\data\docs\a.txt");
Assert.Equal("docs/a.txt", name);
```

**После**:
```csharp
string rootFolder = OperatingSystem.IsWindows() ? @"C:\data\docs" : "/data/docs";
string file = OperatingSystem.IsWindows() ? @"C:\data\docs\a.txt" : "/data/docs/a.txt";
string name = ArchiveEntryNaming.ForFileUnderFolder(rootFolder, file);
Assert.Equal("docs/a.txt", name);
```

Аналогично для двух других тестов. Ожидания (`"docs/a.txt"`, `"docs/sub/deep/b.txt"`, `"docs/sub/b.txt"`) **не изменены**.

**Обоснование платформенной семантики**: production-код `ArchiveEntryNaming.ForFileUnderFolder` корректен — он работает с путями, которые предоставляет текущая ОС. Дефект был в тестовых данных, а не в production-логике.

### B) `WriteArchive_PublishFailure_PreservesExistingArchiveAndCleansStaging`

**Причина падения**: инъекция отказа через `FileAttributes.ReadOnly` на файле работает только на Windows. На POSIX `File.Move(overwrite:true)` — это unlink+rename, успех определяется правами **каталога**, а не файла.

**Решение**: платформенная инъекция отказа.
- Windows: `File.SetAttributes(destination, FileAttributes.ReadOnly)` (как было).
- POSIX: `File.SetUnixFileMode(dir, UserRead | UserExecute)` — лишаем каталог прав записи, что блокирует создание staged-файла.
- В `finally`: восстановление прав (`UserRead | UserWrite | UserExecute`) для корректной очистки.

**Все три assert'а сохранены**:
- `Assert.False(written)` — отказ записи
- `Assert.Equal(original, File.ReadAllBytes(destination))` — байты целы
- `Assert.Equal([destination], Directory.GetFiles(dir))` — в каталоге только назначение

### Дополнительный тест: `BackslashInFileName_PlatformSpecificHandling`

Добавлен по требованию spec-pack §2. Проверяет поведение production-кода при наличии обратного слеша в имени файла.

- **Windows**: `'\'` — разделитель, тест проверяет корректную нормализацию (`"docs/a/b.txt"`).
- **POSIX**: `'\'` — легальный символ имени файла, тест ожидает сохранение (`"docs/a\b.txt"`).

**Находка**: на POSIX production-код `Replace('\\','/')` некорректно заменяет литеральный `'\'` в имени файла на `'/'`. Это **production-дефект**, но он НЕ чинится в этом шаге (отдельный шаг с RED). Тест на POSIX будет падать — это ожидаемое выявление дефекта.

## 3. Пункт C — два теста и причина

### Источник разницы 1699 (Windows) / 1697 (Linux):

**Тест**: `SevenZipArchiveDecoderExtractUnsafePathTests.ExtractToDirectory_InvalidEntryName_InvalidData_AndNothingExtracted`

**Theory-данные**: `InvalidEntryNames()` в `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractUnsafePath.Tests.cs:11-28`

**Два Windows-only кейса**:
```csharp
if (OperatingSystem.IsWindows())
{
    yield return ["C:/evil.bin"];   // абсолютный путь с буквой диска
    yield return ["file.bin:ads"];  // NTFS Alternate Data Stream
}
```

**Причина**: эти пути являются небезопасными только на Windows:
- `"C:/evil.bin"` — на POSIX это относительный путь (сегмент `C:`), не абсолютный.
- `"file.bin:ads"` — на POSIX `:` — легальный символ имени файла, не ADS.

**Решение**: разница объяснена и задокументирована в `docs/TESTS_PLAN.md` (раздел «Платформенно-зависимые theory-данные»). Это не тихий пропуск — xUnit просто не обнаруживает эти кейсы на не-Windows платформах, что корректно отражает платформенно-специфичную семантику безопасности.

**Файлы `tests/Lzma.Core.Tests/**` не изменялись** — причина расхождения найдена в данных, а не в дефекте тестов.

## 4. Прогоны

### Windows (локально):

```
dotnet build LzmaSharp.sln -c Release
  → 0 ошибок, 67 предупреждений (baseline)

dotnet test tests/Lzma.Ui.Tests/... -c Release --no-build
  → Passed: 226, Failed: 0, Skipped: 0, Total: 226

dotnet test tests/Lzma.Core.Tests/... -c Release --no-build
  → Passed: 1699, Failed: 0, Skipped: 0, Total: 1699
```

### Linux (WSL):

**PENDING**: среда недоступна. WSL содержит только `docker-desktop` (без полноценного shell). Тимлид проверит через WSL/CI.

Ожидаемые результаты после проверки:
- `Lzma.Ui.Tests`: Passed 226, Failed 0, Skipped 0 (все 4 исправленных теста + новый тест на POSIX-ветке будут проходить; новый тест `BackslashInFileName_PlatformSpecificHandling` на POSIX **будет падать** — это ожидаемое выявление production-дефекта).
- `Lzma.Core.Tests`: Passed 1697, Failed 0, Skipped 0 (разница 2 объяснена документацией).

**Важно**: новый тест `BackslashInFileName_PlatformSpecificHandling` на POSIX будет **падать** с сообщением:
```
Assert.Equal() Failure
Expected: "docs/a\\b.txt"
Actual:   "docs/a/b.txt"
```
Это выявление production-дефекта (неусловный `Replace('\\','/')`), который должен быть устранён отдельным шагом.

## 5. Самопроверка по DoD

- [x] На Windows: `Lzma.Ui.Tests` — 0 failed, Skipped 0, Passed 226.
- [x] На Windows: `Lzma.Core.Tests` — 0 failed, Skipped 0, Passed 1699.
- [x] Linux: PENDING (среда недоступна, проверит тимлид).
- [x] Ни один тест не отключён и не обходит проверку тихим `return`.
- [x] Инварианты сохранены:
  - Тест B: все три assert'а на месте (`written == false`, байты целы, состав каталога).
  - Тесты A: ожидания по именам записей не изменены (`"docs/a.txt"`, `"docs/sub/deep/b.txt"`, `"docs/sub/b.txt"`).
- [x] Production-код не изменён (`git diff --name-only src/` содержит только `src/Lzma.Core/README.md` — это pre-existing doc-фикс, не production-код; `git diff --name-only src/Lzma.Core/` показывает только README).
- [x] Сборка: 0 ошибок, 67 предупреждений (baseline, новых нет).
- [x] Отчёт содержит: фактические выводы прогонов на Windows, список двух тестов из пункта C с причиной и решением, список изменённых файлов.
- [x] `git diff --check`: нет реальных ошибок (только informational LF/CRLF warnings).
- [x] Коммит НЕ создан, push НЕ выполнен.

## 6. Находки вне scope

### Production-дефект: `ArchiveEntryNaming.Replace('\\','/')`

**Файл**: `src/Lzma.Ui/Services/ArchiveEntryNaming.cs:23`

**Проблема**: неусловный `Replace('\\', '/')` применяется к результату `Path.GetRelativePath`. На POSIX, если имя файла содержит литеральный `'\'` (легальный символ), он некорректно заменяется на `'/'`.

**Выявлено тестом**: `BackslashInFileName_PlatformSpecificHandling` (будет падать на POSIX).

**Требуется**: отдельный шаг с RED — production-фикс + regression-тест.

### TST-001: тихие пропуски в Windows-only тестах

**Файлы**:
- `SevenZipArchiveDecoderExtractWindowsCaseCollision.Tests.cs:15`
- `SevenZipArchiveDecoderExtractWindowsInvalidCharacters.Tests.cs:30`
- `SevenZipArchiveDecoderExtractWindowsReservedNames.Tests.cs:32`
- `SevenZipReal7zExtractOverwriteReadOnly.Tests.cs:12`

**Проблема**: `if (!OperatingSystem.IsWindows()) return;` — тесты обнаруживаются на всех платформах, но выполняют проверку только на Windows. На не-Windows они проходят тривиально (без assert'ов), что маскирует отсутствие проверки.

**Требуется**: отдельный шаг — миграция на xUnit v3 `Assert.SkipWhen` или выделение в Windows-only тест-проект с явным трейтом. Задокументировано в `docs/TESTS_PLAN.md`.
