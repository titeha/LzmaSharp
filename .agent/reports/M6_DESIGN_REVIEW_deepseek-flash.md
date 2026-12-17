# M6 — дизайн-ревью: opt-in для `SevenZipArchiveInspector` (после публикации 1.4.0)

Ревьюер: `deepseek-flash` (кросс-семейное ДИЗАЙН-ревью, реализации нет).
Репозиторий: `W:\Projects\Windows\LzmaSharp`, ветка `main`, HEAD `b395514`, тег `core/1.4.0` опубликован.
Входной пакет: `.agent/reports/M6_DESIGN_REVIEW_PACKET.md`.
Пакет прочитан целиком; дополнительно прочитаны все production-места, на которые он ссылается, и смежные маршруты.

**ВЕРДИКТ: `SOUND_WITH_CHANGES`.** Направление пакета (аддитивная перегрузка `…, SevenZipDecodeOptions, …`) верное,
подвариант `В1a` — правильный, но только вместе с обязательным guard-тестом (M4) и обязательным
compile-guard тестом на позиционный `null` (M5). Форму `В2` использовать нельзя, `В2 + OverloadResolutionPriority`
тоже (измерено: не спасает потребителей с `LangVersion` 12), `В3` (новое имя) — не рекомендуется.
Перечень обязательных правок — раздел 8.

---

## 0. Что измерено, а что прочитано

Окружение измерений: `dotnet` SDK **10.0.112** (та же версия, которую выбирает `global.json` репозитория:
`sdk.version` = `10.0.101`, установлен 10.0.112 → roll-forward). Для `net8.0` действует `LangVersion` по
умолчанию = **12**. Скратч: `C:\Users\Артемий\AppData\Local\Temp\m6_probe` (вне репозитория).
Репозиторий не изменялся: `git status --short` пуст (проверено на входе и на выходе).

### Измерено (прогнано, воспроизводимо)

| # | Что | Результат |
|---|-----|-----------|
| I1 | `CS0121` для наивной 3-арной перегрузки (`В2`), позиционный `null` | **ПОДТВЕРЖДЕНО**, точный текст ниже |
| I2 | То же для литерала `default` | **тоже `CS0121`** (в пакете не упомянуто) |
| I3 | `password: null` (именованный), типизированная `string?`, `(string?)null`, реальный пароль | компилируются, биндятся на старую 3-арную перегрузку (проверено и на этапе компиляции, и по значению `description` в раннере) |
| I4 | `В1` (4 параметра `password, options, out`) | все старые формы и новые формы компилируются; рантайм-бинд верный |
| I5 | `В4-opt` (4 параметра `options, out desc, string? password = null`) | **компилируется без `CS0121`** (перегрузка без заполнения необязательного параметра выигрывает); рантайм-бинд верный |
| I6 | Бинарная совместимость: потребитель, собранный против 1.4.0-формы, запускается с новой сборкой (и `В1`, и `В2`) | **работает**, `MissingMethodException` нет |
| I7 | `OverloadResolutionPriorityAttribute` в `net8.0` BCL | **отсутствует**: `error CS0246` |
| I8 | Своё объявление атрибута в `net8.0` проекте с LangVersion по умолчанию | **`error CS9202`: «Функция "приоритет разрешения перегрузки" недоступна в C# 12.0. Используйте язык версии 13.0 или более поздней.»** |
| I9 | Тот же атрибут + `LangVersion 13` в библиотеке; потребитель `LangVersion 12` | **`CS0121` остаётся** (атрибут игнорируется) |
| I10 | То же; потребитель `LangVersion 13` | `CS0121` снят |
| I11 | `PropertyInfo.SetValue` на init-only свойстве (`net8.0`) | работает: `CanWrite=True`, `MaxA=123` после `SetValue` → reflection-guard тест реализуем |

### Прочитано, НЕ измерено (помечено явно)

* Сам fixture с сжатым заголовком и словарём > 1 ГиБ на маршруте `Inspector` — не собирал (см. раздел 7.3;
  вывод сделан по коду `Lzma2IncrementalDecoder` / `LzmaDictionary` и по существующему тесту-прецеденту C10).
* Точный токен результата в тексте описания при поднятом пределе (ожидание — `(InvalidData)`, см. 7.3).
* Поведение UI-маршрута на архиве со словарём > 1 ГиБ (анализ по коду, не прогон).
* Отсутствие регрессий времени/памяти на реальном архиве (не запускал тесты репозитория — см. «Ограничения»).

---

## 1. Вопрос 1 — воспроизведение `CS0121` (подтверждено и расширено)

Стенд: две сборки — библиотека-«1.4.0» с `TryDescribe(ReadOnlySpan<byte>, string?, out string)` и варианты с
перегрузками; потребитель с набором форм вызова. Точный текст ошибки для наивной перегрузки (`В2`),
позиционный `null` (`shared/CallForms.cs:10`):

```
error CS0121: Неоднозначный вызов следующих методов или свойств:
  "Insp.TryDescribe(ReadOnlySpan<byte>, string?, out string)" и
  "Insp.TryDescribe(ReadOnlySpan<byte>, Options, out string)"
```

