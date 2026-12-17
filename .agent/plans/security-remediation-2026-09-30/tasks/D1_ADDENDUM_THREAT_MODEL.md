# D1 ADDENDUM — Threat model SEC-003 и фиксация решений владельца

> Статус: **read-only дополнение** к `D1_SEC003_DESIGN_REPORT.md`. Не переписывает его.
> Ветка: `fix/sec003-path-trust`, HEAD `96defd7`. Дата: 2026-10-23.
> Все якоря кода сверены исполнителем на текущем SHA (номера строк проверены grep'ом).
> TFM: Lzma.Core = `net8.0`. Ограничения: 100% managed, P/Invoke и unsafe запрещены.

---

## 1.1 Границы доверия

| Что | Статус | Обоснование |
|---|---|---|
| Содержимое архива (имена записей, размеры, CRC, атрибуты) | **Недоверенное** | Исходят из декодера, который читает байты архива. Лексическая валидация `TryBuildSafePath` (`SevenZipArchiveDecoder.SafeExtraction.cs:28`) защищает от `..`, device-имён, абсолютных путей, но не от reparse-компонентов в ФС. |
| Путь назначения и его предки (root → целевой файл) | **Недоверенные при профиле B** | При профиле A (приватный каталог) — доверенные. При профиле B — атакующий может создать symlink/junction в любом промежуточном компоненте. Текущий код не проверяет `FileAttributes.ReparsePoint` ни на одном компоненте (grep `ReparsePoint` по `src/` → 0 вхождений). |
| Вызывающий код в процессе | **Недоверенный при профиле C** | `Stream`-API не даёт гарантий против hostile `Stream`. Ресурсный бюджет отсутствует. |
| Состояние ФС между проверкой и открытием | **Недоверенное** | TOCTOU: между `FileExists(fullPath)` (`StagedExtractionJournal.cs:83`) и `MoveFile(staged, full)` (`:127`) файл может появиться. Без handle-anchored доступа (P/Invoke) это окно принципиально не закрывается. |
| Том назначения и его свойства | **Частично недоверенный** | Регистрозависимость, reparse-точки, длинный путь — проверяются pre-flight, но pre-flight сам подвержен TOCTOU. |

## 1.2 Атакующие

**Профиль A — недоверенный архив + приватный каталог назначения.**
Закрываем полностью. Основной профиль продукта. Лексическая валидация + публикация переносом + pre-flight + откат — работают. Приватный каталог исключает reparse-атаки через предков.

**Профиль B — локальный атакующий контролирует каталог назначения или его предков.**
Закрываем частично. Обнаружение reparse-компонентов (D3) закрывает подготовленный каталог. Публикация `File.Move` без overwrite на Windows атомарно отказывает при появлении файла. Остаток: TOCTOU между проверкой reparse и открытием; на POSIX атомарность публикации не подтверждена.

**Профиль C — враждебный вызывающий код в процессе.**
Частично существующими защитами (CRC на лету, копирование коллекций на границе `ExtractCore`). Ресурсный бюджет — вне фазы (фаза C, RES-001/002/003).

**НЕ моделируем:**
- Профиль D (crash/power loss) — вне фазы. Механизм публикации не обеспечивает атомарности набора имён при обесточивании.

## 1.3 Поверхность атаки

### Точка 1: `TryBuildSafePath` — `SevenZipArchiveDecoder.SafeExtraction.cs:28`
- **Что подменяет атакующий:** имя записи в архиве.
- **Когда:** до валидации.
- **Защита:** лексический запрет `..`, `:`, device-имён, абсолютных путей. Работает.
- **Пробел:** не обращается к ФС — symlink/junction в цепочке назначения не обнаруживает.

### Точка 2: `HasFileOnPath` / `HasFileOnDirectoryPath` — `:202` / `:235`
- **Что подменяет:** существующий файловый объект на пути.
- **Когда:** до записи, после валидации имени.
- **Защита:** обнаруживает **файл** на пути (не каталог-reparse-точку).
- **Пробел:** `File.GetAttributes` / `File.Exists` не проверяют `ReparsePoint`. Атакующий создаёт symlink-каталог → `HasFileOnPath` не обнаруживает (каталог ≠ файл).

### Точка 3: Охраны `overwrite=false`
- **Zip:** `ZipExtractor.cs:200-203` — `File.Exists(…) → if (!overwrite) return InvalidData`.
- **7z:** `SevenZipArchiveDecoder.cs:1030` — `File.Exists(…) && !overwrite → InvalidData` (ранняя валидация); `:1132-1135` — аналогично в цикле записи.
- **Что подменяет:** файл появляется между проверкой `File.Exists` и `Publish`.
- **Когда:** между валидацией и записью стадии / между записью стадии и публикацией.
- **Результат гонки:** `MoveFile` (`StagedExtractionJournal.cs:127`) → `File.Move` без overwrite → `IOException` → мапится в `IOError` (ZIP, `ZipExtractor.cs:244-246`) или `InternalError` (7z, `SevenZipArchiveDecoder.cs:1412-1414`), а не в документированный `InvalidData`.

### Точка 4: `RegisterTarget` и `Publish`
- `RegisterTarget` — `StagedExtractionJournal.cs:81`: `FileExists(fullPath)` (`:83`) → `CreatedNew` или `Replaced`.
- `Publish` — `:111`: вызывает `RegisterTarget` → `MoveFile(fullPath, backupPath)` (`:123`, только `overwrite=true`) → `MoveFile(stagedPath, fullPath)` (`:127`).
- **Что подменяет:** файл создаётся между `FileExists` (`:83`) и `MoveFile` (`:127`).
- **Окно:** пользовательский код `Publish` (не ядерный вызов) — между `:83` и `:127` проходит логика backup.

### Точка 5: Обёртки файловых вызовов
- `FileExists` — `:343` (`File.Exists(ToFileSystemPath(path))`)
- `MoveFile` — `:344` (`File.Move(ToFileSystemPath(from), ToFileSystemPath(to))`)
- `SetAttributes` — `:347`
- `ToFileSystemPath` — `:318` (расширенная форма `\\?\` на Windows от 259 символов)
- **Что подменяет:** содержимое ФС между вызовами обёрток.

### Точка 6: Создание каталогов (`CreateDirsTracked`)
- `ZipExtractor.cs:154` — локальная функция; `SevenZipArchiveDecoder.cs:1048-1059` — аналогичный блок.
- `Directory.CreateDirectory` создаёт промежуточные каталоги. Если компонент — symlink на внешний путь, `CreateDirectory` пройдёт по ссылке.
- **Пробел:** нет проверки `ReparsePoint` перед/после создания.

### Точка 7: Pre-flight длины пути
- `StagedExtractionJournal.cs:394` (`FullPathLimit`), `:407` (`IsPathTooLongForStaging`), `:421` (`IsPathTooLong`).
- `ZipExtractor.cs:134-145` — pre-flight длины.
- `SevenZipArchiveDecoder.cs:1075-1095` — pre-flight длины.
- **Что подменяет:** архив с длинными именами.
- **Защита:** pre-flight до мутации. Работает.

## 1.4 Меры и их границы

**Профиль A закрываем полностью:**
- Лексическая валидация (`TryBuildSafePath`, `:28`).
- Публикация переносом без overwrite (`File.Move` в `MoveFile`, `:344`).
- Pre-flight длины пути и места.
- Откат при сбое (`StagedExtractionJournal.Rollback`).

**Профиль B закрываем частично:**
- Отказ при reparse-компонентах цепочки назначения по общему флагу `FileAttributes.ReparsePoint` (без различения типов ссылок — **решение владельца**).
- Диагностика гонки: код результата при появлении файла в окне (D2b — маппинг `IOException` → `InvalidData`).
- Публикация переносом без overwrite (Windows: атомарный отказ; POSIX: ТРЕБУЕТ ПРОВЕРКИ ТИМЛИДОМ).

**Что остаётся незакрытым (честное ограничение):**
- Без P/Invoke нет handle-anchored (openat) доступа и no-follow флагов. Гонка «проверка → открытие» при профиле B не закрывается полностью.
- На POSIX атомарность `File.Move(overwrite:false)` не подтверждена документацией .NET 8 (ТРЕБУЕТ ПРОВЕРКИ ТИМЛИДОМ). Гипотеза: на macOS `rename()` заменяет цель, что нарушило бы контракт `overwrite:false`.

## 1.5 Тестовая стратегия

**RED-характеризации вместо «зелёных по построению»:**
- D2a: файл появляется между проверкой и публикацией → фиксируем фактический код результата.
- D3b: symlink/junction на sentinel → sentinel не изменён, файл вне root не создан.

**Capability-probe с видимым `Assert.Skip` и причиной:**
- Образец: `tests/Lzma.Core.Tests/Platform/PlatformCapabilityProbe.Tests.cs` (строки 164, 170, 239, 259, 276, 311, 322, 331, 393, 397, 463).
- Тихий `return` из `[Fact]` запрещён (правило `03_TEST_QUALITY.md` §7).
- Probe жёстко падает, только если платформа строже модели.

**Junction создаётся внешним процессом:**
- Windows: `cmd /c mklink /J <link> <target>` — production и тесты остаются без P/Invoke.
- Managed API (`Directory.CreateSymbolicLink`) создаёт symlink, не junction.

**Fixtures:**
- Locked file (открыт с `FileShare.None`).
- Read-only каталог (`DirectoryInfo.Attributes |= ReadOnly`).
- Case-sensitivity фактического тома.
- Длинный путь (>260 на Windows, >PATH_MAX на POSIX).
- Unicode NFC/NFD (macOS).
- Относительные пути и смена CWD.

**Принцип жёсткости probe:** падаем только если платформа строже модели.

## 1.6 Documentation honesty

**Разрешённые формулировки после каждого шага:**

| Шаг | Разрешено |
|---|---|
| D2a | «Публикация при `overwrite: false` использует перенос без замены; на Windows отказ атомарен; на POSIX поведение измеряется.» |
| D2b | «При появлении файла в окне операция отказывает с `InvalidData`; прежний файл не затрагивается.» |
| D3a | «Capability-зонды измерили создание symlink/junction на каждой ОС.» |
| D3b | «RED-тесты подтверждают: архив через symlink/junction пишет вне root.» |
| D3c | «Компоненты цепочки назначения проверяются на reparse-точку; проверка обнаруживает заранее созданные ссылки; ссылка, созданная после проверки, может остаться незамеченной.» |
| D4a | «Платформенное поведение измерено; сценарии без capability пропущены с явной причиной.» |
| D4c | «Профиль A закрыт полностью; профиль B закрыт частично; остаток — TOCTOU без handle-anchored доступа.» |

**Запрещены навсегда (без точного профиля и доказательств):**
- «symlink-safe», «защита от TOCTOU обеспечена», «полностью безопасно», «атака невозможна».
- «SEC-003 закрыт» — без блокирующих production-регрессий.
- «Гарантированная атомарность на всех ОС» — без подтверждения POSIX.

**Обязательная оговорка:**
> «Профиль B (локальный атакующий с контролем каталога назначения) закрыт частично. Полное закрытие требует handle-anchored доступа (P/Invoke), что выходит за рамки 100% managed-модели. Атомарность публикации на POSIX не подтверждена документацией и требует измерения.»

---

## 2. Решения владельца (2026-10-23) — обязательные для следующих шагов

### (1) Junction: внешний процесс в тесте; проверка по общему флагу ReparsePoint
- Junction в тестах создаётся внешним процессом (`cmd /c mklink /J`).
- Production-код проверяет `FileAttributes.ReparsePoint` без различения типов ссылок (junction vs symlink vs mount point).
- Обоснование: без P/Invoke junction не создаётся; различение типов reparse требует `REPARSE_DATA_BUFFER` (P/Invoke).

### (2) D2 подтверждён в суженном составе
- Только POSIX-атомарность публикации + диагностика кода результата при гонке.
- `overwrite=true` не трогаем.
- Обоснование: на Windows `File.Move` без overwrite уже атомарен (MoveFileEx без `MOVEFILE_REPLACE_EXISTING`); реальный дефект — маппинг `IOException` → `IOError`/`InternalError` вместо `InvalidData`.

### (3) P/Invoke = НЕТ, остаёмся 100% managed
- `src/Lzma.Core/README.md:3`, `docs/SDL.md:22-25` — заявленное свойство.
- No-follow флаги, handle-anchored доступ, `REPARSE_DATA_BUFFER` — недостижимы.
- Честно публикуем как ограничение.

### (4) Приватный staging-root (D4b) отложен до отдельного решения
- Не утверждён, не реализуем, не считаем частью плана.
- Оценка из D1 §2.6: защищает запись, но не публикацию; цена — двойной объём, кросс-томные риски.

### (5) Профиль A полностью, B частично, ограничение B заявляем честно
- В документации после фазы — явная запись: «профиль B закрыт частично; остаток — TOCTOU без handle-anchored доступа».

---

## Открытый вопрос (б): атомарность `File.Move(overwrite:false)` на POSIX

**Гипотеза:** на macOS `rename()` заменяет цель (семантика POSIX `rename` — атомарная замена), что нарушило бы контракт `overwrite:false`. На Linux .NET 8 предположительно использует `renameat2(RENAME_NOREPLACE)` при доступности (ядро 3.15+).

**Статус:** ТРЕБУЕТ ПРОВЕРКИ ТИМЛИДОМ (документация .NET / исходники `System.IO.FileSystem` для net8.0).

**Действие:** в D2a измерить фактическое поведение на Linux и macOS — создать файл в другом потоке между `RegisterTarget` и `MoveFile`, зафиксировать результат. До замера документация не утверждает атомарность публикации на POSIX.

---

## Расхождения с D1_SEC003_DESIGN_REPORT.md

| Пункт | D1-отчёт | Факт на 96defd7 | Комментарий |
|---|---|---|---|
| Обёртки `MoveFile`/`FileExists`/`SetAttributes` | `:344-350` | `:343-349` | Сдвиг на 1 строку; `ToFileSystemPath` на `:318`, обёртки начинаются на `:343`. |
| `FullPathLimit` / `IsPathTooLong` | `:405-475` | `FullPathLimit` на `:394`, `IsPathTooLongForStaging` на `:407`, `IsPathTooLong` на `:421` | Начало диапазона на 11 строк раньше указанного. |
| Pre-flight длины 7z | `:1055-1095` | `:1075-1095` (pre-flight длины); `:1048-1059` (CreateDirsTracked) | Сдвиг на ~20 строк. |
| Catch IOException → InternalError (7z) | «строка ~1550» (из spec-pack) | `:1412-1414` | Значительное расхождение; `ExtractHeaderToDirectory` заканчивается на `:1425`. |

Расхождения — косметические (номера строк поехали при рефакторинге между датами проверок). Содержательных противоречий с D1-отчётом не обнаружено.

---

## Утверждения, требующие проверки тимлидом

1. Поведение `File.Move` без overwrite на Linux/net8.0: `renameat2(RENAME_NOREPLACE)` или stat+rename?
2. Поведение `File.Move` без overwrite на macOS/net8.0: `rename()` заменяет цель или отказывает?
3. `File.ResolveLinkTarget` на junction (Windows): возвращает цель или `null`?
4. `FileAttributes.ReparsePoint` через `File.GetAttributes` на junction: возвращает флаг?

---

## Проверки перед сдачей

```
$ git status --short
(пусто — на момент начала работы)

$ git branch --show-current
fix/sec003-path-trust

$ git log --oneline -1
96defd7 Возможность: транзакционное извлечение и создание архивов (SEC-001, SEC-002) — слияние ветки fix/sec002-multivolume-transaction в main (A12)
```

---

## ЧАСТЬ 2. Факты по официальной документации (проверено ТИМЛИДОМ 2026-10-23)

> Инструмент: Microsoft Learn MCP через CLI `mslearn fetch <url>` (официальная документация).
> Исполнитель D1-ADDENDUM веб-доступа не имел (foreground-ребёнок не загружает ambient-расширения;
> async-запуск невозможен — хост-пакет не предоставляет @earendil-works/pi-agent-core/node и
> @earendil-works/chord), поэтому часть 2 заполнена тимлидом. Ниже — только то, что подтверждено
> документом или измерением; непроверенное помечено явно.

### 2.1 Подтверждено документацией

| API | Факт (формулировка документации) | Ссылка |
|---|---|---|
| `File.Move(string, string, bool)` | `IOException`: «`destFileName` already exists and `overwrite` is `false`» — контракт отказа при существующем назначении подтверждён | learn.microsoft.com/en-us/dotnet/api/system.io.file.move |
| `FileAttributes.ReparsePoint` | `ReparsePoint = 1024`: «The file contains a reparse point, which is a block of user-defined data associated with a file or a directory. **`ReparsePoint` is supported on Windows, Linux, and macOS**» | learn.microsoft.com/en-us/dotnet/api/system.io.fileattributes |
| `FileSystemInfo.ResolveLinkTarget(bool)` | «**Symbolic links and junctions are the types of links this API can resolve**»; возвращает `FileSystemInfo`, если объект — ссылка (независимо от существования цели), иначе `null`; при `returnFinalTarget: true` ограничено 40 уровнями на Unix и 63 на Windows; при зацикливании — «There are too many levels of symbolic links» | learn.microsoft.com/en-us/dotnet/api/system.io.filesysteminfo.resolvelinktarget |

**Следствия для дизайна (важно):**
1. Решение владельца «проверка по общему флагу `ReparsePoint`» корректно и **кросс-платформенно**
   (флаг поддержан на Windows, Linux и macOS) — различать типы ссылок не требуется.
2. Открытый вопрос исполнителя №3 (`ResolveLinkTarget` на junction) **ЗАКРЫТ документацией**:
   junction распознаётся. Вопрос №4 (флаг `ReparsePoint` через `File.GetAttributes` на конкретном
   junction) документация подтверждает в общем виде, но факт на объекте измеряем в D3a.
3. Контракт `File.Move(…, overwrite: false)` — отказ исключением, а не молчаливая замена.
   Однако **атомарность и способ реализации на Unix документация НЕ определяет** (см. 2.2).

### 2.2 Подтверждено нашим измерением (не документацией)

| Факт | Основание |
|---|---|
| `Path.GetFullPath` / `Path.GetTempPath` НЕ разрешают промежуточные символические ссылки | Измерено capability-probe 2026-10-20 на macOS: `/var/folders/…` не канонизировалось в `/private/var/…`, из-за чего длина пути расходилась на 8 символов; потребовалась покомпонентная канонизация через `Directory.ResolveLinkTarget` (коммиты `2728751`, `aafb5b4`). Вывод для D3: **полагаться на нормализацию `GetFullPath` при проверке цепочки нельзя** — проверять нужно по компонентам фактического пути. |
| `Directory.ResolveLinkTarget(path, returnFinalTarget: true)` НЕ разрешает ссылку, если ссылкой является ПРОМЕЖУТОЧНЫЙ компонент | Там же (2026-10-20). Для D3c: обход цепочки должен быть покомпонентным сверху. |

### 2.3 НЕ подтверждено — остаётся измерением (запрещено выдавать за факт)

```text
(б) ЗАКРЫТО ИЗМЕРЕНИЕМ 2026-10-23 (шаг D2a, коммит 2d8d6bd, CI run 40204664877 — ВСЕ три
    job'а success: ubuntu, windows, macos): probe File.Move(overwrite:false) на существующий
    файл НЕ привёл к молчаливой замене цели ни на одной из трёх ОС (иначе тест дал бы Assert.Fail
    на ubuntu/macos). То есть контракт «IOException: destFileName already exists and overwrite is
    false» соблюдается и на POSIX в .NET 10; гипотеза «на macOS rename() заменяет цель»
    НЕ ПОДТВЕРДИЛАСЬ. Способ реализации (renameat2(RENAME_NOREPLACE) против stat+rename) по-прежнему
    документацией не определён, но для наших гарантий это не существенно: молчаливой замены нет,
    а остаточное окно гонки проявляется как отказ с откатом, а не как потеря данных.
    Остаток (честно): само окно «проверка → открытие» при профиле B без P/Invoke не закрывается.
Привилегии создания symbolic link на Windows-раннере CI (SeCreateSymbolicLink / Developer Mode):
    страница Directory.CreateSymbolicLink в извлечённом тексте явной формулировки не дала
    → ИЗМЕРЯЕТСЯ в D3a (probe) с видимым Assert.Skip и причиной при отсутствии права.
MoveFileEx (Win32): извлечение текста страницы не удалось (grep пуст) — факт НЕ ИСПОЛЬЗУЕТСЯ
    в дизайне, так как production работает через managed File.Move; помечено как непроверенное.
```

### 2.4 Влияние на состав шагов (рекомендация тимлида, утверждает владелец)

- **D2a** (мидл): characterization гонки в `RegisterTarget` → `Publish` + probe по пункту (б)
  на трёх ОС. Один test-файл. Именно probe решает, нужен ли D2b вообще и в каком объёме.
- **D2b** (около-мидл + сильное ревью): только если (б) покажет неатомарность или неверный код
  результата — сузить до «диагностика + POSIX-атомарность», `overwrite=true` не трогать
  (сужение подтверждено владельцем 2026-10-23).
- **D3a** (джун): capability-probe создания symlink (Windows-привилегия) и junction ВНЕШНИМ
  ПРОЦЕССОМ (`cmd /c mklink /J`) — решение владельца; probe флага `ReparsePoint` на обоих типах.
- **D3c** (около-мидл + сильное ревью): покомпонентный обход цепочки от root до цели с проверкой
  `FileAttributes.ReparsePoint`, кэш результатов в пределах операции, отказ при reparse-компоненте.
  Обход именно ПОКОМПОНЕНТНЫЙ — по измеренному факту 2.2.

## Дополнение по решению владельца (2026-10-23): нормализация Unicode имён

> Формулировка владельца (обязательна к воспроизведению в документации фазы):
> **«Нормализация Unicode имён (NFC/NFD) — известное ограничение, вне scope SEC-003;
> не претендуем на кросс-платформенную эквивалентность имён; зафиксировано как known limitation
> в документации фазы».**

Измеренные факты (тесты `tests/Lzma.Core.Tests/Platform/DestinationCapabilityFixtures.Tests.cs`,
коммит `bf4ed8a`; TRX CI run 40219674655 прочитан владельцем):

| ОС / ФС | `File.Exists` по NFC и NFD | Конфликт при заранее созданном NFD-файле и NFC-элементе архива, `overwrite: false` |
|---|---|---|
| Windows / NTFS | только по той форме, в которой имя записано (NFC — true, NFD — false) | извлечение проходит, в каталоге становятся ДВА файла |
| Linux / ext4 | только по записанной форме (тест прошёл в ветви «Windows или Linux») | извлечение проходит, два файла |
| macOS / APFS | по ОБЕИМ формам (тест прошёл в ветви «macOS») | конфликт обнаруживается, извлечение отклоняется |

Вывод для threat model: поиск коллизий имён в маршруте идёт через `HashSet`/`StringComparer`
по строкам, поэтому имена в разной нормализации на Windows/Linux считаются РАЗНЫМИ, а на macOS —
одинаковыми. Кросс-платформенной эквивалентности имён мы НЕ заявляем и не обеспечиваем;
это не дефект фазы D (механизм SEC-003 — про reparse-компоненты), а отдельное known limitation.
В профиль угроз это не добавляет нового атакующего: речь о неоднозначности имён легитимных
элементов, а не о выходе за пределы root.
