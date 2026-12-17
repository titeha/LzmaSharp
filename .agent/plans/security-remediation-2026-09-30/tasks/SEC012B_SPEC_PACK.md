# SEC-012b — автономный контракт: фактический вывод BZip2 в in-memory маршруте 7z ограничен заявленным размером

> Вторая часть находки **MAJOR-1** внешнего ревью `.agent/reports/BRANCH_REVIEW_phase-C.md`.
> Первая часть (LZMA2) уже выполнена и влита: коммит `65819e6`, контракт
> `tasks/SEC012A_SPEC_PACK.md` — **прочитай его разделы 3, 4 и 5 перед этим шагом**, там та же
> логика предела и те же требования к тестам. После приёмки обоих шагов идёт одно общее
> кросс-семейное ревью `deepseek/deepseek-flash`, поэтому отчёт пиши подробно и на русском.
>
> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила — как в
> `tasks/C6_SPEC_PACK.md`: не коммитить и не пушить, существующие тесты не менять, при падении
> существующего теста — откат и `BLOCKED`, отчёт инкрементально и статус первым в
> `.agent/reports/SEC012B_EXECUTOR_REPORT.md`. **Отчёт — на русском.**

## 1. Состояние

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминалах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-codec-limits (активна, переключаться не нужно)
HEAD:     65819e6
Worktree: чист
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1873 passed / 5 skipped / 1878
          Lzma.Ui.Tests   → 239 / 0 / 0
Номера строк сняты с HEAD 65819e6; перед каждой правкой сверять их grep'ом по тексту.
```

## 2. Allowlist (три файла: два production и один тестовый)

```text
src/Lzma.Core/BZip2/BZip2Decoder.cs
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderBzip2.Tests.cs
```

Не менять `Lzma2Decoder.cs` (уже сделан в SEC-012a), `BZip2Encoder.cs`, `SevenZipMemoryPolicy.cs`
и публичный API вообще: `public enum BZip2DecodeResult` остаётся из трёх значений
(`Ok`, `InvalidData`, `NotSupported`) — **новое значение в публичный enum не добавлять**.

## 3. Дефект

`TryDecodeBZip2Coder` (`SevenZipFolderDecoder.cs:751`–`:768`) вызывает кодек без предела и сверяет
длину уже после полного декодирования:

```text
:758    BZip2DecodeResult result = BZip2Decoder.Decode(input, out byte[] output);
:763    if (result != BZip2DecodeResult.Ok || output.Length != expectedUnpackSize)
:764      return SevenZipFolderDecodeResult.InvalidData;
```

Внутри `BZip2Decoder` выход растёт без верхней границы:

```text
:104    private void Emit(byte b)
:106      if (_outLen == _out.Length)
:107        Array.Resize(ref _out, _out.Length * 2);      ← удвоение без предела
:130    _out = new byte[Math.Max(maxBlock, _input.Length * 4)];   ← стартовая ёмкость без предела
```

Прогон внешнего аудитора: folder BZip2 с packed 242 байта, заявлено 16 байт, фактически 300 МиБ →
результат `InvalidData` при дельте аллокаций **1 239 829 456 байт**. Путь тот же, что у LZMA2:
in-memory конвейер, декодирование EncodedHeader и потоковый fallback для не-LZMA2 folder'ов
(`DecodeNonLzma2FolderFromStream` → `DecodeFolderToArray`), то есть типичный `.exe` с BCJ+BZip2.

Таблицы и окна BZip2 ограничены константами формата (`_tt` не больше 900 001 × 4 байт, `_ll8` не
больше 900 000, селекторы — константы), поэтому они не являются дефектом и пределу не подлежат.
Ограничивать нужно только выходной буфер `_out`.

## 4. Правка (код дословно)

Приём тот же, что в SEC-012a: предел передаётся в кодек, отказ происходит до материализации выхода.
Отличие: в `BZip2DecodeResult` нет значения «нужно больше вывода», а добавлять его в публичный enum
нельзя, поэтому предел исчерпан → `InvalidData` с пустым выходом. Для вызывающего
(`TryDecodeBZip2Coder`) результат тот же, что и сегодня при расхождении длины, то есть публичная
классификация не меняется.

### 4.1 Приватное исключение предела

Рядом с существующими приватными исключениями (`:69`–`:71`: `InvalidBZip2Exception`,
`NotSupportedBZip2Exception`) добавить

```csharp
  // SEC-012b: фактический вывод превысил предел, переданный вызывающим. Исключение — способ
  // немедленно прервать декодирование из глубины побитовых readers'ов, где вызывается Emit;
  // перехватывается в DecodeBounded и переводится в InvalidData. Тип приватный, наружу не уходит.
  private sealed class OutputLimitExceededException : Exception;
