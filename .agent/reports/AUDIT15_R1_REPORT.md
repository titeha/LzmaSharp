# Отчёт: AUDIT15-R1 — B3, переполнение `long` в containment `ReadHeader`

**Исполнитель:** локальная модель (назначен владельцем). **Шаг R1** плана `audit15-remediation`.
**Статус:** `DONE` (все критерии приёмки выполнены и подтверждены фактическим выводом).

---

## 1. Ветка, HEAD, `git status` до/после

- **Ветка:** `fix/audit15-b3-nextheader-overflow` (создана от `main`).
- **HEAD:** `1746d67` (неизменен — коммит не вносил).
- **`git status` ДО** (на `main`, рабочая чистая): пусто, изменений нет.
- **`git status` ПОСЛЕ:**

```
 M src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs
?? tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveStreamReaderNextHeaderContainmentTests.cs
```

Только production-файл из allowlist + один новый тестовый файл. Прочих изменений нет.
Push / merge в `main` не выполнялись.

---

## 2. Фактический дифф и почему он минимальный

```diff
diff --git a/src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs
index 72e3417..985fd93 100644
--- a/src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs
+++ b/src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs
@@ -73,7 +73,11 @@ public static class SevenZipArchiveStreamReader
     long nextHeaderPos = SevenZipSignatureHeader.Size + (long)signature.NextHeaderOffset;
     int nextHeaderSize = (int)signature.NextHeaderSize;

-    if (nextHeaderPos < SevenZipSignatureHeader.Size || nextHeaderPos + nextHeaderSize > archive.Length)
+    // Сдерживание вычитанием, без переполнения long: сначала валидность позиции, затем размера.
+    if (nextHeaderPos < SevenZipSignatureHeader.Size || nextHeaderPos > archive.Length)
+      return SevenZipArchiveDecodeResult.InvalidData;
+
+    if (nextHeaderSize > archive.Length - nextHeaderPos)
       return SevenZipArchiveDecodeResult.InvalidData;

     byte[] nextHeader = new byte[nextHeaderSize];
```

**Почему минимальный:** изменена ровно одна строка проверки + добавлены две строки второй
проверки и один комментарий. Ничего кроме containment-проверки не тронуто: порядок CRC-проверки,
детект kinds, разбор обычного/EncodedHeader, публичная сигнатура (`ReadHeader(Stream, out, out)`
и `(Stream, SevenZipDecodeOptions, out, out)`) и дальнейшая логика не изменены, новых опций нет.
Аллокация `new byte[nextHeaderSize]` по-прежнему выполняется только после обеих проверок.

---

## 3. Тест

**Файл (новый):** `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveStreamReaderNextHeaderContainmentTests.cs`

**Что проверяет (3 кейса):**

1. **Враждебный (RED-триггер):** поток ровно 32 байта — валидная сигнатура + StartHeader с
   корректным CRC32 (`NextHeaderCrc = 0` → вычисляется автоматически),
   `NextHeaderOffset = long.MaxValue - 64`, `NextHeaderSize = int.MaxValue`. Ожидание:
   `InvalidData` **и** дельта аллокаций `< 1 МиБ` (порог по образцу RES-001).
2. **Граничный валидный (не регрессия):** легитимный архив (через `BuildLzma2ArchiveToStream`),
   next-header реально помещается → `Ok`.
3. **Граничный невалидный:** `nextHeaderPos = 32`, `size = 1` → граница ровно на 1 больше длины
   потока (`33 > 32`) → `InvalidData`.

**ВЫВОД RED (до правки, текущий код):**

```
[xUnit] ...SevenZipArchiveStreamReaderNextHeaderContainmentTests.Вражебный_... [FAIL]
 Сообщение об ошибке:
   System.OutOfMemoryException : Array dimensions exceeded supported range.
  at Lzma.Core.SevenZip.SevenZipArchiveStreamReader.ReadHeader(...) 
     SevenZipArchiveStreamReader.cs:line 79
  ...
Не пройден!: не пройдено 1, пройдено 2, пропущено 0, всего 3
```

