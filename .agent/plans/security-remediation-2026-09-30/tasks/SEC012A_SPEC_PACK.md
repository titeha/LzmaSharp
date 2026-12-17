# SEC-012a — автономный контракт: фактический вывод LZMA2 в in-memory маршруте 7z ограничен заявленным размером

> Соответствует находке **MAJOR-1** внешнего ревью `.agent/reports/BRANCH_REVIEW_phase-C.md`
> (в части LZMA2). Владелец решил 2026-11-19: чинить до релиза 1.4.0. BZip2 — отдельный шаг
> **SEC-012b**, его здесь не делать.
>
> **Шаг меняет поведение** (новый отказ для архивов, у которых фактический вывод больше заявленного),
> поэтому после приёмки тимлидом идёт кросс-семейное ревью `deepseek/deepseek-flash`. Отчёт пиши так,
> чтобы ревьюеру не пришлось ничего додумывать: факты, числа, что проверено и что нет.
>
> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила — как в
> `tasks/C6_SPEC_PACK.md`: не коммитить и не пушить, существующие тесты не менять, при падении
> существующего теста — откат и `BLOCKED`, отчёт инкрементально и статус первым в
> `.agent/reports/SEC012A_EXECUTOR_REPORT.md`. **Отчёт — на русском.**

## 1. Состояние

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминалах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-codec-limits (активна, переключаться не нужно)
HEAD:     a070f5c
Worktree: чист
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1868 passed / 5 skipped / 1873
          Lzma.Ui.Tests   → 239 / 0 / 0
Номера строк сняты с HEAD a070f5c; перед каждой правкой сверять их grep'ом по тексту.
```

## 2. Allowlist (три файла: два production и один тестовый)

```text
src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs
```

Не менять `BZip2Decoder.cs` (это SEC-012b), `Lzma2IncrementalDecoder.cs`, `SevenZipMemoryPolicy.cs`,
публичные перегрузки `DecodeToArray` и публичный API вообще. `internal`-метод добавить можно:
сборка объявляет `InternalsVisibleTo` для `Lzma.Core.Tests` (`Lzma.Core.csproj:36`).

## 3. Дефект

Политика RES-002 (`SevenZipFolderDecoder.cs:434` и `:1448`) ограничивает **заявленную** сумму
распакованных размеров потоков folder'а, а фактический вывод in-memory маршрута не ограничен ничем:

```text
:1030   Lzma2DecodeResult lzma2Result = Lzma2Decoder.DecodeToArray(
:1031     input: input, dictionaryProp: lzma2PropertiesByte, output: out decoded,
          bytesConsumed: out int lzma2BytesConsumed, progress: progress, token: token);
:1050   if (decoded.Length != expectedUnpackSize)  → InvalidData   ← сверка ПОСЛЕ полного декодирования

:1682   Lzma2DecodeResult lzma2Result = Lzma2Decoder.DecodeToArray(
          input: src, dictionaryProp: lzma2PropertiesByte, output: out decoded,
          bytesConsumed: out int bytesConsumed);                  ← продюсер BCJ2
