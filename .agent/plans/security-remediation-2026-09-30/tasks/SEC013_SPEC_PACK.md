# SEC-013 — автономный контракт: читатель NextHeader не выделяет буферы по заявленным значениям заголовка до поступления данных

> Соответствует находке **MAJOR-2** внешнего ревью `.agent/reports/BRANCH_REVIEW_phase-C.md`.
> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила — как в
> `tasks/C6_SPEC_PACK.md`: не коммитить и не пушить, существующие тесты не менять, при падении
> существующего теста — откат и `BLOCKED`, отчёт инкрементально и статус первым в
> `.agent/reports/SEC013_EXECUTOR_REPORT.md`.

## 1. Состояние

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-codec-limits (активна, переключаться не нужно)
HEAD:     548fe78
Worktree: чист
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1851 passed / 5 skipped / 1856
          Lzma.Ui.Tests   → 239 / 0 / 0
Номера строк сняты с HEAD 548fe78; перед каждой правкой сверять их grep'ом по тексту.
```

## 2. Allowlist (ровно два файла)

```text
src/Lzma.Core/SevenZip/Reading/SevenZipNextHeaderReader.cs
tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipNextHeaderReaderLimitsAndReset.Tests.cs
```

Другие файлы не менять. В частности **не трогать** `SevenZipArchiveReader.cs`,
`SevenZipArchiveDecoder.cs`, `SevenZipArchiveStreamReader.cs` (потоковый маршрут уже проверяет
`nextHeaderPos + nextHeaderSize > archive.Length` → `InvalidData`, `:49`–`:51`) и не менять
публичные сигнатуры: `SevenZipNextHeaderReader` — публичный тип, его API остаётся как есть.

## 3. Дефект (две точки, один класс)

Инкрементальный читатель выделяет буферы **сразу по значениям из недоверенного 32-байтного
стартового заголовка**, до того как соответствующие данные пришли:

```text
:63     private const int _maxPackedStreamsBytes = int.MaxValue;   ← проверка ниже по сути пустая
:192    _skipRemaining = _signatureHeader.NextHeaderOffset;
:194    if (_skipRemaining > _maxPackedStreamsBytes)               ← ловит только > int.MaxValue
:197    _packedStreams = _skipRemaining == 0
:199      : new byte[checked((int)_skipRemaining)];                ← ТОЧКА 1: до 2 ГиБ сразу

:203    if (_signatureHeader.NextHeaderSize > int.MaxValue)        ← ловит только > int.MaxValue
:206    _nextHeader = new byte[(int)_signatureHeader.NextHeaderSize];  ← ТОЧКА 2: до 2 ГиБ сразу
```

Оба значения приходят из файла и не связаны с его фактической длиной. Внешний аудитор снял
прогоном: файл 96 байт с `NextHeaderOffset = 0x7FFFFF00` → дельта аллокаций **2 147 486 408 байт**
и результат `NeedMoreData`; с `NextHeaderOffset = 0x7FFFFFFF` → **`OutOfMemoryException`
("Array dimensions exceeded supported range") наружу из публичного API**. Точка 2 (`:206`) — тот же
класс дефекта для `NextHeaderSize`; в ревью она явно не названа, найдена тимлидом при проверке.

Достижимость из публичного API: `SevenZipArchiveReader` (`:23` — поле `_nextHeaderReader = new()`)
используется в `SevenZipArchiveDecoder.cs:184`, `:681`, `:782` и в `SevenZipArchiveInspector.cs:28`,
то есть из `DecodeToArray`, `DecodeToEntries`, `ExtractToDirectory` (байтовый маршрут) и из
инспектора. UI открывает 7z ≤ 2 ГиБ in-memory, поэтому путь пользовательский.

Оба буфера заполняются одинаково: `take = min(доступно, осталось)` и копирование в
`AsSpan(_filled)` (`:228`–`:236` для packed streams, `:262`–`:270` для next header). Значит
физический массив можно растить по мере поступления данных — поведение для корректных архивов
не изменится.

## 4. Правка: ленивое наращивание вместо eager-аллокации

Смысл: выделять не больше, чем реально пришло байт (с небольшим запасом на рост), и никогда не
больше заявленного размера. Код результата не меняется: при нехватке данных по-прежнему
`NeedMoreInput`, при расхождении CRC — `InvalidData`.

### 4.1 Поля (рядом с `:76`–`:81`)

Добавить два поля целевого (заявленного) размера и константу начального запаса:

```csharp
  // SEC-013: заявленные размеры держим отдельно от физического буфера — буфер растёт по мере
  // поступления данных, а не выделяется целиком по недоверенному значению заголовка.
  private int _packedStreamsTarget;
  private int _nextHeaderTarget;

  // Начальный запас роста: достаточно для типичного заголовка и ограничивает число переразбиений.
  private const int _growFloor = 64 * 1024;
