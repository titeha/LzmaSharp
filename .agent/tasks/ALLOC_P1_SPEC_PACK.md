# SPEC-PACK ALLOC-P1 — диагностика churn аллокаций потокового извлечения 7z

> Выдан тимлидом исполнителю **Ornith-1.5-35B-A3B** (локальная модель, назначена владельцем
> 2026-12-29; квантование Q6_K_L 28.7 GiB или Q8_0 35.2 GiB — выбирает владелец).
> Файл **самодостаточен**: его можно передать в отдельной сессии/окне без другого контекста.
> Канонический план задачи — `.agent/plans/7z-extract-alloc-churn.md` (шаг **P1**).
> Исполнитель **НЕ коммитит и НЕ пушит**; приёмку фактами делает тимлид.
> Отчёт исполнителя — `.agent/reports/EXTRACT_ALLOC_DIAGNOSIS.md`.
>
> **Не путать с `.agent/tasks/P1_SPEC_PACK.md`** — тот пакет про миграцию xUnit v2 → v3,
> другая задача. Здесь префикс `ALLOC-` относится к задаче `7z-extract-alloc-churn`.

## 1. Роль и рамки

- Роль: исполнитель **read-only диагностики**. Никаких правок production-кода, тестов, конфигов.
- Один шаг = одна причина = один вопрос: «откуда 516.61 МиБ аллокаций и что с этим делать».
- Отклонение от allowlist или невозможность ответить фактами ⇒ остановиться и вернуть `BLOCKED`
  с причиной и собранными фактами. Не предлагать правку наугад.
- Коммиты, push, смена ветки, удаление файлов, установка пакетов — **запрещены**.
- Длительные замеры (серии бенчмарков) без явного разрешения — **запрещены**; воспроизведение
  фикстуры с 1 повтором разрешено (см. §6).

## 2. Состояние репозитория (проверено тимлидом 2026-12-29)

```text
Путь:      W:\Projects\Windows\LzmaSharp
Ветка:     main
HEAD:      1f3ff23 (док: чистка устаревших ссылок на модели)
Worktree:  чист
Проект:    LzmaSharp — 100% managed (без unsafe и P/Invoke) библиотека 7z/LZMA/ZIP для .NET
Сборка:    dotnet build bench/Lzma.Core.Benchmarks -c Release → 0 ошибок / 0 предупреждений
Тесты:     полный набор в этой сессии НЕ прогонялся; для read-only шага P1 не требуется
Окружение: i9-13900F (32 логических), Windows 11 28000.3782, .NET SDK 10.0.112, runtime 10.0.16,
           том W: = NVMe SSD (MSI M480 PRO), свободно ~86 ГБ
```

## 3. Измеренный факт (откуда задача)

Отчёт: `.agent/reports/BENCH_E2E_GUARD_COST_20261229.md`, сырые CSV `bench/results/e2e-ab/`.

```text
Маршрут:   SevenZipArchiveDecoder.ExtractToDirectoryFromStream(FileStream,
           SevenZipDecodeOptions.Default, dest, overwrite: true)
Фикстура:  128 файлов × 512 КиБ, сырьё 67 108 864 байт; 7z = 12 827 095 байт
           (LZMA2, словарь 4 МиБ, потоковый writer); имена dir0..dir3/fileNNNNN.bin
Результат: total allocated (GC.GetTotalAllocatedBytes, precise) = 516.61 МиБ
           пик WorkingSet ≈ 48 МиБ; медиана времени ≈ 783–810 мс
Важно:     значение ОДИНАКОВО у core/1.3.0 (cbdd4f3) и HEAD → это НЕ регресс security-работ
Сравнение: ZIP-маршрут на тех же данных — 33.70 МиБ аллокаций, ≈419–431 мс
```

Пик 48 МиБ при 516 МиБ суммарных аллокаций означает **churn (GC-давление), а не footprint**.
Выигрыш по времени НЕ гарантирован: в `bench/BASELINE.md` есть прецедент BZip2 (аллокации
160→26 МБ, время не изменилось) и отклонённый шаг без измеренной пользы.

## 4. Гипотеза H1 (НЕ факт — её надо подтвердить или опровергнуть)

Потоковый writer создаёт **по folder'у на файл**, а декодер на каждый folder пересоздаёт
`LzmaDecoder` → новый словарь 4 МиБ. Тогда 128 × 4 МиБ = **512 МиБ**, что близко к измеренным
516.61 МиБ (остаток ~4.6 МиБ — прочее).

Проверенная цепочка аллокаций (пути и символы актуальны на HEAD):

```text
src/Lzma.Core/Lzma2/Decoder/Lzma2IncrementalDecoder.cs
    _lzma ??= new Lzma1.LzmaDecoder(new Lzma1.LzmaProperties(3, 0, 2), _dictionarySize);
    _lzma   = new Lzma1.LzmaDecoder(props, _dictionarySize);   // пересоздание при сбросе состояния/props
src/Lzma.Core/Lzma1/Decoder/LzmaDecoder.cs
    _dictionary = new LzmaDictionary(dictionarySize);
src/Lzma.Core/Lzma1/LzmaDictionary.cs
    _buffer = new byte[size];
```

Альтернативы, которые обязаны быть исключены (или подтверждены): выходные буферы на файл,
`SubstreamRoutingWriter`, `SevenZipFolderDecoder.DecodeFolderStreamToStream`, LOH-фрагментация.

Существующая конвенция пула в проекте (для предложения механизма, не для правки на этом шаге):
`ArrayPool<byte>.Shared.Rent/Return` в `src/Lzma.Core/Lzma2/Decoder/Lzma2Decoder.cs`.

