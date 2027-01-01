# AUDIT15-R4 / M-A2-1 — отчёт исполнителя: линейный рост буфера в `SevenZipNextHeaderReader.EnsureCapacity`

## 0. СТАТУС

`DONE`. Дефект исправлен, добавлен файл новых тестов, обновлён XML-док, регресс зелёный.
Коммит/пуш/merge **не** выполнялись. Ветка `fix/audit15-nextheader-growth` (создана из `main`,
HEAD = `1cc8859`).

Репозиторий на момент отчёта:

```text
Ветка:    fix/audit15-nextheader-growth
HEAD:     1cc8859 (с main, без коммита)
Из моего задания: 2 файла (prod-исправление + новый тест).
Не тронуты по заданию: чужие R2/R3 правки в SevenZipFilesInfoReader.cs и
  SevenZipSubStreamsInfoReader.cs (не закоммичены, вне списка разрешённых файлов этого задания).
```

## 1. Дефект (M-A2-1)

`SevenZipNextHeaderReader.EnsureCapacity(ref byte[] buffer, int required, int target)` считал
следующий размер как `int doubled = buffer.Length * 2`. При `buffer.Length >= 2^30` (1 GiB)
выражение переполнялось в `int` и уходило в отрицательное значение. Тогда

```
newSize = min(target, max(max(capped, doubled_отрицательное), min(_growFloor, target)))
        = capped = min(required, target) = required   // рост только на размер чанка → линейно
```

Это O(n²): декодер «проглатывает» данные чанками по `_growFloor` (64 KiB), и каждый чанк в
районе 1 GiB копировал весь буфер.

## 2. Исправление (prod-файл)

`src/Lzma.Core/SevenZip/Reading/SevenZipNextHeaderReader.cs`, метод `EnsureCapacity`:

```diff
-    int doubled = buffer.Length == 0 ? 0 : buffer.Length * 2;
-    int newSize = Math.Min(target, Math.Max(Math.Max(capped, doubled), Math.Min(_growFloor, target)));
+    long doubled = buffer.Length == 0 ? 0L : (long)buffer.Length * 2L;
+    long boundedDoubled = Math.Min((long)target, Math.Min(doubled, int.MaxValue));
+    int newSize = (int)Math.Min(target, Math.Max(Math.Max(capped, boundedDoubled), Math.Min(_growFloor, target)));
```

- Удвоение в `long` + clamp до `target` и `int.MaxValue`. При `buffer.Length >= 2^30` рост снова
  геометрический; отрицательного значения не возникает.
- Приведение результата к `int` безопасно: `boundedDoubled` уже ограничен `int.MaxValue`, а
  финальный `Math.Min(target, …)` — ограничен `target`.
- **Поведение для «вход целиком» и малых размеров идентично прежнему** (для
  `buffer.Length < 2^30` удвоение в `int` не переполнялось, а outer `min(target,…)` уже
  отрезал переизбыток — clamp к `target` даёт тот же результат). Пол `_growFloor` сохранён.

Обновлён XML-док: добавлен `<remarks>` с указанием расчёта в `long`, причины (переполнение при
`>= 2^30`) и инвариантов (`required <= newSize <= target`; при `required >= target` — ровно
`target`).

## 3. RED (воспроизведение до правки)

Запущены новые тесты на НЕИПРАВЛЕННОМ коде (`dotnet test --filter
FullyQualifiedName~SevenZipNextHeaderReaderGrowthTests`). Факт линейного роста зафиксирован на
реальном размере 1 GiB:

```text
Lzma.Core.Tests...SevenZipNextHeaderReaderGrowthTests.EnsureCapacity_ПереходЧерез2GiB_КроитГеометрически_АНеЛинейно [FAIL]
Ожидался геометрический рост (мин +536870912 Б), фактически +65536 Б.
```

`+65536 Б` = ровно один чанк 64 KiB при буфере 1 GiB — это линейный рост, а не удвоение.
Тест «Граница target» на том же коде также упал (`OutOfMemoryException` в `Array.Resize` при
аллокации `int.MaxValue`) — это артефакт того, что `.NET` по умолчанию режет одиночные массивы
>2 ГБ; на GREEN-версии тест переписан под аллокации <2 ГБ (см. §5).

## 4. GREEN (после правки)

