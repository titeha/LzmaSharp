# SPEC-PACK B2 — RED-тесты `TX-EX-01`, `TX-EX-02` (ZIP stream, `overwrite: true`)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` сверены тимлидом на HEAD `8c13d93`. Шаг **тестовый**: production-код не менять.
> Решения владельца D1–D3 учтены: `.agent/plans/security-remediation-2026-09-30/tasks/B1_AMENDMENT_DECISIONS.md`.

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      8c13d93 «Док: зафиксировать дизайн SEC-001 (B1) и границу — реализация не начата»
Worktree:  CLEAN
Baseline:  Windows: Lzma.Core.Tests 1699/0/0, Lzma.Ui.Tests 226/0/0; Rebuild 0 ошибок,
           67 уникальных предупреждений. CI run 38817656320 (HEAD 8c13d93) — success на трёх ОС.
Фреймворк: xunit.v3 3.2.2 (доступен Assert.Skip), runner.visualstudio 3.1.4, Test.Sdk 17.14.1.
TFM:       Lzma.Core = net8.0 (библиотека), тесты = net10.0.
```

## 2. Цель шага

Написать **два RED-теста**, которые фиксируют целевой инвариант SEC-001 для ZIP stream-маршрута
и **падают на текущем коде** по правильной причине: прежние байты существующего файла теряются.

Целевой инвариант (утверждён владельцем, Q10 = а): при извлечении с `overwrite: true` отказ
операции (неверный пароль / повреждённые данные) обязан оставить прежние байты существующего
файла нетронутыми и не оставить временных/backup-файлов.

**Это RED-шаг:** тесты обязаны падать до фикса (B3). Подгонять тесты под текущее поведение
ЗАПРЕЩЕНО. Если тест unexpectedly проходит или падает по другой причине — вернуть `BLOCKED`
с фактическим текстом ошибки.

## 3. Allowlist (строго)

```text
tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs   — НОВЫЙ файл (единственная правка кода)
.agent/reports/B2_RED_TX_EX_01_02_REPORT.md                          — отчёт (инкрементально)
```

Запрещено: менять production-код (`src/**`), существующие тесты, csproj, sln, `.github/**`,
`docs/**`, план-файлы; создавать коммиты; выполнять push; подавлять предупреждения;
добавлять package references.

## 4. Точки отказа в текущем коде (сверено, HEAD `8c13d93`)

```text
src/Lzma.Core/Zip/ZipStreamExtractor.cs:33–41   сигнатура ExtractToDirectory(
                                                    Stream archive, IReadOnlyList<ZipStreamEntry> entries,
                                                    string destinationDirectory, bool overwrite = false,
                                                    IProgress<string>? currentFile = null,
                                                    CancellationToken token = default,
                                                    IProgress<SevenZipProgress>? progress = null,
                                                    byte[]? password = null)
src/Lzma.Core/Zip/ZipStreamExtractor.cs:55–60   вызов ZipExtractor.ExtractCore(...), делегат writeAt:
                                                  (i, fullPath) => WriteEntry(archive, entries[i], fullPath,
                                                                              token, progress, total, processed, password)
src/Lzma.Core/Zip/ZipStreamExtractor.cs:73      archive.Position = entry.LocalHeaderOffset
src/Lzma.Core/Zip/ZipStreamExtractor.cs:88–90   nameLen = local[26..28], extraLen = local[28..30],
                                                dataStart = LocalHeaderOffset + LocalHeaderSize + nameLen + extraLen
src/Lzma.Core/Zip/ZipStreamExtractor.cs:97      using var file = new FileStream(fullPath, FileMode.Create,
                                                                                 FileAccess.Write);
                                                ← ТОЧКА ПЕРВОЙ МУТАЦИИ: существующий файл ОБРЕЗАЕТСЯ
                                                  до проверки пароля/HMAC/CRC/метода
src/Lzma.Core/Zip/ZipStreamExtractor.cs:99–100  IsEncrypted → WriteEncryptedEntry(...)
src/Lzma.Core/Zip/ZipStreamExtractor.cs:104–108 Store: CompressedSize != UncompressedSize → InvalidData;
                                                иначе CopyStore(...)
src/Lzma.Core/Zip/ZipStreamExtractor.cs:111     Deflate → InflateToFile(...)
src/Lzma.Core/Zip/ZipStreamExtractor.cs:122–123 password is null → WrongPassword
src/Lzma.Core/Zip/ZipStreamExtractor.cs:139–142 TryDecrypt: WrongPassword → WrongPassword;
                                                прочее (HMAC/структура) → InvalidData
src/Lzma.Core/Zip/ZipStreamExtractor.cs:197     CopyStore: Crc32.Finalize(crc) != entry.Crc → InvalidData
src/Lzma.Core/Zip/ZipStreamExtractor.cs:220–223 InflateToFile: Decode != Ok || written != UncompressedSize
                                                → InvalidData; CRC != entry.Crc → InvalidData

src/Lzma.Core/Zip/ZipExtractor.cs:55            internal static ZipExtractResult ExtractCore(...)
src/Lzma.Core/Zip/ZipExtractor.cs:160–161       существующий файл && !overwrite → InvalidData
src/Lzma.Core/Zip/ZipExtractor.cs:163–164       TryPrepareExistingFileForOverwrite → при неудаче IOError
src/Lzma.Core/Zip/ZipExtractor.cs:172–175       createdFiles.Add(fullPath) ДО записи; writeAt(i, fullPath);
                                                written != Ok → return written
src/Lzma.Core/Zip/ZipExtractor.cs:185–192       finally при !committed: File.Delete(createdFiles[i])
                                                в обратном порядке ← ПОЧЕМУ ФАЙЛ ИСЧЕЗАЕТ ЦЕЛИКОМ
src/Lzma.Core/Zip/ZipExtractor.cs:202–213       OperationCanceledException → throw;
                                                IOException / UnauthorizedAccessException → IOError
```

**Механизм потери данных сегодня:** `:97` обрезает существующий файл, затем проверка пароля/CRC
возвращает отрицательный результат, `ExtractCore` идёт в `finally` (`:185–192`) и **удаляет**
файл как «созданный» (он попал в `createdFiles` на `:172`). Итог: прежних байт нет, файла нет.

## 5. Конвенции существующих тестов (соблюдать)

Образец — `tests/Lzma.Core.Tests/Zip/ZipStreamEncryption.Tests.cs`:

```csharp
using System.Text;
using Lzma.Core.Zip;
using Xunit;

namespace Lzma.Core.Tests.Zip;

public sealed class ZipStreamEncryptionTests
{
  private static ZipStreamingEntry F(string name, byte[] c)
      => new(name, c.LongLength, () => new MemoryStream(c, writable: false));

  private static string TempDir() => Path.Combine(Path.GetTempPath(), "lzs-zipenc-" + Guid.NewGuid().ToString("N"));
  ...
  finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
}
```

- Создание архива: `ZipStreamWriter.Write([F(name, bytes)], ms, progress: null, token: default,
  currentFile: null, maxDegreeOfParallelism: 0, password: password)` → `ZipWriteResult.Ok`.
- Чтение каталога: `ZipStreamReader.ReadCentralDirectory(read, out ZipStreamEntry[] entries)` → `ZipReadResult.Ok`.
- Извлечение: `ZipStreamExtractor.ExtractToDirectory(read, entries, dest, overwrite: true,
  currentFile: null, token: default, progress: null, password: pwd)`.
- Архив в тестах держат в `MemoryStream` (`new MemoryStream(archive, writable: false)`), он seekable —
  это требование `ExtractToDirectory` (`:43` проверяет `CanSeek`).
- Имена тестов — на русском, стиль проекта: `Метод_Условие_Ожидание`.
- XML-док на класс и тесты; cleanup в `finally`; assertions ДО cleanup.
- Тихий `return` из теста запрещён; при необходимости пропуска — `Assert.Skip("причина")`.

## 6. Тест 1 — `TX-EX-01`: неверный пароль, прежние байты обязаны уцелеть

Имя теста: `Извлечь_Перезапись_НеверныйПароль_ПрежниеБайтыСохранены_ИНетОстатков`

Сценарий (детерминированный, без production-seam):

1. Данные члена: `byte[] payload` — псевдослучайные байты фиксированного размера (например, 4096)
   от `new Random(11)` (чтобы член пошёл по Deflate-ветке, как в образце: шум → Store/Deflate
   выбирается writer-ом; для надёжности использовать ОДИН член и не зависеть от метода).
2. Пароль архива: `Encoding.UTF8.GetBytes("right-password")`.
3. Записать архив в `MemoryStream` через `ZipStreamWriter.Write([F("aes.bin", payload)], ms, ..., password: pwd)`;
   проверить `ZipWriteResult.Ok`; взять `byte[] archive = ms.ToArray()`.
4. Создать каталог назначения `dest = TempDir()`; **заранее** создать в нём `aes.bin` с sentinel-байтами:
   `byte[] sentinel` — ДРУГОЙ набор байт (например, от `new Random(7)`, размер тот же 4096),
   заполненный значением, отличным от payload (проверить `Assert.NotEqual(payload, sentinel)` в setup,
   чтобы тест не мог «пройти» случайно).
5. Прочитать каталог: `ZipStreamReader.ReadCentralDirectory` → `entries`.
6. Вызвать извлечение с **неверным** паролем и `overwrite: true`:
   `ZipStreamExtractor.ExtractToDirectory(read, entries, dest, overwrite: true, currentFile: null,
   token: default, progress: null, password: Encoding.UTF8.GetBytes("wrong-password"))`.
7. Assertions (именно в этом порядке, до cleanup):
   - `Assert.Equal(ZipExtractResult.WrongPassword, result);`
   - `Assert.True(File.Exists(target), "прежний файл удалён — потеря данных (SEC-001)");`
   - `Assert.Equal(sentinel, File.ReadAllBytes(target));` ← **главный инвариант**
   - остатков нет: `Assert.Empty(Directory.GetFiles(dest, "*.tmp", SearchOption.AllDirectories));`
     и `Assert.Empty(Directory.GetFiles(dest, "*.bak", SearchOption.AllDirectories));`
     (дополнительно: `Directory.GetFileSystemEntries(dest)` содержит ровно один элемент — `aes.bin`).

Ожидаемое падение на текущем коде (RED): файл `aes.bin` **удалён** rollback-ом (`ZipExtractor.cs:185–192`)
после того, как был обрезан на `ZipStreamExtractor.cs:97` → `Assert.True(File.Exists(...))` падает
с сообщением про потерю данных. Это и есть правильная RED-причина.

## 7. Тест 2 — `TX-EX-02`: верный пароль + повреждённые данные, прежние байты обязаны уцелеть

Имя теста: `Извлечь_Перезапись_ПовреждённыеДанные_ПрежниеБайтыСохранены_ИНетОстатков`

Сценарий:

1. Тот же архив с ОДНИМ зашифрованным членом `aes.bin` и паролем `right-password`.
2. **Инъекция повреждения** (детерминированная, в теле члена, не в заголовках):
   - прочитать каталог, взять `entries[0]`;
   - вычислить `dataStart` ТОЧНО как это делает production (`ZipStreamExtractor.cs:88–90`):
     ```csharp
     // archive — byte[] архива; LocalHeaderSize = 30
     int nameLen   = BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan((int)e.LocalHeaderOffset + 26, 2));
     int extraLen  = BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan((int)e.LocalHeaderOffset + 28, 2));
     long dataStart = e.LocalHeaderOffset + 30 + nameLen + extraLen;
     ```
     (`using System.Buffers.Binary;` — добавить в usings нового файла.)
   - испортить несколько байт в середине тела члена, НЕ меняя длины архива:
     ```csharp
     long mid = dataStart + Math.Max(1, e.CompressedSize / 2);
     for (int k = 0; k < 8 && mid + k < archive.LongLength; k++) archive[mid + k] ^= 0xFF;
     ```
   - Проверить в setup, что повреждение действительно попало в тело:
     `Assert.True(mid >= dataStart && mid < dataStart + e.CompressedSize);`
3. Sentinel-файл в назначении — как в тесте 1 (другой seed).
4. Извлечение с **верным** паролем и `overwrite: true`.
5. Assertions:
   - результат отрицательный и НЕ `Ok`:
     `Assert.NotEqual(ZipExtractResult.Ok, result);`
     (допустимые значения: `InvalidData` — HMAC/CRC/Deflate; при желании зафиксировать точнее —
     `Assert.Equal(ZipExtractResult.InvalidData, result)`, но тогда в отчёте привести фактическое
     значение; если фактически вернётся `WrongPassword` из-за повреждения верификатора пароля —
     это допустимо, зафиксировать в отчёте как факт и использовать `NotEqual(Ok, ...)`);
   - `Assert.True(File.Exists(target), "прежний файл удалён — потеря данных (SEC-001)");`
   - `Assert.Equal(sentinel, File.ReadAllBytes(target));`
   - остатков `*.tmp` / `*.bak` нет.

Ожидаемое падение на текущем коде (RED): то же — файл обрезан на `:97`, затем удалён rollback-ом.

## 8. Обязательные свойства обоих тестов

- Независимость: каждый тест создаёт свой архив, свой `dest`, свой sentinel; порядок запуска не важен.
- Cleanup в `finally`: `if (Directory.Exists(dest)) Directory.Delete(dest, true);`
- Никаких `Assert.Skip` — оба теста обязаны выполняться на всех ОС (платформенно-независимый сценарий).
- Никаких обращений к внешнему 7-Zip (это не interop-тест).
- Никаких новых хелперов в общих файлах: всё необходимое — внутри нового тестового файла
  (частные статические методы `F`, `TempDir`, `MakeFilled(seed, size)`).
- Код компилируется без новых предупреждений (baseline 67 уникальных при Rebuild не должен вырасти).

## 9. Критерии приёмки (DoD)

- [ ] Новый файл `tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs` содержит
      ровно два `[Fact]`-теста с указанными именами и XML-доками.
- [ ] `dotnet build LzmaSharp.sln -c Release` → 0 ошибок; предупреждений не больше baseline.
- [ ] Оба теста **ПАДАЮТ** на текущем коде, и причина падения — потеря прежних байт
      (`File.Exists` == false или байты не равны sentinel), а НЕ ошибка setup/fixture.
      В отчёте привести **фактический текст ошибки** каждого теста (скопировать, не пересказывать).
- [ ] Остальные тесты не сломаны: `dotnet test tests/Lzma.Core.Tests -c Release --no-build`
      → ожидается `1699 passed + 2 failed` (именно два новых падают); привести фактические числа.
      `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] `git diff --name-only` → только новый тестовый файл; `git diff --check` пусто;
      `git status --short` → только `?? tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs`.
- [ ] Коммит НЕ создан, push НЕ выполнен (коммит и решение о push — за тимлидом/владельцем).

## 10. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
```

Дополнительно — точечный запуск только новых тестов (чтобы получить текст ошибок):

```bash
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipStreamExtractorTransactional"
```

## 11. Отчёт и финальный ответ

Отчёт `.agent/reports/B2_RED_TX_EX_01_02_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО**: раздел «0. СТАТУС»
первым, сохранение после каждого раздела (в этой сессии шаги гибли по таймауту — отложенная запись
теряла результат). Разделы: 0 СТАТУС; 1 что добавлено (файл, имена тестов); 2 фактический текст
ошибки каждого теста (RED-доказательство); 3 числа прогонов (passed/failed/skipped по обоим
проектам); 4 самопроверка по DoD; 5 отклонения от spec-pack (если есть) с обоснованием;
6 неясности.

Финальный ответ текстом, на русском, строго по формату:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B2 — RED-тесты TX-EX-01/02 (ZIP stream, overwrite=true)
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; фактический текст ошибок RED; git status/diff)
5. SELF REVIEW: (почему падение — именно потеря байт, а не дефект fixture; что не менялось в production)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → B3 fix staged-записи → затем зелёный прогон)
```

Язык отчёта и комментариев — русский; код, пути, идентификаторы, сигнатуры — в оригинале.
Если якорь не находится дословно или тест не падает по ожидаемой причине — вернуть `BLOCKED`
с фактическими строками/текстом ошибки, НЕ подгонять тест под текущее поведение.
