# C3c — автономный контракт микрошага (RES-001, `SevenZipFilesInfoReader`)

> **Версия 2 (2026-10-27).** Первая версия контракта содержала два дефекта, найденных
> исполнителем и подтверждённых тимлидом по коду: (1) проверки в §5.3/§5.4 возвращали
> `InvalidData` безусловно и ломали приоритет `NotSupported` для `External != 0` (два
> существующих теста); (2) пример граничного теста на имена в §7.2 был недоопределён
> (4 байта `nameBytes` — это одно имя, а не два). Исправлены §5.3, §5.4, §6 (добавлена
> вторая часть доказательства — сохранение кодов отказов), §7.1 (шесть RED-тестов вместо
> четырёх, включая защиту `NotSupported`), §7.2, §8, §9. Исполнитель откатил свои правки
> и вернул `BLOCKED` по правилам — репозиторий чист на `91eb420`, работа начинается заново
> с этой версией контракта.

> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила (роль, запреты,
> порядок, формат отчёта, критерии приёмки) — как в `tasks/C3A_SPEC_PACK.md` §§1, 7–10 и
> `tasks/C3B_SPEC_PACK.md` §6–7. Исполнитель НЕ коммитит и НЕ пушит; отчёт —
> `.agent/reports/C3C_EXECUTOR_REPORT.md`.
>
> **Соответствие нумерации задания:** это подшаг **C3c** из `tasks/C_SEC004_SEC010_BUDGETS.md`,
> суженный до одного файла `SevenZipFilesInfoReader` (второй файл того подшага,
> `SevenZipPackInfoReader`, уже закрыт коммитом `ac08c03`).

## 1. Состояние репозитория

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-resource-budgets     (уже активна, переключаться НЕ нужно)
HEAD:     91eb420
Worktree: чист до начала работы
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1790 passed / 5 skipped / 1795
          Lzma.Ui.Tests   → 239 passed / 0 skipped
```

## 2. Allowlist (ровно два файла)

```text
src/Lzma.Core/SevenZip/Reading/SevenZipFilesInfoReader.cs
tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipFilesInfoReaderNegativeMetadata.Tests.cs
```

## 3. Дефект (RES-001): четыре аллокации по недоверенному `fileCount` до проверки payload

`fileCount` читается из заголовка как varint и проверяется только на `> int.MaxValue` (`:45`),
после чего используется как размер массивов. Каркас блока свойств (`:70`–`:84`) уже гарантирует,
что весь payload заявленного размера присутствует во входе
(`if (size > src.Length - offset) return NeedMoreInput;`), но **внутри** помощников массив по
`fileCount` выделяется раньше, чем проверяется, способен ли payload описать столько элементов:

```text
:276  var result = new string[fileCount];      (TryParseNames)          — до проверки числа имён
:325  bool[] def = new bool[fileCount];        (TryParseCrcDigest)      — до проверки :338
:397  bool[] def = new bool[fileCount];        (TryParseTimeProperty)   — до проверки :410
:478  bool[] def = new bool[fileCount];        (TryParseWinAttribProperty) — до проверки :491
```

Последствие: заголовок с `fileCount` до `int.MaxValue` и payload в несколько байт приводит к
выделению `string[2^31-1]` (~16 ГиБ ссылок) или `bool[2^31-1]` (~2 ГиБ) до того, как будет
обнаружена нехватка данных, — `OutOfMemoryException` наружу вместо контролируемого отказа.

**Не трогать** (уже ограничены, проверка точная): `:362` `new uint[fileCount]` и `:443`
`new ulong[fileCount]`, `:522` `new uint[fileCount]` — им предшествует точная сверка размера
хвоста payload (`crcBytesU64 != payload.Length - offset` и аналоги); `:563` и `:600`
(`TryParseEmptyStreamVector`, `TryParseEmptyStreamsSubVector`) — им предшествует точная сверка
`payload.Length != bytesRequired`. Также не менять `:45` (`> int.MaxValue` → `NotSupported`).

## 4. Ключевое отличие от C3a/C3b: код отказа — `InvalidData`, НЕ `NeedMoreInput`

В `PackInfoReader`/`SubStreamsInfoReader` reader работал прямо по `src`, который в потоковом
маршруте бывает частичным буфером, поэтому отказ был `NeedMoreInput`. Здесь иначе: цикл-каркас
`:81`–`:82` уже вернул `NeedMoreInput`, если payload не поместился во вход, значит к моменту вызова
помощника весь заявленный payload **присутствует**. Нехватка байтов внутри него — признак
некорректных данных, дополнительный вход не поможет. Поэтому базовый код отказа у всех четырёх
проверок — `SevenZipFilesInfoReadResult.InvalidData`, как у соседних проверок в этих же
помощниках (`:338`, `:359`, `:373`, `:410`, `:440`).

**Исключение (важно, версия 2 контракта):** в `TryParseTimeProperty` и
`TryParseWinAttribProperty` исходный код читает байт `External` ПОСЛЕ аллокации и при
`External != 0` возвращает `NotSupported`. Новая проверка стоит раньше аллокации, поэтому
обязана воспроизвести этот приоритет: в ветви `AllAreDefined == 1` байт `External` доступен
как `payload[1]`, и при его ненулевом значении возвращается `NotSupported`. Точный код
приведён в §5.3/§5.4, доказательство эквивалентности по всем ветвям — в §6 (часть 2).
В `TryParseNames` `External` проверяется до аллокации, в `TryParseCrcDigest` пути
`NotSupported` нет вовсе. Менять коды существующих отказов запрещено.

## 5. Четыре проверки (код приведён дословно, вывод предела сделал тимлид)

Во всех четырёх случаях арифметику вести в `long`: `(fileCount + 7)` при `fileCount = int.MaxValue`
переполняет `int`. Каждая проверка — **необходимое условие успеха**, поэтому легитимные архивы она
отклонить не может (доказательства в §6).

### 5.1 `TryParseNames` — перед `var result = new string[fileCount];` (`:276`)

К этому месту `fileCount > 0` (случай `fileCount == 0` обработан выше) и `nameBytes.Length` чётно.
Каждое имя завершается UTF-16 нулём, то есть занимает минимум два байта.

```csharp
    // RES-001: каждое имя завершается UTF-16 нулём и занимает минимум два байта, поэтому
    // fileCount имён не умещаются в nameBytes короче 2*fileCount. Проверка до аллокации:
    // иначе new string[fileCount] выделяет до ~16 ГиБ ссылок по недоверенному счётчику.
    if ((ulong)fileCount * 2UL > (ulong)nameBytes.Length)
      return SevenZipFilesInfoReadResult.InvalidData;
