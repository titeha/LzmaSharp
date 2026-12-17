# SPEC-PACK B5-RED — RED-тест `TX-EX-04` (7z: публикация folder-а после проверки)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Шаг ТЕСТОВЫЙ: production-код не менять. Все `file:line` и факты о фикстуре сверены тимлидом
> на HEAD `b675c7e`. Дизайн: `.agent/plans/security-remediation-2026-09-30/tasks/B1_SEC001_DESIGN_REPORT.md`
> §3.4 и §5.5 (спецификация `TX-EX-04`).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      b675c7e «Док: закрыть пробел Zip64-размеров и обновить факты прогонов»
Worktree:  CLEAN (HEAD == origin)
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1738 passed / 0 failed / 0 skipped,
           Lzma.Ui.Tests 226/0/0 (итого 1964); Rebuild — 0 ошибок, 67 уникальных предупреждений.
           CI run 39054975729 (440a7b2) и 39055429779 (b675c7e) — success на трёх ОС.
Файл 7z-декодера НЕ менялся с момента дизайна: git diff 009f2f5 HEAD -- SevenZipArchiveDecoder.cs
           SevenZipArchiveDecoder.SafeExtraction.cs SubstreamRoutingWriter.cs → пусто,
           поэтому все file:line из отчёта B1 действительны.