Строка 25 того же файла — литерал `default`:

```
error CS0121: Неоднозначный вызов следующих методов или свойств:
  "Insp.TryDescribe(ReadOnlySpan<byte>, string?, out string)" и
  "Insp.TryDescribe(ReadOnlySpan<byte>, Options, out string)"
```

**Измерение тимлида подтверждено.** Дополнение, которого в пакете нет: ломается не только `null`, но и
`default` — то есть потребитель, писавший `TryDescribeMethods(bytes, default, out var d)`, тоже перестаёт
компилироваться.

Матрица форм вызова (✔ — компилируется и биндится в ожидаемую перегрузку; ✘ — не компилируется):

| Форма вызова | 1.4.0 (3 арг.) | `В2` (3 арг. + options) | `В1` (4 арг.) | `В4-opt` (options + опц. password) |
|---|---|---|---|---|
| `TryDescribe(a, null, out _)` (позиционный `null`) | ✔ string? | **✘ CS0121** | ✔ string? | ✔ string? |
| `TryDescribe(a, default, out _)` | ✔ string? | **✘ CS0121** | ✔ string? | ✔ string? |
| `TryDescribe(a, password: null, out _)` (именованный) | ✔ string? | ✔ string? | ✔ string? | ✔ string? |
| `string? p = null; TryDescribe(a, p, out _)` (типизированная) | ✔ string? | ✔ string? | ✔ string? | ✔ string? |
| `TryDescribe(a, (string?)null, out _)` | ✔ string? | ✔ string? | ✔ string? | ✔ string? |
| `TryDescribe(a, "secret", out _)` | ✔ string? | ✔ string? | ✔ string? | ✔ string? |
| `TryDescribe(a, options, out _)` | — | ✔ options | компилируется только с 4-м аргументом | ✔ (4-арг. с опущенным `password`) |
| `TryDescribe(a, null, options, out _)` | — | — | ✔ 4-арг. | — |

Рантайм-бинд (значение `description` из перегрузок с разными метками) подтверждает, что старые формы
попадают именно в старую `string?`-перегрузку, а не в новую: для `В4-opt` `(a, null, out _)` → `"none"`
(строка), `(a, options, out _)` → `"vopt"`.

**Почему внутренние вызывающие этого не ловят** — подтверждено кодом и стендом: `src/Lzma.Ui/Services/LzmaArchiveService.cs:539`
передаёт типизированную `string? password` (строка 4 матрицы), тесты
`tests/Lzma.Core.Tests/SevenZip/SevenZipArchiveInspector.Tests.cs:14,38,50` передают именованный `password: null`
(строка 3). Обе формы неоднозначности не дают. Значит «тесты зелёные» здесь ничего не доказывает — нужен
compile-guard с позиционным `null` (обязательная правка M5).

**Бинарная совместимость.** Потребитель, собранный против сборки 1.4.0-формы (IL `call bool Insp::TryDescribe(ReadOnlySpan<byte>, string, out string)`),
без перекомпиляции запускается с новой сборкой — и для `В1`, и для наивного `В2`: вывод `ok=True description=none`
во всех трёх прогонах. Добавление перегрузки метаданные существующего метода не меняет.

---

## 2. Вопрос 2 — наименьшая корректная форма

### Сравнение

| Вариант | Source-совместимость | Бинарная | Цена |
|---|---|---|---|
| `В2` 3 арг. только options | **ломается** (`CS0121` для `null`/`default`) — измерено | ок | минимальная поверхность, но недопустима |
| `В2` + `OverloadResolutionPriorityAttribute` | **ломается у потребителей с LangVersion 12** — измерено (I7-I9); в `net8.0` атрибута нет, нужен `LangVersion 13` + своё объявление типа в `System.Runtime.CompilerServices` | ок | новая зависимость от версии компилятора потребителя + самодельный тип в `System.*` |
| `В1` 4 арг. (`password`, `options`, `out`) | **ок** (все формы матрицы) | ок | нужна семантика комбинирования `password`+`options` (см. ниже) |
| `В4-opt` 4 арг. (`options`, `out`, `password = null`) | ок (измерено I5) | ок | необязательный параметр ПОСЛЕ `out` — неидиоматично; та же задача комбинирования; выигрыша в объёме кода нет |
| `В3` новое имя (`TryDescribeMethodsWithOptions`) | ок | ок | новое имя вне конвенции семейства; и, главное, **уводит владение паролем вызывающему**: `SevenZipPassword` придётся создавать и освобождать ему, тогда как существующий метод владеет паролем сам (`:20,57`) |

`OverloadResolutionPriorityAttribute` отклоняю по трём измеренным причинам: (1) в `net8.0` BCL его нет
(`CS0246`), (2) без `LangVersion 13` он не компилируется вообще (`CS9202`) — то есть требует поднять языковую
версию в пакуемом проекте, (3) даже поднятая версия **не спасает потребителя с LangVersion 12** — а это
дефолт любого `net8.0`-проекта, то есть основная масса потребителей пакета. Атрибут решает проблему только
для тех, кто и так не ломается меньше всех.

### Рекомендованная сигнатура (точно)

