# AUDIT-15 A5 — UI opt-in, C13, SEC-015, совместимость с 1.4.0 и честность документации

> **ЧЕРНОВИК ОТЧЁТА (пишется инкрементально).** Аудитор: независимая сессия (deepseek-flash).
> Режим: только чтение кода + разрешённые прогоны `dotnet build` / `dotnet test`; правки кода,
> тестов, конфигов и документации НЕ выполнялись.
> Пакет задания: `.agent/reports/AUDIT15_A5_REVIEW_PACKET.md`.
> HEAD на момент аудита: `1b208a6` (поверх `c78f821`; изменения `1b208a6` — только `.agent/reports/**`).

## Статус проверки (инкрементально)

- [x] Сборка решения Release
- [x] UI-тесты (числа приложены)
- [x] Тесты ядра (`Lzma.Core.Tests`)
- [x] Чтение кода UI / C13 / SEC-015 / публичной поверхности ядра
- [x] Проверка документации на честность
- [x] Финальный вердикт

---

## 1. VERDICT

**APPROVE_WITH_FINDINGS** — BLOCKING не найдено; есть 4 MAJOR и 5 MINOR (плюс INFO).
Вердикт не APPROVE: MAJOR-1 (неполнота границы SEC-015), MAJOR-2 (ложное утверждение в диалоге
согласия), MAJOR-3 (ложное «В разработке» в пакетном README), MAJOR-4 (неполный раздел совместимости
релизных нот) должны быть исправлены либо явно приняты владельцем до тега `core/1.5.0`.
Условия допустимости релиза — в §6.

---

## 2. Находки

### MAJOR

**MAJOR-1. Граница SEC-015 не покрывает команды целиком: исключения до входа в
`RunOpenAsync`/`RunOperationAsync` по-прежнему выходят из `ICommand.Execute` и завершают процесс.**

- `src/Lzma.Ui/ViewModels/MainViewModel.cs`:
  - `OpenAsync`: `await _picker.PickForOpenAsync()` (строка 1017) и `await _picker.PickAsync()`
    (строка 1026) — ВНЕ `RunOpenAsync` (он начинается только на 1020/1031);
  - `OpenArchiveFromBrowserAsync` (строки 630-659): чтение файла до `RunOpenAsync`, ловятся только
    `IOException`/`UnauthorizedAccessException`;
  - `ExtractAllAsync`: `await _folderPicker.PickFolderAsync()` (1349), `ResolveStreamingExtractPasswordAsync`
    (1356 → 1644 `IsArchiveEncryptedAsync`, 1648 `_passwordPrompt.RequestAsync`);
  - `ExtractSelectedAsync`: 1414 (`PickFolderAsync`), 1425 (`IsZipEncryptedAsync`), 1427 (пароль);
  - `ExtractZipAsync`: 1549; `ExtractZipStreamingAsync`: 1571, 1578, 1580;
  - `ExtractArchiveFileAsync`: 1655, 1660, 1666, 1672;
  - `CreateFromSourceAsync`: `files = await pickSources(...)` (1777) — `catch` только
    `OperationCanceledException`, `await _saveFilePicker.PickSavePathAsync(...)` (1795);
  - `CreateStreamingFromSourceAsync`: 1851, 1869, 1885; `CreateFromSelectionAsync`: 1732
    (`EnumerateForArchive` в `Task.Run`); `CreateZipStreamingAsync`: 1972.
- `src/Lzma.Ui/MainWindow.axaml.cs`: `async void OnOpenArchiveInfo` (45), `OnItemDoubleTapped` (62),
  `OnTreeNodeDoubleTapped` (72) — не команды и не обёрнуты общей границей.
- Почему это реально: `src/Lzma.Ui/Services/AvaloniaSourceFilesPicker.cs` (строки 36-40 и 62-68
  `file.OpenReadAsync()` / `stream.CopyToAsync(...)`) не ловит `IOException`/`UnauthorizedAccessException`;
  `AvaloniaArchivePicker.PickForOpenAsync` (76-77) и `PickAsync` (34-36) — то же; `AvaloniaFolderPicker`,
  `AvaloniaSaveFilePicker`, `AvaloniaLimitPrompt`, `AvaloniaPasswordPrompt` не имеют обработки ошибок
  диалога/StorageProvider. Исключение из такой точки выходит из `AsyncRelayCommand.Execute`, а по
  зафиксированному в коде измерению (комментарий `MainViewModel.cs:2204-2208`, тест
  `tests/Lzma.Ui.Tests/MainViewModelUnexpectedFailureTests.cs:8-14`) это `Task.ThrowAsync` →
  `AppDomain.UnhandledException` с `IsTerminating=True` → процесс завершается.