Старый код доходил до `new byte[int.MaxValue]` (строка 79) и падал с `OutOfMemoryException` —
неконтролируемая аллокация ~2 ГБ вместо управляемого отказ-кода. Именно это и есть уязвимость:
переполнение `nextHeaderPos + nextHeaderSize` в отрицательное → проверка вложения проходила,
аллокация происходила до чтения из 32-байтного потока.

**ВЫВОД GREEN (after правки):**

```
Пройден!   : не пройдено 0, пройдено 3, пропущено 0, всего 3 - Lzma.Core.Tests.dll (net10.0)
```

**Дельта аллокаций (измерена отдельно, net10.0, `-c Release`):**

```
RESULT=InvalidData DELTA_BYTES=136
```

136 байт (внутренние буферы MemoryStream/Stream) — строго меньше порога `1 МиБ`. Аллокация
~2 ГБ не происходит, так как отказ наступает до `new byte[nextHeaderSize]`.

---

## 4. Вывод всех команд §5

```text
$ git switch -c fix/audit15-b3-nextheader-overflow
Switched to a new branch 'fix/audit15-b3-nextheader-overflow'

$ dotnet build src/Lzma.Core -c Release
    Предупреждений: 62
    Ошибок: 0
Прошло времени 00:00:02.63

$ dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
    Пройден!   : не пройдено 0, пройдено 2022, пропущено 5, всего 2027, длительность 3 s
```

(Полный набор гонялся дважды: до удаления временного лога и после — результат идентичен.
5 пропущенных тестов — независимые platform-reparse-пробы, к задаче отношения не имеют.)

Дополнительно (верификация allowlist и чистоты диффа):

```text
$ git status --short
 M src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs
?? tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveStreamReaderNextHeaderContainmentTests.cs

$ git diff --stat
 .../SevenZipArchiveStreamReader.cs | 6 +++++-
 1 file changed, 5 insertions(+), 1 deletion(-)

$ git diff --check
(ошибок форматирования нет)
```

---

## 5. Самопроверка

- **Валидные архивы не затронуты:** кейс «ГраничныйВалидный» (реальный 7z через writer) — `Ok`;
  полный набор из 2022 тестов зелёный, регрессий нет.
- **Классификация сохранена:** отказ всё так же `SevenZipArchiveDecodeResult.InvalidData` (ранее —
  некорректный `OutOfMemoryException`); порядок CRC-проверки и дальнейшей логики не изменён.
- **Публичная сигнатура не изменена:** сигнатуры `ReadHeader` те же, новые параметры/опции не
  добавлены.

---

## 6. Что НЕ проверялось

- **Переполнение в `ReadEncodedHeader` и других reader'ах** (B1/B2 из плана R3/R4) — за рамками
  этого микрошага; RES-001 «закрыт во всех reader'ах» не заявляется.
- **Прочие арифметические переполнения** вReading-пайплайне (например `EnsureCapacity` в
  `SevenZipNextHeaderReader`, M-A2-1 из R4).
- **UI-поведение** (`src/Lzma.Ui`) — не входит в allowlist R1.
- Длиннотёлые сценарии под память/GC-стресс за пределами измеренного одного вызова.

---

## Итог по критериям приёмки (§5)

- ✅ build 0 ошибок;
- ✅ полный набор зелёный (2022 passed / 5 skipped / 0 failed);
- ✅ новый тест RED→GREEN (до: `OutOfMemoryException` строка 79; после: `InvalidData`, 136 байт);
- ✅ diff только в allowlist (1 production-файл + 1 новый тест);
- ✅ публичная сигнатура не изменена.

**Следующее действие:** по workflow владельца — повторное ревью + merge в `main` (не самостоятельно).
