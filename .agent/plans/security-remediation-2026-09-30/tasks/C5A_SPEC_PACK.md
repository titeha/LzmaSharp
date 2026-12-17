# C5a — автономный контракт (RES-003): предел memSize PPMd и размера словаря LZMA1

> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила — как в
> `tasks/C4_SPEC_PACK.md`: не коммитить и не пушить, существующие тесты не менять, при падении
> существующего теста — откат и `BLOCKED`, отчёт инкрементально и статус первым в
> `.agent/reports/C5A_EXECUTOR_REPORT.md`.
>
> Шаг C5 разделён на два: **C5a** (этот) — PPMd `memSize` и словарь LZMA1; **C5b** (следующий) —
> словарь LZMA2 в трёх маршрутах. Деление по природе размера: у PPMd и LZMA1 размер приходит как
> произвольный `uint32` из свойств кодека, у LZMA2 — из таблицы по одному байту свойств.
> Значение предела утверждено владельцем 2026-10-27: **1 ГиБ на одну аллокацию кодека**.

## 1. Состояние

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-codec-limits (от main, активна — переключаться не нужно)
HEAD:     f342fde (прежняя ветка fix/sec004-resource-budgets влита в main как cbdd4f3 и
          опубликована тегом core/1.3.0; SevenZipFolderDecoder.cs с тех пор не менялся,
          поэтому якоря контракта, снятые с adc2204, верны — сверено grep'ом на f342fde)
Worktree: чист
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1825 passed / 5 skipped / 1830
          Lzma.Ui.Tests   → 239 / 0 / 0
Все номера строк ниже перепроверены grep'ом на HEAD 5d1aa99 (:772, :1073, :1077, :1689, :1693).
Перед каждой правкой сверять их grep'ом по тексту, а не по номеру.
```

## 2. Allowlist (ровно три файла)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs       (добавить одну константу)
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs      (три проверки)
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs
```

Кодеки (`Ppmd7Model`, `Ppmd7Decoder`, `LzmaDictionary`, `LzmaDecoder`) и их тесты **не менять**:
предел применяется в точке декодирования архива, как требует `ACCEPTANCE_C.md` §C5.

## 3. Дефект (RES-003)

Размер буферов кодеков берётся из свойств, лежащих в недоверенном заголовке, и ограничен только
представимостью в `int` либо wire-границами формата:

```text
PPMd   SevenZipFolderDecoder.cs:772   uint memSize = BinaryPrimitives.ReadUInt32LittleEndian(coder.Properties.AsSpan(1, 4));
       SevenZipFolderDecoder.cs:776   Ppmd7Decoder.Decode(input, order, memSize, output)
         → Ppmd/Ppmd7Decoder.cs:44    wire-валидация memSize ∈ [1<<11 .. 0xFFFFFFFF − 36]  (~4 ГиБ)
         → Ppmd/Ppmd7Model.cs:88      _base = new byte[_alignOffset + memSize]              ← аллокация
LZMA1  SevenZipFolderDecoder.cs:1073  uint dictU32 = …Properties.AsSpan(1, 4);
       SevenZipFolderDecoder.cs:1077  guard «dictU32 > int.MaxValue → NotSupported»
       SevenZipFolderDecoder.cs:1080  int dictSize = (int)dictU32;  → LzmaDecoder → LzmaDictionary
         → Lzma1/LzmaDictionary.cs:61 _buffer = new byte[size]                              ← аллокация
BCJ2   SevenZipFolderDecoder.cs:1689  uint dictU32 = …producerCoder.Properties…
       SevenZipFolderDecoder.cs:1693  guard «dictU32 > int.MaxValue → NotSupported»
       SevenZipFolderDecoder.cs:1697  new LzmaDecoder(lzmaProps, (int)dictU32) → LzmaDictionary:61
```

То есть архив в несколько десятков байт может заставить процесс выделить до ~4 ГиБ (PPMd) или
~2 ГиБ (словарь LZMA1) до того, как будет прочитан хоть один байт данных. Существующие guard'ы
отсекают только значения больше `int.MaxValue`, поэтому значения «чуть больше 1 ГиБ» проходят.

Wire-валидацию PPMd (`[1<<11 .. 0xFFFFFFFF − 36]`) **не отменять и не ослаблять**: предел политики
строже и стоит раньше, но wire-проверка остаётся защитой для других вызывающих сторон кодека.

## 4. Правки (код дословно; значение утверждено владельцем)

### 4.1 `SevenZipMemoryPolicy.cs` — добавить константу (после `CapBytes`)

```csharp
  /// <summary>
  /// Предел размера одного буфера кодека: словарь LZMA/LZMA2 и память модели PPMd.
  /// В отличие от <see cref="CapBytes"/> не зависит от длины packed-данных и не имеет нижней
  /// планки: размер словаря и memSize задаются свойствами кодека в заголовке и не связаны
  /// с объёмом архива. Значение утверждено владельцем 2026-10-27.
  /// </summary>
  internal const long MaxCodecBufferBytes = 1L << 30;
```

Функцию `GetMaxUnpackBytes` не менять.

### 4.2 PPMd — между `:772` (чтение `memSize`) и `:776` (вызов `Ppmd7Decoder.Decode`)

```csharp
    // RES-003: memSize приходит из свойств кодека в недоверенном заголовке, wire-границы формата
    // допускают до ~4 ГиБ, а Ppmd7Model выделяет _alignOffset + memSize сразу, до чтения данных.
    // Предел политики проверяется здесь, а не в кодеке: кодеки и их тесты остаются без изменений.
    if (memSize > SevenZipMemoryPolicy.MaxCodecBufferBytes)
      return SevenZipFolderDecodeResult.NotSupported;
```

### 4.3 LZMA1 (конвейер) — сразу после существующего guard'а `:1077`–`:1078`

```csharp
    // RES-003: словарь LZMA выделяется целиком (LzmaDictionary._buffer = new byte[size]),
    // поэтому значение из свойств кодека ограничивается политикой до создания декодера.
    if (dictU32 > SevenZipMemoryPolicy.MaxCodecBufferBytes)
      return SevenZipFolderDecodeResult.NotSupported;
```

### 4.4 LZMA1 (продюсер BCJ2) — сразу после существующего guard'а `:1693`–`:1694`

Тот же блок и тот же текст комментария, что в §4.3 (отступ этого места — 8 пробелов).

Существующие guard'ы «> int.MaxValue → NotSupported» **оставить**: они сохраняют прежний код отказа
для значений, которые не представимы в `int`, и не мешают новому пределу (1 ГиБ < int.MaxValue,
поэтому новый guard срабатывает раньше и возвращает тот же `NotSupported`).

Код отказа — `NotSupported`: данные формата корректны и проходят wire-валидацию, превышена политика
среды выполнения (согласовано с C4).

## 5. Тесты (добавить в `SevenZipFolderDecoder.Tests.cs`)

Строить folder'ы через существующие хелперы файла (см. тесты C4/C4b: `CreateSingleCoderStreamsInfo`,
`CreateLzma1CoderForRed`, `CreateBcj2…`); байты заголовка собирать не нужно. Свойства кодека для
PPMd — 5 байт: `[0] = order`, `[1..4] = memSize` little-endian (см. комментарий `:748`). Для LZMA1 —
5 байт: `[0] = lc/lp/pb`, `[1..4] = dictionarySize` little-endian.