:1694   if (decoded.Length != expectedSize) → InvalidData         ← тоже после факта
```

Внутри `Lzma2Decoder` все три публичные перегрузки `DecodeToArray` (`:25`, `:40`, `:62`) сводятся к
приватному ядру (`:333`), где выход растёт в `ArrayBufferWriter<byte>` без верхней границы:

```text
:349      Span<byte> outSpan = writer.GetSpan(_defaultOutputChunkSize);
:351      Lzma2DecodeResult result = decoder.Decode(input.Slice(inputOffset), outSpan, out …, out …);
:360      if (result == Lzma2DecodeResult.NeedMoreOutput) { … continue; }   ← растёт, пока не кончится память
:369      output = writer.WrittenSpan.ToArray();
```

Прогон внешнего аудитора: 7z-архив **45 907 байт** с одним LZMA2-folder'ом, заявлено 16 байт,
фактически 300 МиБ нулей → результат `InvalidData`, но дельта аллокаций **1 389 370 384 байта**;
архив **351 551 байт** с фактическими 2,25 ГиБ → **`System.OutOfMemoryException: Cannot allocate a
buffer of size 2147549127` наружу из публичного API**. Затронуты in-memory конвейер, продюсер BCJ2,
декодирование EncodedHeader (идёт через `DecodeFolderToArray`) и потоковый fallback для не-LZMA2
folder'ов (`DecodeNonLzma2FolderFromStream` → `DecodeFolderToArray`).

## 4. Правка (код дословно)

Идея: ограничить рост выхода в приватном ядре значением, которое передаёт вызывающий, и вернуть
`NeedMoreOutput`, когда декодеру нужно больше места, чем разрешено. `Lzma2DecodeResult.NeedMoreOutput`
в enum уже есть — новый код результата не вводим. Публичные перегрузки получают предел
`long.MaxValue`, то есть их поведение не меняется.

### 4.1 Приватное ядро: параметр предела и обрезка выходного span

Заменить метод `:333`–`:372` целиком на

```csharp
  private static Lzma2DecodeResult DecodeToArray(
      Lzma2IncrementalDecoder decoder,
      ReadOnlySpan<byte> input,
      out byte[] output,
      out int bytesConsumed,
      System.Threading.CancellationToken token = default,
      long maxOutputBytes = long.MaxValue)
  {
    int inputOffset = 0;
    var writer = new ArrayBufferWriter<byte>();
    bool decoderAskedForMoreOutput = false;

    while (true)
    {
      // Кооперативная отмена на границе выходного чанка (~64 КБ) — так отменяется
      // и распаковка одного большого файла посреди, а не только между folder-ами.
      token.ThrowIfCancellationRequested();

      // SEC-012: просим у буфера не больше, чем осталось до предела выхода, и ОБРЕЗАЕМ span до
      // этого остатка — GetSpan(sizeHint) может вернуть span длиннее запрошенного, и без обрезки
      // декодер записал бы больше разрешённого.
      long remaining = maxOutputBytes - writer.WrittenCount;

      if (remaining <= 0 && decoderAskedForMoreOutput)
      {
        // Предел исчерпан, а декодер на предыдущей итерации попросил ещё места: фактический вывод
        // больше разрешённого. Выход не материализуем — именно ради этого предел и введён.
        bytesConsumed = inputOffset;
        output = [];
        return Lzma2DecodeResult.NeedMoreOutput;
      }

      int chunk = remaining >= _defaultOutputChunkSize
        ? _defaultOutputChunkSize
        : (int)Math.Max(remaining, 0);

      Span<byte> outSpan = writer.GetSpan(chunk).Slice(0, chunk);

      Lzma2DecodeResult result = decoder.Decode(
          input.Slice(inputOffset),
          outSpan,
          out int consumed,
          out int written);

      inputOffset += consumed;
      writer.Advance(written);

      if (result == Lzma2DecodeResult.NeedMoreOutput)
      {
        decoderAskedForMoreOutput = true;

        // Прежняя гарантия сохранена: при НЕнулевом выходном span отсутствие прогресса — это
        // дефект декодера. Нулевой span (предел выхода равен нулю) прогресса дать и не может.
        if (consumed == 0 && written == 0 && chunk > 0)
          throw new InvalidOperationException("Декодер не продвинулся: не потребил ввод и не записал вывод.");

        continue;
      }

      bytesConsumed = inputOffset;
      output = writer.WrittenSpan.ToArray();
      return result;
    }
  }
```

Параметр `maxOutputBytes` добавлен **в конец** списка, поэтому три существующих вызова приватного
ядра (из публичных перегрузок) компилируются без правок и ведут себя как раньше: при
`long.MaxValue` остаток всегда больше `_defaultOutputChunkSize`, значит `chunk` равен 64 КиБ, как и
было. Единственное отличие — span теперь обрезан до `chunk`, то есть декодер не может записать
больше 64 КиБ за итерацию; на результат это не влияет, итераций становится не больше, чем было бы
при заполнении того же объёма.

### 4.2 Внутренняя точка входа с пределом

Добавить после публичной перегрузки `DecodeToArray(ReadOnlySpan<byte> input, byte dictionaryProp, …)`
(заканчивается около `:79`):

```csharp
  /// <summary>
  /// SEC-012: декодирует поток LZMA2 в массив, ограничивая суммарный выход значением
  /// <paramref name="maxOutputBytes"/>. Если фактический вывод больше предела, возвращает
  /// <see cref="Lzma2DecodeResult.NeedMoreOutput"/> и выход не материализуется, поэтому вызывающий
  /// не платит памятью за архив, у которого заявленный размер расходится с фактическим.
  /// Метод внутренний: публичные перегрузки <see cref="DecodeToArray"/> поведения не меняют.
  /// </summary>
  internal static Lzma2DecodeResult DecodeToArrayBounded(
      ReadOnlySpan<byte> input,
      byte dictionaryProp,
      long maxOutputBytes,
      out byte[] output,
      out int bytesConsumed,
      IProgress<LzmaProgress>? progress = null,
      System.Threading.CancellationToken token = default)
  {
    if (!Lzma2Properties.TryParse(dictionaryProp, out var properties))
    {
      output = [];
      bytesConsumed = 0;
      return Lzma2DecodeResult.NotSupported;
    }

    if (!properties.TryGetDictionarySizeInt32(out int dictionarySize))
    {
      output = [];
      bytesConsumed = 0;
      return Lzma2DecodeResult.NotSupported;
    }

    var decoder = new Lzma2IncrementalDecoder(progress: progress, dictionarySize: dictionarySize);
    return DecodeToArray(decoder, input, out output, out bytesConsumed, token, maxOutputBytes);
  }
