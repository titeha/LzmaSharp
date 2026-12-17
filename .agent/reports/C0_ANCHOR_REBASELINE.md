# C0 — re-baseline якорей фазы C и подтверждение baseline

Дата: 2026-10-26. База: `main` = `cd89113`, рабочая ветка `fix/sec004-resource-budgets` (создана от `cd89113`).
Автор: тимлид (`qwen3.8-max`), без субагентов. План фазы: `tasks/C_MICROSTEP_PLAN.md`.
Причина шага: задание `tasks/C_SEC004_SEC010_BUDGETS.md` сверяло якоря на HEAD `042ffeb` (до фаз B и D),
поэтому перед выдачей шагов исполнителям якоря перепроверены на текущем HEAD.

## 1. Baseline

Дерево `cd89113` идентично `faecfcf` (`git diff --stat faecfcf cd89113` — пусто), на котором числа
уже измерены в этой сессии, поэтому полный прогон НЕ повторялся (правило экономии 8):

```text
Windows 11 Pro 10.0.28000, SDK 10.0.112 при global.json 10.0.101, Release:
  Lzma.Core.Tests  1785 passed / 5 skipped / 1790
  Lzma.Ui.Tests     239 passed / 0 skipped / 0
  dotnet build -c Release: 0 ошибок / 67 предупреждений на полном дереве (62 в Lzma.Core) = baseline
  CI: run 40358185456 (main cd89113) — 3 job'а success (windows-, macos-, ubuntu-latest)
```

## 2. C1 (META-01/02) — подтверждено закрытие в фазе B

```text
Код:   src/Lzma.Core/Zip/ZipStreamReader.cs, TryApplyZip64Extra (:262+):
       проверки «< 0» стоят после ВСЕХ трёх присваиваний ZIP64 extra —
       uncompSize, compSize, localOffset (с комментариями про значение ≥ 2^63).
Тесты: dotnet test tests/Lzma.Core.Tests -c Release --no-build
       --filter "FullyQualifiedName~ZipStreamReader|FullyQualifiedName~ZipStreamExtractorUntrustedEntry"
       → 18 passed / 0 failed / 0 skipped (105 ms)
       в т.ч. ZIP64_Extra_ОтрицательныйUncompressedSize_InvalidData (:309),
              ZIP64_Extra_ОтрицательныйCompressedSize_InvalidData (:324),
              ZIP64_Extra_ОтрицательныйLocalOffset_InvalidData (:339),
              ZIP64_Locator_СмещениеСПереполнением_InvalidDataБезИсключения (:442)
Вывод: C1 из задания фазы C НЕ требует работы; в план шагов не включается.
```

## 3. Якоря на текущем HEAD (проверено grep'ом)

### C3a — `SevenZipPackInfoReader.cs` (188 строк), reader работает по `ReadOnlySpan<byte>`

```text
:53   if (numPackStreamsU64 > int.MaxValue) return NotSupported;   ← единственный существующий guard
:55   int numPackStreams = (int)numPackStreamsU64;
:77   if (nid == SevenZipNid.Size)
:82   sizes = new ulong[numPackStreams];                            ← ЕДИНСТВЕННАЯ незащищённая аллокация
:119  ulong needed = (ulong)numPackStreams * 4UL;  → :120-122 NeedMoreInput ДО аллокации
:123  crcDefined = new bool[numPackStreams];       ← уже ограничена проверкой :119-122
:124  crc = new uint[numPackStreams];              ← то же
:138  int definedBytes = (numPackStreams + 7) / 8; → :139 NeedMoreInput ДО аллокации
:152  ulong needed = (ulong)definedCount * 4UL;    → :153 NeedMoreInput ДО аллокации
:156  crcDefined = new bool[numPackStreams];       ← уже ограничена :139 и :153
:157  crc = new uint[numPackStreams];              ← то же
Вызов: src/Lzma.Core/SevenZip/Reading/SevenZipStreamsInfoReader.cs:50 — NeedMoreInput пробрасывается
       наверх (:56-57), терминальность NeedMoreInput покрыта
       tests/.../SevenZipArchiveReaderNeedMoreInputTerminal.Tests.cs
Вывод: шаг C3a сужается до ОДНОЙ проверки перед :82; CRC-ветви не трогаем (уже admission-checked).
```

