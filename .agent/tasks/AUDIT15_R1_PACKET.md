# SPEC-PACK AUDIT15-R1 — B3: переполнение `long` в containment `ReadHeader`

> Выдан тимлидом локальному исполнителю (модель назначает владелец). Файл **самодостаточен**.
> План — `.agent/plans/audit15-remediation.md`, шаг **R1**. Находка: `AUDIT15_SYNTHESIS.md` §1 B3
> (она же `AUDIT15_A2_STREAMHEADER.md` B-A2-2), **перепроверена тимлидом по коду**.
> Исполнитель **НЕ мержит в main и НЕ пушит**; коммит в своей ветке — по правилам workflow.
> Отчёт — `.agent/reports/AUDIT15_R1_REPORT.md`.

## 1. Рамки

- Ветка: **`fix/audit15-b3-nextheader-overflow`**, создать от `main` (`git switch -c …`).
- Одна причина изменения: убрать переполнение при проверке вхождения next-header.
- **Allowlist:** production — `src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs`;
  тест — **один новый** файл в `tests/Lzma.Core.Tests/SevenZip/Reading/`; отчёт; план.
- Запрещено: другие production-файлы, правки существующих тестов, публичный API, конфиги,
  `git reset/clean/checkout/stash`, push, merge в main.
- Поведение на валидных архивах не меняется; отказ — результат-код, не исключение.

## 2. Дефект (проверено тимлидом)

`src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs`, `ReadHeader`, строки ~73–79:

```csharp
long nextHeaderPos = SevenZipSignatureHeader.Size + (long)signature.NextHeaderOffset;
int nextHeaderSize = (int)signature.NextHeaderSize;

if (nextHeaderPos < SevenZipSignatureHeader.Size || nextHeaderPos + nextHeaderSize > archive.Length)
  return SevenZipArchiveDecodeResult.InvalidData;

byte[] nextHeader = new byte[nextHeaderSize];
```

`NextHeaderOffset` — `ulong` из недоверенного StartHeader. При значении вблизи `long.MaxValue`
сумма `nextHeaderPos + nextHeaderSize` **переполняется в отрицательное**, сравнение
`> archive.Length` становится ложным, проверка проходит → `new byte[nextHeaderSize]` до ~2 ГиБ
из потока в 32 байта. `NextHeaderSize` ограничен только `int.MaxValue` (строкой выше).

Дефект **пре-существующий** (есть в `cbdd4f3` и в опубликованном 1.4.0), не регрессия диапазона.

## 3. Правка

Containment **вычитанием**, без переполнения:
1. сначала убедиться, что `nextHeaderPos` представим и не выходит за длину архива
   (`nextHeaderPos < SevenZipSignatureHeader.Size || nextHeaderPos > archive.Length` → `InvalidData`);
2. затем `nextHeaderSize > archive.Length - nextHeaderPos` → `InvalidData`;
3. аллокация — только после обеих проверок.

Сохранить существующую классификацию (`InvalidData`), порядок CRC-проверки и дальнейшую логику.
Не менять публичную сигнатуру. Не добавлять новых опций.

## 4. Обязательный тест (RED → GREEN)

Новый файл, например `SevenZipArchiveStreamReaderNextHeaderContainmentTests.cs`:

1. **Враждебный:** поток ~32 байта: валидный signature + StartHeader с корректным CRC32,
   `NextHeaderOffset` вблизи `long.MaxValue` (например `long.MaxValue - 64`),
   `NextHeaderSize = int.MaxValue`. Ожидание: **`InvalidData`**, и **дельта аллокаций мала**
   (`GC.GetAllocatedBytesForCurrentThread` до/после, порог по образцу существующих RES-001-тестов).
2. **Граничный валидный:** next-header реально помещается в поток → прежний результат (не регрессия).
3. **Граничный невалидный:** `nextHeaderPos + nextHeaderSize` ровно на 1 больше длины → `InvalidData`.

Тест должен **падать до правки** (на враждебном случае) и проходить после. Приложить вывод до/после.

## 5. Проверка (приложить фактический вывод)

```text
git switch -c fix/audit15-b3-nextheader-overflow
dotnet build src/Lzma.Core -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
git status --short
git diff --stat
git diff --check
```

Приёмка: build 0 ошибок; **полный** набор зелёный (числа приложить); новый тест RED→GREEN;
diff только в allowlist; публичная сигнатура не изменена.

## 6. Формат отчёта

1. Ветка, HEAD, `git status` до/после.
2. Фактический дифф и почему он минимальный.
3. Тест: что проверяет, вывод RED и GREEN, дельта аллокаций.
4. Вывод всех команд §5.
5. Самопроверка: валидные архивы не затронуты, классификация сохранена, API не изменён.
6. Что НЕ проверялось.

## 7. Стоп / эскалация

- Нужен второй production-файл → допустимо только с обоснованием и фиксацией в отчёте; третий → `BLOCKED`.
- Тест не падает до правки → перепроверить конструкцию входа; если дефект не воспроизводится —
  вернуть `BLOCKED` с фактами, не подгонять.
- Красные тесты не по своей правке → `BLOCKED`, чужие тесты не «чинить».
