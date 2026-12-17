# SPEC-PACK CI-RED — устранить падения тестов на ubuntu/macos (без ослабления проверок)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все факты получены из лога CI (прислан владельцем) и чтением кода на HEAD `9d597be`.
> Цель — зелёный CI на трёх ОС **без тихих пропусков и без ослабления инвариантов**.

## 1. Факты CI (лог владельца, run `38773220694`, HEAD `a25a411`, ubuntu-latest)

```text
Lzma.Ui.Tests   : Failed: 4, Passed: 221, Skipped: 0, Total: 225
Lzma.Core.Tests : Failed: 0, Passed: 1697, Skipped: 0, Total: 1697
Сборка Release  : успешна на ubuntu/windows/macos
windows-latest  : success (те же тесты зелёные)
```

Упавшие тесты (ubuntu; на macos ожидается то же):

```text
1. Lzma.Ui.Tests.LzmaArchiveServiceWriteArchiveTests.WriteArchive_PublishFailure_PreservesExistingArchiveAndCleansStaging
2. Lzma.Ui.Tests.ArchiveEntryNamingTests.КореньСЗавершающимСлешем_НеЛомаетИмя
3. Lzma.Ui.Tests.ArchiveEntryNamingTests.Файл_ВКорнеПапки_ИмяПапкиПлюсФайл
4. Lzma.Ui.Tests.ArchiveEntryNamingTests.Файл_ВПодпапке_ОтносительныйПутьЧерезСлеш
```

Отдельный факт: на Windows `Lzma.Core.Tests` даёт **1699**, на Linux **1697** — разница в 2 теста
при `Skipped: 0`. Это надо объяснить (пункт C ниже): расхождение в числе выполненных тестов —
та же категория риска, что TST-001 (проверка не выполняется, но выглядит выполненной).

## 2. Диагноз A — три теста `ArchiveEntryNamingTests` (факт по коду)

Production (`src/Lzma.Ui/Services/ArchiveEntryNaming.cs`) платформенно-нейтрален:

```csharp
string root = rootFolderPath.TrimEnd('/', '\\');
string rootName = Path.GetFileName(root);
string relative = Path.GetRelativePath(root, fileFullPath).Replace('\\', '/');
return string.IsNullOrEmpty(rootName) ? relative : rootName + "/" + relative;
```

Тесты (`tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs:8,15,22`) подают **Windows-пути**:

```csharp
ArchiveEntryNaming.ForFileUnderFolder(@"C:\data\docs", @"C:\data\docs\a.txt")      // ждут "docs/a.txt"
ArchiveEntryNaming.ForFileUnderFolder(@"C:\data\docs", @"C:\data\docs\sub\deep\b.txt") // ждут "docs/sub/deep/b.txt"
ArchiveEntryNaming.ForFileUnderFolder(@"C:\data\docs\", @"C:\data\docs\sub\b.txt")  // ждут "docs/sub/b.txt"
```

На Linux `'\'` не является разделителем, поэтому `Path.GetFileName("C:\data\docs")` возвращает
всю строку, а `Path.GetRelativePath` трактует оба аргумента как относительные имена —
результат не совпадает с ожиданием. **Production-код для реального сценария корректен**
(в production пути приходят от текущей ОС), дефект — в платформенно-зависимых входных данных теста.

Требуемое решение (без ослабления): строить входные пути от текущей ОС, ожидание оставить тем же.
Образец:

```csharp
// Windows: C:\data\docs и C:\data\docs\a.txt ; POSIX: /data/docs и /data/docs/a.txt
string rootFolder = OperatingSystem.IsWindows() ? @"C:\data\docs" : "/data/docs";
string file = OperatingSystem.IsWindows() ? @"C:\data\docs\a.txt" : "/data/docs/a.txt";
Assert.Equal("docs/a.txt", ArchiveEntryNaming.ForFileUnderFolder(rootFolder, file));
```

Для теста с завершающим слешем — аналогично: `@"C:\data\docs\"` / `"/data/docs/"`.
Для вложенного пути — `@"C:\data\docs\sub\deep\b.txt"` / `"/data/docs/sub/deep/b.txt"`.