```

Обработка ошибок разбора свойств повторяет публичные перегрузки (`:40`–`:56` и `:62`–`:79`), чтобы
коды результата не различались.

### 4.3 Вызывающие места в `SevenZipFolderDecoder.cs`

**In-memory конвейер (`:1030`–`:1036`).** Заменить вызов

```csharp
    Lzma2DecodeResult lzma2Result = Lzma2Decoder.DecodeToArray(
      input: input,
      dictionaryProp: lzma2PropertiesByte,
      output: out decoded,
      bytesConsumed: out int lzma2BytesConsumed,
      progress: progress,
      token: token);
```

на

```csharp
    // SEC-012: фактический вывод ограничен заявленным размером. Заявленный размер здесь уже
    // ограничен политикой RES-002 (проверка выше по потоку), поэтому предел представим и безопасен.
    Lzma2DecodeResult lzma2Result = Lzma2Decoder.DecodeToArrayBounded(
      input: input,
      dictionaryProp: lzma2PropertiesByte,
      maxOutputBytes: expectedUnpackSize,
      output: out decoded,
      bytesConsumed: out int lzma2BytesConsumed,
      progress: progress,
      token: token);
```

и **сразу после** существующей ветки `if (lzma2Result == Lzma2DecodeResult.InvalidData)` (около
`:1044`–`:1049`) добавить ветку

```csharp
    if (lzma2Result == Lzma2DecodeResult.NeedMoreOutput)
    {
      // SEC-012: фактический вывод больше заявленного — это повреждённый или враждебный архив.
      // Без этой ветки случай expectedUnpackSize == 0 прошёл бы дальше: decoded пуст, сравнение
      // длины совпало бы, и folder был бы принят как корректный.
      decoded = [];
      return SevenZipFolderDecodeResult.InvalidData;
    }
```

**Продюсер BCJ2 (`:1682`–`:1687`).** Заменить вызов

```csharp
        Lzma2DecodeResult lzma2Result = Lzma2Decoder.DecodeToArray(
          input: src,
          dictionaryProp: lzma2PropertiesByte,
          output: out decoded,
          bytesConsumed: out int bytesConsumed);
```

на

```csharp
        // SEC-012: фактический вывод ограничен заявленным размером продюсера.
        Lzma2DecodeResult lzma2Result = Lzma2Decoder.DecodeToArrayBounded(
          input: src,
          dictionaryProp: lzma2PropertiesByte,
          maxOutputBytes: expectedSize,
          output: out decoded,
          bytesConsumed: out int bytesConsumed);
```

и после существующей ветки `if (lzma2Result == Lzma2DecodeResult.InvalidData)` (около `:1692`)
добавить

```csharp
        if (lzma2Result == Lzma2DecodeResult.NeedMoreOutput)
          return SevenZipFolderDecodeResult.InvalidData;