```

### 4.2 `Worker`: предел, ограниченная стартовая ёмкость и ограниченное удвоение

Конструктор (`:102`) заменить на

```csharp
    public Worker(ReadOnlySpan<byte> input, long maxOutputBytes)
    {
      _input = input.ToArray();
      _maxOutputBytes = maxOutputBytes < 0 ? 0 : maxOutputBytes;
    }
```

и добавить поле рядом с `_outLen` (`:100`):

```csharp
    // SEC-012b: предел фактического вывода; long.MaxValue у публичного Decode, то есть без предела.
    private readonly long _maxOutputBytes;
```

`Emit` (`:104`–`:110`) заменить на

```csharp
    private void Emit(byte b)
    {
      if (_outLen == _out.Length)
      {
        // Предел достигнут: дальше писать некуда. Прерываем декодирование, а не удваиваем буфер.
        if (_outLen >= _maxOutputBytes)
          throw new OutputLimitExceededException();

        // Удвоение, но не больше предела. Арифметика в long, чтобы _out.Length * 2 не переполнил int.
        long next = (long)_out.Length * 2;

        if (next > _maxOutputBytes)
          next = _maxOutputBytes;

        // Гарантия прогресса: если расти некуда, это тот же исчерпанный предел.
        if (next <= _out.Length)
          throw new OutputLimitExceededException();

        Array.Resize(ref _out, (int)next);
      }

      _out[_outLen++] = b;
    }
```

Стартовую ёмкость (`:130`) заменить на

```csharp
      // Стартовая ёмкость выхода: оценка по размеру входа (bzip2-сжатие текста ~3-9×), но не меньше
      // размера блока — и не больше предела вывода (SEC-012b), иначе «бомба» платила бы памятью
      // ещё до первого удвоения.
      long startCapacity = Math.Max(maxBlock, (long)_input.Length * 4);

      if (startCapacity > _maxOutputBytes)
        startCapacity = _maxOutputBytes;

      _out = new byte[(int)startCapacity];
      _outLen = 0;
```

`maxBlock` при этом остаётся как был (`_blockSize100k * 100000`, не больше 900 000), таблицы `_tt`
и `_ll8` не менять.

### 4.3 Публичный `Decode` и внутренний `DecodeBounded`

В публичном `Decode` (`:46`–`:68`) заменить создание Worker'а

```csharp
    var decoder = new Worker(input);
```

на

```csharp
    var decoder = new Worker(input, long.MaxValue);
```

— поведение публичного метода не меняется: предел `long.MaxValue` недостижим.

Сразу после публичного `Decode` добавить

```csharp
  /// <summary>
  /// SEC-012b: декодирует поток BZip2, ограничивая фактический вывод значением
  /// <paramref name="maxOutputBytes"/>. Если потоку нужно больше вывода, возвращает
  /// <see cref="BZip2DecodeResult.InvalidData"/> и выход не материализуется, поэтому вызывающий не
  /// платит памятью за архив, у которого заявленный размер расходится с фактическим. Отдельного кода
  /// результата нет намеренно: публичный <see cref="BZip2DecodeResult"/> не расширяется, а для
  /// вызывающего расхождение заявленного и фактического размера — это в любом случае InvalidData.
  /// Метод внутренний: публичный <see cref="Decode"/> поведения не меняет.
  /// </summary>
  internal static BZip2DecodeResult DecodeBounded(
      ReadOnlySpan<byte> input,
      long maxOutputBytes,
      out byte[] output)
  {
    output = [];

    var decoder = new Worker(input, maxOutputBytes);

    try
    {
      output = decoder.Decode();
      return BZip2DecodeResult.Ok;
    }
    catch (OutputLimitExceededException)
    {
      output = [];
      return BZip2DecodeResult.InvalidData;
    }
    catch (NotSupportedBZip2Exception)
    {
      output = [];
      return BZip2DecodeResult.NotSupported;
    }
    catch (InvalidBZip2Exception)
    {
      output = [];
      return BZip2DecodeResult.InvalidData;
    }
  }
```

Порядок catch-блоков важен: более конкретное исключение предела — первым.

### 4.4 Вызывающее место в `SevenZipFolderDecoder.cs`

В `TryDecodeBZip2Coder` заменить

```csharp
    BZip2DecodeResult result = BZip2Decoder.Decode(input, out byte[] output);
```

на

```csharp
    // SEC-012b: фактический вывод ограничен заявленным размером. Заявленный размер уже ограничен
    // политикой RES-002 (проверка выше по потоку), поэтому предел представим и безопасен.
    BZip2DecodeResult result = BZip2Decoder.DecodeBounded(input, expectedUnpackSize, out byte[] output);