- Формулировка в `.agent/reports/RELEASE_NOTES_core-1.5.0.md:28`
  («непредвиденное исключение в команде больше не завершает процесс приложения») и
  `docs/plans/CURRENT_WORK_STATE.md:10` («SEC-015 ЗАВЕРШЁН») шире фактического покрытия.
- Тестом закрыты только два сценария: исключение внутри `RunOpenAsync` (через `IArchiveService.OpenAsync`)
  и внутри `RunOperationAsync` (через `IArchiveService.CreateArchiveAsync`), плюс отмена
  (`MainViewModelUnexpectedFailureTests.cs:89-138`). Сценариев «исключение пикера/диалога/проверки
  шифрования до операции» в тестах нет.

**MAJOR-2. Диалог подъёма предела утверждает превышение предела и тогда, когда причина отказа —
неподдерживаемый метод (не предел).**

- Ветка `MainViewModel.cs:1103-1143` срабатывает на ЛЮБОЙ `NotSupported` без видимого шифрования
  (`!PasswordMayHelp(...)`). Это и предел памяти, и неподдерживаемый кодек/фильтр. Собственный тест
  фиксирует второй случай: `tests/Lzma.Ui.Tests/MainViewModelPasswordPromptCauseTests.cs:92-99`
  (`"Deflate64"` → 0 запросов пароля; «неподдерживаемая возможность формата»). В боевом приложении
  `_limitPrompt` не null (`App.axaml.cs:34,46`), поэтому в этом же случае откроется диалог.
- Текст диалога: `src/Lzma.Ui/LimitWindow.axaml.cs:26`
  — «Архив «{archiveName}» превышает действующий предел памяти при открытии в память.» и
  `LimitWindow.axaml.cs:27` — «Поднять предел до: …». Утверждение ложно, если предел не превышен;
  пользователю предлагают согласиться на снятие защиты (`int.MaxValue` для обоих пределов,
  `MainViewModel.cs:1111-1121`), после чего повтор всё равно отклоняется.
- Это противоречит цели C13/M8 («сообщения называют реальные причины отказа», «без выдуманной причины»)
  и вводит пользователя в заблуждение в диалоге согласия на ослабление защиты.

**MAJOR-3. Пакетный README (`src/Lzma.Core/README.md`, входит в NuGet-пакет) содержит ложное
«В разработке» и устаревшие числа тестов.**

- `src/Lzma.Core/README.md:110-116`:
  «**В разработке:** единый бюджет операции и абсолютный потолок, ограничение числа одновременно
  открытых выходных файлов и публичные опции для изменения пределов (C9/C10).»
  На HEAD всё перечисленное реализовано: C9 и C10 опубликованы в 1.4.0 (CWS/README/SDL это фиксируют),
  `MaxOperationUnpackBytes` (C14) есть в main (`SevenZipDecodeOptions.cs`). Файл упаковывается как
  PackageReadme: `src/Lzma.Core/Lzma.Core.csproj:22,38` (`<PackageReadmeFile>README.md</PackageReadmeFile>`).
  Без правки это утверждение уйдёт в пакет 1.5.0.
- `src/Lzma.Core/README.md:12-13`: «Локальные числа последнего прогона … 1825 passed / 5 skipped / 1830;
  `Lzma.Ui.Tests` 239 / 0 / 0» — устарело относительно HEAD (ядро 2019/0/5, UI 268/0/0 по факту
  прогона; см. §4). Точные числа запрещено выдумывать (AGENTS.md §9), но и устаревшие точные числа
  в пакете вводят в заблуждение.

**MAJOR-4. Раздел «Совместимость» релизных нот неполон: изменений поведения существующих public-членов
больше одного.**

- `.agent/reports/RELEASE_NOTES_core-1.5.0.md:44-45`: «**Единственное изменение поведения существующего
  public-члена** — `NextHeader` теперь возвращает фактически полученные байты».
- Фактически в диапазоне `6267692..c78f821` изменили наблюдаемое поведение существующие public-члены:
  1. `SevenZipNextHeaderReader.NextHeader` (SEC-013b) — возвращает фактические байты;
  2. `SevenZipArchiveStreamReader.ReadHeader(Stream, out SevenZipHeader, out long)` — раньше на
     `EncodedHeader` возвращал `NotSupported`, теперь читает сжатый заголовок и может вернуть `Ok`
     (`SevenZipArchiveStreamReader.cs:14-48,96-99`; реализация RH1);
  3. `SevenZipArchiveDecoder.ListEntriesFromStream(Stream, out …)` — через п.2 теперь принимает архивы
     с `EncodedHeader` (раньше `NotSupported`);
  4. `SevenZipArchiveDecoder.ExtractToDirectoryFromStream(...)` — через п.2/`ExtractHeaderToDirectory`
     теперь извлекает архивы с `EncodedHeader` (раньше `NotSupported`);
  5. `SevenZipArchiveInspector.TryDescribeMethods(archive, password, out description)` — текст причины
     отказа изменён (добавлены «неверный пароль или превышен предел буфера кодека»);
  6. `ZipReader.Read` — SEC-017b: поддельный `compSize` в центральном каталоге теперь отклоняется
     (зажим `packedTotal` по длине архива, `ZipReader.cs:76-86`), ранее мог пройти дальше.
