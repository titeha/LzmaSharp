# SPEC-PACK B3 — Fix: staged-запись, публикация и откат в ZIP-маршруте (SEC-001)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Это PRODUCTION-шаг. Все `file:line` сверены тимлидом на HEAD `d69a5a6` (файлы прочитаны целиком).
> Дизайн: `.agent/plans/security-remediation-2026-09-30/tasks/B1_SEC001_DESIGN_REPORT.md` (§3.1–§3.6)
> + решения владельца `.agent/plans/security-remediation-2026-09-30/tasks/B1_AMENDMENT_DECISIONS.md`
> + вердикт архитектора `.agent/plans/security-remediation-2026-09-30/review/REVIEWER_B1_DESIGN.md` (§4, R1–R8).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      d69a5a6 «Тесты: RED для SEC-001 — прежние байты теряются при отказе извлечения с перезаписью»
           (ЛОКАЛЬНЫЙ, push задержан до зелёного состояния этого шага)
Worktree:  CLEAN
Baseline:  НАМЕРЕННО КРАСНЫЙ: Lzma.Core.Tests 1699 passed + 2 failed (RED-тесты TX-EX-01/02),
           Lzma.Ui.Tests 226/0/0, Rebuild 0 ошибок, 67 уникальных предупреждений.
Цель шага: 1701 passed / 0 failed / 0 skipped в Lzma.Core.Tests, 226/0/0 в Lzma.Ui.Tests,
           0 ошибок сборки, предупреждений не больше baseline (67).
