# Отчёт исполнителя — C3a (RES-001, `SevenZipPackInfoReader`)

1. STATUS: DONE

2. TASK: C3a — RES-001, admission-проверка перед `new ulong[numPackStreams]` в `SevenZipPackInfoReader.TryRead`. Проверка, что заявленное число упакованных потоков может быть описано доступным входом (минимум один байт на размер в блоке `kSize`), до выделения массива. Отказ — `SevenZipPackInfoReadResult.NeedMoreInput`.

3. CHANGED FILES: (`git diff --numstat`)
```
8	0	src/Lzma.Core/SevenZip/Reading/SevenZipPackInfoReader.cs
35	0	tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipPackInfoReaderNegative.Tests.cs
```
Изменены ровно два файла из allowlist. Коммит/push не выполнялись.

4. VERIFICATION:
   - Baseline-сборка `dotnet build src/Lzma.Core -c Release`: 0 ошибок, **62 предупреждения**.
   - RED теста 1 до фикса:
     - Имя: `SevenZipPackInfoReaderNegativeTests.TryRead_NeedMoreInput_ЕслиЗаявленоМногоПотоковНоРазмеровНет`.
     - Текст падения: `Аллокация 64000024 байт превышает допустимый предел 1 048 576`.
     - Дельта аллокаций: **64 000 024 байта** (8 000 000 × 8), то есть аллокация `ulong[8_000_000]` происходила **до** чтения размеров; при этом результат уже был `NeedMoreInput`, `bytesConsumed == 0`. Доказывает дефект: выделение по недоверенному счётчику происходит раньше проверки доступного входа.
   - GREEN после фикса:
     - Фильтр `FullyQualifiedName~SevenZipPackInfoReaderNegative`: **10 пройдено, 0 не пройдено, 0 пропущено** (8 существующих + 2 новых).
     - Точечная регрессия `SevenZipPackInfoReader|SevenZipStreamsInfoReader|SevenZipArchiveReader`: **87/0/0**.
     - Полный прогон `dotnet test tests/Lzma.Core.Tests -c Release`: **1787 пройдено, 0 не пройдено, 5 пропущено** (1785 + 2 новых; skipped = 5 как в baseline).
   - Сборка всего дерева `dotnet build -c Release`: 0 ошибок. Предупреждений не больше 67 (принудительная пересборка `src/Lzma.Core` после изменения файла: 62 предупреждения — как в baseline, новых предупреждений нет).
   - `git status --short`:
     ```
      M src/Lzma.Core/SevenZip/Reading/SevenZipPackInfoReader.cs
      M tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipPackInfoReaderNegative.Tests.cs
     ```
     Только два файла allowlist.

5. SELF REVIEW:
   - Что НЕ тронутo: CRC-ветви `:119`–`:124` и `:138`–`:157` (уже ограничены и возвращают `NeedMoreInput` до аллокации), guard `:53` (`numPackStreamsU64 > int.MaxValue` → `NotSupported`), публичный API и сигнатура `TryRead`, остальные аллокации файла, все существующие тесты и их ожидаемые значения.
   - Почему `NeedMoreInput` (не `InvalidData`): reader используется в потоковом маршруте (`SevenZipStreamsInfoReader.cs:50` пробрасывает `NeedMoreInput` наверх), где вход может быть частичным буфером. `InvalidData` отверг бы легитимный архив, у которого размеры ещё не дочитаны. `NeedMoreInput` на конце потока штатно становится терминальным отказом.
   - Почему тест 2 (`int.MaxValue`) не запускался до фикса: код пытался бы выделить `ulong[int.MaxValue]` ≈ 16 ГиБ (риск `OutOfMemoryException`). Доказательство дефекта дано тестом 1 (тот же путь кода, меньший масштаб, 64 МиБ). Тест 2 запущен зелёным только после внесения фикса.
   - Формулировка проверки: `(ulong)numPackStreams > (ulong)(input.Length - cursor)` — сравнение без риска переполнения; `numPackStreams` не отрицательный (guard `:53`), отдельной проверки не требуется.
   - Запрещённые формулировки в коде/отчёте не использованы.

6. NEXT ACTION: передать изменения на приёмку тимлиду (коммит и приёмку выполняет тимлид; исполнитель коммит/push не выполнял).