- Т.е. заявление «единственное изменение» противоречит и другим разделам самих нот (там же описаны
  поддержка `EncodedHeader` и SEC-017b), и диффу. Для нот, которые станут аннотацией тега `core/1.5.0`,
  формулировку нужно исправить.

### MINOR

**MINOR-1. Корневой `README.md` противоречит сам себе о версии опубликованного пакета.**

- `README.md:18-20`: «на момент последней сверки — **1.3.0**, тег `core/1.3.0`», при этом
  `README.md:33-41` заявляет «**закрыто и опубликовано — 1.4.0**». По пакету задания 1.4.0 опубликован
  (`6267692`, тег на обоих remote); `docs/plans/CURRENT_WORK_STATE.md:10` утверждает, что
  «Неопубликованное в main отделено от опубликованного 1.4.0 в README» — не выполнено на строке 20.

**MINOR-2. C13b закрыта частично: насыщенный знаменатель обработан только в `ByteSizeFormat.Format`,
но из него по-прежнему выводятся проценты и ETA.**

- `src/Lzma.Ui/Models/ByteSizeFormat.cs:19-20` — `long.MaxValue` → «неизвестно» (только текст объёма).
- `MainViewModel.ToPercent` (2110-2117) для `TotalBytes == long.MaxValue` даёт ~0 % (индикатор
  замирает на 0 вместо «неизвестно»), а `EstimateRemaining` (2122-2138) считает `long.MaxValue`
  реальным объёмом и возвращает `TimeSpan.MaxValue` (`tests/Lzma.Ui.Tests/MainViewModelEtaTests.cs:73-80`
  это прямо фиксирует), после чего `FormatRemaining` (2141-2163) печатает «осталось ~256204778 ч 48 мин».
  Для насыщенного (неизвестного) объёма это такой же выдуманный объём/срок, как «8388608 ТБ».

**MINOR-3. Устаревшее сообщение потокового обзора 7z после RH1.**

- `MainViewModel.cs:1251-1253`: при `NotSupported` пишет «Этот архив нельзя открыть потоково (например,
  шифрование, **закодированный заголовок** или сложные фильтры)». После RH1 (`EncodedHeader` читается
  потоково, `SevenZipArchiveStreamReader.ReadHeader` / `ListEntriesFromStream` / `ExtractToDirectoryFromStream`)
  закодированный заголовок больше не является причиной отказа; реальные причины — шифрованный заголовок
  без пароля (обзор пароль не передаёт), сработавший предел памяти на packed-регион заголовка или
  сложные/неподдерживаемые фильтры. Пользователь получает неверную причину и совет «попробуйте без потока».

**MINOR-4. Связь `PasswordMayHelp` с русскими текстовыми маркерами ядра хрупка.**

- `MainViewModel.cs:1289-1299` определяет, нужен ли пароль, подстрочным поиском по
  `DescribeMethodsAsync`: `"заголовок не разобран"`, `"AES-256"`, `"ГОСТ"`. Источник — свободный текст
  `SevenZipArchiveInspector.cs:74,102-129`. Любое изменение формулировки/локализации ядра молча
  переключит ветку на «пароль не поможет» (архив с зашифрованным заголовком перестанет спрашивать
  пароль) или наоборот. Контракт следовало бы выразить структурно (флаг/код), но это не менялось
  в диапазоне как отдельный публичный API.

**MINOR-5. Поднятый предел не запоминается для последующих операций и не предлагается на ветке пароля;
сообщения об отказе извлечения не называют предел.**

- После согласия и успешного открытия `StoreOpenedArchive(picked.Bytes, password: null)`
  (`MainViewModel.cs:1124-1125`, `1228-1234`) сохраняет только байты и пароль; поднятые пределы не
  сохраняются. Последующее «Извлечь всё»/«Извлечь выбранное» (`ExtractAllAsync` 1380-1391,
  `ExtractSelectedAsync` 1523-1535) идёт с политикой по умолчанию и при отказе по тому же пределу
  покажет общее «Извлечение не поддерживается для этого архива.» (`ExtractStatus`, 1397-1406) без
  причины «предел памяти».