```csharp
public static bool TryDescribeMethods(
    ReadOnlySpan<byte> archive,
    string? password,
    SevenZipDecodeOptions options,
    out string description)
```

Обоснование выбора именно `В1`:

1. Арность отличается от существующей (4 против 3) → `CS0121` физически невозможен, включая `null` и `default`.
   Измерено.
2. Аддитивность: существующий метод остаётся байт-в-байт тем же в метаданных; бинарная совместимость
   опубликованного 1.4.0 сохранена (измерено).
3. Сохраняет конвенцию семейства: `DecodeSingleFileToArray`, `DecodeToArray`, `DecodeToEntries`,
   `ExtractToDirectory`, `SevenZipFolderDecoder.DecodeFolderToArray`, `SevenZipArchiveReader.Read` — все имеют
   `options`-перегрузку тем же именем. `В3` эту конвенцию ломает.
4. Сохраняет **владение паролем**: строковая форма по-прежнему создаёт `SevenZipPassword` и освобождает его
   в `finally` (`SevenZipArchiveInspector.cs:20,57`). При `В3`/`В2` потребитель обязан сам управлять временем
   жизни пароля — это смена семантики внутри одного класса.
5. Порядок `password, options` (а не `options, password`) — минимальная дельта к существующему методу:
   «существующий метод + вставленный `options`».

### Долговременное ограничение поверхности (важно записать в XML-док)

Пока публична 3-арная `TryDescribeMethods(ReadOnlySpan<byte>, string?, out string)`, **нельзя** добавлять
3-арную `TryDescribeMethods(ReadOnlySpan<byte>, SevenZipDecodeOptions, out string)` — ни в этом шаге, ни позже:
именно она даёт `CS0121`. Любая будущая возможность обязана либо жить в 4-арной форме, либо получать новое имя.
Это же ограничение стоит продублировать комментарием над перегрузкой, иначе следующий исполнитель «для
симметрии семейства» добавит options-only перегрузку и тихо сломает исходники потребителей.

---

## 3. Вопрос 3 — maintenance hazard `В1a` и нехрупкий тест

### Насколько hazard реален

Реален и, главное, **уже запланирован**. В `SevenZipDecodeOptions` три публичных свойства
(`Password` `:20`, `MaxCodecBufferBytes` `:56`, `MaxInMemoryFolderUnpackBytes` `:84`), и в
`docs/plans/CURRENT_WORK_STATE.md:10` следующей задачей стоит **C14 — «единый бюджет операции + абсолютный
потолок»**; тот же текст продублирован в `Description` пакета (`src/Lzma.Core/Lzma.Core.csproj`). То есть
четвёртое свойство-limit в этом типе — не гипотеза, а ближайшая работа. Если `В1a` скопирует два предела
явным кодом внутри `Inspector`, то после C14 маршрут `password + options` будет **молча** работать без нового
бюджетного предела — то есть opt-in поднимет один предел и не применит другой. Это не косметика: это тихая
потеря ограничения безопасности.

Второй, уже существующий сайт с тем же дефектом — `SevenZipDecodeOptions.WithPassword` (`:30-36`): он создаёт
новый объект только с `Password`. Поэтому копирование обязано жить в **одном** месте и рядом с этим фабричным
методом, а не в `Inspector`.

### Куда положить комбинирование

`src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs` — добавить `internal`-перегрузку существующего имени:

```csharp
internal static SevenZipDecodeOptions WithPassword(SevenZipDecodeOptions source, SevenZipPassword password)
{
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(password);

    if (source.HasPassword)
        throw new ArgumentException(
            "Пароль задан дважды: и параметром password, и в SevenZipDecodeOptions.Password.",
            nameof(password));

    return new SevenZipDecodeOptions
    {
        Password = password,
        MaxCodecBufferBytes = source.MaxCodecBufferBytes,
        MaxInMemoryFolderUnpackBytes = source.MaxInMemoryFolderUnpackBytes,
    };
}
```

Перегрузка по арности легальна (существующая `public static WithPassword(SevenZipPassword)` не конфликтует),
`internal` не расширяет публичную поверхность, а `InternalsVisibleTo("Lzma.Core.Tests")` уже настроен
(`src/Lzma.Core/Lzma.Core.csproj`) — тест достаёт хелпер напрямую. Микрошаг остаётся в пределах двух
production-файлов (`SevenZipArchiveInspector.cs` + `SevenZipDecodeOptions.cs`).

### Нехрупкий тест (обязателен, форма проверена измерением I11)

Тест не перечисляет свойства — он обходит **весь** публичный init-набор и падает как при добавлении нового
свойства известного типа (не скопировано → значение не совпало), так и при добавлении свойства неизвестного
типа (`SampleValue` бросает). Оба падения — громкие, тихой потери не остаётся.

