# SEC-014b — отчёт исполнителя

1. STATUS: DONE
2. TASK: SEC-014b — граница усиления Deflate (1032:1) в in-memory маршруте ZIP вместо общей константы 1024, переиспользование утверждённых Floor/Cap.
3. CHANGED FILES: три из allowlist.
4. VERIFICATION: сборка, полный прогон, UI, rebuild — все зелёные.
5. SELF REVIEW: диффы production-файлов дословно соответствуют §4 спецификации; тесты — только добавления.
6. NEXT ACTION: нет (не коммитить, не пушить). Следующая карточка — SEC-017 (суммарный объем in-memory ZIP).

## 1. Состояние

- Путь: `W:\Projects\Windows\LzmaSharp` (`/w/Projects/Windows/LzmaSharp`).
- Ветка: `fix/sec004-codec-limits` (не переключался).
- HEAD: `d77061e`. Worktree чист до моих правок.
- Номера строк сверял grep'ом перед каждой правкой.

## 2. Allowlist (три файла)

```
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs
src/Lzma.Core/Zip/ZipReader.cs
tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs
```
Другие файлы не трогал.

## 3. Вызовы GetMaxUnpackBytes в src (пункт 6.1)

Найден grep'ом, ни один вызов 7z не изменён:

```
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:434:  GetMaxUnpackBytes(packedStreams.Length)   // 7z, без 2-го аргумента
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs:1448: GetMaxUnpackBytes(packedStreams.Length)   // 7z, без 2-го аргумента
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs:36:    определение метода
src/Lzma.Core/Zip/ZipReader.cs:112:                            GetMaxUnpackBytes(compSize, DeflateMaxAmplification)  // единственный, изменён
```

Вызовы в `SevenZipFolderDecoder.cs` (434, 1448) остались с одним аргументом: значение по умолчанию
`amplification = Amplification` (1024) равно прежней константе, поэтому политика 7z (RES-002) не
изменена. Это проверяется существующими тестами `C4_Policy_*` — они зелёные без правок.

## 4. Baseline (пункт 6.2)

- `dotnet build tests/Lzma.Core.Tests -c Release` → 0 ошибок, 62 предупреждения.
- Регрессия `FullyQualifiedName~ZipReader|~SevenZipFolderDecoder|~SevenZipMemoryPolicy` → **235 пройдено / 0 пропущено**.

## 5. RED до правки (пункт 6.3)

Добавил 6 тестов §5, затем собрал тестовый проект. Фактический RED — 7 ошибок компиляции CS1501
(метод ещё не принимает 2 аргумента):

```
error CS1501: Ни одна из перегрузок метода "GetMaxUnpackBytes" не принимает 2 аргументов.
  (ZipReader.Tests.cs:162, 174, 180, 189, 198, 207, 220) — по одной на каждый вызов со 2-м аргументом
```

Порядок, как предписано в §3: RED был ошибкой компиляции (метод не принимал второй аргумент).
Сразу внес правку §4.1, после которой все 7 CS1501 исчезли и новые тесты стали GREEN. Тесты 1, 2, 4
(факт из прогона, дискриминация против 1024, насыщение до Cap) — в числе упавших по компиляции.

## 6. Правки (пункт 6.4)

§4.1 `SevenZipMemoryPolicy.cs` — метод получил необязательный параметр:

```csharp
  internal static long GetMaxUnpackBytes(long packedLength, long amplification = Amplification)
  {
    if (packedLength < 0)
      packedLength = 0;

    if (amplification <= 0)
      amplification = Amplification;

    long byAmplification = packedLength >= CapBytes / amplification
      ? CapBytes
      : packedLength * amplification;

    long limit = byAmplification > FloorBytes ? byAmplification : FloorBytes;
    return limit > CapBytes ? CapBytes : limit;
  }
```

Константы `FloorBytes`, `CapBytes`, `Amplification` и XML-комментарий класса не менял. Guard
`amplification <= 0` защищает от деления на ноль/отрицательное (`CapBytes / amplification`).

§4.2 `ZipReader.cs` — константа формата и её применение:

```csharp
  // SEC-014b: максимальное усиление Deflate ограничено самим форматом и составляет примерно
  // 1032:1, поэтому для ZIP применяется эта граница, а не общая константа политики 1024:
  // значение 1024 отказывало легитимным архивам с максимально сжимаемым содержимым (нули,
  // разреженные данные). Прогон: 260 МиБ нулей → compSize 265 029 Б, ratio 1028,7:1.
  private const long DeflateMaxAmplification = 1032;
```