## 5. Проверенный публичный путь к структуре архива (без правок production)

```text
new SevenZipArchiveReader()
    .Read(ReadOnlySpan<byte> input, SevenZipDecodeOptions options, out int bytesConsumed)
    .Header                                  // SevenZipHeader?
    .StreamsInfo                             // SevenZipStreamsInfo
    .UnpackInfo                              // SevenZipUnpackInfo
    .Folders                                 // SevenZipFolder[]
    .FolderUnpackSizes                       // ulong[][]
```

Properties coder'а — в `SevenZipFolder` / `SevenZipCoderInfo`; размер словаря LZMA2 получается
из properties через `Lzma2Properties` (`TryParse`, `TryGetDictionarySizeInt32`).
Файлы модели: `src/Lzma.Core/SevenZip/Model/`. Инспектор `SevenZipArchiveInspector.TryDescribeMethods`
возвращает **текстовое** описание методов, а не число folder'ов — для подсчёта использовать цепочку выше.

## 6. Воспроизведение фикстуры (разрешено, 1 повтор)

Фикстура удалена после замеров; создаётся заново детерминированно:

```text
dotnet build bench/Lzma.Core.Benchmarks -c Release
dotnet run -c Release --project bench/Lzma.Core.Benchmarks --no-build -- extract-e2e bench/results/e2e-diag diag 1 64 128
```

Сценарий: `bench/Lzma.Core.Benchmarks/ExtractE2EReport.cs` (константа `Lzma2DictionarySize = 1 << 22`),
режим подключён в `Program.cs`. Ожидаемый размер 7z-фикстуры — **12 827 095 байт**; если отличается,
зафиксировать расхождение и не подгонять числа.

## 7. Задача (что именно сделать)

1. Посчитать **число folder'ов** и **размер словаря каждого** на фикстуре.
2. Перечислить **все сайты аллокаций** на пути извлечения (путь + символ), включая выходные буферы,
   `SubstreamRoutingWriter`, `DecodeFolderStreamToStream`.
3. Сверить арифметику с **516.61 МиБ**; остаток объяснить (или честно записать необъяснённым).
4. Исключить альтернативы из §4 фактами, а не рассуждением.
5. Вывод по H1: подтверждена / опровергнута / частично.
6. Предложить **числовой target** для шага P4 в форме «total allocated ≤ X МиБ на этой фикстуре»
   и назвать механизм из двух кандидатов: переиспользование словаря через существующий `Reset`
   либо `ArrayPool<byte>.Shared`. Обосновать выбор фактами кода.

## 8. Allowlist

```text
ЧИТАТЬ:    src/Lzma.Core/**, bench/**, tests/**,
           .agent/reports/BENCH_E2E_GUARD_COST_20261229.md,
           .agent/plans/7z-extract-alloc-churn.md, bench/BASELINE.md
ПИСАТЬ:    .agent/reports/EXTRACT_ALLOC_DIAGNOSIS.md   (единственный отслеживаемый файл)
           bench/results/e2e-diag/**                   (gitignored, воспроизведение фикстуры)
ЗАПРЕЩЕНО: src/**, tests/**, bench/Lzma.Core.Benchmarks/** (правки), конфиги, .gitignore,
           коммиты, push, смена ветки, удаление файлов, установка пакетов
```

Выход за allowlist ⇒ `BLOCKED` с объяснением, без молчаливого расширения.

## 9. Формат отчёта `.agent/reports/EXTRACT_ALLOC_DIAGNOSIS.md`

1. Состояние репозитория на момент работы (ветка, HEAD, чистота дерева).
2. Число folder'ов и словари (таблица или сводка), как получено (какой API/код).
3. Сайты аллокаций: путь + символ + оценка вклада в байтах.
4. Арифметика сверки с 516.61 МиБ, необъяснённый остаток.
5. Исключённые альтернативы и чем именно исключены.
6. Вывод по H1.
7. Предложенный target (число) и механизм, обоснование.
8. Что НЕ проверялось и какие остались неизвестные.
9. Команды, которые фактически запускались, и их результат.

## 10. Приёмка (проверяет тимлид)

- Арифметика сходится с измеренным значением либо расхождение объяснено.
- Каждый сайт аллокаций процитирован путём и символом, существование проверено по коду.
- Воспроизведение фикстуры даёт ожидаемый размер архива.
- В отчёте нет утверждений без доказательства; неизвестное помечено как неизвестное.
- `git status --short` показывает только `.agent/reports/EXTRACT_ALLOC_DIAGNOSIS.md`
  (плюс gitignored `bench/results/`).

## 11. Стоп / эскалация

- Источник аллокаций не найден или это не словарь ⇒ `BLOCKED` с фактами; план пересматривает тимлид.
- Требуется правка production-кода или третий файл ⇒ `BLOCKED` (это шаг P3, не P1).
- Число folder'ов публичным API не получить ⇒ зафиксировать как находку и предложить диагностику
  на стороне bench; **не** менять production ради диагностики.
- Машина нагружена (фоновая LLM и т.п.) ⇒ не замерять, вернуть `BLOCKED`.

## 12. Что дальше (не часть этого пакета)

P2 — гейт go/no-go по измеренным GC/времени; P3 — минимальная правка в ветке
`perf/7z-extract-alloc-churn` (≤2 production-файла + 1 тест) с обязательным отдельным ревью;
P4 — чередующийся замер до/после; P5 — merge только при выполнении всех критериев плана.
Подробности и критерии — в `.agent/plans/7z-extract-alloc-churn.md`.
