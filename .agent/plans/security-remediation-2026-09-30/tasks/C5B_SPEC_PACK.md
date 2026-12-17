# C5b — автономный контракт (RES-003, остаток): предел словаря LZMA2 во всех четырёх маршрутах

> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила — как в
> `tasks/C5A_SPEC_PACK.md`: не коммитить и не пушить, существующие тесты не менять, при падении
> существующего теста — откат и `BLOCKED`, отчёт инкрементально и статус первым в
> `.agent/reports/C5B_EXECUTOR_REPORT.md`.
>
> Шаг завершает RES-003: `memSize` PPMd и словарь LZMA1 уже ограничены в `da4c002` (шаг C5a),
> здесь — словарь LZMA2. Константа политики `SevenZipMemoryPolicy.MaxCodecBufferBytes = 1 ГиБ`
> **уже существует**, менять её нельзя (значение утверждено владельцем 2026-10-27).

## 1. Состояние

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-codec-limits (активна, переключаться не нужно)
HEAD:     da4c002
Worktree: чист
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1831 passed / 5 skipped / 1836
          Lzma.Ui.Tests   → 239 / 0 / 0
          интероп и fixture (фильтр Real7z|Interop) → 153 / 0 / 0
Все номера строк сняты с HEAD da4c002 и сверены grep'ом. Перед каждой правкой сверять по тексту.
```

## 2. Allowlist (ровно два файла)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs
```

`SevenZipMemoryPolicy.cs` не трогать (константа уже есть). Кодеки (`Lzma2Decoder`,
`Lzma2IncrementalDecoder`, `Lzma1/LzmaDecoder`, `LzmaDictionary`) и их тесты не менять — предел
ставится в точке декодирования архива, как и в C5a.

## 3. Дефект и где именно дыра

Размер словаря LZMA2 задаётся **одним байтом свойств** и вычисляется по таблице
(`SevenZipLzma2Coder.TryDecodeDictionarySize`, `:30`–`:46`):

```text
p > 40            → false (свойства не распознаны)
p == 40           → 0xFFFFFFFF (~4 ГиБ)
иначе             → (2 | (p & 1)) << (p / 2 + 11)
                    p = 36 → 2^30 = 1 ГиБ (ровно предел, допустимо)
                    p = 37 → 3·2^29 = 1,5 ГиБ (первое значение ВЫШЕ предела)
                    p = 38 → 2 ГиБ, p = 39 → 3 ГиБ
```

Словарь выделяется целиком внутри кодека: `Lzma2IncrementalDecoder` (`:177`, `:222`) создаёт
`Lzma1.LzmaDecoder(…, _dictionarySize)` → `Lzma1/LzmaDictionary.cs:61` `_buffer = new byte[size]`.

Текущая защита есть **только в двух in-memory точках** и только на представимость в `int`:

```text
:1005  TryDecodeDictionarySize(...)   :1008 guard «> int.MaxValue → NotSupported»   :1011 DecodeToArray
:1652  TryDecodeDictionarySize(...)   :1655 guard «> int.MaxValue → NotSupported»   :1658 DecodeToArray (продюсер BCJ2)
```

А **два потоковых маршрута не защищены вовсе** — там байт свойств уходит прямо в кодек:

```text
:85-88    DecodeFolderToStream: TryGetSingleLzma2Coder(… out byte lzma2PropertiesByte)
            → Lzma2Decoder.DecodeToStream(packStream, lzma2PropertiesByte, output, …)
:201-206  DecodeFolderStreamToStream: Lzma2Properties.TryParse(lzma2PropertiesByte, out properties)
            → Lzma2Decoder.DecodeStreamToStream(archive, packSize, properties, output, …)
```

Внутри кодека `Lzma2Properties.TryGetDictionarySizeInt32` (`Lzma2/Lzma2Properties.cs:59`–`:67`)
отклоняет только `0xFFFF_FFFF` и значения больше `int.MaxValue`, то есть `p = 37..39`
(1,5 / 2 / 3 ГиБ) проходят и приводят к аллокации соответствующего словаря.

Обе функции `DecodeFolderToStream` (`:78`) и `DecodeFolderStreamToStream` (`:183`) присваивают
`bytesWritten = 0` в самом начале, поэтому ранний `return` безопасен — out-параметр определён.

## 4. Четыре правки (код дословно)

### 4.1 Быстрый потоковый путь — внутри ветви `if (TryGetSingleLzma2Coder(…))`, перед `:88`

```csharp
      // RES-003: словарь LZMA2 выделяется целиком внутри кодека (Lzma2IncrementalDecoder →
      // Lzma1.LzmaDecoder → LzmaDictionary._buffer = new byte[size]), поэтому размер, заданный
      // байтом свойств, ограничивается политикой до входа в кодек. Если свойства не распознаны
      // (TryDecodeDictionarySize вернул false), поведение не меняется — ошибку обработает
      // прежний путь внутри кодека.
      if (SevenZipLzma2Coder.TryDecodeDictionarySize(lzma2PropertiesByte, out uint streamDictSize)
          && streamDictSize > SevenZipMemoryPolicy.MaxCodecBufferBytes)
        return SevenZipFolderDecodeResult.NotSupported;
```

