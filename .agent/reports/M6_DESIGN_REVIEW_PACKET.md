# Дизайн-ревью: m6 — opt-in для `SevenZipArchiveInspector` (после релиза 1.4.0)

Ты — независимый кросс-семейный ревьюер дизайна. Реализации ещё НЕТ. Твоя задача — оценить
предлагаемые формы публичной перегрузки и выбрать наименьшую корректную, НЕ сломав существующих
потребителей. Репозиторий: `W:\Projects\Windows\LzmaSharp`, ветка `main`, HEAD `b395514`.
Релиз 1.4.0 уже опубликован (тег `core/1.4.0`), поэтому любое изменение публичной поверхности
теперь затрагивает опубликованный контракт.

## 1. Дефект (находка m6 ревью реализации C10, `.agent/reports/C10_IMPL_REVIEW_deepseek-flash.md:220`)

`src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveInspector.cs` — единственный маршрут 7z, где
потребитель НЕ может поднять предел памяти:

- `:22-27` строит options внутри себя: `SevenZipDecodeOptions.Default` либо
  `SevenZipDecodeOptions.WithPassword(...)`. Параметра options у метода нет.
- `:30` `reader.Read(archive, options, out _)` разбирает заголовок; если заголовок сам сжат
  (`EncodedHeader`), он декодируется через `SevenZipFolderDecoder.DecodeFolderToArray` и попадает
  под предел буфера кодека RES-003 (1 ГиБ) и под политику RES-002.
- Следствие: архив, у которого ЗАГОЛОВОК сжат со словарём > 1 ГиБ, нельзя даже проинспектировать.
  Сообщение «заголовок не разобран (NotSupported) — возможно, многотомный/обрезанный архив»
  направляет пользователя не туда: причина не в многотомности, а в пределе.

Ревьюер C10 предписал минимальное исправление: «an additive `TryDescribeMethods(…,
SevenZipDecodeOptions, …)` overload», явно вне scope C10.

## 2. ИЗМЕРЕННЫЙ факт тимлида: наивная форма ломает исходную совместимость

Существующая сигнатура (3 параметра):

```csharp
public static bool TryDescribeMethods(ReadOnlySpan<byte> archive, string? password, out string description)
```

Наивная перегрузка той же арности:

```csharp
public static bool TryDescribeMethods(ReadOnlySpan<byte> archive, SevenZipDecodeOptions options, out string description)
```

Тимлид собрал ОТДЕЛЬНЫЙ минимальный probe вне репозитория (два метода с такими сигнатурами, вызов
с позиционным `null`) и получил:

```
error CS0121: Неоднозначный вызов следующих методов или свойств:
  "Insp.TryDescribe(ReadOnlySpan<byte>, string?, out string)" и
  "Insp.TryDescribe(ReadOnlySpan<byte>, Options, out string)"
```

То есть внешний потребитель, писавший `TryDescribeMethods(bytes, null, out var d)`, после добавления
такой перегрузки НЕ СКОМПИЛИРУЕТСЯ. Это source-breaking изменение опубликованного контракта и прямо
нарушает принцип владельца «не ломать то, что работает».

Внутренние вызывающие этого не ловят:
- `src/Lzma.Ui/Services/LzmaArchiveService.cs:539` передаёт типизированную `string? password`;
- тесты передают ИМЕНОВАННЫЙ `password: null` (именованный аргумент снимает неоднозначность).
Поэтому «тесты зелёные» НЕ доказывает отсутствие поломки для внешних потребителей.

## 3. Существующая поверхность options (факты из кода)

`src/Lzma.Core/SevenZip/Decoding/SevenZipDecodeOptions.cs`:
- `public sealed class` (НЕ record, `with` недоступен);
- `public static SevenZipDecodeOptions Default { get; } = new();`
- `public SevenZipPassword? Password { get; init; }`
- `public bool HasPassword => Password is not null;`
- `public static SevenZipDecodeOptions WithPassword(SevenZipPassword password)` — создаёт НОВЫЙ
  объект, в котором задан ТОЛЬКО `Password`; остальные свойства НЕ сохраняет;
- `public long? MaxCodecBufferBytes { get; init; }` (валидация в `init`: null либо > 0 и ≤ int.MaxValue);
- `public long? MaxInMemoryFolderUnpackBytes { get; init; }` (null либо > 0).

Все свойства init-only, мутировать существующий экземпляр нельзя. Механизма копирования/`with` нет.
Options НЕ владеет паролем и не вызывает Dispose (см. XML-remarks у `Password`).