```csharp
// tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs (или рядом)
[Fact]
public void WithPasswordOverOptions_CopiesEveryPublicInitPropertyExceptPassword()
{
    PropertyInfo[] copied = typeof(SevenZipDecodeOptions)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.Name != nameof(SevenZipDecodeOptions.Password) && p.SetMethod is not null)
        .ToArray();

    Assert.NotEmpty(copied); // защита от «набора из нуля свойств»

    var source = new SevenZipDecodeOptions();
    foreach (PropertyInfo p in copied)
        p.SetValue(source, SampleValue(p.PropertyType));

    using SevenZipPassword password = SevenZipPassword.FromString("m6-probe");
    SevenZipDecodeOptions merged = SevenZipDecodeOptions.WithPassword(source, password);

    foreach (PropertyInfo p in copied)
        Assert.Equal(p.GetValue(source), p.GetValue(merged));

    Assert.Same(password, merged.Password);
    Assert.Null(SevenZipDecodeOptions.Default.MaxCodecBufferBytes); // Default не мутирован
}

private static object SampleValue(Type type)
{
    if (type == typeof(long?)) return 1L << 30;
    if (type == typeof(int?)) return 1 << 20;
    if (type == typeof(bool?) || type == typeof(bool)) return true;
    if (type == typeof(string)) return "sample";

    throw new InvalidOperationException(
        $"Тип {type} не поддержан helper'ом: расширьте SampleValue, иначе новое свойство options " +
        "может потеряться при комбинировании.");
}
```

Плюс дешёвый поведенческий тест на конфликт (он же фиксирует выбранную семантику):

```csharp
[Fact]
public void WithPasswordOverOptions_WhenOptionsAlreadyHasPassword_Throws()
{
    using SevenZipPassword first = SevenZipPassword.FromString("a");
    using SevenZipPassword second = SevenZipPassword.FromString("b");
    var source = new SevenZipDecodeOptions { Password = first };

    Assert.Throws<ArgumentException>(() => SevenZipDecodeOptions.WithPassword(source, second));
}
```

Альтернатива reflection-тесту (отказ от копирования вообще) — сделать `SevenZipDecodeOptions` записью
(`record`) ради `with`. Это изменение публичной семантики типа (`Equals`/`GetHashCode`, новый член
`<Clone>$`) — в микрошаг «добавить перегрузку» не влезает и владельцем не запрошено. Не рекомендую.

---

## 4. Вопрос 4 — текст диагностики `NotSupported`: отдельный шаг

Сейчас `SevenZipArchiveInspector.cs:33`:

```csharp
description = $"заголовок не разобран ({read}) — возможно, многотомный/обрезанный архив";
```

Менять это в том же шаге нельзя:

1. Правило микрошага — одна причина изменения. «Добавить возможность поднять предел» и «изменить текст
   существующего сообщения» — две разные причины, и вторая меняет наблюдаемое поведение существующего
   публичного метода (потребитель мог парсить строку; тест
   `SevenZipArchiveInspector.Tests.cs:45-55` проверяет подстроку «заголовок не разобран»).
2. Само сообщение **не может** отличить «предел» от «многотомности»: и то и другое приходит как
   `SevenZipArchiveReadResult.NotSupported` после `reader.Read` (`:29`). Чтобы честно разделить причины, нужен
   отдельный признак (например, «был ли сжат EncodedHeader и сработал ли RES-003»), а это уже не правка строки,
   а изменение контракта диагностики.
3. Пока перегрузки нет, честнее не обещать в тексте то, чего потребитель не может сделать.

Рекомендация: **отдельный микро-шаг после m6**, минимально-честная формулировка вида
`"заголовок не разобран ({read}) — возможно, многотомный/обрезанный архив, неверный пароль или превышен предел буфера кодека"`,
с одновременной правкой XML-доков `:10-14` и теста на подстроку. Формулировки — по разделу 9 `AGENTS.md`
(никаких «полностью», «гарантированно», «без риска»).

---

## 5. Вопрос 5 — должно ли существующее 3-арное тело делегировать новому

**Да, делегировать.** Это единственный способ не раздваивать реализацию и не разъехаться в семантике
комбинирования.

Проверено по коду, что при делегировании ничего не меняется:

* **Владение паролем.** Сейчас: `SevenZipPassword? sevenZipPassword = null;` (`:20`) → присваивание внутри
  тернарного выражения (`:24-26`) → `sevenZipPassword?.Dispose()` в `finally` (`:57`). Если `password is null`,
  объект не создаётся и `Dispose` — no-op. При делегировании
  `TryDescribeMethods(archive, password, SevenZipDecodeOptions.Default, out description)` создание и освобождение
  остаются в 4-арном методе, то есть **один** владелец и **один** `Dispose`. Двойного освобождения не будет:
  3-арный метод перестаёт создавать пароль сам.
* **Порядок валидации.** Сейчас пароль валидируется (`SevenZipPassword.FromString` → `ArgumentNullException`
  для `null`; пустая строка не запрещена — `SevenZipPassword.cs:26-31`) **до** `reader.Read` (`:29`), то есть до
  любого разбора архива. В 4-арном методе `ArgumentNullException.ThrowIfNull(options)` идёт первым, затем
  создание пароля, затем `reader.Read` — для делегирующего вызова `options` = `Default` (не `null`), поэтому
  новая проверка не добавляет наблюдаемых исключений и порядок «сначала пароль, потом разбор» сохраняется.