```

Сверку `output.Length != expectedUnpackSize` (`:763`) оставить как вторую линию защиты. Больше в
файле не менять ничего.

### 4.5 Что проверить перед правкой (записать фактом в отчёт)

- grep'ом найти **все** вызовы `BZip2Decoder.Decode` в `src` и перечислить их: меняется только
  вызов в `TryDecodeBZip2Coder`, остальные (если есть) остаются на публичном методе.
- Убедиться, что `expectedUnpackSize` в `TryDecodeBZip2Coder` — это `int` и что проверка политики
  RES-002 (`:434`, `:1448`) выполняется раньше. Привести номера строк.
- Найти все места, где `Worker` создаётся, и убедиться, что конструктор с двумя параметрами
  использован везде (компилятор подскажет, но факт нужен в отчёте).

## 5. Тесты (добавить в `SevenZipFolderDecoderBzip2.Tests.cs`)

Существующие тесты и хелперы **не менять**. В файле уже есть `EncodeBzip2(byte[] plain)` (`:112`,
использует `BZip2Encoder` проекта) и `DecodeSingleCoderFolderToArray(...)` (`:125`) — использовать их.

### 5.1 RED-тест (главный): фактический вывод больше заявленного

Folder с одним BZip2-кодером: packed-поток — настоящий `EncodeBzip2` от **4 МиБ нулей**, заявленный
распакованный размер — 16 байт. Вызвать тем же хелпером, что и остальные тесты файла, измерив дельту
аллокаций вокруг вызова (`GC.GetAllocatedBytesForCurrentThread()`).

- Утверждения ПОСЛЕ правки: результат `InvalidData` **и** дельта аллокаций меньше порога, который
  ты вычислишь сам по правилу ниже.
- **Порог выбирать так (обязательно записать оба фактических числа в отчёт):** сними дельту ДО
  правки и ПОСЛЕ правки; порог должен быть выше послеправочного значения минимум на 30 % и ниже
 доправочного. Ориентир: после правки остаются только таблицы формата (`_tt` около 3,6 МиБ и
  `_ll8` около 0,9 МиБ при `_blockSize100k = 9`), то есть примерно 4,5–5 МиБ, а до правки к ним
  добавляется рост `_out` удвоениями до 4 МиБ — порядка 10–12 МиБ. Если фактические числа не
  попадают в этот ориентир, взять фактические и объяснить в отчёте.
- **RED ДО правки:** результат тот же `InvalidData`, но дельта заметно больше порога. Красный статус
  обеспечивается утверждением про дельту, а не про код результата — код не меняется, это оговорено
  заранее, чтобы не возникло соблазна подогнать ожидание.

### 5.2 Крайний случай: заявленный размер 0

Тот же сценарий, но заявленный размер **0**, а поток содержит реальные данные (достаточно нескольких
сотен байт). Утверждение после правки: `InvalidData`. До правки тест, скорее всего, тоже зелёный
(отказ давала сверка длины) — так и написать в отчёте: это регрессионный предохранитель, а не RED.
Смысл тот же, что в SEC-012a: без предела пустой заявленный размер не защищает от фактического
вывода.

### 5.3 Прямая проверка внутреннего метода

Через `InternalsVisibleTo` (`Lzma.Core.csproj:36`) вызвать `BZip2Decoder.DecodeBounded` напрямую на
настоящем потоке от `BZip2Encoder.Encode`:

- предел меньше реального выхода (например 16 при выходе 100 000) → `InvalidData`, а `output` пуст;
- предел ровно равен реальному выходу → `Ok`, `output.Length` равен пределу и байты совпадают с
  исходными (граница не откусывает легитимный последний байт);
- предел 0 на потоке от пустых входных данных (`BZip2Encoder.Encode([])`) → `Ok` с пустым выходом;
  если `BZip2Encoder` не принимает пустой вход и бросает, заменить случай на предел 0 при
  фактическом выходе 0 другим способом или честно написать в отчёте, что случай не покрыт и почему
  (не подгонять ожидание).

### 5.4 Позитивный контроль

Ничего нового не нужно: существующие тесты BZip2 (включая `SevenZipReal7zBcjX86Bzip2*` — интероп с
внешним 7-Zip) обязаны остаться зелёными без правок. Отдельно проверить, что существующие тесты
`DecodeFolderToArray_Bzip2_ЛишниеРаспакованныеБайты_ВозвращаетInvalidData` и
`DecodeFolderToArray_Bzip2_ОжидаемыйРазмерБольшеРеального_ВозвращаетInvalidData` зелёные: первый
теперь отказывает по пределу, а не по сверке длины, но код результата тот же.

Новых тестов: 4–5. Ожидание полного прогона: **1877 / 5 / 1882** или **1878 / 5 / 1883**.

### 5.5 Запреты по тестам

Не выделять сотни мегабайт и гигабайты: 4 МиБ в RED-тесте — потолок. Не заполнять диск, не
использовать UNC-пути и wall-clock-утверждения, не менять существующие тесты и хелперы, не добавлять
другие файлы, не ослаблять утверждения ради зелёного прогона.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `BZip2Decoder.cs` целиком: публичный `Decode` с его try/catch, приватные исключения,
   `Worker` (поля, `Emit`, `Decode`, стартовая ёмкость, таблицы). Прочитать
   `TryDecodeBZip2Coder` в `SevenZipFolderDecoder.cs` и разделы 3–5 контракта SEC-012a
   (`tasks/SEC012A_SPEC_PACK.md`) — там тот же класс дефекта и тот же приём.
2. Выполнить §4.5 и записать факты.
3. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (ловушка `--no-build` — в
   `tasks/C3D_SPEC_PACK.md` §7), прогнать `Bzip2|BZip2|SevenZipFolderDecoder` и записать числа.
4. Написать тесты §5.1–§5.3 и снять RED **до** правки: фактическая дельта аллокаций и фактический код
   результата. Если блок §5.3 не компилируется без `DecodeBounded`, временно отключи его директивой
   `#if … #endif`, сними RED, затем убери директиву — этот приём использован в SEC-012a и описан в
   отчёте исполнителя. Если RED не снимается — `BLOCKED` с фактами, не подгонять тест.
