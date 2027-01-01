# SPEC-PACK AUDIT15-R2 — B2: kCRC-ветвь `SubStreamsInfo` выделяет до проверки входа

> Выдан тимлидом локальному исполнителю (модель назначает владелец). Файл **самодостаточен**.
> План — `.agent/plans/audit15-remediation.md`, шаг **R2**. Находка: `AUDIT15_SYNTHESIS.md` §1 B2
> (она же `AUDIT15_A1_MEMORY.md` B2 и `AUDIT15_A2_STREAMHEADER.md` B-A2-1), **перепроверена тимлидом**.
> Исполнитель **НЕ мержит в main и НЕ пушит**. Отчёт — `.agent/reports/AUDIT15_R2_REPORT.md`.

## 1. Рамки

- Ветка: **`fix/audit15-b2-substream-crc`**, создать от `main`.
- Одна причина: убрать аллокации по недоверенному счётчику до проверки доступного входа.
- **Allowlist:** production — `src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs`;
  тест — **один новый** файл в `tests/Lzma.Core.Tests/SevenZip/Reading/`; отчёт; план.
- Запрещено: другие production-файлы, правки существующих тестов, публичный API, конфиги,
  `git reset/clean/checkout/stash`, push, merge в main.
- Поведение на валидных архивах не меняется; отказ — существующий результат-код reader'а.

## 2. Дефект (проверено тимлидом)

`src/Lzma.Core/SevenZip/Reading/SevenZipSubStreamsInfoReader.cs`, kCRC-ветвь, строки ~304–332:

```csharp
int streams = (int)nU64;          // проверено только nU64 > int.MaxValue
var def = new bool[streams];
var crc = new uint[streams];
```

`NumUnpackStream` приходит из недоверенного заголовка и **не привязан к доступным байтам**.
Свойство `kCRC` может идти **до** `kSize`, поэтому Size-проверка (которая в Size-ветви есть,
строки ~198–211) здесь не срабатывает. Заголовок ~30 байт с `NumUnpackStream = 10^9` даёт
~1 ГиБ (`bool[]`) + ~4 ГиБ (`uint[]`).

Достигается и через **потоковый** маршрут: `ReadEncodedHeader` → `TryParseLayout` → `TryRead`,
то есть **до** containment/политики RH1 — это опровергает формулировку «отказы по размерам
до аллокации». Дефект пре-существующий (есть в `cbdd4f3` и в 1.4.0).

## 3. Правка

До `new bool[streams]` / `new uint[streams]` проверять **доступный вход** для этой ветви:
битовая карта определённости CRC (`ceil(streams/8)` при не-all-defined) и сами CRC (`4 × число
определённых`), по образцу уже существующей Size-ветви. При нехватке байт — существующий
результат-код отказа (`NeedMoreInput` / `InvalidData` — выбрать по контракту reader'а и зафиксировать
в отчёте, почему именно он).

Требования:
- проверка **до** любой аллокации по `streams`;
- арифметика в `long`/`ulong`, без int-переполнения (см. также m1 аудита: `(n+7)/8`);
- случай `streams == 1 && hasFolderCrc` (seed из UnpackInfo, в SubStreamsInfo не кодируется)
  сохранить — для него payload может быть пустым;
- не менять публичную сигнатуру и формат разбора.

## 4. Обязательный тест (RED → GREEN)

Новый файл, например `SevenZipSubStreamsInfoReaderCrcAdmissionTests.cs`:

1. **Враждебный:** `SubStreamsInfo(NumUnpackStream = int.MaxValue, kCRC, kEnd)` без данных CRC →
   отказ, **дельта аллокаций < 1 МиБ** (`GC.GetAllocatedBytesForCurrentThread` до/после, по образцу
   существующего Size-теста RES-001).
2. **Враждебный через потоковый маршрут** (если достижимо без правок других файлов): тот же вход
   через `ReadEncodedHeader`/листинг → отказ до большой аллокации. Если недостижимо в рамках
   allowlist — зафиксировать как непроверенное, не расширять scope.
3. **Позитивный:** легитимный архив с kCRC (все определённые / частично определённые /
   `streams == 1` с folder-CRC) по-прежнему читается, значения CRC корректны.

Тест должен падать до правки на враждебном случае. Приложить вывод до/после.

## 5. Проверка (приложить фактический вывод)

```text
git switch -c fix/audit15-b2-substream-crc
dotnet build src/Lzma.Core -c Release
dotnet test tests/Lzma.Core.Tests/Lzma.Core.Tests.csproj -c Release
git status --short
git diff --stat
git diff --check
```

Приёмка: build 0 ошибок; полный набор зелёный (числа приложить); RED→GREEN; diff только в allowlist.

## 6. Формат отчёта

1. Ветка, HEAD, `git status` до/после.
2. Фактический дифф; какой результат-код отказа выбран и почему.
3. Тест: конструкция входа, вывод RED и GREEN, дельта аллокаций.
4. Вывод команд §5.
5. Самопроверка: валидные kCRC-архивы не затронуты, seed из UnpackInfo сохранён, API не изменён.
6. Что НЕ проверялось.

## 7. Стоп / эскалация

- Нужен второй production-файл → только с обоснованием; третий → `BLOCKED`.
- Тест не падает до правки → перепроверить вход; не подгонять, вернуть `BLOCKED` с фактами.
- Красные тесты не по своей правке → `BLOCKED`.