* **`Default`-синглтон.** При `password is null` 4-арный метод использует `options` как есть (без копирования),
  поэтому передача `SevenZipDecodeOptions.Default` из 3-арного метода безопасна: объект init-only, мутировать
  его нельзя, и он не «портится» паролем.
* **Эквивалентность результата.** При `password is not null` и `Default` (у которого `HasPassword == false`)
  комбинирование даёт объект ровно с `Password` и двумя `null`-пределами — то есть тот же эффективный набор,
  что `WithPassword(password)` сегодня. Наблюдаемое поведение не меняется.

Единственное, что стоит зафиксировать в XML-доке: `options` обязателен (`null` → `ArgumentNullException`), а при
одновременном `password != null` и `options.HasPassword` — `ArgumentException`.

---

## 6. Вопрос 6 — другие production-маршруты без opt-in (m6 не последний)

Метод: `grep -rn "SevenZipDecodeOptions.Default|WithPassword" --include=*.cs src` + чтение каждого сайта.
Тесты и `.agent/tmp/**` исключены (в `.agent/tmp` лежат копии тестового кода, к production отношения не имеют).

### 6.1 Маршруты БЕЗ возможности поднять предел (дефект того же класса, что m6)

| Файл:строка | Что именно | Комментарий |
|---|---|---|
| `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveInspector.cs:24-26` | строит `Default`/`WithPassword` внутри себя; параметра `options` нет | **это и есть m6** |
| `src/Lzma.Ui/Services/LzmaArchiveService.cs:602-615` (`WithOptions`), вызовы `:18` (`OpenAsync`), `:58` (`ExtractAllAsync`), `:72` (`ExtractSelectedAsync`), `:92` и `:302` (`ExtractSelectedArchiveFileAsync`) | строит `Default`/`WithPassword` внутри себя | UI-уровень: у пользователя приложения **нет** способа поднять пределы. Это не опубликованный контракт библиотеки, но реальный продуктовый маршрут: архив с большим словарём в UI просто не откроется (`NotSupported`) |
| `src/Lzma.Ui/Services/LzmaArchiveService.cs:32` (`OpenZipAsync` → `ZipReader.Read(bytes, out entries)`) | 2-арная ZIP-перегрузка без `ZipReadOptions` | та же болезнь в ZIP-семействе на UI-уровне: `ZipReadOptions.MaxUnpackBytes` из UI не поднимается |

### 6.2 Маршруты БЕЗ opt-in по другой причине (не предел, а отсутствие поддержки)