```

В `Reset()` (`:122`–`:130` рядом с `_skipRemaining = 0;` и `_packedStreams = [];`) обнулить оба
новых поля.

### 4.2 Шаг подготовки (замена `:197`–`:207`)

Заменить

```csharp
        _packedStreams = _skipRemaining == 0
          ? []
          : new byte[checked((int)_skipRemaining)];
        _packedStreamsFilled = 0;

        // Если NextHeaderSize не помещается в int — пока не поддерживаем.
        if (_signatureHeader.NextHeaderSize > int.MaxValue)
          return SetTerminal(SevenZipNextHeaderReadResult.NotSupported);

        _nextHeader = new byte[(int)_signatureHeader.NextHeaderSize];
        _nextHeaderFilled = 0;
```

на

```csharp
        // SEC-013: буфер не выделяется по заявленному NextHeaderOffset. Заявленный размер
        // запоминается как цель, физический массив растёт в EnsureCapacity по фактически
        // поступившим данным. Для файла-«бомбы» в 96 байт это килобайты вместо гигабайтов,
        // а для корректного архива, поданного целиком, — ровно одно выделение нужного размера.
        _packedStreams = [];
        _packedStreamsTarget = (int)_skipRemaining;
        _packedStreamsFilled = 0;

        // Если NextHeaderSize не помещается в int — пока не поддерживаем.
        if (_signatureHeader.NextHeaderSize > int.MaxValue)
          return SetTerminal(SevenZipNextHeaderReadResult.NotSupported);

        _nextHeader = [];
        _nextHeaderTarget = (int)_signatureHeader.NextHeaderSize;
        _nextHeaderFilled = 0;
```

Проверку `_skipRemaining > _maxPackedStreamsBytes` (`:194`) оставить как есть: она по-прежнему
отсекает значения, не представимые в `int`, поэтому приведение `(int)_skipRemaining` безопасно.

### 4.3 Вспомогательный метод (добавить рядом с `SetTerminal`, `:285`)

```csharp
  /// <summary>
  /// SEC-013: наращивает физический буфер так, чтобы в него поместилось <paramref name="required"/>
  /// байт, но не больше заявленного <paramref name="target"/>. Рост геометрический с полом
  /// <c>_growFloor</c>, поэтому при подаче данных кусками число переразбиений логарифмическое,
  /// а при подаче целиком выделяется ровно нужный размер.
  /// </summary>
  private static void EnsureCapacity(ref byte[] buffer, int required, int target)
  {
    if (buffer.Length >= required)
      return;

    int capped = Math.Min(required, target);
    int doubled = buffer.Length == 0 ? 0 : buffer.Length * 2;
    int newSize = Math.Min(target, Math.Max(Math.Max(capped, doubled), Math.Min(_growFloor, target)));
    if (newSize < required)
      newSize = Math.Min(target, required);

    Array.Resize(ref buffer, newSize);
  }
```

### 4.4 Шаг `SkipToNextHeader` (`:225`–`:241`)

Заменить блок копирования на

```csharp
        ulong takeU64 = Math.Min((ulong)available, _skipRemaining);
        int take = (int)takeU64;

        if (take > 0)
        {
          EnsureCapacity(ref _packedStreams, _packedStreamsFilled + take, _packedStreamsTarget);
          input.Slice(bytesConsumed, take)
            .CopyTo(_packedStreams.AsSpan(_packedStreamsFilled));
          _packedStreamsFilled += take;
        }