### 4.2 `DecodeFolderStreamToStream` — между `:202` (после `TryParse`) и `:204` (`archive.Position`)

```csharp
      // RES-003: тот же предел для потокового маршрута из архива-Stream. DictionarySize уже
      // разобрана из байта свойств, поэтому повторно декодировать её не нужно.
      if (properties.DictionarySize > SevenZipMemoryPolicy.MaxCodecBufferBytes)
        return SevenZipFolderDecodeResult.NotSupported;
```

### 4.3 In-memory конвейер — сразу после guard'а `:1008`–`:1009`, до `:1011`

```csharp
    // RES-003: предел буфера кодека (словарь LZMA2) — до входа в кодек. Существующий guard
    // «> int.MaxValue» сохранён: он отвечает за представимость значения, а не за политику.
    if (dictionarySize > SevenZipMemoryPolicy.MaxCodecBufferBytes)
      return SevenZipFolderDecodeResult.NotSupported;
```

### 4.4 Продюсер LZMA2 в BCJ2 — сразу после guard'а `:1655`–`:1656`, до `:1658`

Тот же блок и тот же комментарий, что в §4.3, с отступом этого места (8 пробелов).

### 4.5 Что НЕ менять

- константу `MaxCodecBufferBytes` и функцию `GetMaxUnpackBytes`;
- guard'ы «> int.MaxValue → NotSupported» (`:1008`, `:1655`) и «TryDecodeDictionarySize вернул
  false → InvalidData» (`:1005`, `:1652`);