5. Внести §4.1 → §4.2 → §4.3 → §4.4 → тесты GREEN; существующие тесты зелёные без правок.
6. Точечная регрессия:
   `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~BZip2|FullyQualifiedName~Bzip2|FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~Real7z|FullyQualifiedName~Interop"`
7. Полный прогон `dotnet test tests/Lzma.Core.Tests -c Release` → ожидать 1877 / 5 / 1882 или
   1878 / 5 / 1883.
8. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
9. `dotnet build -c Release -t:Rebuild` → 0 ошибок, ≤ 67 предупреждений.
10. `git status --short`, `git diff --numstat` → ровно три файла allowlist; в диффе
    `BZip2Decoder.cs` — исключение предела, поле и конструктор Worker'а, `Emit`, стартовая ёмкость,
    одна строка в публичном `Decode` и новый internal-метод; публичный enum не изменён.
11. Отчёт `.agent/reports/SEC012B_EXECUTOR_REPORT.md` **на русском**: что изменено, фактические
    дельты RED и GREEN, выбранный порог и почему, что проверено чтением кода, что осталось
    непроверенным. НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида и вопросы ревьюеру

- Публичный API `BZip2Decoder` не изменился: `Decode(ReadOnlySpan<byte>, out byte[])` прежний, enum
  из трёх значений, добавлен один `internal`-метод и одно приватное исключение.
- Предел соблюдается в трёх местах: стартовая ёмкость, удвоение и проверка перед записью байта;
  арифметика в `long`, переполнения `int` нет; гарантия прогресса при `next <= _out.Length` есть.
- Поведение при `maxOutputBytes = long.MaxValue` (публичный путь) не изменилось: существующие тесты
  BZip2, интероп с внешним 7-Zip и fixture зелёные без правок.
- RED снят фактической дельтой аллокаций при неизменном коде результата `InvalidData`; порог обоснован
  двумя фактическими числами.
- Полный прогон 1877 / 5 / 1882 (или 1878 / 5 / 1883); UI 239 / 0 / 0; `-t:Rebuild` 0 ошибок /
  ≤ 67 предупреждений; `CheckForOverflowUnderflow` не включён.
- Ревьюеру отдельно: (а) не остаётся ли пути, где `Emit` вызывается в обход проверки (например,
  прямая запись в `_out` вне `Emit`); (б) корректно ли исключение предела проходит через все
  промежуточные catch-блоки декодера — не перехватывает ли его один из существующих catch как
  повреждённые данные; (в) не меняется ли семантика для случая, когда предел исчерпан ровно на
  последнем байте потока (должен остаться `Ok`, это покрыто тестом §5.3); (г) достаточно ли того, что
  таблицы `_tt`/`_ll8` не ограничены пределом, поскольку они ограничены константами формата.

## 8. Запрещённые формулировки

«полностью безопасно», «защита обеспечена», «любой размер», «DoS исключён», «работает везде».
Допустимо: «фактический вывод ограничен заявленным размером», «отказ возвращается без материализации
выхода», «поведение публичного Decode не изменено». Комментарии, имена тестов и отчёт — на русском;
имена тестов допускается давать по конвенции файла (в `SevenZipFolderDecoderBzip2.Tests.cs` имена
смешанные, в `SevenZipFolderDecoder.Tests.cs` RED-тесты предыдущих шагов названы по-английски).