- Архив с видимым шифрованием, у которого после ввода пароля отказ вызван пределом памяти
  (`MainViewModel.cs:1164-1172`, `ApplyResult` 2281-2286), получает сообщение «неподдерживаемая
  возможность формата» и диалог подъёма предела не предлагается (ветка `_limitPrompt` только в
  `!PasswordMayHelp`, 1103-1143). Тихим ослаблением это не является, но диагностика неполна.

### INFO

- **INFO-1. `LimitWindow.axaml:22`**: кнопка «Поднять» помечена `IsDefault="True"` — нажатие Enter в
  диалоге согласия на ослабление защиты сразу подтверждает подъём; для consent-диалога безопаснее
  сделать кнопкой по умолчанию «Отмена» (или убрать `IsDefault`). Закрытие окна крестиком возвращает
  `null` (отказ) — корректно.
- **INFO-2. `ILimitPrompt.RequestAsync` возвращает `long?`, и `MainViewModel.cs:1117-1119` передаёт
  `agreed` в ядро без проверки, что значение равно предложенному `int.MaxValue` или хотя бы допустимо.**
  Реальный `AvaloniaLimitPrompt`/`LimitWindow` возвращает только `_proposedLimitBytes` либо `null`,
  но альтернативная реализация интерфейса может вернуть `long.MaxValue` и тем самым отключить
  суммарную защиту. Контракт интерфейса стоило бы ограничить (например, `bool`-согласие + предел
  задаёт VM).
- **INFO-3. При отказе по пределу `ApplyResult` вызывает `ResetTree()`** (`MainViewModel.cs:2276,
  1141`) — ранее открытый архив закрывается. Это прежнее поведение всех неуспешных открытий, но
  после нового диалога отказ пользователя выглядит как потеря текущего архива.
- **INFO-4. Диалог не показывает действующий предел** (осознанно зафиксировано в
  `ILimitPrompt.cs:20-24`: политика ядра internal). Честно документировано, но для информированного
  согласия пользователь видит только предлагаемое число `int.MaxValue` (≈2 ГиБ).
- **INFO-5. `MainViewModel.RunOperationAsync`/`RunOpenAsync` показывают только имя типа исключения**
  (`UnexpectedFailureStatus`, `MainViewModel.cs:2251-2252`), без сообщения/стека и без логирования.
  Сообщение видно пользователю (не «молчаливое проглатывание»), но диагностическая информация для
  разбора дефекта теряется.
- **INFO-6. Совместимость UI-сборки:** `MainViewModel` — public-конструктор с новым опциональным
  параметром `ILimitPrompt? limitPrompt = null` (`MainViewModel.cs:130-141`), а `IArchiveService`
  получил новый метод с реализацией по умолчанию (`IArchiveService.cs:62-78`). Исходно совместимо;
  бинарно для уже собранных потребителей `Lzma.Ui` — нет (параметр конструктора меняет сигнатуру),
  но `Lzma.Ui` не публикуется как пакет. Для опубликованного пакета `Ti-Soft.LzmaSharp` (Lzma.Core)
  см. §3.4.

### Проверка запрещённых формулировок (AGENTS.md §9)

Точные английские запрещённые формулы (`fully atomic`, `atomic create`, `preserves existing archive`,
`guaranteed cleanup`, `no risk`, `works everywhere`, `any size`, `mobile supported`,
`SEC-001 closed`, `SEC-002 closed`) в проверенных документах HEAD не найдены. Найдены смысловые
эквиваленты и оговорки:

- `README.md:27-28` — «**закрыто и опубликовано**: … (SEC-002) … (SEC-001)». Это смысловой аналог
  запрещённой формулировки «SEC-001/002 closed» (формулировка существовала и до диапазона, в диапазоне
  расширена). AGENTS.md §9 требует для таких заявлений блокирующие production-тесты; в репозитории
  есть транзакционные тесты (`tests/Lzma.Ui.Tests/LzmaArchiveServiceExtractTransactionalTests.cs`,
  `LzmaArchiveServiceCreatePreservationTests.cs` и др.), но AGENTS.md §4 при этом до сих пор утверждает
  обратное («SEC-001/SEC-002 не реализованы») — противоречие документации самого репозитория, требует
  решения владельца, не правки аудитора.
- `src/Lzma.Core/Lzma.Core.csproj:18` (`<Description>`) и `README.md:110-118`:
  «Извлечение и создание архивов транзакционные … при контролируемом отказе операция откатывается
  целиком — … заменённые восстанавливаются из backup вместе с прежними байтами и атрибутами» — по сути
  близко к «preserves existing archive». Есть явные границы («атомарность набора имён … не
  гарантируются», «остатки `.tmp`/`.bak` при аварии возможны»), и в диапазоне эти формулировки не
  ослаблялись; но релизные ноты (`.agent/reports/RELEASE_NOTES_core-1.5.0.md:63`) заявляют «Не
  заявляется: атомарность операций…» — стоит согласовать формулировки, чтобы пакет и ноты не спорили.