```

## 2. Цель шага

Зафиксировать блокирующим тестом целевой инвариант SEC-001 для **7z-маршрута** и показать, что
сегодня он нарушается: при извлечении с `overwrite: true` отказ операции обязан оставить прежние
байты **всех** затронутых файлов и не оставить временных/backup-файлов.

**Это RED-шаг:** тест обязан ПАДАТЬ на текущем коде по правильной причине (потеря прежних байт).
Подгонять тест под текущее поведение ЗАПРЕЩЕНО. Если тест неожиданно проходит или падает по другой
причине (дефект фикстуры/пути) — вернуть `BLOCKED` с фактическим текстом ошибки.

## 3. Allowlist (строго)

```text
tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs   — НОВЫЙ файл
.agent/reports/B5_RED_TX_EX_04_REPORT.md                               — отчёт (инкрементально)
```

Запрещено: менять `src/**` (включая `SevenZipArchiveDecoder*.cs`, `SubstreamRoutingWriter.cs`,
`StagedExtractionJournal.cs`), существующие тесты, csproj/sln, `.github/**`, `docs/**`,
план-файлы; добавлять package references и новые фикстуры; подавлять предупреждения;
создавать коммиты и выполнять push.

## 4. Механизм потери данных сегодня (сверено на HEAD b675c7e)

```text
SevenZipArchiveDecoder.cs:1086–1093  существующий файл && !overwrite → InvalidData;
                                     иначе TryPrepareExistingFileForOverwrite(fullPath)
                                     ← снятие атрибутов ДО успеха операции
SevenZipArchiveDecoder.cs:1096–1100  plan[i].Kind == ExtractEntryKind.EmptyFile →
                                     File.WriteAllBytes(fullPath, []) + createdFiles.Add(fullPath)
                                     ← ПУСТОЙ ФАЙЛ ПЕРЕЗАПИСЫВАЕТСЯ СРАЗУ, до декодирования
SevenZipArchiveDecoder.cs:1146–1148  new FileStream(fullPaths[i], FileMode.Create, FileAccess.Write)
                                     + openStreams.Add(fs) + createdFiles.Add(fullPaths[i])
                                     ← DATA-ФАЙЛЫ FOLDER-А ОБРЕЗАЮТСЯ ДО ПРОВЕРКИ
SevenZipArchiveDecoder.cs:1153       невыбранный подпоток → Segment(Stream.Null, …)
SevenZipArchiveDecoder.cs:1168       decodeFolder(folder, routing, folderProgress, token)
SevenZipArchiveDecoder.cs:1170–1175  маппинг SevenZipFolderDecodeResult → InvalidData/NotSupported/
                                     InternalError
SevenZipArchiveDecoder.cs:1178       if (!routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch)
                                       return InvalidData;      ← проверка ПОСЛЕ открытия конечных файлов
SevenZipArchiveDecoder.cs:1185–1188  finally { foreach (FileStream fs in openStreams) fs.Dispose(); }
SevenZipArchiveDecoder.cs:1193       committed = true
SevenZipArchiveDecoder.cs:1195–1211  finally при !committed: File.Delete(createdFiles[i]) в обратном
                                     порядке, затем Directory.Delete(createdDirs[i])
                                     ← прежние байты НЕ восстанавливаются, файлы удаляются
```

Итог на текущем коде: при неверном пароле `empty.bin` уже перезаписан пустым массивом (`:1098`),
data-файлы folder-а уже обрезаны (`:1146`), затем отказ (`:1170–1178`) и откат (`:1195–1211`)
удаляет их как «созданные» ⇒ прежние байты потеряны безвозвратно.

## 5. Фикстура и API (сверено)

```text
Фикстура:  tests/Lzma.Core.Tests/SevenZip/TestData/Real/aes_lzma2_solid_multifile_pwd_mhe_off.7z
           (реальный 7-Zip: AES-256 + LZMA2, ОДИН solid folder, несколько файлов)
Пароль:    "LzmaSharp-AES-Stage15"   (константа в
           tests/Lzma.Core.Tests/SevenZip/Crypto/SevenZipReal7zAesLzma2SolidMultiFile.Tests.cs:10)
Состав архива (там же, CreateExpectedFiles):
           "alpha.txt"      = UTF8("alpha alpha alpha alpha alpha\r\nsolid AES LZMA2 test payload A\r\n")
           "nested/beta.txt"= UTF8("beta beta beta beta beta\r\nsolid AES LZMA2 test payload B\r\n")
           "empty.bin"      = пустой (0 байт)
Известный факт: неверный пароль даёт SevenZipArchiveDecodeResult.InvalidData
           (существующий тест …SolidMultiFile.Tests.cs:59–70 — для DecodeToEntries)

Полная сигнатура извлечения на диск (SevenZipArchiveDecoder.cs:751–760):
  public static SevenZipArchiveDecodeResult ExtractToDirectory(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      string destinationDirectory,
      bool overwrite,
      out int bytesConsumed,
      IProgress<SevenZipProgress>? progress = null,
      System.Threading.CancellationToken token = default,
      IProgress<string>? currentFile = null,
      Func<string, bool>? shouldExtract = null)

Пароль/опции:  using SevenZipPassword password = SevenZipPassword.FromString("…");
               SevenZipDecodeOptions.WithPassword(password)

Helper загрузки фикстуры — образец из существующих тестов
(SevenZipReal7zAesCopy.Tests.cs:164–172), ВНИМАНИЕ к относительному пути: новый файл лежит
в tests/Lzma.Core.Tests/SevenZip/, поэтому путь "TestData/Real/…" (без "../"):

  private static byte[] ReadTestDataBytes(
      string relativePathFromSevenZipFolder,
      [CallerFilePath] string callerFile = "")
  {
    string dir = Path.GetDirectoryName(callerFile)!;
    string fullPath = Path.GetFullPath(Path.Combine(dir, relativePathFromSevenZipFolder));
    return File.ReadAllBytes(fullPath);
  }

Требуется using System.Runtime.CompilerServices; для [CallerFilePath].
Каталог назначения создаёт САМ тест (нужны sentinel-файлы), включая подкаталог nested.
```

## 6. Требуемые тесты

Новый файл `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs`,
namespace `Lzma.Core.Tests.SevenZip`, класс `SevenZipExtractTransactionalTests`.

### 6.1 Тест 1 — `Извлечь_Перезапись_НеверныйПароль_SolidFolder_ПрежниеБайтыВсехЧленовСохранены`

1. Прочитать фикстуру (`ReadTestDataBytes("TestData/Real/aes_lzma2_solid_multifile_pwd_mhe_off.7z")`).
2. Создать уникальный каталог назначения (образец `CreateTempRoot()` из соседних тестов:
   `Path.Combine(Path.GetTempPath(), "LzmaSharpTests", nameof(SevenZipExtractTransactionalTests), Guid…)`)
   и подкаталог `nested`.
3. Заранее создать в назначении **sentinel-файлы** для всех трёх членов архива:
   - `alpha.txt` = байты sentinel A;
   - `nested/beta.txt` = байты sentinel B;
   - `empty.bin` = байты sentinel C (НЕ пустые — именно это показывает, что текущий код
     перезаписывает его пустым массивом на `:1098` до всякой проверки).
   Sentinel-байты обязаны отличаться от содержимого архива: в setup утверждать
   `Assert.NotEqual(archiveAlphaBytes, sentinelA)` и т.д. (содержимое архива известно из §5).
4. Вызвать извлечение с **неверным** паролем и `overwrite: true`:
   ```csharp
   using SevenZipPassword wrong = SevenZipPassword.FromString("wrong-password");
   SevenZipArchiveDecodeResult result = SevenZipArchiveDecoder.ExtractToDirectory(
       archive, SevenZipDecodeOptions.WithPassword(wrong), dest, overwrite: true,
       bytesConsumed: out _);
   ```
5. Assertions (именно в этом порядке, ДО cleanup):
   - `Assert.NotEqual(SevenZipArchiveDecodeResult.Ok, result);` (фактически ожидается `InvalidData`;
     если вернётся другое значение — зафиксировать в отчёте как факт, утверждение оставить
     `NotEqual(Ok, …)`);
   - каждый из трёх sentinel-файлов существует и его байты равны sentinel
     (`Assert.True(File.Exists(…), "прежний файл удалён — потеря данных (SEC-001)")` +
     `Assert.Equal(sentinelX, File.ReadAllBytes(…))`);
   - остатков нет: `Assert.Empty(Directory.GetFiles(dest, "*.tmp", SearchOption.AllDirectories))`
     и то же для `"*.bak"`;
   - в назначении нет посторонних файлов: все найденные `Directory.GetFiles(dest, "*", AllDirectories)`
     — только три ожидаемых имени.
6. Cleanup в `finally`: удалить каталог назначения рекурсивно.

**Ожидаемое падение на текущем коде (RED):** `empty.bin` перезаписан пустым массивом (`:1098`),
`alpha.txt` и `nested/beta.txt` обрезаны (`:1146`) и затем удалены откатом (`:1195–1211`) ⇒
`Assert.True(File.Exists(…))` или `Assert.Equal(sentinelX, …)` падает с сообщением о потере данных.

### 6.2 Тест 2 — `Извлечь_Частичное_НеверныйПароль_ПрежниеБайтыВыбранногоЧленаСохранены`

То же, но с `shouldExtract: name => name == "alpha.txt"` (частичное извлечение: выбранный подпоток
идёт в файл, невыбранные — в `Stream.Null`, `:1153`). Sentinel создаётся только для `alpha.txt`;
утверждения: результат не `Ok`; `alpha.txt` сохраняет sentinel; остатков `*.tmp`/`*.bak` нет.
Цель — закрепить инвариант на маршруте частичного извлечения, который B5a обязан не сломать.

### 6.3 Обязательные свойства

- Оба теста детерминированы: фикстура реальная (из репозитория), отказ — неверный пароль.
- Тихий `return` запрещён; `Assert.Skip` не нужен (сценарий платформенно-независим).
- Никаких обращений к внешнему 7-Zip (это не interop-тест).
- XML-доки на класс и оба теста; в доках явно указать, что на текущем коде тесты падают
  и почему (ссылки на `:1098`, `:1146`, `:1195–1211`).
- Sentinel-байты генерировать детерминированно (`new Random(seed)` или явный массив),
  размеры — небольшие (десятки байт), но ОТЛИЧАЮЩИЕСЯ от содержимого архива.

## 7. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1738 passed + 2 failed**
      (всего 1740); падают ровно два новых теста. Привести фактические числа.
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Точечный прогон `--filter "FullyQualifiedName~SevenZipExtractTransactional"` → 2 failed,
      и в отчёт **скопирован фактический текст ошибок** (это RED-доказательство).
- [ ] Причина падения — потеря прежних байт (отсутствие файла или несовпадение sentinel),
      а не дефект фикстуры/пути/пароля: в отчёте показать, что чтение фикстуры и создание
      sentinel-файлов прошли (например, утверждения setup'а не падали).
- [ ] `git status --short` → только `?? tests/Lzma.Core.Tests/SevenZip/SevenZipExtractTransactional.Tests.cs`;
      `git diff --check` пусто; production-код не изменён; коммит НЕ создан, push НЕ выполнен.

## 8. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~SevenZipExtractTransactional"
```

## 9. Отчёт и финальный ответ

Отчёт `.agent/reports/B5_RED_TX_EX_04_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО**: «0. СТАТУС» первым,
сохранение после каждого раздела (в этой сессии несколько шагов погибли по таймауту — частичный
сохранённый отчёт ценнее полного, но не записанного). Разделы: 0 СТАТУС; 1 что добавлено
(файл, имена тестов); 2 фактический текст ошибок обоих тестов (RED-доказательство); 3 числа
прогонов по обоим проектам; 4 самопроверка по DoD; 5 отклонения от spec-pack; 6 неясности.

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B5-RED — TX-EX-04 (7z: прежние байты при отказе извлечения с перезаписью)
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; фактический текст ошибок; git status/diff)
5. SELF REVIEW: (почему падение — именно потеря байт, а не дефект fixture; что не менялось в production)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид
7. NEXT ACTION: (верификация тимлида → B5a: стадинг folder-а и публикация после проверки)
```

Язык отчёта и комментариев — русский; код, пути, идентификаторы, сигнатуры — в оригинале.
Если фикстура не находится, пароль не подходит или тест не падает по ожидаемой причине —
вернуть `BLOCKED` с фактическими данными, НЕ подгоняя тест.