- блоки RES-002 (политика распаковки folder'а) и проверки RES-003 из C5a;
- кодеки и их тесты; публичный API и сигнатуры.

Код отказа — `NotSupported`: свойства формата корректны, превышена политика среды выполнения
(согласовано с C4 и C5a).

## 5. Тесты (добавить в `SevenZipFolderDecoder.Tests.cs`)

Использовать существующие хелперы файла (`CreateSingleCoderStreamsInfo`, `DecodeSingleCoderFolderRed`
и появившиеся в C5a `CreateLzma1CoderForRedDict`, `CreatePpmdCoderForRed`); при необходимости
добавить приватный хелпер `CreateLzma2CoderForRed(byte propertiesByte)` — свойства LZMA2 это
ОДИН байт (в отличие от пяти байт LZMA1). Существующие тесты и хелперы не менять.

### 5.1 Unit-тест таблицы размеров (фиксирует расчёт, на котором держится весь шаг)

`SevenZipLzma2Coder.TryDecodeDictionarySize` — public static, вызывается из теста напрямую:
- `36` → `1073741824` (ровно 1 ГиБ, наибольшее допустимое);
- `37` → `1610612736` (1,5 ГиБ, первое отклоняемое);
- `40` → `0xFFFFFFFF`;
- `41` → `false`.

### 5.2 Четыре RED-теста — по одному на каждую точку §4

Во всех четырёх байт свойств = **37** (1,5 ГиБ: выше предела, ниже `int.MaxValue` — значения выше
`int.MaxValue` отклонялись и до правки, поэтому RED не доказывают; требование `ACCEPTANCE_C.md` §C5).
packed-данные — короткий мусор (например 8 байт). Утверждения: результат
`SevenZipFolderDecodeResult.NotSupported`.

| # | Точка | Как вызвать |
|---|---|---|
| 1 | §4.3 (in-memory конвейер) | `DecodeFolderToArray(streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out _)` |
| 2 | §4.1 (быстрый потоковый) | `DecodeFolderToStream(streamsInfo, packedStreams, 0, options, new MemoryStream(), out _)` |
| 3 | §4.2 (поточный из архива) | `DecodeFolderStreamToStream(streamsInfo, archiveStream, 0, 0, options, new MemoryStream(), out _)` — архив-поток собрать так, чтобы `packStart`/`packSize` указывали на мусор (образец есть в существующих тестах `DecodeFolderStreamToStream`) |
| 4 | §4.4 (продюсер BCJ2) | folder с BCJ2 и LZMA2-продюсером со свойствами 37 → `TryDecodeBcj2InputStreamsToArrays(...)` либо `DecodeFolderToArray` (как в тесте C5a на продюсера LZMA1) |

**Важно про форму RED для LZMA2 (отличие от C5a).** Словарь LZMA2 выделяется **лениво** — при первом
чанке данных (`Lzma2IncrementalDecoder:177/:222`), поэтому на мусорных packed-данных большой
аллокации до правки может и не произойти: RED здесь доказывается **сменой кода отказа**
(до правки — `InvalidData` или иной, после — `NotSupported`). Исполнитель обязан для каждого из
четырёх тестов снять фактический код результата ДО правки и привести его в отчёте. Если до правки
тест тоже даёт `NotSupported` (то есть не дискриминирует) — не подгонять, а зафиксировать факт и
вернуть `BLOCKED` с объяснением. Пытаться построить валидный LZMA2-поток ради наблюдения аллокации
НЕ нужно: путь к аллокации подтверждён чтением кода и уже доказан в C5a для LZMA1.

### 5.3 Граничный тест (GREEN и до, и после правки)

Байт свойств = **36** (ровно 1 ГиБ) через in-memory маршрут: ожидать «не `NotSupported`»
(фактический код привести в отчёте — на мусорных данных он, скорее всего, `InvalidData`).
Смысл: предел строгий (`>`), на границе не срабатывает, легитимные архивы со словарём 1 ГиБ
не отклоняются.

Новых тестов: 6 (1 unit + 4 RED + 1 граничный). Ожидание полного прогона:
`1837 passed / 5 skipped / 1842`.

### 5.4 Запреты по тестам

Не выделять гигабайты (в этом шаге таких тестов быть не должно вовсе), не создавать fixture-файлы,
не использовать wall-clock-утверждения, не менять существующие тесты, не добавлять другие файлы.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `SevenZipFolderDecoder.cs`: `:68`–`:112` (`DecodeFolderToStream`), `:172`–`:210`
   (`DecodeFolderStreamToStream`), `:1000`–`:1015` (конвейер), `:1645`–`:1660` (продюсер BCJ2);
   `SevenZipLzma2Coder.cs:25`–`:46` (таблица размеров); `Lzma2/Lzma2Properties.cs:55`–`:70`
   (`TryGetDictionarySizeInt32`); `Lzma2/Decoder/Lzma2IncrementalDecoder.cs:170`–`:225`
   (ленивое создание `LzmaDecoder`) и `Lzma1/LzmaDictionary.cs:55`–`:65` (аллокация).
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (именно тестовый проект — ловушка
   `--no-build` описана в `tasks/C3D_SPEC_PACK.md` §7), прогнать `SevenZipFolderDecoder*` и `Lzma2*`,
   записать числа.
3. Написать unit-тест §5.1 → GREEN (он не зависит от правок и проверяет таблицу).
4. Написать RED-тест №1 (§4.3), снять фактический код ДО правки, внести §4.3 → `NotSupported`.
5. Повторить цикл для №2 (§4.1), №3 (§4.2), №4 (§4.4): сначала фиксация кода до правки, затем
   правка, затем GREEN. После каждой правки прогонять `SevenZipFolderDecoder*`.
6. Добавить граничный тест §5.3 → GREEN.
7. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~Lzma2|FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~Bcj2"`
8. Интероп и fixture (доказательство отсутствия ложных отказов):
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~Real7z|FullyQualifiedName~Interop"` → ожидать 153 / 0 / 0.
9. Полный прогон `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать 1837 / 5 / 1842.
10. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
11. `dotnet build -c Release -t:Rebuild` → 0 ошибок, ≤ 67 предупреждений.
12. `git status --short`, `git diff --numstat` → ровно два файла allowlist; в production-диффе
    четыре проверки и комментарии, больше ничего; удалённых строк нет.
13. Отчёт `.agent/reports/C5B_EXECUTOR_REPORT.md`. НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида

- Четыре проверки стоят во всех четырёх точках (§4.1–§4.4), каждая — **до** вызова кодека;
  guard'ы `> int.MaxValue` и проверка распознанности свойств сохранены.
- Кодексы и их тесты не изменены (`git status` по `src/Lzma.Core/Lzma2` и `src/Lzma.Core/Lzma1` пуст).
- Для каждого из четырёх RED-тестов в отчёте приведён фактический код результата ДО правки и после;
  если хотя бы один не дискриминирует — это честно указано, а не замаскировано.
- Unit-тест таблицы размеров зелёный (36 → 1 ГиБ, 37 → 1,5 ГиБ, 40 → 0xFFFFFFFF, 41 → false).
- Интероп и fixture: 153 / 0 / 0 (наибольший словарь в fixture `TestData/Real` — 2^26 = 64 МиБ,
  запас до предела 16×, поэтому ложных отказов быть не должно).
- Полный прогон 1837 / 5 / 1842 (или фактическое число с объяснением); UI 239 / 0 / 0;
  `-t:Rebuild` 0 ошибок / ≤ 67 предупреждений.
- Публичный API не изменён; новых `public`/`internal` членов нет.
- В отчёте зафиксировано известное последствие (его внесут в документацию отдельным шагом):
  предел теперь действует и на **настоящие потоковые маршруты** LZMA2, поэтому легитимный архив
  со словарём больше 1 ГиБ (байт свойств 37–39) будет отклонён `NotSupported` — это сознательное
  следствие утверждённой политики, а не дефект.

## 8. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «размер словаря кодека ограничен политикой до 1 ГиБ», «значения выше предела
отклоняются контролируемым результатом NotSupported до входа в кодек», «легитимные архивы
со словарём больше 1 ГиБ требуют подъёма предела (публичные опции — шаг C10)».
Комментарии, имена тестов и отчёт — на русском.
