# SPEC-PACK B4b — валидация отрицательных Zip64-размеров (недоверенный заголовок)

> Выдан тимлидом (`qwen3.8-max`) исполнителю роли **мидл** (`qwen-token-plan-individual/qwen3.7-plus`).
> Все `file:line` сверены тимлидом на HEAD `c2581a1`. Шаг PRODUCTION (один файл) + тесты.
> Найден ревью B3b-1: `ZipStreamReader.cs:283` приводит `UInt64` к `long` без проверки диапазона,
> поэтому Zip64-значение ≥ 2^63 даёт отрицательный размер. Это отдельный reason for change
> от шага B3b-1 (там защита — насыщение суммы в pre-flight, здесь — отклонение битых метаданных).

## 1. Состояние репозитория

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     fix/sec002-multivolume-transaction
HEAD:      c2581a1 «Док: отразить покрытие отката in-memory и фактические числа тестов»
Worktree:  CLEAN (HEAD == origin)
Baseline:  ЗЕЛЁНЫЙ. Windows: Lzma.Core.Tests 1735 passed / 0 failed / 0 skipped,
           Lzma.Ui.Tests 226/0/0 (итого 1961); Rebuild — 0 ошибок, 67 уникальных предупреждений.
           CI run 39053033743 (6dceae5) и 39053444167 (c2581a1) — success на трёх ОС.