Дополнительно (усиление, не замена): добавить **один** новый тест на POSIX-вход с обратным
слешем в имени файла на Linux (имя файла может содержать `\`), чтобы зафиксировать:
`Replace('\\','/')` применяется к разделителям пути, а не к именам. Если реализация okaжется
некорректной для такого входа — **не чинить production в этом шаге**, а вернуть `BLOCKED`
с фактами: это отдельный шаг (production-изменение + RED).

## 3. Диагноз B — `WriteArchive_PublishFailure_PreservesExistingArchiveAndCleansStaging`

Тест (`tests/Lzma.Ui.Tests/LzmaArchiveServiceWriteArchiveTests.cs:76`) инъектирует отказ так:

```csharp
File.WriteAllBytes(destination, original);
File.SetAttributes(destination, FileAttributes.ReadOnly);
bool written = await service.WriteArchiveAsync(archive, destination);
Assert.False(written);                                  // ← падает на Linux
Assert.Equal(original, File.ReadAllBytes(destination));
Assert.Equal([destination], Directory.GetFiles(dir));
```

Публикация выполняется `StagedDestination.Commit` → `File.Move(staged, destination, overwrite: true)`.
На Windows перезапись read-only файла запрещена ⇒ отказ ⇒ `written == false`.
На POSIX `File.Move(overwrite:true)` — это unlink+rename, успех определяется правами **каталога**,
а не файла, поэтому read-only атрибут файла отказ не вызывает ⇒ `written == true` ⇒ падение assert.
Это платформенное различие семантики, а не дефект production-кода.

Требуемое решение: инъекция должна **действительно** вызывать отказ на текущей ОС.
- Windows: оставить `FileAttributes.ReadOnly` на файле.
- POSIX: лишить прав записи **каталог** назначения — `File.SetUnixFileMode(dir, UnixFileMode.UserRead |
  UnixFileMode.UserExecute)` (или эквивалент), затем в `finally` вернуть
  `UserRead | UserWrite | UserExecute`. Проверить, что отказ приводит к `written == false`,
  исходный архив байт-в-байт цел, staged-файлов в каталоге не осталось.
- Оба варианта обязаны сохранять те же три assert'а (инварианты не ослабляются).
- Если на POSIX отказ не воспроизводится и вторым способом — вернуть `BLOCKED` с фактическим
  поведением (не превращать тест в «всегда зелёный» и не отключать его).

Запрещено: `if (!OperatingSystem.IsWindows()) return;` и любые формы тихого пропуска
(это TST-001, с которым проект борется).

## 4. Диагноз C — разница 1699 (Windows) / 1697 (Linux) в `Lzma.Core.Tests`

Задача: назвать **два** теста, которые не выполняются на Linux, и причину (theory-данные,
условная компиляция, платформенный guard, фикстура). Метод:

```bash
# на Windows и на Linux собрать списки тестов и сравнить
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build -- --list-tests
# либо через TRX: сравнить набор testName
```

Требуемый результат: список двух тестов + причина + решение:
- если причина в платформенных входных данных — сделать тест платформенно-корректным (как в A);
- если тест проверяет Windows-специфику (reserved names, case collision, invalid characters,
  read-only overwrite) — он обязан быть **явно** помечен как Windows-only видимым способом
  (не тихим `return`): до миграции на xUnit v3 (`Assert.Skip`) использовать отдельный
  Windows-only тест-проект/трейт с фиксацией в отчёте и в `docs/TESTS_PLAN.md`, а не молчание;
- если причина в другом — `BLOCKED` с фактами.

## 5. Allowlist (строго)

```text
tests/Lzma.Ui.Tests/ArchiveEntryNamingTests.cs
tests/Lzma.Ui.Tests/LzmaArchiveServiceWriteArchiveTests.cs
tests/Lzma.Core.Tests/**          — только если пункт C потребует правки конкретного теста
docs/TESTS_PLAN.md                — только если потребуется зафиксировать Windows-only семантику
.agent/reports/CI_RED_REPORT.md   — отчёт (инкрементально)
```

Production-код (`src/**`) в этом шаге НЕ меняется. Если диагностика покажет production-дефект
(например, некорректная обработка `\` в именах на POSIX) — вернуть `BLOCKED`/отдельную находку:
production-фикс оформляется отдельным шагом со своим RED.

Запрещено: отключать/удалять тесты, добавлять тихие `return`, ослаблять assert'ы, создавать
коммиты, выполнять push, менять `.github/**`, csproj/sln.

## 6. Проверка (обязательна на двух ОС)

Локально Windows:

```bash
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
```

Локально Linux (WSL Ubuntu, готовит владелец; каталог доступен как `/mnt/w/Projects/Windows/LzmaSharp`):

```bash
wsl.exe -d Ubuntu-24.04 -- bash -lc "cd /mnt/w/Projects/Windows/LzmaSharp && export PATH=\$HOME/.dotnet:\$PATH && dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release && dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release"
```

DoD:

- [ ] На Linux и на Windows: `Lzma.Ui.Tests` — 0 failed, `Skipped: 0`; число passed одинаково
      на обеих ОС (или разница явно объяснена и задокументирована).
- [ ] `Lzma.Core.Tests` — 0 failed; число passed **одинаково** на Windows и Linux
      (разница 1699/1697 устранена или объяснена видимым способом).
- [ ] Ни один тест не отключён и не обходит проверку тихим `return`.
- [ ] Инварианты сохранены: в тесте B остались все три assert'а (written == false, байты целы,
      состав каталога); в тестах A ожидания по именам записей не изменены.
- [ ] Production-код не изменён (`git diff --name-only src/` пуст).
- [ ] Сборка: 0 ошибок; новых предупреждений нет (baseline 67 при Rebuild).
- [ ] Отчёт содержит: фактические выводы прогонов на двух ОС, список двух тестов из пункта C
      с причиной и принятым решением, список изменённых файлов.

## 7. Отчёт и финальный ответ

Отчёт `.agent/reports/CI_RED_REPORT.md` — инкрементально, раздел «0. СТАТУС» первым.
Разделы: 0 СТАТУС; 1 факты CI и что подтверждено локально; 2 правки по каждому тесту
(до/после); 3 пункт C — два теста и причина; 4 прогоны на двух ОС (фактические числа);
5 самопроверка по DoD; 6 находки вне scope (включая возможные production-дефекты).

Финальный ответ текстом:

```text
1. STATUS: DONE | BLOCKED
2. TASK: CI-RED — устранение падений на ubuntu/macos
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов Windows и Linux; git diff --name-only; git diff --check)
5. SELF REVIEW: (как сохранены инварианты; почему нет тихих skip; что осталось вне scope)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид после верификации
7. NEXT ACTION: (ожидание верификации тимлида; затем push и проверка CI на трёх ОС)
```