```

Больше в файле не менять ничего: проверки RES-003 (предел словаря) остаются на своих местах и
выполняются ДО вызова декодера, сверка `decoded.Length != expectedUnpackSize` остаётся как вторая
линия защиты.

### 4.4 Что проверить перед правкой (записать фактом в отчёт)

- grep'ом найти **все** вызовы `Lzma2Decoder.DecodeToArray` в `src` и перечислить их: убедиться, что
  меняются только два указанных, а остальные (если есть) остаются на публичных перегрузках.
- Убедиться, что в обоих местах `expectedUnpackSize` / `expectedSize` — это `int` и что проверка
  политики RES-002 выполняется раньше вызова (иначе предел не ограничен). Привести номера строк.

## 5. Тесты (добавить в `SevenZipFolderDecoder.Tests.cs`)

Существующие тесты и хелперы **не менять**. В файле уже есть machinery для C5B: хелперы
`CreateLzma2CoderForRed(propertiesByte: …)`, построение `streamsInfo`, `Lzma2InvalidHeaderGarbage` —
использовать их, а не изобретать новые. Настоящий LZMA2-поток получить средствами проекта:
в `src/Lzma.Core/Lzma2/Encoder/` есть `Lzma2CopyEncoder` (копирующий режим, самый простой) и
`Lzma2LzmaEncoder` (настоящее сжатие); для тестов достаточно любого валидного потока.

### 5.1 RED-тест (главный): фактический вывод больше заявленного

Собрать folder с одним LZMA2-кодером, у которого:

- packed-поток — **настоящий** LZMA2-поток, распаковывающийся в N байт (взять N порядка 1–4 МиБ,
  содержимое — нули, чтобы сжатие было быстрым; при использовании `Lzma2CopyEncoder` packed будет
  того же порядка, это допустимо);
- заявленный распакованный размер в метаданных folder'а — 16 байт (то есть заведомо меньше N).

Вызвать тот же вход, что используют тесты C5B (`DecodeFolderToArray` / соответствующий хелпер),
измерив дельту аллокаций вокруг вызова (`GC.GetAllocatedBytesForCurrentThread()`).

- Утверждения ПОСЛЕ правки: результат `InvalidData` **и** дельта аллокаций меньше 1 МиБ (предел
  равен 16 байтам, поэтому рост выхода останавливается сразу; запас взят на служебные объекты и
  буфер словаря, который ограничивает RES-003).
- **RED ДО правки:** результат тот же `InvalidData`, но дельта аллокаций порядка N байт (то есть
  мегабайты). Привести фактическое число в отчёте. Красный статус теста до правки обеспечивается
  утверждением про дельту, а не про код результата — код не меняется, и это надо явно написать.

Если для продюсера BCJ2 удастся собрать такой же сценарий существующими хелперами (см. тест
`C5B_RED_Bcj2Lzma2Producer_…`) — добавить второй тест по той же схеме. Если это потребует нового
сложного хелпера, не делать: вместо этого честно написать в отчёте, что вторая точка покрыта
только чтением кода, и оставить её ревьюеру.

### 5.2 Крайний случай: заявленный размер 0

Тот же сценарий, но заявленный распакованный размер равен **0**, а поток содержит реальные данные.
Утверждение после правки: `InvalidData`. Это защита от дыры, которую тимлид нашёл при проектировании:
без явной ветки `NeedMoreOutput` пустой `decoded` совпал бы по длине с нулевым заявленным размером,
и folder был бы принят как корректный. До правки тест, скорее всего, тоже зелёный (декодирование
доходило до сверки длины) — так и написать в отчёте: тест не RED, а регрессионный предохранитель.

### 5.3 Прямая проверка внутреннего метода

Через `InternalsVisibleTo` вызвать `Lzma2Decoder.DecodeToArrayBounded` напрямую на настоящем
LZMA2-потоке:

- `maxOutputBytes` меньше реального выхода → `NeedMoreOutput`, а `output` пуст (не материализован);
- `maxOutputBytes` ровно равен реальному выходу → `Finished` и `output.Length == maxOutputBytes`
  (граница не откусывает легитимный последний байт);
- `maxOutputBytes = 0` на потоке, состоящем только из маркера конца, → `Finished` и пустой выход
  (случай пустого файла не сломан). Если такой поток построить не удастся, написать об этом в
  отчёте как о непроверенном, а не подгонять ожидание.

### 5.4 Позитивный контроль

Ничего нового добавлять не нужно: существующие тесты LZMA2 (включая интероп с внешним 7-Zip и
fixture) обязаны остаться зелёными без правок — это и есть доказательство, что предел не сломал
нормальное декодирование. Привести в отчёте числа точечного прогона.

Новых тестов: 3–4. Ожидание полного прогона: **1871 / 5 / 1876** или **1872 / 5 / 1877**.

### 5.5 Запреты по тестам

Не выделять сотни мегабайт и гигабайты: N в RED-тесте — мегабайты, не больше. Не заполнять диск, не
использовать UNC-пути и wall-clock-утверждения, не менять существующие тесты и хелперы, не добавлять
другие файлы, не ослаблять утверждения ради зелёного прогона.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать в `Lzma2Decoder.cs`: три публичные перегрузки `DecodeToArray`, приватное ядро
   (`:333`–`:372`) и `_defaultOutputChunkSize`. Прочитать в `Lzma2IncrementalDecoder.cs` метод
   `Decode` — понять семантику `NeedMoreOutput` и поведение при пустом выходном span.
2. Прочитать в `SevenZipFolderDecoder.cs`: оба вызова (`:1030`, `:1682`), сверки длины (`:1050`,
   `:1694`), проверки RES-003 рядом с ними и проверки политики RES-002 (`:434`, `:1448`). Выполнить
   §4.4 и записать факты.
3. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (ловушка `--no-build` — в
   `tasks/C3D_SPEC_PACK.md` §7), прогнать `SevenZipFolderDecoder*` и `Lzma2*` и записать числа.
4. Написать тесты §5.1–§5.3 и снять RED **до** правки: фактическая дельта аллокаций и фактический
   код результата. Если RED не снимается — `BLOCKED` с фактами, не подгонять тест.
5. Внести §4.1 → §4.2 → §4.3 → тесты GREEN; существующие тесты зелёные без правок.
6. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~Lzma2|FullyQualifiedName~Real7z|FullyQualifiedName~Interop|FullyQualifiedName~SevenZipArchiveDecoder"`
7. Полный прогон `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать 1871 / 5 / 1876 или
   1872 / 5 / 1877.
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` → 0 ошибок, ≤ 67 предупреждений.
10. `git status --short`, `git diff --numstat` → ровно три файла allowlist; в диффе
    `Lzma2Decoder.cs` — только приватное ядро и новый internal-метод; публичные перегрузки не
    изменены (проверить `git diff -- src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs` построчно).