TFM:       Lzma.Core = net8.0, тесты = net10.0.
```

## 2. Дефект и цель шага

В `TryApplyZip64Extra` три значения читаются из недоверенного заголовка архива и приводятся
к `long` **без проверки знака**. Zip64-значение ≥ 2^63 (например `0xFFFFFFFFFFFFFFFF`) даёт
отрицательное число, которое дальше используется как размер/смещение.

Последствия сегодня: отрицательный `UncompressedSize` уходит в `sizeAt` pre-flight проверки
(шаг B3b-1 уже отбрасывает неположительные слагаемые, поэтому ложного отказа нет) и в сравнение
`written != entry.UncompressedSize` в `ZipStreamExtractor` (что дало бы `InvalidData` позже,
уже после открытия staged-файла). То есть битые метаданные отклоняются, но **не на границе
чтения каталога**, а в середине извлечения — это несогласованно с остальным кодом файла.

Цель шага: отклонять такие значения **на границе чтения каталога** (`ZipReadResult.InvalidData`),
как это уже сделано для Zip64 EOCD в этом же файле.

## 3. Allowlist (строго)

```text
src/Lzma.Core/Zip/ZipStreamReader.cs                      — три проверки знака
tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs        — три новых теста (существующие не править)
.agent/reports/B4B_ZIP64_SIGN_VALIDATION_REPORT.md        — отчёт (инкрементально)
```

Запрещено: менять другие production-файлы, `ZipExtractor.cs`, `ZipStreamExtractor.cs`,
`StagedExtractionJournal.cs`, enum'ы, публичный API, `src/Lzma.Ui/**`, `docs/**`, csproj/sln,
`.github/**`, план-файлы, существующие тесты (включая их переименование и перенос);
package references; подавление предупреждений; коммиты и push.

## 4. Line map (сверено на HEAD c2581a1)

```text
src/Lzma.Core/Zip/ZipStreamReader.cs (339 строк)
  :106–114 вызывающий код:
      bool needUncomp = uncompSize32 == Zip64Sentinel32;
      bool needComp   = compSize32   == Zip64Sentinel32;
      bool needOffset = localOffset32 == Zip64Sentinel32;
      if (needUncomp || needComp || needOffset)
      {
  :112    if (!TryApplyZip64Extra(extra, ref compSize, ref uncompSize, ref localOffset,
                needUncomp, needComp, needOffset))
  :113      return ZipReadResult.InvalidData;      ← false уже маппится в InvalidData
      }
  :224–226 ПРЕЦЕДЕНТ (локатор): long zip64EocdOffset = (long)ReadUInt64LittleEndian(...);
           if (zip64EocdOffset < 0 || zip64EocdOffset + Zip64EocdMinSize > archive.Length)
             return ZipReadResult.InvalidData;
  :242–247 ПРЕЦЕДЕНТ (Zip64 EOCD): totalEntries/cdSize/cdOffset = (long)ReadUInt64LittleEndian(...);
           if (totalEntries < 0 || cdSize < 0 || cdOffset < 0) return ZipReadResult.InvalidData;
  :256–264 private static bool TryApplyZip64Extra(ReadOnlySpan<byte> extra, ref long compSize,
           ref long uncompSize, ref long localOffset, bool needUncomp, bool needComp, bool needOffset)
  :281–286 if (needUncomp) { if (q + 8 > end) return false;
  :283       uncompSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
             q += 8; }                                                    ← ПРОВЕРКИ ЗНАКА НЕТ
  :288–292 if (needComp) { if (q + 8 > end) return false;
  :290       compSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
             q += 8; }                                                    ← ПРОВЕРКИ ЗНАКА НЕТ
  :294–298 if (needOffset) { if (q + 8 > end) return false;
  :297       localOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8)); }
                                                                        ← ПРОВЕРКИ ЗНАКА НЕТ
```

Все семь приведений `UInt64 → long` в `src/Lzma.Core/Zip` (сверено grep-ом): `:224`, `:242`, `:243`,
`:244` — **уже защищены** проверкой знака; `:283`, `:290`, `:297` — **не защищены**. Других мест нет.

## 5. Требуемая реализация

В `TryApplyZip64Extra` после каждого из трёх чтений добавить проверку знака, в том же стиле,
что и существующий код файла (см. прецеденты `:224–226` и `:242–247`). Точные правки:

```csharp
        if (needUncomp)
        {
          if (q + 8 > end) return false;
          uncompSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
          if (uncompSize < 0) return false;   // Zip64-значение ≥ 2^63 не помещается в Int64
          q += 8;
        }

        if (needComp)
        {
          if (q + 8 > end) return false;
          compSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
          if (compSize < 0) return false;     // Zip64-значение ≥ 2^63 не помещается в Int64
          q += 8;
        }

        if (needOffset)
        {
          if (q + 8 > end) return false;
          localOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
          if (localOffset < 0) return false;  // Zip64-значение ≥ 2^63 не помещается в Int64
        }
```

Требования:
- порядок операций и сигнатура метода не меняются; `false` по-прежнему маппится вызывающим
  в `ZipReadResult.InvalidData` (`:112–113`) — новых кодов результата не добавляем;
- XML-дока метода дополняется одной фразой о том, что значения, не помещающиеся в `Int64`,
  отклоняются как некорректные (стиль доки файла — русский);
- никакие другие проверки не добавляются и не удаляются (в частности, не трогать `q + 8 > end`).

## 6. Тесты (три новых в `ZipStreamReader.Tests.cs`)

В файле уже есть побайтовый рецепт построения ZIP с Zip64 extra — тест
`ZIP64_ПоэлементныйExtra_РазмерыИСмещениеИзExtra` (строки 111–180) и helpers `WriteU16` (:214),
`WriteU32` (:220), `WriteU64` (:226), `BuildBclZip` (:232). **Существующие тесты и helpers не
править**; новый код может использовать существующие helpers (они private static в том же классе).

Рекомендуемая структура: один частный helper-строитель архива с параметризованными значениями
Zip64 extra (копия логики существующего теста, а не его правка), и три `[Fact]`:

1. `ZIP64_Extra_ОтрицательныйUncompressedSize_InvalidData` — uncomp = `ulong.MaxValue`
   (или `1UL << 63`), comp и offset валидны ⇒ `ZipReadResult.InvalidData`.
2. `ZIP64_Extra_ОтрицательныйCompressedSize_InvalidData` — comp = `ulong.MaxValue`, остальное валидно.
3. `ZIP64_Extra_ОтрицательныйLocalOffset_InvalidData` — offset = `ulong.MaxValue`, остальное валидно.

Дополнительно (обязательно): в каждом тестеassert'ить, что каталог НЕ прочитан частично —
то есть `ReadCentralDirectory` вернул `InvalidData` и `entries` не заполнен (или `out`-массив
пуст/`null` в соответствии с сигнатурой; проверить фактическую сигнатуру в коде и утверждать
по ней, не выдумывая).

Позитивный контроль уже существует (`ZIP64_ПоэлементныйExtra_РазмерыИСмещениеИзExtra`) — он
обязан остаться зелёным, что доказывает отсутствие регресса для валидных значений.

Конвенции: русские имена тестов, XML-доки, cleanup в `finally` (если создаются временные файлы;
в этих тестах архив живёт в `MemoryStream`, поэтому cleanup обычно не нужен), assertions до cleanup,
тихий `return` запрещён.

## 7. Критерии приёмки (DoD)

- [ ] `dotnet build LzmaSharp.sln -c Release --no-incremental` → 0 ошибок, **не больше 67**
      уникальных предупреждений (новые перечислить; подавление запрещено).
- [ ] `dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1735 + 3 = 1738 passed /
      0 failed / 0 skipped** (привести фактические числа).
- [ ] `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 226/0/0.
- [ ] Позитивный контроль: `--filter "FullyQualifiedName~ZIP64"` → все Zip64-тесты зелёные
      (старый позитивный + три новых).
- [ ] Публичный API не изменён: `git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )"` → пусто.
- [ ] `git diff --name-only` → только два файла из allowlist; `git diff --check` пусто;
      существующие тесты не изменены (подтвердить, что в диффе тестового файла нет удалённых строк
      кроме контекста: `git diff --numstat` по тестовому файлу должен показывать `0` удалённых).
- [ ] Коммит НЕ создан, push НЕ выполнен.

## 8. Команды (приложить фактический вывод)

```bash
git status --short
git diff --name-only
git diff --numstat
git diff --check
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" | head -10
dotnet build LzmaSharp.sln -c Release --no-incremental
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~ZIP64"
```

## 9. Отчёт и финальный ответ

Отчёт `.agent/reports/B4B_ZIP64_SIGN_VALIDATION_REPORT.md` писать **ИНКРЕМЕНТАЛЬНО**
(«0. СТАТУС» первым, сохранение после каждого раздела). Разделы: 0 СТАТУС; 1 что изменено
(файл:строка, до/после); 2 как обеспечена согласованность с существующими проверками знака
(`:224–226`, `:242–247`); 3 фактические числа прогонов; 4 самопроверка по DoD; 5 отклонения;
6 неясности.

Финальный ответ текстом, на русском:

```text
1. STATUS: DONE | BLOCKED
2. TASK: B4b — валидация отрицательных Zip64-размеров
3. CHANGED FILES:
4. VERIFICATION: (фактические числа; grep public/enum; git diff --name-only; git diff --numstat; git diff --check)
5. SELF REVIEW: (что не менялось; почему это согласовано с существующим стилем файла; что не покрыто)
6. DOC SYNC: не выполняется исполнителем — doc-tail делает тимлид (в SDL §2 есть пункт
   «[частично] Защита от переполнений размеров», где этот пробел перечислен как открытый —
   после шага пункт должен быть обновлён)
7. NEXT ACTION: (верификация тимлида → кросс-семейное ревью → коммит → push → CI → B5: стадинг 7z)
```

Если якорь не совпадает дословно или нужна правка вне allowlist — вернуть `BLOCKED`
с фактическими строками; scope самостоятельно не расширять.