### 5.1 Unit-тест политики

`SevenZipMemoryPolicy.MaxCodecBufferBytes == 1L << 30` — фиксирует утверждённое владельцем значение,
чтобы его изменение было видно в диффе.

### 5.2 Два RED-теста

1. **PPMd.** coder PPMd со свойствами, где `memSize = (1 ГиБ) + 1` (`1073741825`, входит в
   wire-границы `[2048 .. 4294967259]` и меньше `int.MaxValue`), packed-данные короткие.
   Утверждения: результат `NotSupported` и дельта `GC.GetAllocatedBytesForCurrentThread`
   `< 1_048_576`.
2. **LZMA1 (конвейер).** coder LZMA1 со свойствами, где `dictionarySize = (1 ГиБ) + 1`.
   Те же утверждения.

Значения выбраны как минимальные выше предела и ниже `int.MaxValue`: значения выше `int.MaxValue`
отклонялись и до правки, поэтому RED не доказывают (требование `ACCEPTANCE_C.md` §C5).

### 5.3 ⚠ Требования безопасности при снятии RED (обязательно прочитать)

До правки эти два теста приводят к реальной аллокации ~1 ГиБ каждый (PPMd дополнительно
инициализирует модель, LZMA1 — очищает словарь). Поэтому:

- запускать RED **по одному тесту**, фильтром по имени, а не всем набором;
- закрыть другие приложения, потребляющие память;
- если среда не может выделить память и тест завершается `OutOfMemoryException` — это
  **допустимое и даже более сильное** доказательство дефекта: зафиксировать текст исключения
  в отчёте как RED, не пытаться «починить» тест;
- тест с `int.MaxValue` и тем более с wire-максимумом PPMd (~4 ГиБ) до правки **не запускать**.

### 5.4 Позитивный контроль (GREEN и до, и после правки)