11. Отчёт `.agent/reports/SEC012A_EXECUTOR_REPORT.md` **на русском**: что изменено, фактические
    числа RED и GREEN, что проверено чтением кода без прогона, что осталось непроверенным.
    НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида и вопросы ревьюеру

- Публичный API `Lzma2Decoder` не изменился: три перегрузки `DecodeToArray`, `DecodeToStream`,
  `DecodeStreamToStream` прежние; добавлен один `internal`-метод.
- Предел применяется в приватном ядре через обрезку span, а не через проверку после факта; при
  исчерпании предела выход не материализуется (`output = []`).
- `NeedMoreOutput` явно переведён в `InvalidData` в **обоих** вызывающих местах; случай
  `expectedUnpackSize == 0` покрыт тестом.
- Поведение при `maxOutputBytes = long.MaxValue` (все публичные пути) не изменилось: существующие
  тесты LZMA2, интероп и fixture зелёные без правок.
- RED снят фактической дельтой аллокаций (мегабайты до правки, меньше 1 МиБ после) при неизменном
  коде результата `InvalidData`.
- Полный прогон 1871 / 5 / 1876 (или 1872 / 5 / 1877); UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок /
  ≤ 67 предупреждений; `CheckForOverflowUnderflow` не включён.
- Ревьюеру отдельно: корректна ли обрезка `writer.GetSpan(chunk).Slice(0, chunk)` с точки зрения
  контракта `ArrayBufferWriter` (не ломает ли `Advance(written)` при `written ≤ chunk`), нет ли
  сценария бесконечного цикла при `chunk == 0`, и не меняется ли семантика `bytesConsumed` для
  вызывающих, которые полагаются на него после отказа.

## 8. Вне объёма этого шага

BZip2 (`BZip2Decoder.Worker.Emit` `:107` с `Array.Resize` ×2 и стартовая ёмкость `:130`,
`TryDecodeBZip2Coder` `:750`–`:770`) — шаг **SEC-012b**. Публичные API кодеков без предела
(`LzmaAloneIncrementalDecoder`, `Lzma2Decoder.DecodeToArray` с явным `dictionarySize` и др.) —
карточка **SEC-016**. Ничего из этого здесь не делать.

## 9. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «фактический вывод ограничен заявленным размером», «отказ возвращается без материализации
выхода», «поведение публичных перегрузок не изменено». Комментарии, имена тестов и отчёт — на
русском, без латинских вкраплений в русских словах и без посторонних письменностей.