```

(остальное в шаге не меняется: `_skipRemaining -= takeU64;` и возврат `NeedMoreInput` при
`_skipRemaining > 0` остаются).

### 4.5 Шаг `NextHeader` (`:248`–`:270`)

- `int need = _nextHeader.Length - _nextHeaderFilled;` → `int need = _nextHeaderTarget - _nextHeaderFilled;`
- CRC считать по заполненной части, а не по физическому массиву:
  `uint crc = Crc32.Compute(_nextHeader);` → `uint crc = Crc32.Compute(_nextHeader.AsSpan(0, _nextHeaderTarget));`
  (проверить сигнатуру `Crc32.Compute`: если она принимает только `byte[]` или
  `ReadOnlySpan<byte>`, передать span; при отсутствии такой перегрузки — `BLOCKED`, не добавлять
  перегрузку в `Crc32` в этом шаге).
- перед копированием добавить `EnsureCapacity(ref _nextHeader, _nextHeaderFilled + take, _nextHeaderTarget);`
- проверку «прочитан не полностью» вести от цели: `if (_nextHeaderFilled < _nextHeaderTarget)`.

### 4.6 Публичные свойства (`:112`, `:117`)

`NextHeader` сейчас возвращает весь физический массив; при ленивом росте он может быть больше цели.
Заменить `public ReadOnlyMemory<byte> NextHeader => _nextHeader;` на
`public ReadOnlyMemory<byte> NextHeader => _nextHeader.AsMemory(0, _nextHeaderTarget);`
(`PackedStreams` уже возвращает `AsMemory(0, _packedStreamsFilled)` — не менять). Сигнатуры и типы
свойств остаются прежними.

### 4.7 Комментарии

В XML-комментарий класса (`:28`–`:46`, блок «Важно») добавить одну строку про то, что буферы
растут по фактически поступившим данным, а не по заявленным размерам заголовка (SEC-013).
Другие комментарии не переписывать.

## 5. Тесты (добавить в `SevenZipNextHeaderReaderLimitsAndReset.Tests.cs`)

Существующие тесты файла и `SevenZipNextHeaderReader.Tests.cs` **не менять** — они обязаны остаться
зелёными без правок (это доказательство, что ленивый рост не изменил содержимое `PackedStreams` и
`NextHeader`). Заголовок для тестов собирать так же, как это делают существующие тесты файла
(32-байтный стартовый заголовок: сигнатура, версия, CRC, `NextHeaderSize`, `NextHeaderOffset`,
`NextHeaderCrc`); готовый хелпер взять из них, новый хелпер не изобретать.

### 5.1 RED-тест 1: огромный `NextHeaderOffset` при коротком входе

Вход — только стартовый заголовок (32 байта, дальше данных нет), `NextHeaderOffset = 0x7FFFFFFF`,
`NextHeaderSize = 0`.

- Измерить дельту аллокаций вокруг `reader.Read(...)`:
  `long before = GC.GetAllocatedBytesForCurrentThread();` … `long after = …;`
- Утверждения ПОСЛЕ правки: результат `NeedMoreInput` (зафиксировать фактический код и до, и после
  правки — он обязан совпасть) и дельта аллокаций **меньше 1 МиБ**.
- **RED ДО правки:** `OutOfMemoryException` ("Array dimensions exceeded supported range") либо
  дельта ≈ 2 147 483 647 байт — привести фактическое значение/исключение в отчёте.

### 5.2 RED-тест 2: огромный `NextHeaderSize` (точка 2, `:206`)

Вход — 32 байта, `NextHeaderOffset = 0`, `NextHeaderSize = 0x7FFFFFFF`.
Утверждения после правки: результат `NeedMoreInput` (фактический код до и после совпадает),
дельта аллокаций меньше 1 МиБ. До правки — `OutOfMemoryException` или дельта ≈ 2 ГиБ (привести факт).

### 5.3 Позитивный контроль: корректный архив читается побайтово теми же результатами

Взять существующий валидный набор байт (fixture или хелпер существующих тестов), подать его
**кусками по 7 байт** до `Ok`, и утвердить: результат `Ok`, `NextHeader.Length` равен заявленному
`NextHeaderSize`, содержимое `NextHeader` и `PackedStreams` совпадает с полученным при подаче всего
входа одним вызовом. Это доказывает, что ленивый рост не ломает инкрементальный сценарий.

### 5.4 Контроль отсутствия перерасхода для легитимного случая

Один вызов `Read` с полным корректным входом: дельта аллокаций не больше, чем
`NextHeaderOffset + NextHeaderSize + 128 КиБ` (запас на служебные объекты). Защищает от регрессии,
при которой рост стал бы квадратичным или избыточным.

Новых тестов: 4. Ожидание полного прогона: **1855 / 5 / 1860**.

### 5.5 Запреты по тестам

Не выделять гигабайты (после правки их и не будет, но до правки RED-тест обязан падать быстро —
если среда не может выделить 2 ГиБ, тест упадёт с `OutOfMemoryException`, это и есть RED;
записать факт), не заполнять диск, не использовать UNC-пути, не писать wall-clock-утверждения,
не менять существующие тесты и хелперы, не добавлять другие файлы.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `SevenZipNextHeaderReader.cs` целиком (файл небольшой): шаги машины состояний,
   `Reset()`, свойства, `SetTerminal`. Прочитать оба существующих тестовых файла читателя и
   понять, как они собирают стартовый заголовок.
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (ловушка `--no-build` — в
   `tasks/C3D_SPEC_PACK.md` §7), прогнать `SevenZipNextHeaderReader*` и записать число.
3. Написать тесты §5.1 и §5.2 и снять RED **до** правки: привести фактические исключения и дельты
   аллокаций.
4. Внести правки §4.1–§4.7 → тесты §5.1, §5.2 GREEN; коды результата совпадают с п. 3.
5. Добавить §5.3 и §5.4, прогнать.
6. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipNextHeaderReader|FullyQualifiedName~SevenZipArchiveReader|FullyQualifiedName~SevenZipArchiveInspector|FullyQualifiedName~SevenZipArchiveDecoder"`
   — все существующие тесты зелёные **без изменений в них**.
