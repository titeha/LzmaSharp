# SEC-013 — отчёт исполнителя

> Контракт: `tasks/SEC013_SPEC_PACK.md`. Соответствует находке **MAJOR-2** (внешний ревью
> `BRANCH_REVIEW_phase-C.md`). Ветка `fix/sec004-codec-limits`, HEAD 548fe78.
> Не коммитить, не пушить.

---

## 1. STATUS: DONE

Обе непосредственные аллокации (`:199` — упакованные потоки, `:206` — NextHeader) заменены ленивым
наращиванием буферов. Публичный API не изменён. RED снят фактическими исключениями до правки,
коды результата совпадают, существующие тесты не тронуты. Полный прогон: **1855 / 5 / 1860**,
UI **239 / 0 / 0**, `-t:Rebuild` **0 ошибок / 67 предупреждений**.

---

## 2. TASK

Самодостаточный контракт: читатель `SevenZipNextHeaderReader` не должен выделять буферы по
заявленным из недоверенного стартового заголовка размерам до поступления данных. Две точки
одного класса дефекта — непосредственное выделение `_packedStreams` (`new byte[checked((int)_skipRemaining)]`)
и `_nextHeader` (`new byte[(int)_signatureHeader.NextHeaderSize]`).

## 3. CHANGED FILES (ровно два, allowlist)

| Путь | + / − |
| --- | --- |
| `src/Lzma.Core/SevenZip/Reading/SevenZipNextHeaderReader.cs` | +54 / −12 |
| `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipNextHeaderReaderLimitsAndReset.Tests.cs` | +123 / −0 |

Прочие файлы (в т.ч. `SevenZipArchiveReader.cs`, `SevenZipArchiveDecoder.cs`,
`SevenZipArchiveStreamReader.cs`, `Crc32.cs`, `SevenZipNextHeaderReader.Tests.cs`) **не менялись**.
`git status --short` показывает только два файла выше.

---

## 4. VERIFICATION (факты по шагам §6)

### П.1 — прочитаны
`SevenZipNextHeaderReader.cs` целиком; оба тестовых файла читателя; собраны стартовые заголовки
через существующие хелперы `BuildSignatureHeaderOnly` / `Build7zFile` (новый хелпер не изобретён).
Сигнатура `Crc32.Compute(ReadOnlySpan<byte>)` подтверждена — перегрузку добавлять не нужно,
`BLOCKED` не возникает.

### П.2 — Baseline
`dotnet build tests/Lzma.Core.Tests -c Release` → 0 ошибок.
`--filter SevenZipNextHeaderReader` → **9 / 0 / 9** (4 в `SevenZipNextHeaderReaderTests`,
5 в `SevenZipNextHeaderReaderLimitsAndResetTests`).

### П.3 — RED до правки (фактические исключения)
Добавлены тесты §5.1/§5.2, прогнаны в изоляции **до** правки. Оба упали с одним и тем же
исключением, выброшенным из публичного `Read`:

- **§5.1** (`NextHeaderOffset = 0x7FFFFFFF`, `NextHeaderSize = 0`):
  `System.OutOfMemoryException : Array dimensions exceeded supported range`
  в `SevenZipNextHeaderReader.cs:line 197` (непосредственное выделение `_packedStreams`).
- **§5.2** (`NextHeaderOffset = 0`, `NextHeaderSize = 0x7FFFFFFF`):
  `System.OutOfMemoryException : Array dimensions exceeded supported range`
  в `SevenZipNextHeaderReader.cs:line 206` (непосредственное выделение `_nextHeader`).

Гибель наступила на самой аллокации (среда выполнения отклонил размер массива «Array dimensions
exceeded supported range») — физические 2 ГиБ не выделялись. Это и есть ожидаемый RED
(альтернатива в контракте: дельта ≈ 2 ГиБ — на этой среде не реализовалась, сработала
исчерпание размера массива).

### П.4 — правка §4.1–§4.7 + GREEN
Внесены правки. `--filter SevenZipNextHeaderReader` → **13 / 0 / 13** (9 исходных + 4 новых).
Коды результата: после правки §5.1 и §5.2 возвращают
`SevenZipNextHeaderReadResult.NeedMoreInput` (фактический код зафиксирован ассертом в тесте;
до правки результат не возвращался — см. П.3).

### П.5 — позитивные контрольные §5.3/§5.4
Оба зелёные:
- §5.3 (чтение кусками по 7 байт vs целиком): `Ok`, `NextHeader.Length ==` заявленному размеру,
  содержимое `NextHeader` и `PackedStreams` совпадает с эталоном одного вызова.