Существующий метод Inspector владеет паролем: создаёт `SevenZipPassword.FromString(password)` и
Dispose в `finally`.

## 4. Варианты, которые оцени

**В1.** 4 параметра, options добавлен к существующим:
`TryDescribeMethods(ReadOnlySpan<byte> archive, string? password, SevenZipDecodeOptions options, out string description)`.
Арность отличается → CS0121 нет. Проблема: как совместить `password` и `options`?
`WithPassword` не сохраняет пределы. Подварианты:
  - В1a: если `password is null` — использовать `options` как есть; иначе сконструировать новый
    options, явно скопировав `MaxCodecBufferBytes` и `MaxInMemoryFolderUnpackBytes`. Риск: при
    добавлении нового свойства в options оно будет молча потеряно (maintenance hazard).
  - В1b: если `password is not null` и `options.HasPassword` — бросать `ArgumentException`
    (двусмысленность), иначе применить password поверх options копированием.
  - В1c: игнорировать `password`, если `options.HasPassword`; иначе применить.

**В2.** 3 параметра, только options (password передаётся внутри options, т.к. `Password` — публичное
init-свойство): `TryDescribeMethods(ReadOnlySpan<byte> archive, SevenZipDecodeOptions options, out string description)`.
Меньше поверхности, нет проблемы комбинирования. НО измеренный CS0121 для позиционного `null`.
Оцени: допустим ли этот риск, и можно ли его снять (например, иным порядком параметров, иным именем,
или атрибутами). Учти: `OverloadResolutionPriorityAttribute` (.NET 9+) — существует ли он и решает
 ли именно этот случай, и не является ли это новой зависимостью/усложнением.

**В3.** Иное имя метода, например `TryDescribeMethodsWithOptions(...)`. Нет неоднозначности, но
плодит имена и расходится с конвенцией остальных маршрутов (C10 добавлял перегрузки, не новые имена).

**В4.** Твой вариант, если видишь меньший корректный.

## 5. Вопросы, на которые ответь по фактам

1. Воспроизведи CS0121 сам в scratch-копии ВНЕ репозитория (не меняй файлы репозитория). Подтверди
   или опровергни измерение тимлида. Проверь также: именованный `password: null`, типизированную
   `string?` переменную, и `null` для options-перегрузки.
2. Какой вариант наименьший корректный и НЕ ломает ни исходную, ни бинарную совместимость
   опубликованного 1.4.0? Обоснуй.
3. Для В1a: насколько реален maintenance hazard молчаливой потери нового свойства? Можно ли его
   закрыть тестом, который не хрупкий? Предложи конкретную форму теста.
4. Нужно ли трогать текст диагностического сообщения при `NotSupported` («возможно,
   многотомный/обрезанный архив»)? Это изменение поведения существующего метода. Оцени: тот же
   микро-шаг или отдельный? Учти правило проекта: один шаг = одна причина, ≤2 production-файлов.
5. Должен ли существующий 3-параметрный метод делегировать новому? Если да — не изменится ли
   владение/Dispose пароля и порядок валидации? Проверь по коду.
6. Есть ли ДРУГИЕ маршруты без opt-in, которые ревью C10 не покрыло? Проверь grep'ом по
   `SevenZipDecodeOptions.Default` и `WithPassword` в production-коде (не в тестах). Назови файлы и
   строки. Это важно: m6 мог быть не последним.
7. Какой минимальный набор тестов доказывает: (а) opt-in действительно поднимает предел на маршруте
   Inspector, (б) default-путь не изменился, (в) существующие вызывающие компилируются? Для (а)
   учти: нужен архив, у которого ЗАГОЛОВОК сжат со словарём > 1 ГиБ — оцени, построим ли такой
   fixture существующим writer'ом, или нужен иной путь (и не упрётся ли это в HeavyAlloc ~1 ГиБ).
8. Вердикт: SOUND / SOUND_WITH_CHANGES / UNSOUND, с перечнем обязательных правок.

## 6. Ограничения

- НЕ меняй файлы репозитория. Scratch-копии делай ВНЕ репозитория (например в temp-каталоге).
- НЕ коммить, НЕ пушь, НЕ ставь пакеты/тулзы.
- Отчёт сохрани в `.agent/reports/M6_DESIGN_REVIEW_deepseek-flash.md` (это единственный файл,
  который тебе разрешено создать в репозитории).
- Отчёт на русском. Код, идентификаторы, пути, точные сообщения компилятора — в оригинале.
- Не выдумывай измерения: если что-то не прогонял, помечай «прочитано, не измерено».
- Правило владельца: не ломать то, что работает. Предпочитай меньшее изменение.