TFM:       Lzma.Core = net8.0 ⇒ любое используемое API должно существовать в net8.0.
```

## 2. Цель шага (один reason for change)

Устранить потерю прежних байт в ZIP-маршруте извлечения: запись идёт во временный файл рядом с
назначением, публикация выполняется только после успешной проверки и закрытия потока, при любом
контролируемом отказе выполняется откат ВСЕЙ операции с восстановлением прежних байт.

Уровень гарантии утверждён владельцем (Q10 = а) и не пересматривается:
**per-file staging + публикация после проверки + whole-operation rollback**.

## 3. Allowlist (строго)

```text
src/Lzma.Core/StagedExtractionJournal.cs      — НОВЫЙ файл (internal-тип, общая механика)
src/Lzma.Core/Zip/ZipExtractor.cs             — правка ExtractCore (215 строк сейчас)
src/Lzma.Core/Zip/ZipStreamExtractor.cs       — правка WriteEntry: открытие потока на staged-пути (265 строк)
.agent/reports/B3_ZIP_STAGED_FIX_REPORT.md    — отчёт (инкрементально)
```

Разрешено также обновлять XML-документацию **только в перечисленных production-файлах**
(правило doc-sync для затронутого API).

Запрещено: менять 7z-маршрут (`SevenZipArchiveDecoder*.cs` — это шаги B5/B6), `SafeExtraction.cs`,
enum'ы и любой публичный API (это шаг B3b), `src/Lzma.Ui/**`, тесты (включая RED-тесты B2),
csproj/sln, `.github/**`, `docs/**`, план-файлы; добавлять package references; подавлять
предупреждения; создавать коммиты и выполнять push.

## 4. Line map (сверено на HEAD d69a5a6)

### 4.1 `src/Lzma.Core/Zip/ZipExtractor.cs` (215 строк)

```text
:27–48   public static ZipExtractResult ExtractToDirectory(IReadOnlyList<ZipEntry>, string, bool,
         IProgress<string>?, CancellationToken)  — in-memory маршрут; делегат writeAt:
:40–44     (i, fullPath) => { File.WriteAllBytes(fullPath, entries[i].Bytes); return Ok; }
:55–214  internal static ZipExtractResult ExtractCore(int count, Func<int,string> nameAt,
         Func<int,bool> isDirAt, Func<int,string,ZipExtractResult> writeAt,
         string destinationDirectory, bool overwrite, IProgress<string>? currentFile,
         CancellationToken token)
:66–67   destinationDirectory is null → InvalidData
:70      root = Path.GetFullPath(destinationDirectory)
:72–77   cmp / pathComparer — платформенно-зависимое сравнение (Windows: OrdinalIgnoreCase)
:79–81   File.Exists(root) → InvalidData; HasFileOnDirectoryPath(root, cmp) → InvalidData
:83–85   rootWithSep
:89–100  предварительная валидация ВСЕХ путей: TryBuildSafePath + дубли (seen) → InvalidData;
         fullPaths[i] = fp                       ← ОСТАВИТЬ БЕЗ ИЗМЕНЕНИЙ
:102–104 var createdDirs = new List<string>(); var createdFiles = new List<string>(); bool committed
:106–110 создание root, если отсутствует (+ createdDirs.Add(root))
:112–127 local function CreateDirsTracked(string directory) — стек недостающих уровней,
         Directory.CreateDirectory + createdDirs.Add(d)
:129–179 основной цикл по i:
:131       token.ThrowIfCancellationRequested()
:135–143   isDirAt(i): HasFileOnPath(..., includeSelf: true) → InvalidData; CreateDirsTracked; continue
:145–147   dir = Path.GetDirectoryName(fullPath); null → InvalidData
:150–151   HasFileOnPath(root, fullPath, includeSelf: false) → InvalidData
:154–155   Directory.Exists(fullPath) → InvalidData
:157–165   File.Exists(fullPath): !overwrite → InvalidData;
:163–164     TryPrepareExistingFileForOverwrite(fullPath) → при неудаче IOError   ← УДАЛИТЬ (см. §5.4)
:167       CreateDirsTracked(dir)
:169       currentFile?.Report(nameAt(i))
:172       createdFiles.Add(fullPath)          ← ДО записи; причина удаления прежнего файла при откате
:173       ZipExtractResult written = writeAt(i, fullPath)   ← передать STAGED-путь (см. §5.2)
:174–175   written != Ok → return written
:178–179   committed = true; return Ok
:181–200 finally при !committed: удаление createdFiles (обратный порядок, per-item catch
         IOException/UnauthorizedAccessException), затем createdDirs (обратный порядок)
:202–213 граница ошибок: OperationCanceledException → throw; IOException → IOError;
         UnauthorizedAccessException → IOError
```

### 4.2 `src/Lzma.Core/Zip/ZipStreamExtractor.cs` (265 строк)

```text
:33–65   public static ZipExtractResult ExtractToDirectory(Stream archive,
         IReadOnlyList<ZipStreamEntry> entries, string destinationDirectory, bool overwrite = false,
         IProgress<string>? currentFile = null, CancellationToken token = default,
         IProgress<SevenZipProgress>? progress = null, byte[]? password = null)
:43–44   archive is null || !CanSeek || !CanRead || entries is null → InvalidData
:46–50   total (сумма UncompressedSize не-каталогов)
:53      long[] processed = [0]
:55–64   вызов ZipExtractor.ExtractCore(...); делегат writeAt:
:59        (i, fullPath) => WriteEntry(archive, entries[i], fullPath, token, progress, total,
                                      processed, password)
:68–115  private static ZipExtractResult WriteEntry(Stream archive, ZipStreamEntry entry,
         string fullPath, CancellationToken token, IProgress<SevenZipProgress>? progress,
         long total, long[] processed, byte[]? password)
:73      archive.Position = entry.LocalHeaderOffset
:75–83   чтение локального заголовка (stackalloc 30), EndOfStreamException → InvalidData
:85–86   проверка LocalFileSignature (0x04034b50)
:88–90   nameLen (offset 26), extraLen (offset 28), dataStart = LocalHeaderOffset + 30 + nameLen + extraLen
:92–93   dataStart + CompressedSize > archive.Length → InvalidData
:95      archive.Position = dataStart
:97      using var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write);
         ← ЕДИНСТВЕННАЯ ТОЧКА ПЕРВОЙ МУТАЦИИ: заменить fullPath на staged-путь (параметр уже
           приходит из ExtractCore, поэтому правка заключается в корректной передаче имени)
:99–100  IsEncrypted → WriteEncryptedEntry(archive, entry, file, password, progress, total, processed)
:102–109 MethodStore: CompressedSize != UncompressedSize → InvalidData; иначе CopyStore(...)
:111–112 MethodDeflate → InflateToFile(...)
:113     прочие методы → InvalidData
:118–169 WriteEncryptedEntry: :122–123 password is null → WrongPassword; :125–126 >2 ГиБ → InvalidData;
         :131–136 ReadExactly члена, EndOfStreamException → InvalidData; :138–142 TryDecrypt →
         WrongPassword / InvalidData (HMAC); :146–155 Store: запись + прогресс; :157–167 Deflate:
         Decode → InvalidData при !Ok или written != UncompressedSize
:172–198 CopyStore: :182 token.ThrowIfCancellationRequested(); :186 read <= 0 → InvalidData;
         :188–189 crc + file.Write; :197 Crc32.Finalize(crc) != entry.Crc → InvalidData
:201–225 InflateToFile: :210 Crc32WriteStream(file, ...); :214 Decode(archive, CompressedSize, crcStream);
         :216–219 EndOfStreamException → InvalidData; :221–222 !Ok || written != UncompressedSize →
         InvalidData; :224 CurrentCrc != entry.Crc → InvalidData
:227–265 private sealed class Crc32WriteStream(Stream inner, IProgress<SevenZipProgress>?, long total,
         long[] processed) : Stream   — write-through CRC + прогресс; :250 Flush → inner.Flush()
```

### 4.3 Смежные факты (сверено)

```text
Вызовы ExtractCore: только ZipExtractor.cs:36 и ZipStreamExtractor.cs:55 (тесты его не вызывают)
  ⇒ изменение контракта делегата writeAt локализовано двумя файлами.
TryPrepareExistingFileForOverwrite: определение SevenZipArchiveDecoder.SafeExtraction.cs:29;
  вызовы — SevenZipArchiveDecoder.cs:1091 (7z-маршрут, НЕ ТРОГАТЬ в B3) и ZipExtractor.cs:163
  (ZIP-маршрут — в B3 вызов убирается, метод остаётся для 7z).
ZIP-тесты с overwrite: true — только новые RED-тесты B2
  (tests/Lzma.Core.Tests/Zip/ZipStreamExtractorTransactional.Tests.cs:76, :158)
  ⇒ существующие тесты не проверяют сценарий «перезапись + отказ», регресс-риск низкий.
Assert.False(File.Exists(...)) в ZIP-тестах: ZipExtractor.Tests.cs:65 и ZipStreamExtractor.Tests.cs:96
  — оба про zip-slip (evil.txt СОЗДАЁТСЯ ВНЕ root); стадинг пишет tmp только внутри root,
  поэтому эти проверки обязаны остаться зелёными.
InternalsVisibleTo: src/Lzma.Core/Lzma.Core.csproj:36 → internal-типы доступны Lzma.Core.Tests.
Структура src/Lzma.Core: BZip2, Checksums, Crypto, Deflate, Lzma1, Lzma2, Ppmd, SevenZip, Zip,
  LzmaProgress.cs (корневой файл) ⇒ размещение нового внутреннего типа в КОРНЕ проекта
  (namespace Lzma.Core) соответствует существующей конвенции и не требует новых using
  во вложенных пространствах имён Lzma.Core.Zip / Lzma.Core.SevenZip.
```

## 5. Требуемая реализация

### 5.1 Новый internal-тип `StagedExtractionJournal`

Файл `src/Lzma.Core/StagedExtractionJournal.cs`, `namespace Lzma.Core`, видимость `internal`.
Тип владеет ТОЛЬКО механикой стадии/журнала/публикации/отката/очистки и ничего не знает про
декодирование, CRC, пароли и форматы архивов. Lifetime — одна операция извлечения (one-shot,
не thread-safe; та же дисциплина, что `StagedVolumeSet` в `src/Lzma.Ui`).

Обязательные члены (имена — рекомендация, семантика — требование):

```csharp
internal enum StagedEntryKind { CreatedNew, Replaced, CreatedDir, AttributesChanged }

internal sealed class StagedExtractionJournal
{
  // Создаёт staged-путь РЯДОМ с конечным (тот же каталог ⇒ тот же том ⇒ rename без копирования):
  //   {fullPath}.{16 hex}.tmp
  // 16 hex = 64 бита случайности; при коллизии (File.Exists) — повторная генерация.
  public string CreateStagedPath(string fullPath);

  // Регистрация созданного каталога (для отката в обратном порядке).
  public void TrackCreatedDirectory(string directory);

  // Регистрация элемента перед публикацией: если конечный файл существует — Replaced (нужен backup),
  // иначе CreatedNew. Возвращает backup-путь {fullPath}.{16 hex}.bak для Replaced (или null).
  // ВАЖНО: существование файла проверяется здесь, а не «на глаз» вызывающим.
  public StagedEntryKind RegisterTarget(string fullPath, out string? backupPath);

  // Публикация ОДНОГО элемента: порядок обязателен —
  //   1) если есть прежний файл: File.Move(final → bak)   (атрибуты, включая ReadOnly, переносятся)
  //   2) File.Move(staged → final)                        (цель уже свободна)
  // Вызывается ТОЛЬКО после успешной записи и Dispose потока стадии (требование R1).
  public void Publish(string stagedPath, string fullPath);

  // Точка фиксации: после успешной публикации всех элементов.
  public void Commit();

  // Best-effort удаление .bak/.tmp после Commit; отказ НЕ отменяет успех операции (семантика M4B).
  public void CleanupAfterCommit();

  // Откат ВСЕЙ операции: обратный порядок журнала, per-item catch, первичный результат сохраняется.
  // Порядок действий:
  //   a) опубликованные CreatedNew — удалить;
  //   b) Replaced — удалить опубликованный новый файл, затем File.Move(bak → final)
  //      (восстанавливает и байты, и атрибуты);
  //   c) неопубликованные staged-файлы — удалить;
  //   d) CreatedDir — удалить в обратном порядке (только пустые);
  //   e) AttributesChanged — восстановить исходное значение (fallback, см. §5.5).
  // Файл, существовавший до операции и НЕ имеющий backup, не удаляется НИКОГДА.
  public void Rollback();
}
```

Требования к коду helper'а:
- все файловые операции отката/очистки — per-item `try/catch (IOException) / catch (UnauthorizedAccessException)`,
  откат не должен ронять первичный результат;
- никакого «лечения» потери байт дополнительными catch: если backup не создан, прежний файл не трогаем;
- `Rollback()` и `CleanupAfterCommit()` идемпотентны по последствию (повторный вызов не ломает ФС);
- после `Commit()` вызов `Rollback()` не выполняется (one-shot);
- XML-доки на тип и публичные внутри проекта члены (стиль файла `LzmaProgress.cs`/проекта).

### 5.2 Изменения в `ZipExtractor.ExtractCore` (:55–214)

1. **Делегат `writeAt` получает staged-путь, а не конечный.** Сигнатуру не менять
   (`Func<int, string, ZipExtractResult>`), но передавать в него путь стадии; конечный путь
   журнал хранит сам. Оба существующих вызова (`:40–44` in-memory и `:59` stream) правки не требуют,
   кроме семантики параметра (имя параметра в лямбдах переименовать в `stagedPath` для читаемости).
2. **Убрать `createdFiles`** (:102, :172) и удаление файлов в `finally` (:185–192): их заменяет журнал.
   `createdDirs` заменить на `TrackCreatedDirectory` журнала (:106–110, :112–127 сохраняют логику
   создания, но регистрируют в журнале).
3. **Убрать вызов `TryPrepareExistingFileForOverwrite`** (:163–164). Обоснование (измерено,
   `.agent/evidence/PLATFORM_PROBES_2026-10-15.md` §2): rename файла с атрибутом ReadOnly на Windows
   работает в обе стороны, байты и атрибуты сохраняются, поэтому снятие атрибутов до успеха не нужно
   и является преждевременной мутацией. Метод в `SafeExtraction.cs` остаётся (его использует 7z-маршрут).
4. **Стадия:** для каждого файла — `CreateStagedPath(fullPath)`, `CreateDirsTracked(dir)`,
   `writeAt(i, stagedPath)`; при `written != Ok` — немедленный выход (откат выполнится в finally).
5. **Публикация:** сразу после успешного `writeAt` для элемента (поток стадии к этому моменту
   закрыт — `using` внутри `WriteEntry`/`WriteAllBytes`), вызвать `RegisterTarget` + `Publish`.
   Порядок «сначала валидация и запись всех путей (:89–100), затем публикация по мере успеха»
   сохраняет существующее свойство: отказ по любому элементу откатывает всю операцию.
6. **Commit point:** после успешной публикации всех элементов — `Commit()`, затем
   `CleanupAfterCommit()`; отказ очистки НЕ меняет возвращаемый `Ok`.
7. **Откат:** `finally` при `!committed` вызывает `journal.Rollback()` вместо текущего удаления.
8. **Граница ошибок (:202–213) сохраняется дословно:** `OperationCanceledException` пробрасывается,
   `IOException`/`UnauthorizedAccessException` → `IOError`. Маппинг отрицательных результатов
   (`WrongPassword`, `InvalidData`) не меняется; enum не расширяется (это B3b).
9. **Поведение при `overwrite: false` не меняется:** существующий файл → `InvalidData` до любой мутации
   (:157–162 остаются как есть).

### 5.3 Изменения в `ZipStreamExtractor.WriteEntry` (:68–115)

- `:97` — `FileStream` открывается на том пути, который передан из `ExtractCore` (теперь staged).
  Правка минимальна: переименовать параметр `fullPath` → `stagedPath` (и в `:68–70`, и в теле),
  чтобы имя не врало; `FileMode.Create` сохраняется (staged-файл создаётся заново).
- Проверки и порядок возврата результатов (`:99–113`, `WriteEncryptedEntry`, `CopyStore`,
  `InflateToFile`, `Crc32WriteStream`) НЕ меняются: они уже выполняются до публикации.
- Поток обязан быть закрыт до публикации: `using var file` (:97) обеспечивает это, так как
  `WriteEntry` возвращает управление до вызова `Publish` в `ExtractCore`. Проверить, что
  `Crc32WriteStream` (:227–265) не удерживает `inner` после возврата (он не Dispose-ится явно —
  достаточно закрытия `FileStream`; если потребуется `Flush`, добавить его до возврата, НЕ меняя
  семантику CRC).

### 5.4 Что запрещено менять

- 7z-маршрут и `SafeExtraction.cs` (шаги B5/B6);
- enum'ы, публичные сигнатуры, `src/Lzma.Ui/**` (B3b/B8);
- предварительную валидацию путей (:89–100) и проверки конфликтов ФС (:135–155) — они остаются
  строго ДО первой мутации;
- прогресс/отчёты `currentFile?.Report(...)` (:169) и `progress?.Report(...)` — поведение UI не меняется;
- RED-тесты B2 (подгонка тестов под код запрещена).

### 5.5 Fallback `AttributesChanged`

В основном пути не используется (backup-first rename переносит атрибуты вместе с файлом).
Вид журнала обязан существовать и уметь восстановить исходное значение атрибутов; применять его
разрешено ТОЛЬКО если `File.Move(final → bak)` отказал из-за атрибута/прав. В B3 достаточно
реализовать поддержку вида в журнале; платформенная проверка (`capability-probe`) — шаг B6.

## 6. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release` → 0 ошибок; Rebuild → не больше 67 уникальных
      предупреждений (новые перечислить и объяснить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build` →
      **1701 passed / 0 failed / 0 skipped** (RED-тесты TX-EX-01/02 стали зелёными).
- [ ] `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build` → 226/0/0.
- [ ] Доказать, что тесты не «позеленели случайно»: привести в отчёте текст утверждений RED-тестов
      (инвариант `Assert.Equal(sentinel, File.ReadAllBytes(target))` и отсутствие `*.tmp`/`*.bak`)
      и подтвердить, что production-правки относятся только к стадии/публикации/откату.
- [ ] В каталоге назначения после успешного извлечения НЕ остаётся `*.tmp`/`*.bak`
      (проверяется существующими тестами и RED-тестами; при необходимости привести вывод
      точечного прогона).
- [ ] `git diff --name-only` → только три production-файла из allowlist (один из них новый);
      `git diff --check` пусто; коммит НЕ создан; push НЕ выполнен.
- [ ] Публичный API не изменился: `git diff` не содержит правок сигнатур `public`-членов и enum'ов
      (подтвердить grep-ом по диффу: `git diff -U0 | grep -E "^\+.*public |^\+.*enum "`).
- [ ] `overwrite: false` поведение сохранено (существующие тесты зелёные, включая
      `ZipExtractor.Tests.cs:65`, `ZipStreamExtractor.Tests.cs:96`).

## 7. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --check
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |internal |enum )" | head -40
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~ZipStreamExtractorTransactional"
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build \
  --filter "FullyQualifiedName~Zip"
```

## 8. Отчёт и финальный ответ

Отчёт `.agent/reports/B3_ZIP_STAGED_FIX_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО**: «0. СТАТУС» первым,
сохранение после каждого раздела (в этой сессии шаги гибли по таймауту — частичный сохранённый
отчёт ценнее полного, но не записанного). Разделы: 0 СТАТУС; 1 что изменено по файлам (кратко,
со ссылками на строки); 2 контракт `StagedExtractionJournal` (как реализован, порядок операций);
3 как обеспечен порядок «Dispose → публикация» (R1) и «tmp/bak в том же каталоге» (R6);
4 результаты прогонов (фактические числа); 5 доказательства по DoD (включая grep по public/enum);
6 отклонения от spec-pack с обоснованием; 7 остаточные ограничения и неясности.

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B3 — staged-запись + публикация + откат в ZIP-маршруте
3. CHANGED FILES:
4. VERIFICATION: (фактические числа прогонов; grep public/enum; git diff --name-only; git diff --check)
5. SELF REVIEW: (какие инварианты обеспечены; что НЕ менялось; где остались риски)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид (B2+B3 одним хвостом)
7. NEXT ACTION: (верификация тимлида → кросс-семейное ревью диффа → коммит → push → CI на трёх ОС)
```

Язык отчёта и комментариев — русский; код, пути, идентификаторы, сигнатуры — в оригинале.
Если якорь не совпадает дословно или требуется правка вне allowlist — вернуть `BLOCKED`
с фактическими строками и причиной, НЕ расширять scope самостоятельно.