- §5.4 (дельта аллокаций одного вызова ≤ `NextHeaderOffset + NextHeaderSize + 128 КиБ`):
  проходит, избыточному росту помеха не выявлена.

### П.6 — точечная регрессия
`--filter ...SevenZipNextHeaderReader|...SevenZipArchiveReader|...SevenZipArchiveInspector|...SevenZipArchiveDecoder`
→ **295 / 0 / 295**. Изменений в существующие тесты не вносилось.

### П.7 — полный прогон Core
`dotnet test tests/Lzma.Core.Tests -c Release --no-build` → **1855 passed / 5 skipped / 1860**.
Совпадает с ожиданием контракта (1851 + 4 новых = 1855; 5 skipped без изменений).

### П.8 — UI
`dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → **239 / 0 / 0**.

### П.9 — rebuild
`dotnet build -c Release -t:Rebuild` → **0 ошибок / 67 предупреждений**.
Примечание: после первой сборки было 69 предупреждений — 2 шт. `CS1570` в моём файле
(незакрытый `<paramref name="target">` в XML-комментарии `EnsureCapacity`). Исправлено на
`<paramref name="target"/>` → вернулись к базовым 67. Предупреждения `CheckForOverflowUnderflow`
отсутствуют; флаг не включён.

### П.10 — дифф
`git status --short` / `git diff --numstat` — ровно два файла allowlist. В production-диффе
изменены только места §4:
1. Класс: одна строка в блоке «Важно» про ленивый рост буферов (§4.7).
2. Поля: добавлены `_packedStreamsTarget`, `_nextHeaderTarget`, `_growFloor` (§4.1).
3. Свойство `NextHeader`: `_nextHeader` → `_nextHeader.AsMemory(0, _nextHeaderTarget)` (§4.6).
4. `Reset()`: обнуление `_packedStreamsTarget`, `_nextHeaderTarget` (§4.1).
5. Шаг подготовки: немедленные аллокации заменены на пустые массивы + запоминание цели (§4.2).
6. `SkipToNextHeader`: `EnsureCapacity(ref _packedStreams, ...)` перед копированием (§4.4).
7. `NextHeader`: `need` от `_nextHeaderTarget`, CRC по `_nextHeader.AsSpan(0, _nextHeaderTarget)`,
   `EnsureCapacity(ref _nextHeader, ...)` перед копированием, проверка «не прочитан» от
   `_nextHeaderTarget` (§4.5).
8. Метод: добавлен приватный статический `EnsureCapacity` (§4.3).

Публичные сигнатуры: тип `SevenZipNextHeaderReader` публичный, его публичные свойства
(`HasSignatureHeader`, `SignatureHeader`, `NextHeader`, `PackedStreams`), enum
`SevenZipNextHeaderReadResult`, конструктор — **не изменены**. Тип свойства `NextHeader` тот же
`ReadOnlyMemory<byte>`; изменена только внутренняя выражение (возвращает память длиной в
заявленный размер, а не в физический массив).

---

## 5. SELF REVIEW

- Обе немедленные аллокации заменены ленивым наращиванием; физический буфер никогда не превышает
  заявленный размер (`EnsureCapacity` ограничивает `Math.Min(required, target)` и верхний предел в
  `_growFloor`/удвоение).
- Публичный API не изменился; `NextHeader` возвращает память длиной, равной заявленному размеру, а не размеру физического массива.
- RED снят фактическими исключениями до правки, коды результата совпадают.
- Существующие тесты обоих тестовых файлов читателя зелёные без правок в них (дифф тестов —
  чисто добавочный, 123+/0−).
- Полный прогон 1855 / 5 / 1860; UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок / 67 предупреждений.
- `CheckForOverflowUnderflow` не включён; новых public/internal членов нет, кроме приватных
  полей и приватного статического метода `EnsureCapacity`.
- Запрещённые формулировки (§8) не использованы.

### Ограничения (честно)
Решение ограничивает пиковое выделение заявленным размером и объёмом фактически поступивших
данных; для корректного архива, поданного целиком, выделяется ровно нужный размер. Это снимает
неконтролируемую неконтролируемую немедленную аллокацию до 2 ГиБ по недоверенному заголовку для описанного входа
(`NextHeaderOffset/Size` около `int.MaxValue`), но не является всеобъемлющей гарантией безопасности
для произвольного входа.

---

## 6. NEXT ACTION

Шаг SEC-013 завершён. Дальнейшие действия требуют решения тимлида по приёмку (§7 контракта).
Коммит и push не выполнялись.