- `src/Lzma.Core/README.md:28` — «Потоковые API для файлов и архивов **больше 2 ГиБ**» — с оговоркой
  «см. ограничения памяти ниже для отдельных entry» (строка 29), т.е. квалифицировано; претензий нет.
- «works everywhere / mobile supported» — `src/Lzma.Core/README.md:13-14` прямо говорит, что
  Android/iOS считаются поддерживаемыми только после smoke-задач; релизные ноты (61) — «Замеры на
  Linux/мобильных платформах не проводились». ОК.

---

## 3. Ответы на вопросы §3

### 3.1. Opt-in без тихого ослабления

- **Тихого ослабления не найдено.** Пределы в приложении поднимаются только в ветке
  `MainViewModel.cs:1103-1143`, и только если `await _limitPrompt.RequestAsync(...)` вернул не-null
  (1117-1119). Отмена диалога (`OnCancel` → `Close(null)`, `LimitWindow.axaml.cs:34`; закрытие окна
  крестиком → `null`) даёт `limitRaiseDeclined = true`, повтора с поднятыми пределами нет
  (`service.SeenLimits` пуст в тесте `MainViewModelLimitPromptTests.cs:97-112`). Ошибка/исключение
  диалога не приводят к повтору: исключение уходит в `RunOpenAsync` (граница SEC-015) и показывается
  как непредвиденная ошибка; повторного открытия с поднятым пределом нет. При `_limitPrompt == null`
  (1143, тест 114-127) предел не поднимается. Поднятые пределы не сохраняются между операциями
  (MINOR-5) — повторный запрос снова явный.
- **Отказ контролируемый и с понятной причиной, но с дефектом честности (MAJOR-2):** при отмене
  статус «Архив не открыт: превышен предел памяти … либо используется неподдерживаемая возможность
  формата. … Подъём предела отменён.» + диагностика методов (1140-1142, 1302-1309). Это корректно для
  случая предела, но ветка та же и для неподдерживаемого кодека, где диалог до этого ложно утверждал
  превышение предела.
- Отдельно: UI повышает оба предела до `int.MaxValue` (1111-1121), что соответствует документированному
  максимуму буферного предела; `long.MaxValue` для суммарного предела не используется — комментарий
  1108-1110 соответствует коду.

### 3.2. SEC-015

- Внутри двух границ (`RunOperationAsync`, `RunOpenAsync`) непредвиденные исключения ловятся
  (`MainViewModel.cs:2202-2213`, `2237-2242`), отмена обрабатывается раньше отдельным `catch
  OperationCanceledException` (2198-2201) и сохраняет сообщение «Операция отменена.» (тест
  `OperationRoute_Cancellation_KeepsDedicatedMessage`). Состояние сбрасывается в `finally`
  (`IsBusy=false`, `IsOperating=false`, `_operationCts=null`, прогресс обнуляется; `IsOpening=false`).
  Исключение не проглатывается молча: пользователь видит «Операция не завершена: непредвиденная
  ошибка (Тип).»; при этом детали (Message/stack) и логирование отсутствуют (INFO-5), так что
  обработчик маскирует диагностику дефекта, но не сам отказ.
- **Главный дефект — неполнота границы (MAJOR-1):** всё, что выполняется до входа в обёртку (пикеры,
  чтение выбранных файлов в пикере, проверки шифрования, запросы пароля/папки/пути сохранения,
  `EnumerateForArchive`, а также `async void` обработчики двойного клика), остаётся вне перехвата и
  при исключении завершает процесс через `ICommand.Execute`/`async void`.

### 3.3. C13a / C13b / C13c

- **C13a — выполнено.** `MainViewModel.ZipExtractStatus` (`1604-1620`) для `InvalidData` называет обе
  причины: повреждённые/некорректные данные архива (`ZipStreamExtractor`) и небезопасный путь/конфликт
  имён/существующий файл (`ZipExtractor`). `WrongPassword` обрабатывается вызывающими до маппинга,
  ветка `_` нейтральна. Проверено по `ZipExtractor.cs` (многочисленные `InvalidData` на путях/конфликтах)
  и `ZipStreamExtractor.cs` (структурные/data-отказы).