### C3b–C3d — остальные reader-ы (требуют уточнения перед выдачей каждого шага)

```text
SevenZipFilesInfoReader.cs    :45 guard > int.MaxValue; :276 new string[fileCount];
                               :362 new uint[fileCount]; :443 new ulong[fileCount]; :522 new uint[fileCount]
SevenZipSubStreamsInfoReader.cs :145/:181/:296 guard'ы; :46 new ulong[folderCount];
                               :84/:169 new ulong[folderCount][]; :197 new ulong[streams]; :291 new uint[folderCount][]
SevenZipUnpackInfoReader.cs   :54/:79/:149/:174/:204/:215 guard'ы; :256 new ulong[numPackedStreams];
                               :291 new ulong[numFolders][]
```

### C2, C4–C9

```text
C2  Zip/ZipStreamExtractor.cs:50  total += entries[i].UncompressedSize — без контроля переполнения;
    :110-112 уже overflow-safe (CompressedSize > archiveLength − dataStart); :145 guard int.MaxValue;
    общего checked-помощника в Lzma.Core нет
C4  SevenZip/Decoding/SevenZipFolderDecoder.cs:285, :740, :762, :796, :1048, :1628
C5  Ppmd/Ppmd7Model.cs:88 (_base = new byte[_alignOffset + memSize]); Lzma1/LzmaDictionary.cs:59-61
C6  типа бюджета нет; прецедент константы: SevenZip/Writing/SevenZipArchiveWriter.Solid.cs:20
    SolidWaveMemoryBudget = 256L << 20
C7  Zip/ZipStreamExtractor.cs InflateToFile (~:206-241): сверка written != entry.UncompressedSize
    ПОСЛЕ декодирования; Crc32WriteStream (~:248+) без лимита вывода
C8  SevenZip/Decoding/SevenZipDecodeOptions.cs — только Password/HasPassword/WithPassword;
    SubstreamRoutingWriter.cs:31/:47/:77-82 — ограничение только заявленными размерами
C9  якоря задания НЕАКТУАЛЬНЫ: после фаз B/D выходной файл открывается как staged-поток
    SevenZipArchiveDecoder.cs:1203 (StagedExtractionJournal.ToFileSystemPath) → нужен аудит call graph
```

## 4. Тестовая инфраструктура для C3a (уже существует, новое не нужно)

```text
tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipPackInfoReaderNegative.Tests.cs (192 строки):
  хелперы Concat(params byte[][]) и EncodeUInt64LongForm(ulong) — 9-байтовая длинная форма varint;
  существующие тесты: TryRead_InvalidData_ЕслиОтсутствуетРазделSize,
  TryRead_NotSupported_ЕслиNumPackStreamsБольшеIntMaxValue,
  TryRead_NeedMoreInput_ЕслиНеХватаетБайтовCrcКогдаAllAreDefined и др.
Соседние файлы: SevenZipPackInfoReader.Tests.cs (позитивные), SevenZipStreamsInfoReader.Tests.cs
```

## 5. Итог C0 и следующий шаг

- Baseline зафиксирован, C1 исключён из объёма фазы, якоря C3a уточнены до одной строки кода.
- Следующий шаг: **C3a** по контракту `tasks/C3A_SPEC_PACK.md` (автономный, рассчитан на исполнение
  в отдельной сессии любой моделью, включая локальную; коммит и приёмка — за тимлидом).
- Док-tail для C0 не требуется (изменений кода и документации нет; артефакты в `.agent/`, вне git).