```

### 5.2 `TryParseCrcDigest` — после чтения `allAreDefined`, перед `bool[] def = new bool[fileCount];` (`:325`)

```csharp
    // RES-001: минимальный payload, способный описать fileCount элементов, — либо
    // 1 + 4*fileCount (AllAreDefined = 1), либо 1 + ceil(fileCount/8) (битовый вектор).
    // Проверка до аллокации bool[fileCount] (до ~2 ГиБ по недоверенному счётчику).
    long minRequired = allAreDefined == 1
      ? 1L + 4L * fileCount
      : 1L + ((long)fileCount + 7) / 8;
    if (payload.Length < minRequired)
      return SevenZipFilesInfoReadResult.InvalidData;
```

### 5.3 `TryParseTimeProperty` — перед `bool[] def = new bool[fileCount];` (`:397`)

Здесь в обеих ветвях есть байт `External`, а значение занимает 8 байт (`REAL_UINT64`).

**ИСПРАВЛЕНИЕ КОНТРАКТА от 2026-10-27** (дефект найден исполнителем, подтверждён тимлидом по коду).
Первая версия §5.3/§5.4 возвращала `InvalidData` безусловно и тем самым ломала два существующих
теста: в исходном коде байт `External` читается ПОСЛЕ аллокации `def` (`:430`–`:436`) и при
`External != 0` даёт `NotSupported`. Тесты `TryRead_MTimeExternalData_ЭтоNotSupported` и
`TryRead_WinAttribExternalData_ЭтоNotSupported` (allowlist-файл, строки `:86` и `:139`; вход
`[0x01, 0x01]`, `fileCount = 1`) обязаны остаться зелёными. В ветви `AllAreDefined == 1` байт
`External` — это `payload[1]`, его наличие гарантировано проверкой `payload.Length < 2` в `:391`,
поэтому код отказа выбирается точно:

```csharp
    // RES-001: минимальный payload — либо AllAreDefined + External + 8*fileCount,
    // либо AllAreDefined + битовый вектор + External. Проверка до аллокации bool[fileCount].
    // Приоритет кода отказа сохранён: в ветви AllAreDefined == 1 байт External уже доступен,
    // поэтому некорректный External по-прежнему даёт NotSupported, а не InvalidData.
    long minRequired = allAreDefined == 1
      ? 2L + 8L * fileCount
      : 2L + ((long)fileCount + 7) / 8;
    if (payload.Length < minRequired)
      return allAreDefined == 1 && payload[1] != 0
        ? SevenZipFilesInfoReadResult.NotSupported
        : SevenZipFilesInfoReadResult.InvalidData;