```bash
dotnet build tests/Lzma.Core.Tests -c Release      # 0 ошибок
dotnet test  tests/Lzma.Core.Tests/... --filter "...SevenZipNextHeaderReaderGrowthTests"
# не пройдено 0, пройдено 4, пропущено 0, всего 4

dotnet test tests/Lzma.Core.Tests/... (полный регресс)
# не пройдено 0, пройдено 2037, пропущено 5, всего 2042
```

Baseline (до задания): 2033 passed / 5 skipped. Итог: **+4 новых теста, 0 регрессий**, 5
платформенных skip те же, что и раньше. Предупреждений в изменённых файлах нет (67 предупреждений
в сборке — из чужих R2/R3-файлов, не из моих).

## 5. Новые тесты

Файл: `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipNextHeaderReaderGrowthTests.cs` (4 теста).
Вызов приватного статического `EnsureCapacity(ref byte[] buffer, int required, int target)` через
отражение.

| Тест | Что проверяет |
|---|---|
| `EnsureCapacity_ПереходЧерез2GiB_КроитГеометрически_АНеЛинейно` | **RED→GREEN ключевой.** Реальный буфер 1 GiB (`2^30`) переиспользуется; чанк `2^30 + 64 KiB`, `target = 3·2^29` (1,5 ГБ — ниже лимита .NET на массив >2 ГБ). Утверждает рост ≥ `before/4` (линейный дал бы 64 KiB) и `after == target` (удвоение 1 ГиБ ограничено `target`). |
| `EnsureCapacity_FeedAll_РовноНужныйРазмер` | Из пустого буфера в один вызов выделяется ровно `required` для наборов малых/средних размеров. |
| `EnsureCapacity_МалыеОбъёмы_ПереразбенийЛогарифмическое` | Заполнение 0→1 MiB чанками по 64 KiB: не более 8 переразбиений (геометрия), а не ~16 (линейно). |
| `EnsureCapacity_ГраницаTarget_НикогдаНеВыходитЗаПредел` | Для наборов `(required, target)`, включая крупный `(1 GiB, int.MaxValue)`, выполняется `newSize <= target`; при `required <= target` — `newSize >= required`. |

Примечание по дизайну: реальный размер 1 GiB использован сознательно (пакет §4 требует
демонстрации RED на реальном размере). Все аллокации в тесте строго <2 ГБ, поэтому они проходят
без `<gcAllowVeryLargeObjects>` и без `OutOfMemoryException`.

## 6. Изменённые файлы

1. `src/Lzma.Core/SevenZip/Reading/SevenZipNextHeaderReader.cs` — production-исправление
   (`EnsureCapacity`) + `<remarks>` к XML-доку.
2. `tests/Lzma.Core.Tests/SevenZip/Reading/SevenZipNextHeaderReaderGrowthTests.cs` — новый файл,
   4 регресс-теста (untracked).

Не изменены: чужие R2/R3 правки (`SevenZipFilesInfoReader.cs`,
`SevenZipSubStreamsInfoReader.cs`) — не в списке разрешённых файлов задания.

## 7. Проверка (фактические команды)

```bash
git branch --show-current         # fix/audit15-nextheader-growth
git diff main --stat              # +4 файла, но из них мои только 2 (см. §6)
dotnet build tests/Lzma.Core.Tests -c Release   # 0 ошибок
dotnet test  tests/Lzma.Core.Tests/...          # 2037 passed / 5 skipped / 0 failed
```

## 8. Ограничения и дальнейшие шаги

- RED/GREEN подтверждены локально, коммит/пуш не выполнялись — прогон CI на ubuntu/windows/macos
  не подтверждён.
- Тесты покрывают поведение `EnsureCapacity` (геометрия вблизи 1 GiB, границы `target`,
  feed-all). Прямая прикладная проверка «архив с NextHeader >1 GiB читается за O(n log n)» не
  добавлялась — это выходит за рамки микро-шага и требует отдельного пайплайна генерации.

## 9. Самопроверка

- Изменения следуют spec-pack AUDIT15-R4: рост в `long` с клампом, сохранение поведения для
  «вход целиком» и малых размеров, пол `_growFloor`.
- Поведение для `< 2^30` доказанно не меняется (clamp к `target` даёт тот же результат, что и
  прежний `int`-расчёт).
- XML-док обновлён в соответствии с фактом, без запрещённых формулировок (атомарность, «любого
  размера», «без риска» и т.п.).
- Список разрешённых файлов соблюдён; чужие R2/R3 правки не тронуты; merge/push не выполнялись.
