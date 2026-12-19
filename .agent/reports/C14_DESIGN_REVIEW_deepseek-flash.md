# C14 — независимое кросс-семейное дизайн-ревью (реализации нет)

Ревьюер: `deepseek-flash`. Репозиторий: `W:\Projects\Windows\LzmaSharp`, ветка `main`.
Пакет `.agent/reports/C14_DESIGN_REVIEW_PACKET.md` прочитан целиком; также прочитаны
`AGENTS.md`, карточка `C14_CARD.md`, `C14_UI_DECISIONS.md` (часть 6b), `docs/SDL.md`,
прецеденты `C10/M6/READHEADER`, production-код и существующие тесты маршрутов.

**Вердикт: `SOUND_WITH_CHANGES`.** Форма владельца В1 (одно число на операцию, оно же жёсткий
потолок, аддитивно, default = текущая политика, код результата `NotSupported`, публичный enum не
расширять) реализуема минимальными микро-шагами. Обязательные правки — в разделе 10; точная форма
первого микро-шага — в разделе 11.

---

## 0. Состояние репозитория и измерения

Пакет указывает HEAD `4be9714`; фактический `main` — `bb70cbc` (поверх `4be9714` лежит только
коммит самого пакета дизайн-ревью). Исходники не изменялись.

### Измерено (прогнано, команды и фактический вывод)

| # | Команда | Фактический вывод |
|---|---------|-------------------|
| I1 | `git log --oneline -5 && git status --short && git branch --show-current` | `bb70cbc Док: пакет дизайн-ревью C14...`; `4be9714 Журнал: UI opt-in завершён...`; ветка `main`; `git status --short` пуст (на входе и на выходе) |
| I2 | `dotnet --version` | `10.0.112` |
| I3 | `dotnet build LzmaSharp.sln -c Release` | `Предупреждений: 67`, `Ошибок: 0`, `Прошло времени 00:00:19.71` |
| I4 | `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build` | `Пройден! : не пройдено 0, пройдено 268, пропущено 0, всего 268, длительность 4 s` |
| I5 | `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "Category!=HeavyAlloc"` | `Пройден! : не пройдено 0, пройдено 1982, пропущено 5, всего 1987, длительность 6 s` |
| I6 | `dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~SevenZipDecodeOptionsTests|FullyQualifiedName~SevenZipArchiveDecoderMultiFolderTests|FullyQualifiedName~ZipReaderTests|FullyQualifiedName~SevenZipArchiveDecoderProgress"` | `Пройден! : не пройдено 0, пройдено 53, пропущено 0, всего 53, длительность 327 ms` |
| I7 | `grep -rn "Trait.*Category" tests/Lzma.Core.Tests` | ровно 3 теста с `[Trait("Category", "HeavyAlloc")]` в `SevenZipFolderDecoder.Tests.cs:1342,:1357,:2153` — отсюда разница 1985/5/1990 (полный baseline из задания) против 1982/5/1987 под CI-фильтром; полный прогон с HeavyAlloc не запускался |

Все остальные утверждения ниже — **прочитано по коду, не измерено** (реализации нет; поведение
новой опции проверить нельзя). Никаких гигабайтных аллокаций не запускалось.

---

## 1. Ответ 1 — где живёт опция, имена, XML-док, `CS0121`

### Где и как называется

- **`SevenZipDecodeOptions.MaxOperationUnpackBytes`** — `public long? MaxOperationUnpackBytes { get; init; }`
  (init-only, backing field `_maxOperationUnpackBytes`), в `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs`
  рядом с `MaxInMemoryFolderUnpackBytes` (сейчас `:126`).
- **`ZipReadOptions` — аналог НЕ добавлять.** У `ZipReadOptions` уже есть ровно одно число на
  операцию in-memory чтения: `MaxUnpackBytes` (`ZipReadOptions.cs:29`), применяемое к обеим
  проверкам — суммарной (`ZipReader.cs:88`, pre-pass `SumDeclaredSizes` на `:74`) и поэлементной
  (`ZipReader.cs:150`). Политика по умолчанию даёт абсолютную планку `CapBytes = 1 ГиБ`
  (`SevenZipMemoryPolicy.cs:22`, `:45-59`) и кламп по длине архива (`ZipReader.cs:85`). Второе
  число на ту же операцию:
  - нарушило бы форму В1 «ОДНО число на операцию»;
  - создало бы неоднозначность «заменяет или дополняет `MaxUnpackBytes`»;
  - потребовало бы менять обоснование C10 («один параметр на обе проверки»).
  Поэтому ZIP in-memory не меняется; в документации честно указать соответствие:
  для ZIP in-memory операционная планка — `ZipReadOptions.MaxUnpackBytes`, для 7z — новая опция.
  ZIP потоковое извлечение (`ZipStreamExtractor`) публичной опции не принимает и остаётся известной
  границей (раздел 9).