```

Разбор по ветвям — совпадение с исходным поведением обязательно:

| Случай | Исходный код | После проверки |
|---|---|---|
| `AllAreDefined == 1`, `payload[1] != 0` | аллокация, `Array.Fill`, `NotSupported` (`:436`) | `NotSupported` без аллокации |
| `AllAreDefined == 1`, `payload[1] == 0`, места мало | `InvalidData` на сверке `:440` | `InvalidData` раньше |
| `AllAreDefined == 0`, места мало | `InvalidData` на `:410` | `InvalidData` раньше |
| `AllAreDefined` не 0 и не 1 | `InvalidData` на `:427` (после аллокации) | `InvalidData` раньше (формула ветви 0) |

### 5.4 `TryParseWinAttribProperty` — перед `bool[] def = new bool[fileCount];` (`:478`)

То же, но значение занимает 4 байта (`UINT32`), `External` проверяется в `:511`–`:517`,
`InvalidData` при нехватке — в `:491`, сверка хвоста — в `:519`.

```csharp
    // RES-001: минимальный payload — либо AllAreDefined + External + 4*fileCount,
    // либо AllAreDefined + битовый вектор + External. Проверка до аллокации bool[fileCount].
    // Приоритет NotSupported для External != 0 сохранён (разбор по ветвям — в §5.3).
    long minRequired = allAreDefined == 1
      ? 2L + 4L * fileCount
      : 2L + ((long)fileCount + 7) / 8;
    if (payload.Length < minRequired)
      return allAreDefined == 1 && payload[1] != 0
        ? SevenZipFilesInfoReadResult.NotSupported
        : SevenZipFilesInfoReadResult.InvalidData;
```

## 6. Почему проверки не дают ложных отказов и не меняют коды (привести в отчёте)

Доказательство состоит из ДВУХ частей — обе обязательны (первая версия контракта содержала только
первую, что и привело к BLOCKED):

**Часть 1. Проверка — необходимое условие успеха** (значит, легитимный вход она не отклонит):

- **Имена.** Успех требует ровно `fileCount` нулевых терминаторов, каждый — 2 байта, значит
  `nameBytes.Length ≥ 2*fileCount` — в точности условие проверки.
- **CRC, ветвь `allAreDefined == 1`.** Успех требует `4*fileCount == payload.Length - 1`
  (проверка `:359`), откуда `payload.Length = 1 + 4*fileCount = minRequired`.
- **CRC, ветвь `allAreDefined == 0`.** Существующая проверка `:338` требует
  `payload.Length ≥ 1 + definedBytes` — это и есть `minRequired` ветви 0.
- **MTime/WinAttrib, ветвь 1.** Успех требует `V*fileCount == payload.Length - 2`
  (`:440`/`:519`, V = 8 или 4), откуда `payload.Length = 2 + V*fileCount = minRequired`.
- **MTime/WinAttrib, ветвь 0.** Существующая проверка `:410`/`:491` требует
  `payload.Length ≥ 1 + definedBytes + 1` — это `minRequired` ветви 0.

**Часть 2. Коды отказов на путях ПОСЛЕ аллокации сохранены:**

- `TryParseNames`: `External` проверяется ДО аллокации (`:257`–`:259`), поэтому `NotSupported`
  остаётся приоритетным; других кодов после аллокации нет — только `InvalidData`.
- `TryParseCrcDigest`: пути `NotSupported` в помощнике нет вовсе (проверено: 0 вхождений
  в `:310`–`:378`), все отказы после аллокации — `InvalidData`.
- `TryParseTimeProperty` / `TryParseWinAttribProperty`: после аллокации идёт путь
  `External != 0` → `NotSupported` (`:433`–`:436`, `:514`–`:517`) — он учтён условным кодом
  в §5.3/§5.4 (таблица разбора по ветвям).

**Остаточное ограничение (зафиксировать в отчёте честно, не «закрывать»):** после этих проверок
любая аллокация в файле ограничена линейно длиной payload, но разрежённые массивы значений
(`:362`, `:443`, `:522`) сохраняют коэффициент до 32× (CRC/WinAttrib) и 64× (MTime) от длины
payload, поскольку `fileCount` может превышать `definedCount` до 8 раз на байт битового вектора.
Уменьшение коэффициента требует изменения формы возвращаемых данных (публичный API) — вне scope
шага. Отдельно: сжатый заголовок (EncodedHeader) может увеличить доступный payload при малом
размере архива — это зона бюджетов C4/C8, не C3.

## 7. Тесты (добавить в `SevenZipFilesInfoReaderNegativeMetadata.Tests.cs`)

В файле есть хелперы `BuildFilesInfo(byte fileCount, params byte[][] properties)` (`:195`, пишет
счётчик ОДНИМ байтом) и `Property(byte nid, params byte[] payload)` (`:210`, внутри
`checked((byte)payload.Length)`, то есть payload ≤ 255 байт). Существующие хелперы **не изменять**.

Для больших счётчиков добавить в этот же файл приватный хелпер (образец вызова уже работает
в `SevenZipSubStreamsInfoReader.Tests.cs`):

```csharp
  private static byte[] BuildFilesInfoVarCount(ulong fileCount, params byte[][] properties)
  {
    var bytes = new List<byte> { SevenZipNid.FilesInfo };
    SevenZipEncodedUInt64.TryWrite(bytes, fileCount, out _);   // internal, виден через InternalsVisibleTo
    foreach (byte[] property in properties)
      bytes.AddRange(property);
    bytes.Add(SevenZipNid.End);
    return [.. bytes];
  }