```csharp
        if (uncompSize > Lzma.Core.SevenZip.SevenZipMemoryPolicy.GetMaxUnpackBytes(compSize, DeflateMaxAmplification))
          return ZipReadResult.NotSupported;
```

Комментарий SEC-014 дополнена одной строкой после «256 МиБ / 1024× / 1 ГиБ» (остальной текст не
переписан). Первую проверку (`uncompSize > int.MaxValue`) не менял; ветвь Store, CRC, порядок
проверок не трогал.

## 7. Тесты (пункт 5)

Добавлены 6 тестов в `tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs` (чистая арифметика, без
выделения памяти; существующие тесты SEC-014 и хелперы `BclCreateZip`/`PatchUncompSize`/`MakePseudoRandom`
не менял, в диффе — 0 удалённых строк):

1. `Policy_DeflateFormatAmplification_FactFromRun` — `GetMaxUnpackBytes(265_029, 1032) == 273_509_928`.
2. `Policy_OldVsFormatAmplification_LegitEntryPasses` — старый предел `271_389_696` (1024), новый
   `273_509_928` (1032); `272_000_000` > старого, ≤ нового.
3. `Policy_FloorBoundary_ActsWithFormatAmplification` — `GetMaxUnpackBytes(64, 1032) == 256L << 20`.
4. `Policy_CapBoundary_ActsWithoutOverflow` — `GetMaxUnpackBytes(int.MaxValue, 1032) == 1L << 30`.
5. `Policy_NegativeLength_DoesNotThrow` — `GetMaxUnpackBytes(-1, 1032) == 256L << 20`.
6. `Policy_DefaultPreservesBehavior_GuaranteeFor7z` — `GetMaxUnpackBytes(x) == GetMaxUnpackBytes(x, 1024)`
   для `x ∈ {0, 64, 1_048_575, 1_048_576, 265_029, int.MaxValue}`.

## 8. Верификация (пункты 6.5–6.8)

- Точечная регрессия (шаг 5): `...~ZipReader|~Zip|~SevenZipFolderDecoder|~SevenZipMemoryPolicy|~SevenZipArchiveDecoder`
  → **1463 пройдено / 2 пропущено / 0 падений**. Тесты RES-002 (`C4_Policy_*`) зелёные без правок.
- Полный прогон (шаг 6): **1865 пройдено / 5 пропущено / 1870** — ровно как в ожидаемом числе
  (baseline 1859/5/1864 + 6 новых).
- UI (шаг 7): `Lzma.Ui.Tests` → **239 / 0 / 0**.
- Rebuild (шаг 8): `dotnet build -c Release -t:Rebuild` → **0 ошибок / 67 предупреждения**.
- `CheckForOverflowUnderflow` не включён (проверено grep'ом — пусто).

## 9. Итоговая проверка (пункт 6.9)

```
git status --short:
 M src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs
 M src/Lzma.Core/Zip/ZipReader.cs
 M tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs

git diff --numstat:
17	5	src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs
11	3	src/Lzma.Core/Zip/ZipReader.cs
72	0	tests/Lzma.Core.Tests/Zip/ZipReader.Tests.cs
```

Ровно три файла allowlist. В `SevenZipMemoryPolicy.cs` — только сигнатура, guard и XML-комментарий
(и внутренние употребления нового параметра). В `ZipReader.cs` — константа, второй аргумент и одна
строка комментария. В тестовом файле — только добавления.

## 10. Критерии приёмки (пункт 7)

- Все вызовы `GetMaxUnpackBytes` в 7z не изменены, значение по умолчанию = 1024; тесты RES-002
  зелёные без правок. ✓
- В ZIP-ветке применяется граница формата 1032; Floor и Cap переиспользованы; новых политических
  чисел нет; `SevenZipMemoryPolicy` новых констант не получил. ✓
- Факт из прогона закреплён тестом: `GetMaxUnpackBytes(265_029, 1032) == 273_509_928`. ✓
- Ни один новый тест не выделяет сотни мегабайт (чистая арифметика). ✓
- Публичный API не изменился: новых `public`-членов нет, `internal`-сигнатура расширана
  необязательным параметром. ✓
- Полный прогон 1865 / 5 / 1870; UI 239 / 0 / 0; rebuild 0 / 67; `CheckForOverflowUnderflow` выключен. ✓

## 11. Ограничения (пункт 8)

Граница 1032:1 выведена только для Deflate (инвариант формата); для других методов сжатия она не
утверждается. Суммарный объём содержимого всех элементов in-memory ZIP по-прежнему не ограничен —
это карточка SEC-017, не реализулась в этом шаге. Поведение политики 7z (RES-002) не изменено.

Не коммитил и не пушил.