- **C13b — частично (MINOR-2).** `ByteSizeFormat.Format(long.MaxValue)` → «неизвестно»
  (`ByteSizeFormat.cs:17-20`), `FormatProgressText` при `TotalBytes <= 0` пуст, при `long.MaxValue`
  показывает «X / неизвестно» (2103-2106). Тесты `ByteSizeFormatTests.cs` покрывают sentinel, −1 и
  обычные значения. Но `ToPercent` и `EstimateRemaining`/`FormatRemaining` sentinel не распознают и
  продолжают выводить выдуманный процент/срок (подробно в MINOR-2).
- **C13c — выполнено для заявленного сценария.** До запроса пароля вызывается
  `DescribeMethodsAsync(picked.Bytes, null)` (1104) и `PasswordMayHelp` (1289-1299): без видимого
  шифрования пароль не спрашивается; при `AES-256`/`ГОСТ`, пустом описании и «заголовок не разобран»
  (зашифрованный заголовок) запрос пароля сохранён. Тесты
  `MainViewModelPasswordPromptCauseTests.cs:64-99` покрывают оба класса случаев. Нормальный сценарий
  с паролем не сломан: `MainViewModelLimitPromptTests.cs:129-144` (при видимом AES пароль спрашивается,
  диалог предела — нет), цикл повтора при неверном пароле (`InvalidData`, 1166-1170) не изменён.
  Замечания: хрупкость строковых маркеров (MINOR-4); при зашифрованном заголовке после ввода пароля
  и отказа по пределу диалог предела не предлагается (MINOR-5).

### 3.4. Совместимость с опубликованным 1.4.0 (бинарная и исходная)

Проверено по диффу `git diff 6267692..c78f821 -- src/Lzma.Core` и по публичным объявлениям всех
файлов `src/Lzma.Core` на обоих коммитах.