7. Полный прогон `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать 1855 / 5 / 1860.
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` → 0 ошибок, ≤ 67 предупреждений.
10. `git status --short`, `git diff --numstat` → ровно два файла allowlist; в production-диффе
    только описанные в §4 места; публичные сигнатуры не изменились (`git diff -- src/` прочитать
    целиком и перечислить в отчёте каждое изменённое место).
11. Отчёт `.agent/reports/SEC013_EXECUTOR_REPORT.md`. НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида

- Обе eager-аллокации (`:199` и `:206`) заменены ленивым наращиванием; физический буфер никогда не
  превышает заявленный размер и не превышает объём фактически поступивших данных больше чем
  в `_growFloor`/удвоение.
- Публичный API типа не изменился (сигнатуры, типы свойств, enum, конструктор); `NextHeader`
  возвращает память длиной в заявленный размер, а не в физический массив.
- RED снят фактическими числами/исключениями до правки, коды результата до и после совпадают.
- Существующие тесты обоих тестовых файлов читателя зелёные без правок в них.
- Полный прогон 1855 / 5 / 1860 (или фактическое число с объяснением); UI 239 / 0 / 0;
  `-t:Rebuild` 0 ошибок / ≤ 67 предупреждений.
- `CheckForOverflowUnderflow` не включён; новых `public`/`internal` членов нет, кроме приватных
  полей и приватного статического метода.

## 8. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «буферы растут по фактически поступившим данным и ограничены заявленным размером»,
«коды результата не изменены», «устранено исключение OutOfMemoryException из публичного API для
этого входа». Комментарии, имена тестов и отчёт — на русском, без латинских вкраплений в русских
словах и без посторонних письменностей.