```

### 7.1 Шесть RED-тестов (безопасно запускать ДО фикса)

Общая схема: вход с огромным `fileCount` и коротким payload; измерить
`GC.GetAllocatedBytesForCurrentThread()` до и после `SevenZipFilesInfoReader.TryRead`; утверждения:
ожидаемый код результата, `consumed == 0`, дельта аллокаций `< 1_048_576` байт (сообщение
утверждения печатает фактическую дельту). До фикса код результата уже совпадает с ожидаемым,
поэтому дискриминирующее утверждение — **дельта аллокаций**.

| # | nid | `fileCount` | payload | ожидаемый код | аллокация до фикса |
|---|---|---|---|---|---|
| 1 | `SevenZipNid.Name` | `8_000_000` | `[0x00, 0x41, 0x00]` (external = 0, один символ UTF-16 без нуля) | `InvalidData` | `string[8_000_000]` ≈ 64 МиБ |
| 2 | `SevenZipNid.Crc` | `64_000_000` | `[0x00]` (AllAreDefined = 0) | `InvalidData` | `bool[64_000_000]` ≈ 64 МиБ |
| 3 | `SevenZipNid.MTime` | `64_000_000` | `[0x00, 0x00]` (AllAreDefined = 0; два байта нужны, чтобы пройти проверку `payload.Length < 2`) | `InvalidData` | `bool[64_000_000]` ≈ 64 МиБ |
| 4 | `SevenZipNid.MTime` | `64_000_000` | `[0x01, 0x01]` (AllAreDefined = 1, External ≠ 0) | **`NotSupported`** | `bool[64_000_000]` ≈ 64 МиБ |
| 5 | `SevenZipNid.WinAttrib` | `64_000_000` | `[0x00, 0x00]` | `InvalidData` | `bool[64_000_000]` ≈ 64 МиБ |
| 6 | `SevenZipNid.WinAttrib` | `64_000_000` | `[0x01, 0x01]` | **`NotSupported`** | `bool[64_000_000]` ≈ 64 МиБ |

Тесты 4 и 6 — обязательная защита приоритета `NotSupported` (именно её отсутствие в первой версии
контракта сломало бы два существующих теста). Текст падения каждого из шести тестов привести
в отчёте.

**ЗАПРЕЩЕНО** до внесения проверок запускать тесты с `fileCount = int.MaxValue`:
`string[2^31-1]` — это ~16 ГиБ, `bool[2^31-1]` — ~2 ГиБ. В отчёте честно указать, что RED для
предельного значения не воспроизводился намеренно, доказательство дают тесты на 8/64 млн
(тот же путь кода).

### 7.2 Три граничных теста (GREEN и до, и после фикса — защита от ложных отказов)

- **Имена ровно на границе.** `fileCount = 2`, payload `Name` = `[0x00, 0x00, 0x00, 0x00, 0x00]`
  (external + 4 нулевых байта = 2 единицы UTF-16 = два пустых имени). Ожидание: `Ok`,
  `names` = `["", ""]`. Здесь `nameBytes.Length = 4 = 2*fileCount` ровно, то есть условие
  «не больше» проходит на границе.
  (Прежний пример контракта был неверен: 4 байта `nameBytes` — это ОДНО имя, а не два;
  для `["a", ""]` нужно 6 байт — `[0x00, 0x61, 0x00, 0x00, 0x00, 0x00, 0x00]`. Использовать
  вариант с двумя пустыми именами: он проверяет именно равенство.)
- **CRC ровно на границе.** `fileCount = 1`, payload `Crc` = `[0x01, 0x44, 0x33, 0x22, 0x11]`
  (AllAreDefined = 1 + одно значение): длина ровно `1 + 4*1`. Ожидание: `Ok`.
- **На один элемент больше границы.** `fileCount = 3` при тех же 4 байтах `nameBytes`
  (payload `[0x00, 0x00, 0x00, 0x00, 0x00]`): ожидание `InvalidData` — зелёный и до, и после
  проверки; доказывает, что в условии нет лишнего запаса.

Новых тестов в этом шаге: **9** (6 + 3). Ожидание полного прогона: `1799 passed / 5 skipped / 1804`.

### 7.3 Запреты по тестам

Не выделять гигабайты, не создавать fixture-файлы, не использовать wall-clock-утверждения,
не менять существующие тесты и их ожидания (включая `TryRead_MTimeExternalData_ЭтоNotSupported`
и `TryRead_WinAttribExternalData_ЭтоNotSupported`), не добавлять другие тестовые файлы.

## 8. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `SevenZipFilesInfoReader.cs`: каркас `:60`–`:84`, `TryParseNames` `:247`–`:307`,
   `TryParseCrcDigest` `:310`–`:378`, `TryParseTimeProperty` `:381`–`:459`,
   `TryParseWinAttribProperty` `:462`–`:538`.
2. Baseline: `dotnet build src/Lzma.Core -c Release` — записать число предупреждений; прогнать
   все тесты `SevenZipFilesInfoReader*` и записать число (исходная зелёная база, включая два
   теста `NotSupported`).
3. Добавить хелпер `BuildFilesInfoVarCount` и ТОЛЬКО тест 7.1 №1 (имена). Состав фильтра проверить
   через `--list-tests`, затем запустить и зафиксировать RED (имя, текст падения, дельта аллокаций).
4. Внести проверку §5.1 → тест GREEN; перегнать все `SevenZipFilesInfoReader*` — новых падений нет.
5. Повторить цикл 3–4 для CRC (тест №2 + проверка §5.2).
6. Повторить для MTime: сначала тесты №3 и №4, затем проверка §5.3. Обязательно перегнать
   `SevenZipFilesInfoReader*` и убедиться, что `TryRead_MTimeExternalData_ЭтоNotSupported` зелёный.
7. Повторить для WinAttrib: тесты №5 и №6, затем проверка §5.4;
   `TryRead_WinAttribExternalData_ЭтоNotSupported` зелёный.
8. Добавить три граничных теста §7.2 → GREEN.
9. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFilesInfoReader|FullyQualifiedName~SevenZipArchiveReader|FullyQualifiedName~SevenZipHeaderReader"`
10. Полный прогон: `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать
    1799 passed / 5 skipped / 0 failed.
11. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → ожидать 239 / 0 / 0.
12. `dotnet build -c Release -t:Rebuild` → 0 ошибок, предупреждений не больше 67.
13. `git status --short`, `git diff --numstat` → изменены ровно два файла allowlist.
14. Отчёт `.agent/reports/C3C_EXECUTOR_REPORT.md` (статус первым, писать инкрементально).
    НЕ коммитить, НЕ пушить.

Если после внесения проверки ломается существующий тест — НЕ менять тест и НЕ искать обход:
откатить правку (`git checkout -- <файл>`), вернуть `BLOCKED` с фактами (имя теста, ожидаемый
и фактический коды результата, вход). Именно так был найден дефект первой версии этого контракта.

## 9. Критерии приёмки тимлида

- Дифф = четыре проверки (+ комментарии) и один новый приватный хелпер в тесте; других правок нет.
- Все шесть RED показаны текстом падения по дельте аллокаций, каждый — до внесения своей проверки.
- Приоритет `NotSupported` для `External != 0` в MTime и WinAttrib сохранён: тесты №4 и №6 зелёные
  И два существующих теста `…ExternalData_ЭтоNotSupported` зелёные без изменений.
- Код отказа в остальных случаях — `InvalidData` (не `NeedMoreInput`); обоснование в отчёте.
- Арифметика в `long`, включая `((long)fileCount + 7) / 8`.
- Полный прогон зелёный: 1799 / 5 / 1804; UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок / ≤ 67 предупреждений.
- Остаточное ограничение (§6: коэффициенты 32×/64× и EncodedHeader) отражено в отчёте, а не скрыто.