- Имена не путаются:
  - `MaxInMemoryFolderUnpackBytes` — предел суммарного **заявленного** объёма **одного folder'а**
    (плюс packed-регион `EncodedHeader` на потоковом чтении заголовка);
  - `ZipReadOptions.MaxUnpackBytes` — одно число на in-memory **ZIP** (сумма и элемент);
  - `MaxOperationUnpackBytes` — абсолютный потолок суммарного **заявленного** распакованного
    объёма **всей операции 7z** (по всем folder'ам), **дополнительный** к per-folder пределу.

### Валидация и семантика значения

- `null` — текущая политика: **потолок операции не задан** (поведение по умолчанию не меняется).
- `<= 0` (включая `long.MinValue`) — `ArgumentOutOfRangeException` в init-аксессоре (в момент
  создания объекта, как у C10).
- Верхней границы `int.MaxValue` **нет**: предел ограничивает сумму по folder'ам, а не один
  массив; отдельные элементы по-прежнему ограничены guard'ом представимости `int` (`size > int.MaxValue`).
  `long.MaxValue` формально допустим и фактически отключает потолок операции — явный выбор
  вызывающего, а не сентинел «без предела» (консистентно с C10/`MaxInMemoryFolderUnpackBytes`).

Точный текст исключения — по стилю соседнего свойства:
`"Предел распакованного объёма операции должен быть больше нуля."`

### Точный XML-док (проект контракта; production-комментарии на русском)

```csharp
/// <summary>
/// Абсолютный потолок суммарного ЗАЯВЛЕННОГО распакованного объёма одной операции 7z, байт.
/// <see langword="null"/> — текущая политика: потолок операции не задан, действуют только
/// предел одного folder'а и best-effort проверка свободного места.
/// </summary>
/// <remarks>
/// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
/// Предел ограничивает СУММУ заявленных распакованных размеров данных операции in-memory
/// чтения/декодирования (DecodeToArray/DecodeToEntries/DecodeSingleFileToArray) и извлечения на
/// диск (ExtractToDirectory/ExtractToDirectoryFromStream). Проверка выполняется до аллокации вывода
/// в памяти и до первой мутации файловой системы. Отказ по пределу — <c>NotSupported</c>
/// (код общий с неподдерживаемым методом/шифрованием и пределом folder'а).
/// Предел ДОПОЛНИТЕЛЕН к <see cref="MaxInMemoryFolderUnpackBytes"/> и не заменяет его: оба предела
/// действуют одновременно, побеждает тот, который сработает первым.
/// На частичном извлечении учитываются только folder'ы, которые будут декодированы (невыбранные
/// folder'ы не декодируются и не учитываются); solid-folder декодируется целиком, поэтому его
/// заявленный объём учитывается полностью.
/// Значение должно быть больше нуля; верхней границы int.MaxValue нет, потому что ограничивается
/// сумма по folder'ам, а не один массив (каждый элемент по-прежнему ограничен представимостью int).
/// Значение long.MaxValue фактически отключает потолок операции — это явный выбор вызывающего, а не
/// отдельный сентинел «без предела».
/// Потолок ограничивает заявленный объём, а не пиковую память процесса: транзиентные буферы
/// текущего folder'а и копии файлов, буферы кодеков, структуры заголовка и O(N) метаданные им не
/// ограничиваются. На операции без распаковки данных (листинг/инспекция/чтение заголовка) и на
/// ZIP-маршруты опция не действует.
/// </remarks>
public long? MaxOperationUnpackBytes { ... }
```

### `CS0121`

**Новых перегрузок не добавляется вообще** — опция является свойством существующего
`SevenZipDecodeOptions`, а все публичные 7z-маршруты уже имеют перегрузки с `SevenZipDecodeOptions`
(`DecodeToArray` — 4 формы `:136,:144,:153,:170`; `DecodeToEntries` — 4 формы `:626,:637,:649,:661`;
`DecodeSingleFileToArray` — 4 формы; `ExtractToDirectory` — формы с `options`; `ExtractToDirectoryFromStream`).
Метаданные существующих методов не меняются → `CS0121` невозможен структурно (по прецедентам m6 и
ReadHeader: разная арность безопасна, замена типа той же арности даёт `CS0121`; здесь нет ни того, ни
другого). Не добавлять и «заодно» перегрузку `DecodeAllFilesToArray(archive, options, out files)` —
это лишняя публичная поверхность; вызывающий использует `DecodeToArray(archive, options, out files)`.

**Обязательная деталь:** internal-хелпер `WithPassword(SevenZipDecodeOptions source, SevenZipPassword password)`
(`SevenZipDecodeOptions.cs:73-74`) обязан скопировать новое свойство:
`MaxOperationUnpackBytes = source.MaxOperationUnpackBytes`. Существующий тест
`WithPasswordOverOptions_CopiesEveryPublicInitPropertyExceptPassword`
(`tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs:178`) обходит публичные
init-свойства отражением с различными значениями-образцами и **упадёт**, если свойство не скопировано.
Это готовая защита от потери опции на маршруте «пароль + настройки».

---

## 2. Ответ 2 — что именно ограничивает число и где проверка до аллокации

**Ограничивается сумма ЗАЯВЛЕННЫХ распакованных размеров операции, проверяемая pre-pass до
аллокаций/мутаций.** Фактический вывод как первичный критерий не годится:

- для in-memory учёт фактического вывода **post-hoc**: `folderUnpacked` уже выделен и декодирован;
  отказ по фактическому остановит только накопление в `decoded` (`SevenZipArchiveDecoder.cs:535,:601,:615`),
  но не предотвратит ни одну аллокацию `new byte[expectedUnpackSize]` в декодере folder'а;
- для in-memory при успешном декодировании фактический объём **равен заявленному**: размеры
  folder'а/подпотоков задают `expectedUnpackSize`, а `cursor != folderUnpacked.Length` и проверки
  размеров (`:563-615`) отклоняют расхождение как `InvalidData`; фактические превышения LZMA2/BZip2
  уже остановлены SEC-012 (`DecodeToArrayBounded`), а переполнение раскладки на извлечении — C8
  (`IsComplete`/`SizeOverflow`/`abortOnOverflow`);
- поэтому post-hoc `ExtractionBudget.TryWrite(folderUnpacked.Length)` был бы избыточен (и при
  резервировании declared заранее — двойным счётом).

### Точное место проверки в in-memory маршруте

`DecodeToArray` (`SevenZipArchiveDecoder.cs:170`), после разбора и валидации заголовка/
`unpackSizesPerFolder` и после существующей проверки PackInfo CRC (блок заканчивается на `:440`),
**до** `List<SevenZipDecodedFile> decoded = new(fileCount);` (`:443`), до расчёта/отправки
прогресса (`:448-470`) и до цикла по folder'ам (`:475`). Именно здесь уже известны все
`unpackSizesPerFolder[f][s]` (это те же заявленные размеры, по которым считается знаменатель
прогресса), и ещё не было ни одной аллокации данных folder'ов/файлов. Все существующие проверки
заголовка/метаданных (`InvalidData`/`NotSupported`) сохраняют свой приоритет под opt-in.

Проверка: если `options.MaxOperationUnpackBytes is { } maxOperation`, пройти по всем
`unpackSizesPerFolder[f][s]`, накапливая сумму без переполнения (насыщение до `long.MaxValue` или
`ExtractionBudget.TryWrite`, см. раздел 6); при `sizeU64 > long.MaxValue` или превышении `maxOperation`
вернуть `SevenZipArchiveDecodeResult.NotSupported`. При `null` блок не выполняется — ни одной
лишней операции/ветки поведения.

### Точное место проверки в извлечении на диск

`ExtractHeaderToDirectory` (`SevenZipArchiveDecoder.cs:822` — общее ядро и для
`ExtractToDirectory(ReadOnlySpan<byte>, ...)`, и для `ExtractToDirectoryFromStream`). Нужно прокинуть
`SevenZipDecodeOptions options` параметром (оба вызова в том же файле: `:800` и `:1509`).
Проверку поставить после построения плана и `selected`/`folderHasSelected` (`:852-860`) и после
валидации метаданных, **до создания root-каталога** (`:951`) и до pre-flight свободного места
(`:1084`) — тогда отказ не оставляет ни каталога, ни `.tmp`/`.bak`, ни изменённых файлов.

Считать нужно **объём декодируемых данных операции** так же, как знаменатель прогресса
(`:1170-1186`): сумма `plan[i].Size` по записям, принадлежащим декодируемым folder'ам (при
`filterActive` — только folder'ы с `folderHasSelected[folder] == true`; solid-folder декодируется
целиком, поэтому его невыбранные подпотоки тоже входят в декодируемый объём). Если сумма
насыщена/превышает `maxOperation` — `NotSupported` до любых ФС-эффектов. Это тот же смысл, что и
«суммарный распакованный объём операции», и он согласован с прогрессом; заодно существующий
расчёт знаменателя стоит использовать один раз, чтобы метрика потолка и прогресса не разошлась.