- **Бинарная совместимость — совместимо (аддитивно).** Новые public-члены:
  - `SevenZipDecodeOptions.MaxOperationUnpackBytes` (init-only `long?`, валидация `> 0`; default null);
  - `SevenZipArchiveDecoder.ListEntriesFromStream(Stream, SevenZipDecodeOptions, out SevenZipListedEntry[])`;
  - `SevenZipArchiveInspector.TryDescribeMethods(ReadOnlySpan<byte>, string?, SevenZipDecodeOptions, out string)`
    (добавлен 4-м параметром намеренно, чтобы не было CS0121 на позиционном `null`/`default`);
  - `SevenZipArchiveStreamReader.ReadHeader(Stream, SevenZipDecodeOptions, out SevenZipHeader, out long)`.
  Удалённый `SevenZipEncodedHeaderDecoder.TryDecode(...)` (без options) был в `internal static class`
  (`SevenZipEncodedHeaderDecoder.cs:3` на 6267692), т.е. публичную поверхность не менял. Новые типы
  (`Lzma2DecoderHolder`) и члены (`Lzma2IncrementalDecoder.DictionarySize`, `ResetForNewFolder`,
  `DecodeStreamToStream(..., Lzma2DecoderHolder?, ...)`) — `internal`/private; `Lzma2DecoderHolder`
  объявлен `internal sealed class` (`Lzma2Decoder.cs:12`), несмотря на `public` у его членов.
  Существующие сигнатуры (состав/порядок/опциональность параметров) не изменены; enum-значения не
  добавлялись и не менялись (файлы enum'ов в диффе отсутствуют).
- **Исходная совместимость — совместимо.** Перегрузок с неоднозначностью не добавлено (см. remark
  `SevenZipArchiveInspector.cs:41-46` и комментарии в `SevenZipFolderDecoder.cs:181-197` о ловушке
  позиционного `null` для internal-перегрузки). Единственное изменение конструктора — в `Lzma.Ui`
  (`MainViewModel`, не пакет ядра), см. INFO-6.
- **Изменения поведения существующих public-членов — НЕ только `NextHeader`** (MAJOR-4):
  1. `SevenZipNextHeaderReader.NextHeader` — теперь срез по `_nextHeaderFilled`, до `Ok` возвращает
     фактические байты вместо `ArgumentOutOfRangeException` (SEC-013b, `SevenZipNextHeaderReader.cs:119-130`);
  2. `SevenZipArchiveStreamReader.ReadHeader(Stream, out …, out …)` — `EncodedHeader` теперь
     читается (`ReadEncodedHeader`) вместо `NotSupported`;
  3. `SevenZipArchiveDecoder.ListEntriesFromStream(Stream, out …)` — через п.2 теперь листит архивы
     с `EncodedHeader`;
  4. `SevenZipArchiveDecoder.ExtractToDirectoryFromStream(...)` — через п.2 извлекает архивы с
     `EncodedHeader` (ранее `NotSupported`);
  5. `SevenZipArchiveInspector.TryDescribeMethods(archive, password, out description)` — изменился
     текст причины отказа;
  6. `ZipReader.Read` — SEC-017b: `packedTotal` зажимается длиной архива, поддельный `compSize`
     отклоняется (ранее мог проходить дальше).
  Единственное изменение, влияющее на *валидные* архивы в сторону улучшения — поддержка
  `EncodedHeader` в потоковых маршрутах; остальные — исправления на недоверенных/повреждённых данных.
  В релизных нотах это надо перечислить явно.

### 3.5. Честность документации

- **Найдено (MAJOR-3, MAJOR-4, MINOR-1, MINOR-3; см. выше):** ложное «В разработке (C9/C10)» и
  устаревшие числа тестов в пакетном README; неполный раздел совместимости релизных нот; противоречие
  версии 1.3.0/1.4.0 в корневом README; устаревшее сообщение UI про «закодированный заголовок».
- **Проверено и соответствует факту:**
  - релизные ноты: числа замера (516.61→6.03 МиБ ~86×, Gen 63→0, паузы 21.0→0.00 мс, −6.6% медиана,
    −5.0% минимум, WorkingSet 48.9→44.1) совпадают с `.agent/reports/EXTRACT_ALLOC_RESULT.md` и
    `bench/BASELINE.md`; границы честности (одна фикстура, не «ускорение вообще», in-memory не
    замерялся, остаточный memset ~512 МиБ, Linux/мобильные не замерялись) присутствуют;
  - `bench/BASELINE.md` содержит оговорку о несравнимости с исторической базой (строки 7-16) и
    раздел end-to-end с теми же границами;
  - `docs/SDL.md` по A5-темам (`MaxOperationUnpackBytes`, публичные opt-in пределы, потоковый
    `EncodedHeader`, границы) согласуется с кодом; запрещённых формулировок нет;
  - `docs/plans/CURRENT_WORK_STATE.md` подробно фиксирует решения и границы, но его утверждение
    «Неопубликованное в main отделено от опубликованного 1.4.0 в README» не соответствует строке 20
    корневого README (MINOR-1); `main_commit: 7f644d7` в шапке отстаёт от HEAD `c78f821`/`1b208a6`
    (для `last_verified_date` документа это допустимо, но стоит знать).
  - «Не заявляется: атомарность операций…» (ноты:63) согласуется с духом §9, но находится в
    напряжении с формулировками `README.md:27-28,110-118` и `<Description>` — см. раздел запрещённых
    формулировок.

### 3.6. Новые дефекты диапазона

- **UI-состояние после отказа/отмены:** `RunOpenAsync` в `finally` сбрасывает `IsOpening` (2243-2246),
  `RunOperationAsync` — `IsOperating/IsBusy/_operationCts/прогресс` (2214-2223); отмена диалога предела
  даёт `HasArchive=false` и честный статус (тест 97-112). Замечание: `ApplyResult` при отказе делает
  `ResetTree()` и закрывает ранее открытый архив (INFO-3).
- **Повторное использование поднятых пределов:** не сохраняются — каждый повторный запрос явный
  (MINOR-5).
- **Потокобезопасность диалога/промпта:** `AvaloniaLimitPrompt` не хранит состояния, создаёт новый
  `LimitWindow` на вызов; вызовы идут с UI-контекста (`await` без `ConfigureAwait(false)` в
  `MainViewModel`/`ProcessOpenedArchiveAsync`). `OpenCommand` не имеет `CanExecute`-предиката
  (`MainViewModel.cs:154`), поэтому теоретически возможно два конкурентных открытия/диалога на одном
  owner (как и для прежних парольных диалогов); при ошибке `ShowDialog` исключение остановится
  границей `RunOpenAsync` (не процессом). Отдельного нового дефекта не найдено.
- **+100 строк `MainViewModel`:** кроме MAJOR-2 и MINOR-4/5 новых утечек состояния/исключений в самой
  ветке нет: при `agreed` выполняется один повтор с `(raised, raised)`, успех сохраняет архив и
  вызывает `ApplyResult`; при неуспехе — `ApplyResult` + честное «обе возможности» сообщение + диагностика.
  Замечание: при повторе с поднятыми пределами и результате `InvalidData` (повреждённый архив) текст
  всё равно говорит только о пределе/неподдерживаемой возможности (1140-1143).
- **`ByteSizeFormat`:** честность значений — см. C13b/MINOR-2 (сам `Format` корректен, но соседние
  расчёты ETA/процента sentinel не учитывают). Для `long.MaxValue - 1` формат остаётся числовым
  (тест 20-27) — корректно.

---

## 4. Что проверено прогонами

Все команды выполнялись из `W:\Projects\Windows\LzmaSharp`, HEAD `1b208a6` (дерево чистое, кроме
неотслеживаемых отчётов других аудиторов `.agent/reports/AUDIT15_A*.md`; правок не вносилось).

```text
> dotnet build LzmaSharp.sln -c Release
  Lzma.Core -> ...\artifacts\bin\Lzma.Core\release\Lzma.Core.dll
  Lzma.Core.Tests -> ...
  Lzma.Core.Benchmarks -> ...
  Lzma.Ui -> ...
  Lzma.Ui.CwdProbe -> ...
  Lzma.Ui.Tests -> ...
  Сборка успешно завершена. Предупреждений: 0, Ошибок: 0.

> dotnet test tests/Lzma.Ui.Tests/Lzma.Ui.Tests.csproj -c Release --no-build
  Пройден! : не пройдено 0, пройдено 268, пропущено 0, всего 268, длительность 2 s. - Lzma.Ui.Tests.dll (net10.0)
```

Числа UI-тестов: **268 пройдено / 0 падений / 0 пропущено** (в пакете задания числа не были указаны;
в пакетном README устаревшее 239).

```text
> dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release --no-build
  ... 5 SKIP-тестов платформенных probe/символических ссылок ...
  Пройден! : не пройдено 0, пройдено 2019, пропущено 5, всего 2024, длительность 5 s. - Lzma.Core.Tests.dll (net10.0)
```

Числа ядра на HEAD `1b208a6`: **2019 пройдено / 0 падений / 5 пропущено** (совпадает с заявленным в
пакете задания и релизных нотах). `git status --short` до и после прогонов: только неотслеживаемые
`.agent/reports/AUDIT15_A{1..4}_*.md` (отчёты других аудиторов) и создаваемый этим отчётом
`.agent/reports/AUDIT15_A5_UI_COMPAT.md`; изменённых отслеживаемых файлов нет.

---

## 5. Что не проверено и почему

- **Реальный GUI-прогон приложения Avalonia** (Windows/диалог `LimitWindow`, `ShowDialog<long?>`,
  закрытие крестиком, поведение `IsDefault`/`IsCancel`, DPI/локализация): аудит выполняется без
  интерактивного рабочего стола; выводы по XAML сделаны чтением (`LimitWindow.axaml`,
  `LimitWindow.axaml.cs`, `AvaloniaLimitPrompt.cs`). Юнит-тестов на сам `LimitWindow` в
  `tests/Lzma.Ui.Tests` нет.
- **Опубликованный пакет 1.4.0 на nuget.org** (побайтовая сверка nupkg с `6267692`): сеть/пакет не
  скачивались; совместимость проверена по git-диффу `6267692..c78f821`.
- **Полный прогон `Lzma.Core.Tests` выполнен** (2019/0/5, см. §4), но тяжёлые сценарии с реальными
  большими аллокациями (HeavyAlloc) локально тоже прогонялись в составе этого запуска; отдельных
  ручных GUI/интерактивных проверок не было (см. выше).
- **Бенчмарки** не запускались (разрешены без них); числа замера сверены с отчётами
  `EXTRACT_ALLOC_RESULT.md` и `bench/BASELINE.md`.
- **Ядро A1–A4** (память, заголовок, output limits, LZMA2) — вне scope A5; здесь проверены только
  публичная поверхность и честность документации по ним.

---

## 6. Условия допустимости релиза core/1.5.0 с точки зрения A5

1. Исправить или принять владельцем MAJOR-1 (расширить границу SEC-015 на пикеры/диалоги/проверки до
   операции и `async void`-обработчики, либо сузить формулировку в релизных нотах/CWS до фактического
   покрытия с явным списком непокрытых путей).
2. Исправить MAJOR-2: либо предлагать подъём предела только когда причина действительно может быть
   пределом, либо сделать текст диалога нейтральным (не утверждать превышение предела).
3. Исправить MAJOR-3: обновить `src/Lzma.Core/README.md` (убрать ложное «В разработке (C9/C10)»,
   актуализировать числа тестов или убрать точные числа).
4. Исправить MAJOR-4: перечислить в разделе «Совместимость» релизных нот все изменения поведения
   существующих public-членов (ReadHeader/ListEntriesFromStream/ExtractToDirectoryFromStream на
   `EncodedHeader`, текст `TryDescribeMethods`, SEC-017b в `ZipReader.Read`), а не только `NextHeader`.
5. Желательно до тега: MINOR-1 (версия в корневом README), MINOR-2 (C13b для ETA/процента),
   MINOR-3 (сообщение потокового обзора), MINOR-4/5, INFO-1. Тесты на HEAD сверены: ядро
   2019/0/5, UI 268/0/0.
6. BLOCKING-находок нет; после устранения/принятия MAJOR релиз допустим при отсутствии находок
   других частей A1–A4 и синтеза A6.