| Файл:строка | Что именно |
|---|---|
| `src/Lzma.Core/SevenZip/Reading/SevenZipArchiveStreamReader.cs:19` (`ReadHeader`), отказ на `:73` | у метода **нет** параметра `SevenZipDecodeOptions`, и `EncodedHeader` безусловно → `NotSupported` («потоково пока не читаем»). Через него идут `ListEntriesFromStream` (`SevenZipArchiveDecoder.ExtractionPlan.cs:21`), `TryDetectStreamEncryption` (`:54`) и чтение заголовка в `ExtractToDirectoryFromStream` (`SevenZipArchiveDecoder.cs:1483`, там `options` доходит только до декодирования folder'ов). Следствие: архив со сжатым заголовком нельзя ни проинспектировать, ни извлечь потоковым маршрутом **независимо от пределов** |

Это не m6 и не предел, но это соседняя дыра той же природы («маршрут, на котором возможно меньше, чем на
остальных»), и её закрытие потребует добавить `options` в `ReadHeader` — публичная поверхность снова
расширится, причём там `CS0121` не грозит: сигнатура станет 4-арной
(`Stream, SevenZipDecodeOptions, out SevenZipHeader, out long`).

### 6.3 Проверено и признано корректным (opt-in есть)

* `SevenZipArchiveDecoder.cs:45,83,140,158,632,656,728,756` — 8 удобных перегрузок, каждая делегирует в
  перегрузку с `options` (`:54,96,144,170,637,661,734,762`).
* `SevenZipFolderDecoder.cs:58` (`DecodeFolderToArray` 3 арг.) → sibling `:387` с `options`;
  `:1435` (`TryDecodeBcj2InputStreamsToArrays`) → sibling `:1437`.
* `SevenZipArchiveReader.cs:58` (`Read(input, out bytesConsumed)`) → sibling `:68`.
* `SevenZipEncodedHeaderDecoder.cs:8-19` — `internal`, Default-версия **без вызовов**: единственный вызов
  (`SevenZipArchiveReader.cs:147`) передаёт `options`. Кандидат на удаление как мёртвый код — отдельный шаг,
  к m6 не относится.

**Итог по 6:** кроме m6 в `Lzma.Core` маршрутов без opt-in нет; за пределами ядра их два класса — UI
(`LzmaArchiveService.WithOptions`, `ZipReader.Read(bytes, …)`) и потоковое чтение заголовка (`ReadHeader`).
Ни один из них не входит в m6 и не должен попадать в тот же микрошаг.

---

## 7. Вопрос 7 — минимальный набор тестов

### 7.1 (в) Компилируемость существующих вызывающих — самый дешёвый и самый важный тест

Именно этого теста сейчас нет, и именно поэтому измеренный `CS0121` не был бы поймано в репозитории. Форма —
позиционный `null` (и `default`), то есть ровно ломающиеся строки матрицы:

```csharp
[Fact]
public void TryDescribeMethods_PositionalNullLiteral_StillCompiles()
{
    byte[] archive = ReadTestData("hello_copy_mhc_off.7z");

    // Позиционный null и литерал default — те самые формы, которые дают CS0121 при 3-арной
    // options-перегрузке. Тест существует ради компиляции, не ради рантайма.
    Assert.True(SevenZipArchiveInspector.TryDescribeMethods(archive, null, out string d1));
    Assert.True(SevenZipArchiveInspector.TryDescribeMethods(archive, default, out string d2));
    Assert.Contains("Copy", d1);
    Assert.Contains("Copy", d2);
}
```

### 7.2 (б) default-путь не изменился

Существующие четыре теста `SevenZipArchiveInspector.Tests.cs:10-55` (BCJ2+LZMA2, AES с паролем, Copy,
многотомный том) остаются без правок и должны быть зелёными. Это и есть доказательство «поведение по
умолчанию не изменилось». Если правка текста диагностики (раздел 4) войдёт в тот же шаг — эти тесты начнут
требовать правки, что само по себе сигнал: шаги нужно разделить.

### 7.3 (а) opt-in действительно поднимает предел на маршруте Inspector — можно ли построить fixture

**Writer такой fixture не построит.** Проверено grep'ом: `src/Lzma.Core/SevenZip/Writing/**` не содержит
`SevenZipNid.EncodedHeader` вообще (только `Header`, `MainStreamsInfo`, `PackInfo`, `UnpackInfo`, `End`), то
есть `SevenZipArchiveWriter` сжатый заголовок не пишет никогда. Реальные фикстуры `TestData/Real/*_mhc.7z`
(45 файлов из 85 в каталоге) имеют сжатый заголовок, но словарь там выбирается 7-Zip по размеру заголовка и заведомо
не > 1 ГиБ.

**Fixture строится вручную, по существующему прецеденту.** В
`tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipArchiveReaderEncodedHeader.Tests.cs` уже есть ручная сборка
архива с `EncodedHeader` и **параметризованным байтом свойств LZMA2**
(`BuildNextHeader_EncodedHeader(..., byte lzma2PropertiesByte)`, `:237`; сборка архива — `:293`). Байт `37`
даёт словарь 1.5 ГиБ (> 1 ГиБ и ≤ `int.MaxValue`, то есть проходит guard представимости и должна срабатывать
именно политика) — ровно то, что уже использует тест C10
(`tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoderOptions.Tests.cs:417-440`,
`CreateLzma2CoderForRed(propertiesByte: 37)`).

**Ловушка, в которую легко попасть (найдено чтением кода, не измерено прогоном).** Нельзя делать packed-поток
заголовка из Copy-чанка: в `src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs:177` для Copy-чанка
выполняется `_lzma ??= new Lzma1.LzmaDecoder(..., _dictionarySize)`, а `LzmaDictionary` в конструкторе делает
`_buffer = new byte[size]` и `Array.Clear` (`src/Lzma.Core/Lzma1/LzmaDictionary.cs:61-64`) — то есть **1.5 ГиБ
реально аллоцируются**, и тест немедленно становится `HeavyAlloc`. Рабочий приём — тот, который уже применён
в C10: поток, состоящий **только** из маркера конца LZMA2 (`0x00`). Тогда ветка `Lzma2ChunkKind.End`
завершает декод, не создавая `_lzma` и не аллоцируя словарь. Дальше декод возвращает `Ok` с пустым выводом,
`DecodedHeaderBytes` не разбирается → `InvalidData`.

Ожидаемые наблюдаемые (по коду, **прогоном не подтверждено**):

* `Default` (или `password: null`, `options` = пустой) → `false`, описание содержит `"(NotSupported)"`;
* `new SevenZipDecodeOptions { MaxCodecBufferBytes = int.MaxValue }` → `false`, описание содержит `"(InvalidData)"`,
  то есть предел пройден.

Чтобы тест не зависел от точного токена, ассерт формулируется как инвариант «предел больше не мешает»:

```csharp
[Fact]
public void TryDescribeMethods_OptionsOverload_RaisesCodecBufferLimitForCompressedHeader()
{
    // EncodedHeader, folder = LZMA2, properties byte 37 => 1.5 GiB dictionary;
    // packed-поток заголовка — только маркер конца (иначе Copy/LZMA-чанк аллоцирует 1.5 ГиБ).
    byte[] archive = BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly();

    Assert.False(SevenZipArchiveInspector.TryDescribeMethods(archive, null, out string byDefault));
    Assert.Contains("(NotSupported)", byDefault);          // сработала политика RES-003

    SevenZipDecodeOptions raised = new() { MaxCodecBufferBytes = int.MaxValue };
    Assert.False(SevenZipArchiveInspector.TryDescribeMethods(archive, null, raised, out string withRaisedLimit));
    Assert.DoesNotContain("(NotSupported)", withRaisedLimit); // предел пройден, отказ уже по другой причине
}
```

Тест **не** помечается `[Trait("Category","HeavyAlloc")]`: при маркер-конце аллокации словаря нет. Это стоит
написать комментарием в тесте, иначе следующий исполнитель «для реализма» заменит маркер на Copy-чанк и тест
начнёт съедать 1.5 ГиБ (и попадёт под исключение HeavyAlloc из CI — см. `CURRENT_WORK_STATE.md:10`).

### 7.4 Итоговый минимальный набор

1. `TryDescribeMethods_PositionalNullLiteral_StillCompiles` (7.1) — ловит `CS0121` в репозитории.
2. `TryDescribeMethods_OptionsOverload_RaisesCodecBufferLimitForCompressedHeader` (7.3) — доказывает (а).
3. Без правок: четыре существующих теста Инспектора — доказывают (б).
4. `WithPasswordOverOptions_CopiesEveryPublicInitPropertyExceptPassword` + конфликтный тест (раздел 3) —
   закрывают maintenance hazard `В1a`.
5. Сборка `Lzma.Ui` (и `Lzma.Ui.Tests`) — компиляционный guard для единственного внутреннего вызывающего
   (`LzmaArchiveService.cs:539`).

Всего: 1 production-файл тестов Инспектора (+ helper сборки fixture) и 1 файл тестов options — в пределах
правила «≤1 тестовый файл или ≤1 небольшой helper на шаг», если разделить на два микрошага (m6 — Инспектор;
guard-тест merge — отдельным шагом вместе с хелпером).

---

## 8. Вердикт и обязательные правки

**`SOUND_WITH_CHANGES`.** Направление верное, форма `В1` верная, но пакет неполон в трёх местах: (1) не
предложен compile-guard на позиционный `null`, из-за чего измеренная поломка остаётся невидимой в репозитории;
(2) `В1a` без guard-теста не принимается — hazard не гипотетический, а запланированный (C14); (3) атрибут
`OverloadResolutionPriorityAttribute` рассмотрен как «возможно решает», а измерено, что не решает.

### Обязательные правки

**M1. Форма перегрузки — ровно `В1`, с точной сигнатурой:**

```csharp
public static bool TryDescribeMethods(
    ReadOnlySpan<byte> archive,
    string? password,
    SevenZipDecodeOptions options,
    out string description)
```

3-арную options-перегрузку не добавлять никогда, пока публична 3-арная `string?` (зафиксировать комментарием
в коде и в XML-доке).

**M2. Семантика комбинирования — `В1a` с явным правилом (элемент `В1b` входит в правило, но только как оно, а не как отдельное поведение; `В1c` запрещён):**
`password is null` → `options` используется как есть (без копии); `password is not null && options.HasPassword` →
`ArgumentException` (никакого молчаливого приоритета — `В1c` даёт тихо неверный пароль); `password is not null &&
!options.HasPassword` → новый объект с `Password` + **всеми** остальными свойствами `options` (`В1a`).
`В1b` («бросать при обоих») как *единственное* поведение запрещён: он делает невыразимым легитимный случай
«зашифрованный архив с заголовком > 1 ГиБ», то есть частично воспроизводит сам дефект m6.

**M3. Копирование свойств — один `internal` хелпер `SevenZipDecodeOptions.WithPassword(SevenZipDecodeOptions, SevenZipPassword)`
в `SevenZipDecodeOptions.cs`; в `Inspector` — только вызов.** Два production-файла — в пределах микрошага.

**M4. Reflection-guard тест из раздела 3 обязателен.** Без него `В1a` не принимается (тихая потеря будущего
C14-свойства = тихая потеря ограничения).

**M5. Compile-guard тест с ПОЗИЦИОННЫМ `null` и с `default` обязателен** (раздел 7.1). Существующие
`password: null` его не заменяют.

**M6. Текст диагностики (`SevenZipArchiveInspector.cs:33`) и XML-доки (`:10-14`) — отдельный микро-шаг после m6.**
В шаге m6 их не трогать (иначе правка «поведение существующего метода» попадёт в шаг «новая возможность» и
потребует правки существующих тестов).

**M7. Существующий 3-арный метод делегирует 4-арному** (одна реализация): `TryDescribeMethods(archive, password,
SevenZipDecodeOptions.Default, out description)`. Сохранить: создание `SevenZipPassword` до `reader.Read`,
`Dispose` в `finally`, `ArgumentNullException.ThrowIfNull(options)` первым в 4-арном методе.

**M8. `OverloadResolutionPriorityAttribute` не использовать; `В3` (новое имя) не использовать** — измерено/
обосновано в разделе 2.

**M9. Fixture — ручная сборка `EncodedHeader` с properties byte 37 и packed-потоком «только маркер конца»;
НЕ Copy-чанк; тест не помечать `HeavyAlloc`; причину записать комментарием** (раздел 7.3).

**M10. Документация (`Description` в `Lzma.Core.csproj`, `README.md`, `docs/SDL.md`, release notes) — отдельным
шагом и только после зелёного теста**, формулировки по `AGENTS.md` §9: «opt-in доступен и на маршруте
инспекции» без «полностью», «все маршруты без исключений», «гарантированно».

**M11 (не блокирует m6, отдельный шаг).** Мёртвая `internal`-перегрузка `SevenZipEncodedHeaderDecoder.cs:8-19`
(Default, без вызовов) — удалить или задокументировать, почему оставлена; иначе следующий исполнитель
воспользуется ею и снова получит маршрут без opt-in.

---

## 9. Риски и открытые вопросы

1. **Токен `(InvalidData)` в тексте при поднятом пределе** — ожидание по коду и по прецеденту C10, прогоном
   не подтверждено. Поэтому ассерт сформулирован как `Assert.DoesNotContain("(NotSupported)", …)`, а не как
   точное совпадение строки.
2. **Порядок «сначала options, потом пароль»**: если реализация создаст `SevenZipPassword` до
   `ThrowIfNull(options)`, появится лишний аллоцированный (и, при исключении, не освобождённый) пароль. Порядок
   валидации должен быть: `ThrowIfNull(options)` → конфликт `HasPassword` → создание пароля в `try`/`finally`.
3. **Открытый вопрос к тимлиду — язык имён новых тестов.** В `SevenZipArchiveInspector.Tests.cs` существующие
   тесты названы по-русски (`TryDescribeMethods_Bcj2Lzma2Архив_ПеречисляетBcj2ИLzma2`), а правило шага C10
   (зафиксировано в ревью C10, m5) требовало **английские** имена для НОВЫХ тестов. `AGENTS.md` §1 требует
   «match existing style». Это конфликт правил, решение за владельцем; в отчёте я использую английские имена.
4. **UI-маршрут (6.1)** остаётся без opt-in после m6: пользователь приложения по-прежнему не может открыть
   архив со словарём > 1 ГиБ. Это отдельное решение владельца (настройка UI / запись в known limitations), не
   часть m6, но именно оно определяет, будет ли закрытие m6 заметно пользователю.
5. **Потоковый маршрут (6.2)** не поддерживает `EncodedHeader` вообще — если это когда-нибудь закроют, `ReadHeader`
   получит `options`, и тогда стоит заранее помнить: добавлять `options` надо 4-м параметром (арность), а не
   заменой существующей сигнатуры.
6. **Метрика «не сломали»**: единственные доказательства — компиляция потребителя в repo-тестах с позиционным
   `null` (M5) и зелёные существующие тесты Инспектора. Внешних потребителей 1.4.0 проверить нельзя; но
   `CS0121`-класс поломки закрывается конструктивно (разная арность), а не «надеждой».

---

## 10. Приложение: как воспроизвести измерения

Скратч вне репозитория: `C:\Users\Артемий\AppData\Local\Temp\m6_probe` (внутри — `global.json` с
`sdk.version = 10.0.112`, `orig/` = 1.4.0-форма, `v2/` = наивная 3-арная, `v1/` = 4-арная, `vopt/` =
необязательный `password` после `out`, `prio13/` = атрибут + `LangVersion 13`, потребители `c_*`, раннеры
`run_v1`, `run_vopt`, бинарный тест `bin_orig`).

```bash
# библиотеки
dotnet build orig/orig.csproj -c Release      # 3-арная string? (1.4.0)
dotnet build v2/v2.csproj   -c Release        # + 3-арная Options  -> CS0121 у потребителя
dotnet build v1/v1.csproj   -c Release        # + 4-арная (password, options, out)
dotnet build vopt/vopt.csproj -c Release      # + 4-арная (options, out, password = null)
# потребители (одни и те же формы вызова)
dotnet build c_v2/c_v2.csproj   -c Release    # ожидаемо: 2 x error CS0121 (null, default)
dotnet build c_v1/c_v1.csproj   -c Release    # ожидаемо: 0 ошибок
dotnet build c_vopt/c_vopt.csproj -c Release  # ожидаемо: 0 ошибок
# атрибут разрешения перегрузок
dotnet build attrref/attrref.csproj -c Release        # error CS0246 (нет в net8.0 BCL)
dotnet build vprio/vprio.csproj -c Release            # error CS9202 (нужен LangVersion 13)
dotnet build prio13/prio13.csproj -c Release          # ок (своё объявление + LangVersion 13)
dotnet build c_prio_from13/c_prio_from13.csproj -c Release   # error CS0121 (потребитель C# 12)
dotnet build c_prio13_from13/c_prio13_from13.csproj -c Release # ок (потребитель C# 13)
# бинарная совместимость: собрать против 1.4.0-формы, подменить DLL, запустить
dotnet build bin_orig/bin_orig.csproj -c Release
cp v1/bin/Release/net8.0/ProbeLib.dll bin_orig/bin/Release/net8.0/ProbeLib.dll
dotnet bin_orig/bin/Release/net8.0/bin_orig.dll        # ok=True description=none
# reflection по init-only
dotnet run --project refl/refl.csproj -c Release       # CanWrite=True; MaxA=123 после SetValue
```

Репозиторий при измерениях не менялся (`git status --short` пуст). Тесты репозитория не запускались: это
потребовало бы сборки внутри рабочего дерева (`bin/`, `obj/`), что выходит за рамки ограничения «scratch вне
репозитория»; все утверждения о коде помечены как прочитанные.