---

## 3. Ответ 3 — default `null`, честность SDL

**`null` по умолчанию — это соответствие решению В1, а не недоработка.** Форма В1 утверждена как
аддитивная: default = текущая политика, поведение по умолчанию не меняется (тот же подход, что C10).
Конечный default-потолок изменил бы поведение по умолчанию (потенциально отклонил бы легитимные
многотомные/многоfolder'ные архивы, которые сегодня проходят под per-folder пределом), то есть
потребовал бы minor и отдельного решения владельца. Не вводить.

**Следствие, которое обязательно написать честно:** по умолчанию (пока вызывающий не задал
`MaxOperationUnpackBytes`) пробел остаётся: суммарный объём операции 7z абсолютным числом не
ограничен; действуют per-folder предел и best-effort проверка свободного места. Опция закрывает
пробел только при явном opt-in.

Формулировки SDL после реализации (заменить/уточнить строки, найденные в `docs/SDL.md`:
`:232`, `:274-275`, `:318`, `:331-333`, `:365`, `:391`, `:406`):

- Новый пункт: «**[действует, opt-in] Абсолютный потолок операции 7z** (C14):
  `SevenZipDecodeOptions.MaxOperationUnpackBytes` ограничивает суммарный ЗАЯВЛЕННЫЙ распакованный
  объём одной операции чтения/декодирования in-memory и извлечения на диск; проверка до аллокации
  вывода в памяти и до первой мутации ФС, отказ `NotSupported`; дополнителен к
  `MaxInMemoryFolderUnpackBytes` и не заменяет его. **При значении по умолчанию `null` потолок
  операции НЕ задан; поведение по умолчанию не изменилось**: суммарный объём операции по-прежнему
  ограничен только per-folder пределом и best-effort проверкой свободного места. Потолок
  ограничивает заявленный объём, а не пиковую память процесса; транзиентные буферы folder'а/копии,
  буферы кодеков, заголовок, O(N) метаданные/стадии и O(N²) `RemoveUnpublishedStaged` остаются
  известными границами.»
- Строку про «[план] остаются: единый бюджет операции и абсолютный потолок» переписать в
  «[действует, opt-in] ...; по умолчанию потолок не задан (см. выше)»; не писать «SEC/C14 закрыт»
  или «абсолютный потолок операции действует по умолчанию».
- Строку о нескольких кодексах в одном folder'е (`:318`) **не** объявлять закрытой: потолок
  заявленного распакованного объёма не ограничивает сумму буферов кодеков (RES-003 по-прежнему
  ограничивает одну аллокацию; несколько кодеков могут выделить каждый до `MaxCodecBufferBytes`).
  Это остаётся честной границей (и, при необходимости, отдельной карточкой).
- Строки `:232`, `:365`, `:391`, `:406` про C14/отсутствие потолка заменить на: по умолчанию
  потолка операции нет; opt-in `MaxOperationUnpackBytes` доступен; перечисленные остатки (заголовок,
  O(N) метаданные/подпотоки, staged-файлы) потолком не лечатся; ZIP in-memory уже ограничен
  суммарно `ZipReadOptions.MaxUnpackBytes`, потоковое извлечение ZIP на диск абсолютного потолка
  операции не имеет (известная граница).

Формулировки — только из разрешённого словаря AGENTS §9: «известная граница», «не реализовано»,
«действует при явном opt-in»; запрещённые слова («полностью атомарно», «без риска», «любой размер»
и т. п.) не использовать.

---

## 4. Ответ 4 — маршруты, разбиение на микро-шаги, диск против памяти

### Область действия (рекомендация)

Потолок операции — **суммарный заявленный распакованный объём данных одной операции 7z**.
Применять:

1. **7z in-memory чтение/декодирование**: `DecodeToArray` (и автоматически `DecodeToEntries`,
   `DecodeSingleFileToArray`, `DecodeAllFilesToArray` через делегирование; `:675`).
2. **7z извлечение на диск**: `ExtractToDirectory(ReadOnlySpan<byte>, ...)` и
   `ExtractToDirectoryFromStream` через общее ядро `ExtractHeaderToDirectory`.

Не применять:
- листинг/инспекцию/чтение заголовка (`ListEntriesFromStream`, `TryDescribeMethods`,
  `SevenZipArchiveStreamReader.ReadHeader`): данные не распаковываются, заголовок уже ограничен
  своими мерами (RES-002/RES-003/RH1);
- ZIP in-memory: уже покрыт `ZipReadOptions.MaxUnpackBytes` (одно число на операцию);
- ZIP потоковое извлечение: у `ZipStreamExtractor.ExtractToDirectory` нет параметра настроек; чтобы
  дать ему opt-in, потребуется новая публичная перегрузка/сигнатура (отдельное решение и отдельный
  риск совместимости). Оставить per-entry `ExtractionBudget` (`ZipStreamExtractor.cs:197,:257`) и
  best-effort свободное место; записать как известную границу.

### Почему для 7z извлечения на диск потолок нужен, хотя это «другой ресурс»

- Опция называется не `MaxMemory...`, а `MaxOperationUnpackBytes`; решение владельца — «одно число
  на ОПЕРАЦИЮ». В `C14_UI_DECISIONS` часть 2 В1 прямо описана как «общий счётчик на операцию
  извлечения/чтения, проверка до аллокации и при накоплении».
- `SevenZipDecodeOptions` уже протекает в маршруты извлечения (`ExtractToDirectory`,
  `ExtractToDirectoryFromStream`, UI `WithOptions`). Если опция есть в этом типе, но молча
  игнорируется на извлечении, пользователь получит неожиданный обход потолка; это хуже, чем
  задокументированное применение.
- Пробел C14 сформулирован как «против огромного ЗАЯВЛЕННОГО объёма остаётся только best-effort
  проверка свободного места» — это ровно маршрут извлечения на диск. Потолок по заявленному объёму
  закрывает его (жёсткий отказ `NotSupported` до мутаций ФС), не отменяя и не заменяя
  `InsufficientSpace` (проверка свободного места остаётся отдельной и учитывает выбранные файлы).
- Это не «дисковая квота»: на извлечении ограничивается заявленный объём декодируемых данных
  (будет записано не больше), а не фактическое место ФС; на частичном извлечении невыбранные
  folder'ы не учитываются, но solid-folder, который всё равно декодируется целиком, учитывается
  полностью (честно описать в XML-доке/SDL).
- Для in-memory это ограничивает накопление результата по folder'ам — исходный пробел.

### Разбиение на микро-шаги (≤2 production-файла, одна причина, независимая приёмка)

| Шаг | Allowlist (production) | Allowlist (test) | Одна причина / приёмка |
|-----|------------------------|------------------|------------------------|
| **C14a** (первый; точная форма — раздел 11) | `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs` | `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs` | Публичная opt-in поверхность `MaxOperationUnpackBytes`: null default, валидация `> 0`, копирование в `WithPassword(source, password)`. Приёмка: API компилируется, тесты валидации/копирования зелёные, поведение маршрутов не изменено (свойство ещё не читается) |
| **C14b** | `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` | новый `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderOperationLimit.Tests.cs` | In-memory 7z: pre-pass суммарного заявленного объёма всех folder'ов в `DecodeToArray` до `:443`/цикла `:475`; `NotSupported`; default `null` — no-op. Приёмка: отказ до аллокации, граница `>`, opt-in, per-folder остаётся, мутационная проверка |
| **C14c** | `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.cs` | новый `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipArchiveDecoderExtractOperationLimit.Tests.cs` | 7z извлечение на диск: прокидка `options` в `ExtractHeaderToDirectory` (`:800`, `:1509`), проверка декодируемого заявленного объёма до root-создания `:951`/мутаций; оба маршрута (span и stream), частичное извлечение, default no-op. Приёмка: `NotSupported` без каталога/файлов/`.tmp`/`.bak`, существующие файлы не тронуты, мутационная проверка |
| **C14d** | — (только Markdown) | `docs/SDL.md`, `docs/plans/CURRENT_WORK_STATE.md`, `.agent/plans/security-remediation-2026-09-30/tasks/C14_CARD.md` (статус/ссылки; ≤3 Markdown) | Честные формулировки default/границ; ссылки проверить; `git diff --check`; кодовые тесты не нужны |

Шаги C14b и C14c нельзя объединять: это разные маршруты и разные точки отказа (память против
файловой системы); каждый проверяем сам по себе. C14a отделён как в C10a1 (сначала поверхность
настроек, затем подключение) и даёт независимо проверяемую приёмку без «немой» опции в релизе
(до релиза шаги идут вместе).

---

## 5. Ответ 5 — взаимодействие с существующими пределами

- Потолок операции — **дополнительное** ограничение; `MaxInMemoryFolderUnpackBytes`
  (`SevenZipFolderDecoder.cs:434` и `:1480`, `SevenZipArchiveStreamReader.cs:150`),
  `MaxCodecBufferBytes` (`SevenZipFolderDecoder.cs:94,:215,:624,:632,:643,:1711,:1770`),
  SEC-017/SEC-014 in-memory ZIP (`ZipReader.cs:88,:150`), C7/C8/SEC-012 остаются без изменений.
- Взаимный порядок:
  - in-memory: структурные проверки заголовка и `unpackSizesPerFolder` → проверка PackInfo CRC
    (`:404-440`) → **новый потолок операции** → `decoded`/прогресс → цикл folder'ов → per-folder
    RES-002 внутри `DecodeFolderToArray` → кодечные пределы → SEC-012. При `null` новый блок не
    исполняется вовсе.
  - извлечение: `TryBuildExtractionPlan` → `selected`/`folderHasSelected` → проверки метаданных →
    **новый потолок операции** → создание root/путей/ФС → pre-flight свободного места
    (`ComputeRequiredSpace` + `HasInsufficientSpace`, `:1084-1086`) → pre-flight длины пути →
    запись → C8/раскладка/CRC.
- Классификация существующих отказов **не меняется**: все существующие тесты и вызовы идут с
  `SevenZipDecodeOptions.Default`/`new SevenZipDecodeOptions()`/`WithPassword(password)`, где новая
  опция `null` → новая ветка не выполняется; коды и порядок существующих проверок не тронуты.
- Под явным opt-in возможна смена кода при конфликте причин (архив одновременно превышает новый
  потолок и имел бы, например, битый PackInfo CRC или конфликт пути → вернётся `NotSupported` раньше).
  Это допустимо для явного потолка и должно быть описано; новые тесты с opt-in фиксируют именно его
  приоритет. Двойного отказа «с разными кодами» на одном архиве нет: и per-folder предел, и новый
  потолок возвращают один и тот же `NotSupported`; in-memory ZIP не затронут.

---

## 6. Ответ 6 — переиспользование `ExtractionBudget`

- **Тип подходит как есть, без адаптации и без второго типа.** `ExtractionBudget`
  (`src/Lzma.Core/ExtractionBudget.cs`) уже даёт:
  - `ExtractionBudget(long maxBytes, long maxEntries)` с клампом отрицательных к нулю;
  - `TryWrite(long count)` по принципу «всё или ничего»: `count < 0 || count > RemainingBytes`
    → `false` без изменения состояния, поэтому переполнение `long` исключено и частичного списания
    нет.
- Для pre-pass по заявленным размерам in-memory: создать
  `new ExtractionBudget(maxOperationUnpackBytes, long.MaxValue)` (или `int.MaxValue`; счётчик
  элементов не используется) и для каждого `sizeU64` из `unpackSizesPerFolder`:
  `if (sizeU64 > (ulong)long.MaxValue || !budget.TryWrite((long)sizeU64)) return NotSupported;`.
  Это эквивалентно насыщающей сумме, но без ручной арифметики и без нового типа. В комментарии
  указать, что здесь `TryWrite` учитывает **заявленный** объём до декодирования (инвариант
  равенства фактического заявленному на успешном декодировании), чтобы не путать с фактическим
  учётом в `Crc32WriteStream`/`ExtractionBudget` (C7).
- Для извлечения можно также использовать локальную насыщающую сумму по `plan[i].Size` (тот же
  расчёт, что знаменатель прогресса `:1170-1186`), или тот же `ExtractionBudget`; главное — не
  плодить новый тип и не менять `ExtractionBudget.cs` (иначе третий production-файл и лишний шум).
- **`maxEntries` для операции не нужен**: число файлов уже ограничено guard'ами `fileCount > int.MaxValue`
  (`SevenZipArchiveDecoder.cs:208`, `:685`, `:114` в `ExtractionPlan`), а O(N) метаданные/стадии —
  отдельная известная граница; второе число по числу элементов нарушило бы «одно число на операцию».
  `TryBeginEntry` в новом коде не вызывать.
- **Фактический post-hoc `TryWrite` не подключать** как основную проверку: для in-memory он не
  предотвращает аллокацию (раздел 2), а для извлечения фактическая запись уже ограничена
  сегментами/C8; дублирование не даёт новой защиты и создаёт риск двойного счёта.

---

## 7. Ответ 7 — тесты без гигабайтов

### Приёмы, применимые к потолку операции

1. **Много folder'ов с малым заявленным объёмом каждый + заниженный явный предел.** Это главный
   приём: масштаб задаётся не гигабайтами, а числом folder'ов и маленьким `MaxOperationUnpackBytes`.
   Для in-memory используем существующий прецедент сборки многоfolder'ного архива
   (`SevenZipArchiveDecoderMultiFolder.Tests.cs`: ручной заголовок + `Lzma2CopyEncoder`, Copy/LZMA2,
   без HeavyAlloc). Например, 4 файла по 512 КиБ (4 folder'а, сумма 2 МиБ) и
   `MaxOperationUnpackBytes = 1 МиБ`: при `Default` (`null`) архив декодируется `Ok` (каждый folder
   ниже Floor 256 МиБ), с опцией — `NotSupported`. Никаких гигабайтов; максимум ~2 МиБ тестовых
   данных.
2. **Наблюдение отказа ДО аллокации через `GC.GetAllocatedBytesForCurrentThread`** (прецедент
   SEC-017/RH1/`SevenZipFolderDecoder.Tests.cs`). Измерять дельту вокруг вызова `DecodeToArray` на
   подготовленном заранее архиве; в GREEN (проверка есть) дельта — только разбор заголовка
   (порядка десятков КиБ; порог откалибровать измерением, например `< 512 КиБ`); в RED (проверка
   снята) декодер аллоцирует массивы folder'ов и копии файлов (для 4×512 КиБ — порядка ≥ 4 МиБ),
   то есть превышение очевидно. Важно: не включать в измеряемый участок сборку архива.
3. **Дешёвый дискриминатор порядка проверки (без аллокаций даже в RED).** Синтетический
   многоfolder'ный заголовок с Copy-coder, где заявленный размер не совпадает с длиной packed
   (например, 4 folder'а по 1 МиБ, packed по 1 байту): при `Default` первый же folder даёт
   `InvalidData` (проверка длины Copy до аллокации, `SevenZipFolderDecoder.cs:1204`), а с
   `MaxOperationUnpackBytes` меньше суммы — `NotSupported`. Это доказывает, что проверка стоит
   **до** декодирования folder'ов, и даёт дешёвую мутационную сигналу по коду результата.
4. **Синтетические заголовки с заниженным явным пределом** (RH1: `packSize 4 МиБ` при пределе
   1 МиБ) — тот же принцип: заявленный объём можно сделать большим без реальных данных; для
   операции in-memory нужен валидный путь до аллокации, поэтому основной GC-тест использует
   маленький валидный многоfolder'ный архив, а не фиктивный огромный.
5. **LZMA2 props 37 + маркер конца** (m6/RH2/UI1) к потолку операции напрямую не нужен: он
   проверяет предел буфера кодека (RES-003), а не сумму по folder'ам. Использовать его для C14
   можно лишь как вспомогательный тест «потолок операции не отменяет/не подменяет предел кодека»,
   но проще покрыть взаимодействие через per-folder/per-codec тесты без новых фикстур.

### Обязательный минимальный набор регрессий

- **(а) Отказ по бюджету операции до аллокации:** валидный многоfolder'ный архив 4×512 КиБ,
  `MaxOperationUnpackBytes = 1 МиБ` → `NotSupported`; дельта
  `GC.GetAllocatedBytesForCurrentThread` ниже порога; (плюс дискриминатор из п. 3 — по желанию).
  Для извлечения на диск: тот же архив, `ExtractToDirectory` и `ExtractToDirectoryFromStream` с
  опцией → `NotSupported`, целевой каталог не создан (или существующий не изменён), файлов
  `.tmp`/`.bak` нет.
- **(б) default (`null`) не меняет поведение:** тот же архив с `SevenZipDecodeOptions.Default` и с
  `new SevenZipDecodeOptions { MaxOperationUnpackBytes = null }` → `Ok`, байты совпадают; все
  существующие наборы зелёные без правок.
- **(в) opt-in задаёт потолок (и не заменяет per-folder):**
  - граница `>`: сумма ровно `2 МиБ` при `MaxOperationUnpackBytes = 2 МиБ` → `Ok`; при
    `2 МиБ − 1` → `NotSupported`;
  - per-folder остаётся: `MaxInMemoryFolderUnpackBytes = 512 КиБ` при
    `MaxOperationUnpackBytes = 8 МиБ` → `NotSupported` (сработал folder); при
    `MaxInMemoryFolderUnpackBytes = 2 МиБ`, `MaxOperationUnpackBytes = 1 МиБ` → `NotSupported`
    (сработала операция);
  - извлечение: частичный фильтр `shouldExtract` (выбран один из двух folder'ов) с потолком на
    выбранный объём → `Ok` и извлечён только выбранный; потолок ниже выбранного → `NotSupported`.
- **(г) существующие наборы зелёные без правок:** полный `Lzma.Core.Tests` (с `Category!=HeavyAlloc`
  в CI; локально можно полный — baseline 1985/5/1990) и `Lzma.Ui.Tests` 268/0/0; правок в
  существующих тестах нет. Новые тесты — с английскими именами/комментариями (правило §0.8), без
  `[Trait("Category", "HeavyAlloc")]`.
- **(д) мутационная проверка:** временно снять/обнулить новую проверку (условие `false` или
  закомментировать блок) → новые тесты (а)/(в)/(извлечение) должны упасть: GC-тест — `Ok` вместо
  `NotSupported` и/или дельта выше порога, дискриминатор — `InvalidData` вместо `NotSupported`,
  извлечение — `Ok` с созданными файлами. Зафиксировать фактические выводы RED в отчёте шага и
  вернуть проверку; после возврата — GREEN. (Сейчас не прогонялось — реализации нет.)
- Отдельно тесты валидации опции (шаг C14a): `Default.MaxOperationUnpackBytes == null`;
  `1`, `1 << 20`, `(long)int.MaxValue + 1`, `long.MaxValue` принимаются и возвращаются;
  `0`, `-1`, `long.MinValue` → `ArgumentOutOfRangeException` в инициализаторе; `null` принимается;
  тест копирования `WithPassword(source, password)` (существующий reflection-тест + явный тест,
  что новое свойство сохранено рядом с `MaxCodecBufferBytes`/`MaxInMemoryFolderUnpackBytes`).

---

## 8. Ответ 8 — смежные риски, файлы/строки и что прогнать

| Область | Что проверить / риск | Файлы/строки | Что прогнать |
|---------|----------------------|--------------|--------------|
| Прогресс | В in-memory знаменатель считается насыщающе по тому же `unpackSizesPerFolder` (`:448-470`); новый потолок — та же метрика; при отказе не отправлять `(0, total)` (проверка до `:470`). В извлечении знаменатель (`:1170-1189`) включает невыбранные подпотоки декодируемых solid-folder'ов — брать тот же объём; при отказе прогресс не начинается. Принятые операции не меняют прогресс. | `SevenZipArchiveDecoder.cs:448-470,:1170-1190`; `SevenZipProgress.cs` | `SevenZipArchiveDecoderProgress.Tests`; тесты C2b насыщения; новые тесты с `IProgress<SevenZipProgress>` (нет отчётов при отказе) |
| Откат/публикация C9 | Проверка потолка извлечения стоит до создания root (`:951`) и до журнала/стадий — откат не требуется; если проверку случайно поставить после мутаций, понадобится журнал. Ленивые цели `SubstreamRoutingWriter` и `StagedExtractionJournal` не затрагиваются. | `SevenZipArchiveDecoder.cs:822-1320`, `:951`, `:1084`; `StagedExtractionJournal.cs`; `SubstreamRoutingWriter.cs` | `SevenZipExtractTransactional.Tests` (TX-EX-04/05/06), тесты отката/публикации, новые тесты «каталог не создан/файлы не тронуты» |
| Partial extract | Предикат `shouldExtract` (`:852-860`) определяет `folderHasSelected`; невыбранные folder'ы не декодируются и не должны учитываться; solid-folder декодируется весь (`:1210+`), его объём считается полностью. Существующие проверки длины пути/конфликтов для невыбранных не меняются. | `SevenZipArchiveDecoder.cs:852-860,:1170-1186`; тесты частичного извлечения | существующие тесты partial extract; новый тест partial + потолок |
| Multi-volume | Потоковое извлечение из `VolumeSpanningReadStream` идёт через `ExtractToDirectoryFromStream` → `ExtractHeaderToDirectory`; новый потолок применяется после чтения заголовка, до ФС; UI открывает >2 ГиБ потоково и в in-memory не читает (`MainViewModel.cs:1053`). | `VolumeSpanningReadStream.cs`; `LzmaArchiveService.cs:100,:310,:610-640` | `VolumeSpanningReadStream.Tests`, `SevenZipStreamingExtractMixedCodecs.Tests`, UI service tests |
| AES/ГОСТ | Опция доходит через `WithPassword` (копирование обязательно) и в `DecodeToArray`/`ExtractToDirectoryFromStream`. Для зашифрованного `EncodedHeader` действуют RES-002/RES-003; новый потолок к заголовку не применяется. При opt-in отказ по потолку может наступить раньше отказа по неверному паролю (`InvalidData`) — описать как приоритет явного потолка; при `null` ничего не меняется. | `SevenZipDecodeOptions.cs:73-74`; `SevenZipArchiveDecoder.cs:404-443`; `SevenZipArchiveDecoder.ExtractionPlan.cs`; `SevenZipArchiveStreamReader.cs:149-150` | `SevenZipArchiveDecoderAesCopy`, `SevenZipReal7zAes*`, `SevenZipArchiveDecoderGost*`, `SevenZipReal7zAesEncryptedHeader*`, `SevenZipStreamingEncodedHeaderOptions` |
| UI-диалог предела | UI3 передаёт `proposed = int.MaxValue` для обеих существующих ручек (`MainViewModel.cs:1116-1117`) и `LzmaArchiveService.WithOptions` (`:610-640`) заполняет только `MaxCodecBufferBytes`/`MaxInMemoryFolderUnpackBytes`; новое свойство остаётся `null` → конфликта нет, поведение UI не меняется. Если позже добавить третью ручку в диалог, `proposed = int.MaxValue` станет реальным потолком операции `2 ГиБ − 1` и может отклонить многоfolder'ный in-memory архив >2 ГиБ, который раньше открывался после подъёма per-folder — отдельное решение UI, не в C14. | `MainViewModel.cs:1110-1140`; `LzmaArchiveService.cs:16-26,:610-640`; `ILimitPrompt.cs`; `LimitWindow.axaml.cs` | все `Lzma.Ui.Tests` (268/0/0), UI1-тесты передачи пределов |
| ZIP | In-memory уже ограничен `MaxUnpackBytes`; не трогать. Потоковое извлечение ZIP (`ZipStreamExtractor`) без опции: остаётся per-entry `ExtractionBudget` (`:197,:257`) + free-space `ZipExtractor.ExtractCore` (`:110-126`). Не заявлять, что C14 закрыл ZIP streaming. | `ZipReader.cs:74-88,:150`; `ZipReadOptions.cs:29`; `ZipStreamExtractor.cs:197,:257`; `ZipExtractor.cs:110-126` | `ZipReader.Tests` (C10_Zip_*), ZipExtractor/ZipStreamExtractor тесты |
| Пик памяти/прочие ресурсы | Потолок ограничивает сумму заявленного объёма, а не пик: одновременно живут `folderUnpacked` и копии `fileBytes` (до ~2× последнего folder'а), буферы кодеков (несколько кодеков в одном folder'е могут выделить каждый до `MaxCodecBufferBytes`), структуры заголовка, O(N) `plan`/`fullPaths`/`folderStaged`/`_unpublishedStaged`, O(N) staged-файлов и O(N²) `RemoveUnpublishedStaged`. Не объявлять эти границы закрытыми. | `SevenZipArchiveDecoder.cs:486-615`; `SevenZipFolderDecoder.cs`; `docs/SDL.md:274-275,:318,:406`; `C14_CARD.md` §2 | — (формулировки доков; тесты существующих границ) |

---

## 9. Ответ 9 — вердикт, обязательные правки

### Вердикт: `SOUND_WITH_CHANGES`

Выбранная владельцем форма В1 корректна и реализуема; направление «одно число на операцию,
аддитивно, `NotSupported`, enum не расширять» сохраняется. Обязательные правки до/при реализации:

1. **Одна опция — `SevenZipDecodeOptions.MaxOperationUnpackBytes`; `ZipReadOptions` не трогать.**
   ZIP in-memory уже имеет одно число на операцию (`MaxUnpackBytes`, сумма + элемент, default cap
   ≤1 ГиБ, SEC-017). В документации явно сопоставить два семейства. Новых перегрузок не добавлять →
   `CS0121` исключён конструктивно.
2. **Ограничивать сумму ЗАЯВЛЕННЫХ распакованных размеров операции, проверять pre-pass:**
   in-memory — в `DecodeToArray` после PackInfo CRC (`:440`) и до `List<...> decoded` (`:443`)/прогресса
   (`:470`)/цикла (`:475`); извлечение — в `ExtractHeaderToDirectory` после `selected`/
   `folderHasSelected` (`:852-860`) и до создания root (`:951`)/мутаций ФС, по объёму
   декодируемых folder'ов (как знаменатель прогресса `:1170-1186`). Фактический вывод post-hoc
   (`ExtractionBudget.TryWrite` после декодирования) как основную проверку не использовать: он не
   предотвращает аллокацию.
3. **Область:** применять к 7z in-memory чтению/декодированию и 7z извлечению на диск (span и
   stream — одно ядро); не применять к листингу/инспекции/заголовку (данные не распаковываются) и к
   ZIP; ZIP потоковое извлечение — известная граница (нет публичной опции в API), не заявлять
   закрытым.
4. **Default `null` — оставить:** это соответствие В1/«не ломать то, что работает»; конечный
   default запрещён без minor/решения владельца. В SDL честно написать, что по умолчанию потолок
   не задан и пробел остаётся; обновить все места, где сказано «C14 не закрыт/план», не объявляя
   закрытыми остальные границы (буферы кодеков, пик памяти, O(N)/O(N²), ZIP streaming).
5. **Переиспользовать `ExtractionBudget` как есть** (счётчик «всё или ничего» для pre-pass
   заявленных размеров) без адаптации типа и без второго типа; `maxEntries` для операции не
   вводить; `TryBeginEntry` не вызывать. Обязательно скопировать новое свойство в
   `WithPassword(source, password)` (`SevenZipDecodeOptions.cs:73-74`) — reflection-тест
   `SevenZipDecodeOptions.Tests.cs:178` это проверит.
6. **Тесты без гигабайтов** по разделу 7: многоfolder'ный архив малого объёма (например 4×512 КиБ)
   с заниженным явным пределом; отказ до аллокации (`GC.GetAllocatedBytesForCurrentThread`),
   default no-op, граница `>`, взаимодействие с per-folder, извлечение/partial, существующие
   наборы без правок, мутационная проверка (снятие проверки → RED). Новые тесты — на английском,
   без `HeavyAlloc`.
7. **Не трогать в C14:** enum `SevenZipArchiveDecodeResult`/`ZipReadResult`, `ExtractionBudget.cs`,
   `SevenZipMemoryPolicy.cs`, UI-сервис/диалог (UI3 передаёт только две существующие ручки; новая
   остаётся `null`), ZIP-маршруты, `RemoveUnpublishedStaged`, O(N) метаданные.

---

## 10. Точная форма первого микро-шага (C14a)

**Allowlist (изменяемые файлы):**
- `src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs`;
- `tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipDecodeOptions.Tests.cs` (только новые
  English-тесты; существующие тесты/комментарии не переводить и не менять).

**Целевое поведение:**
1. В `SevenZipDecodeOptions` добавить `public long? MaxOperationUnpackBytes { get; init; }` с
   backing field `_maxOperationUnpackBytes`; init-аксессор: `if (value is <= 0) throw new
   ArgumentOutOfRangeException(nameof(value), value, "Предел распакованного объёма операции должен
   быть больше нуля.");` (null проходит; верхней границы `int.MaxValue` нет; `long.MaxValue`
   допустим).
2. XML-док — по контракту раздела 1 (на русском, открывается практической инструкцией «Если
   легитимный большой архив возвращает `NotSupported`, поднимите этот предел явным числом»;
   описывает сумму заявленных распакованных размеров операции для in-memory чтения/декодирования и
   извлечения на диск, дополнительность к `MaxInMemoryFolderUnpackBytes`, проверку до аллокации/до
   первой мутации ФС, `NotSupported`, отсутствие верхней границы `int`, `long.MaxValue` как явное
   отключение, ограничения пиковой памяти и неприменимость к листингу/ZIP).
3. В `WithPassword(SevenZipDecodeOptions source, SevenZipPassword password)` добавить
   `MaxOperationUnpackBytes = source.MaxOperationUnpackBytes` рядом с двумя существующими
   пределами (`:73-74`).
4. Маршруты декодирования/извлечения в этом шаге **не менять** (подключение — C14b/C14c); поведение
   по умолчанию и все существующие вызовы не меняются.

**DoD:**
- `SevenZipDecodeOptions.Default.MaxOperationUnpackBytes` и новый объект → `null`;
- значения `1`, `1 << 20`, `(long)int.MaxValue + 1`, `long.MaxValue` сохраняются и возвращаются;
- `0`, `-1`, `long.MinValue` → `ArgumentOutOfRangeException` в инициализаторе; `null` принимается;
- `WithPassword(source, password)` сохраняет новое свойство (существующий reflection-тест
  `WithPasswordOverOptions_CopiesEveryPublicInitPropertyExceptPassword` зелёный; добавлен явный
  тест на новое свойство с отличным от других образцом);
- новых публичных методов/перегрузок нет (метаданные существующих методов не меняются, `CS0121`
  не возникает);
- все существующие тесты зелёные без правок; `git status --short` показывает только два
  allowlist-файла.

**Команды проверки (обязательно прогнать и приложить вывод):**

```bash
git status --short
git branch --show-current
git diff --check
git diff --name-only
dotnet build LzmaSharp.sln -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~SevenZipDecodeOptionsTests"
```

Ожидание: `git status --short` — только два файла allowlist; `git diff --check` пуст;
`dotnet build` — `Ошибок: 0`, `Предупреждений: 67` (как baseline I3, без новых предупреждений в
изменённых файлах); тесты опций — все пройдены (было 53 в объединённом фильтре I6; после
добавления новых тестов число вырастет, падений 0). Полный набор для финального шага C14d:
`dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build --filter "Category!=HeavyAlloc"`
(ожидание: 0 падений; 5 skipped как в I5) и `dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build`
(268/0/0).

---

## 11. Краткая выжимка

- **Вердикт:** `SOUND_WITH_CHANGES`.
- **Опция:** только `SevenZipDecodeOptions.MaxOperationUnpackBytes` (`long?`, init-only, `null` =
  без потолка, `> 0`); `ZipReadOptions` не расширять (у него уже есть одно число на операцию —
  `MaxUnpackBytes`). Новых перегрузок нет → `CS0121` невозможен; `WithPassword(source, password)`
  обязан копировать новое свойство.
- **Что ограничивает:** сумма ЗАЯВЛЕННЫХ распакованных размеров операции (pre-pass), не
  post-hoc фактические байты. In-memory: `DecodeToArray` после PackInfo CRC (`:440`), до `decoded`
  (`:443`)/прогресса (`:470`)/цикла folder'ов (`:475`). Извлечение: `ExtractHeaderToDirectory` после
  `selected` (`:852-860`), до создания root (`:951`)/мутаций, по объёму декодируемых folder'ов
  (как знаменатель прогресса `:1170-1186`). Отказ `NotSupported`; default `null` — no-op;
  `ExtractionBudget` переиспользуется как есть, без адаптации и второго типа.
- **Шаги:** C14a — поверхность опции + валидация + копирование + тесты (1 production + 1 test);
  C14b — in-memory `DecodeToArray` pre-pass (1 production + 1 test); C14c — извлечение
  `ExtractHeaderToDirectory` + `options` (1 production + 1 test); C14d — честные формулировки SDL/CWS/
  карточки (≤3 Markdown).
- **Топ-3 риска:** (1) поставить проверку post-hoc (после декодирования) — отказ не предотвращает
  аллокацию и меняет классификацию; (2) молча проигнорировать опцию на `ExtractToDirectory*` (тот
  же `SevenZipDecodeOptions`) или, наоборот, объявить закрытыми ZIP streaming/пик памяти/буферы
  кодеков/O(N)/O(N²); (3) забыть копирование в `WithPassword` или заявить, что default `null`
  закрывает пробел «огромного заявленного объёма» (по умолчанию потолок не задан — это должно быть
  написано в SDL честно).