- Один тест с PPMd `memSize` ровно `1 ГиБ` (граница «не больше» → предел не срабатывает) и один с
  LZMA1 `dictionarySize` ровно `1 ГиБ`. Ожидание: результат НЕ `NotSupported` по причине предела
  (фактический код может быть любым другим — данные не декодируются; привести факт в отчёте).
  ⚠ Эти тесты тоже выделяют ~1 ГиБ, поэтому гонять их точечно и по тому же правилу §5.3.
  Если среда не тянет — заменить граничный контроль на значения `1 ГиБ − 1` с утверждением
  «не NotSupported» и честно описать замену в отчёте.
- Основной позитивный контроль — существующие fixture и интероп: наибольший словарь в fixture
  `TestData/Real` равен 2^26 = 64 МиБ, PPMd встречается с `mem16` (~16 МиБ), то есть до предела
  1 ГиБ запас более чем в 15 раз. Прогон из §6.5 обязан быть зелёным.

Новых тестов: минимум 5 (1 unit + 2 RED + 2 граничных). Ожидание полного прогона:
`1830 passed / 5 skipped / 1835` (или фактическое число с объяснением).

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `SevenZipFolderDecoder.cs`: `:745`–`:790` (PPMd), `:1060`–`:1090` (LZMA1 конвейер),
   `:1680`–`:1700` (продюсер LZMA1 в BCJ2); `SevenZipMemoryPolicy.cs` целиком;
   `Ppmd/Ppmd7Decoder.cs:25`–`:50` и `Lzma1/LzmaDictionary.cs:55`–`:65` (чтобы видеть аллокации,
   которые остаются нетронутыми).
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (ловушка `--no-build` — в
   `tasks/C3D_SPEC_PACK.md` §7), прогнать `SevenZipFolderDecoder*` и `Ppmd*` — записать числа.
3. Написать unit-тест политики (§5.1) и добавить константу (§4.1) → GREEN.
4. Написать RED-тест PPMd (§5.2 №1), снять RED **до** правки по правилам §5.3, зафиксировать
   дельту или `OutOfMemoryException`.
5. Внести §4.2 → тест GREEN (дельта < 1 МиБ, результат `NotSupported`).
6. То же для LZMA1: RED-тест (§5.2 №2) → правка §4.3 → GREEN.
7. Внести §4.4 (продюсер BCJ2). Тест на эту точку желателен, но построение входа BCJ2 с
   LZMA1-продюсером и огромным словарём может оказаться непропорционально сложным: если за 15 минут
   ввода не получилось — НЕ имитировать покрытие, а записать в отчёт факт и основание (тимлид
   проверит эту точку чтением кода и диффа).
8. Добавить граничные тесты §5.4 → GREEN.
9. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~Ppmd|FullyQualifiedName~Lzma|FullyQualifiedName~SevenZipArchiveDecoder"`
10. Интероп и fixture (обязательно — доказательство отсутствия ложных отказов):
    `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
11. Полный прогон `dotnet test tests/Lzma.Core.Tests -c Release`; затем
    `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
12. `dotnet build -c Release -t:Rebuild` → 0 ошибок, ≤ 67 предупреждений.
13. `git status --short`, `git diff --numstat` → ровно три файла allowlist; в production-диффе —
    одна новая константа и три проверки, больше ничего.
14. Отчёт `.agent/reports/C5A_EXECUTOR_REPORT.md`. НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида

- Предел стоит во всех трёх точках (§4.2, §4.3, §4.4) и ни в одной из них не отменена wire-валидация
  PPMd и существующие guard'ы «> int.MaxValue».
- Кодеки (`Ppmd7Model`, `Ppmd7Decoder`, `LzmaDictionary`, `LzmaDecoder`) и их тесты не изменены.
- Оба RED показаны фактическим прогоном до правки (дельта аллокаций или `OutOfMemoryException`),
  значения — выше 1 ГиБ и ниже `int.MaxValue`.
- Интероп и fixture зелёные: `Real7z`/`Interop` без падений.
- Полный прогон 1830 / 5 / 1835 (или факт с объяснением); UI 239 / 0 / 0; `-t:Rebuild` 0 / ≤ 67.
- В отчёте честно указано, покрыт ли тестом продюсер BCJ2 (§6.7), и приведены фактические коды
  результатов граничных тестов.

## 8. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде»,
«экономит память всегда». Допустимо: «размер буфера кодека ограничен политикой до 1 ГиБ»,
«значения выше предела отклоняются контролируемым результатом NotSupported до аллокации»,
«легитимные архивы с большим словарём требуют подъёма предела (публичные опции — шаг C10)».
Комментарии, имена тестов и отчёт — на русском.
