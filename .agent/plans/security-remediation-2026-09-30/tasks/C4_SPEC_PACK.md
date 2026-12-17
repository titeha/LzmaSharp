# C4 — автономный контракт микрошага (RES-002, предел in-memory распаковки folder'а)

> **⛔ СТОП-ТОЧКА 2 СНЯТА: числа политики утверждены владельцем 2026-10-27** (вариант C:
> FLOOR = 256 МиБ, K = 1024, CAP = 1 ГиБ, код отказа `NotSupported`; для C5 тот же 1 ГиБ на
> аллокацию кодека). Обоснование и отклонённые варианты — `.agent/reports/C4C5_POLICY_PROPOSAL.md`.
> **Исполнитель:** `ornith-1.5-35b-a3b` (локальная модель владельца, статус VERIFIED).
> **Ревью production-диффа:** кросс-семейное, `qwen3-coder-next` в отдельном окне, read-only
> по пакету тимлида; исполнитель сам себя не ревьюет. Приёмка фактами — тимлид.
>
> Самодостаточный контракт для исполнителя в отдельной сессии/окне. Общие правила (роль, запреты,
> формат отчёта, критерии приёмки) — как в `tasks/C3A_SPEC_PACK.md` §§1, 7–10 и
> `tasks/C3D_SPEC_PACK.md` §§6, 9–11 (включая правило «сломался существующий тест → откат и
> `BLOCKED`, тест не менять» и ловушку верификации с `--no-build`).
> Исполнитель НЕ коммитит и НЕ пушит; отчёт — `.agent/reports/C4_EXECUTOR_REPORT.md`.

## 1. Состояние репозитория

```text
Путь:     W:\Projects\Windows\LzmaSharp   (в bash-терминах /w/Projects/Windows/LzmaSharp)
Ветка:    fix/sec004-resource-budgets     (уже активна, переключаться НЕ нужно)
HEAD:     c872152
Worktree: чист до начала работы
Baseline: dotnet build -c Release -t:Rebuild → 0 ошибок / 67 предупреждений
          Lzma.Core.Tests → 1804 passed / 5 skipped / 1809
          Lzma.Ui.Tests   → 239 passed / 0 skipped
```

## 2. Allowlist (три файла: два production + один тестовый)

```text
src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs        (НОВЫЙ файл, internal)
src/Lzma.Core/SevenZip/Decoding/SevenZipFolderDecoder.cs
tests/Lzma.Core.Tests/SevenZip/Decoding/SevenZipFolderDecoder.Tests.cs
```

Третий production-файл не нужен: пять аллокаций `new byte[expectedUnpackSize]`
(`:740`, `:762`, `:796`, `:1048`) и `new byte[expectedSize]` (`:1628`) лежат в приватных
помощниках, которые вызываются только из двух точек входа, перечисленных в §3.

## 3. Design (сделан тимлидом, изменению не подлежит)

Факт, проверенный чтением кода на `c872152`: **все** in-memory аллокации folder'а достижимы
только через две публичные точки входа, и в обеих доступны и заявленные размеры распаковки,
 и длина packed-данных:

```text
SevenZipFolderDecoder.cs:373  DecodeFolderToArray(streamsInfo, packedStreams, folderIndex, options, …)
   :403-404  folderUnpackSizes = unpackInfo.FolderUnpackSizes[folderIndex] (уже проверен на null/пусто)
   → далее линейный конвейер: :582 TryDecodeLzmaCoder (:1048), :592 TryDecodePpmdCoder (:740),
     :595 TryDecodeDeflateCoder (:762), :598 TryDecodeDeflate64Coder (:796)
   → либо ветвь BCJ2: :419 TryDecodeBcj2InputStreamsToArrays
SevenZipFolderDecoder.cs:1344 TryDecodeBcj2InputStreamsToArrays(streamsInfo, packedStreams, folderIndex, out inputs)
   :1367-1368  та же проверка folderUnpackSizes   → :1628 new byte[expectedSize]
```

Остальные публичные маршруты покрыты транзитивно: `DecodeFolderToStream` (`:68`) вызывает
`DecodeFolderToArray` (`:100`); `DecodeFolderStreamToStream` (`:172`) для одиночного LZMA2 идёт
настоящим потоковым путём (материализации folder'а нет), а для остальных кодеков — через
`DecodeNonLzma2FolderFromStream` (`:220`) → `DecodeFolderToArray` (`:294`).

**Отклонение от `ACCEPTANCE_C.md` §C4 (зафиксировать в отчёте):** приёмка требует проверку
«во всех точках `:740`, `:762`, `:796`, `:1048`, `:1628`». Фактически достаточно двух
доминирующих проверок в точках входа: каждая из пяти аллокаций не больше заявленного размера
соответствующего потока folder'а, а сумма заявленных размеров проверяется до входа в конвейер.
Проверки в самих помощниках потребовали бы менять сигнатуры пяти приватных методов ради того же
результата. Вторая часть утверждения приёмки («streaming-маршрут этой константой не ограничивается»)
верна только для одиночного LZMA2: для PPMd/LZMA1/Deflate/Deflate64/BCJ2 потоковый маршрут идёт
через `DecodeFolderToArray`, значит предел на него действует — это сознательное решение
(см. §1 предложения по политике).

## 4. Политика (числа утверждены владельцем 2026-10-27, вариант C)

Новый файл `src/Lzma.Core/SevenZip/Decoding/SevenZipMemoryPolicy.cs`:

```csharp
namespace Lzma.Core.SevenZip;

/// <summary>
/// Политика памяти для in-memory маршрута декодирования folder'а 7z (RES-002).
/// Предел выводится из длины packed-данных: заявленный распакованный объём не может превышать
/// max(Floor, packedLength * Amplification), но и не больше Cap. Floor нужен потому, что
/// легитимные архивы бывают исключительно сжимаемыми (в fixture проекта: 70 МиБ из ~450 байт,
/// то есть усиление ~240 000×), а Cap ограничивает пик памяти на операцию.
/// Значения по умолчанию; поднимаются публичными опциями (шаг C10).
/// </summary>
internal static class SevenZipMemoryPolicy
{
  /// <summary>Нижняя планка предела: 256 МиБ (прецедент SolidWaveMemoryBudget в writer'е).</summary>
  internal const long FloorBytes = 256L << 20;

  /// <summary>Верхняя планка предела: 1 ГиБ на распакованный объём folder'а.</summary>
  internal const long CapBytes = 1L << 30;

  /// <summary>Допустимое усиление относительно длины packed-данных.</summary>
  internal const long Amplification = 1024L;

  /// <summary>Предел in-memory распаковки для packed-данных указанной длины (в байтах).</summary>
  internal static long GetMaxUnpackBytes(long packedLength)
  {
    if (packedLength < 0)
      packedLength = 0;

    // Насыщение вместо переполнения: при packedLength >= Cap/Amplification предел равен Cap.
    long byAmplification = packedLength >= CapBytes / Amplification
      ? CapBytes
      : packedLength * Amplification;

    long limit = byAmplification > FloorBytes ? byAmplification : FloorBytes;
    return limit > CapBytes ? CapBytes : limit;
  }
}
```

Правка 1 — `DecodeFolderToArray`, сразу после `:404` (то есть после проверки
`folderUnpackSizes is null || folderUnpackSizes.Length == 0` и до ветвления на BCJ2):

```csharp
    // RES-002: заявленный распакованный объём folder'а проверяется до любой аллокации
    // new byte[expectedUnpackSize] в кодеках. Сумма считается с насыщением: элементы — ulong
    // из недоверенного заголовка и могут превышать long.MaxValue.
    long declaredUnpackTotal = 0;
    for (int i = 0; i < folderUnpackSizes.Length; i++)
    {
      ulong size = folderUnpackSizes[i];
      declaredUnpackTotal = size >= (ulong)(long.MaxValue - declaredUnpackTotal)
        ? long.MaxValue
        : declaredUnpackTotal + (long)size;
    }

    if (declaredUnpackTotal > SevenZipMemoryPolicy.GetMaxUnpackBytes(packedStreams.Length))
      return SevenZipFolderDecodeResult.NotSupported;
```

Правка 2 — `TryDecodeBcj2InputStreamsToArrays`, сразу после `:1368` (та же проверка
`folderUnpackSizes`), тот же блок дословно (метод публичный и может быть вызван напрямую,
поэтому доминирующая проверка первой точки входа его не покрывает).

Код отказа — `NotSupported` (есть в `SevenZipFolderDecodeResult`, `:13`–`:18`): данные формата
корректны, превышена политика среды выполнения. Не `InvalidData`.

## 5. Тесты (добавить в `SevenZipFolderDecoder.Tests.cs`)

Сначала прочитать существующие тесты этого файла и
`SevenZipFolderDecoderBcj2BindPairsValidation.Tests.cs`: в них уже есть образец построения
синтетических `SevenZipStreamsInfo` / `SevenZipUnpackInfo` и вызова `DecodeFolderToArray`.
Использовать тот же приём, новых fixture-файлов не создавать, существующие тесты не менять.

Обязательные тесты (минимум четыре):

1. **RED, главный.** folder с одним кодером, заявленный unpack-размер **300 МиБ**
   (`300L << 20`, то есть выше пола 256 МиБ и ниже `int.MaxValue`), packed-данные — несколько
   байт. Ожидание: `NotSupported` **и** дельта `GC.GetAllocatedBytesForCurrentThread()`
   `< 1_048_576` байт. До правки этот тест обязан падать: код выделяет `new byte[300 МиБ]`
   (или падает иначе — привести фактический исход; если аллокации нет, увеличить заявленный
   размер до 1 ГиБ и записать это в отчёт).
2. **Граница: ровно на пределе.** packed-данные такой длины, что
   `GetMaxUnpackBytes(packedLength)` ровно равен заявленному размеру → предел НЕ срабатывает
   (результат определяется данными; утверждение — не `NotSupported` по причине предела).
3. **Граница: на один байт больше.** заявленный размер = предел + 1 → `NotSupported`.
4. **Пол (FLOOR).** packed-данные 1 байт, заявленный размер 256 МиБ ровно → предел не срабатывает
   (`GetMaxUnpackBytes(1) == FloorBytes`); 256 МиБ + 1 → `NotSupported`.
5. **Unit-тесты самой политики** (чистая функция, без ФС и потоков): `GetMaxUnpackBytes(0) == Floor`;
   `GetMaxUnpackBytes(Cap / Amplification) == Cap`; насыщение при `long.MaxValue` (без переполнения,
   результат `Cap`); отрицательный аргумент трактуется как 0; монотонность на нескольких точках.

Запрещено: выделять гигабайты в тестах (300 МиБ — предел допустимого в RED-тесте №1, и только
до внесения правки; после правки аллокации быть не должно), wall-clock-утверждения, новые
fixture-файлы, изменение существующих тестов.

## 6. Порядок работы (каждый пункт — факт для отчёта)

1. Прочитать `SevenZipFolderDecoder.cs`: `:13`–`:18` (enum), `:373`–`:470` (`DecodeFolderToArray`),
   `:1344`–`:1380` (`TryDecodeBcj2InputStreamsToArrays`), `:68`–`:110`, `:172`–`:300` (маршруты).
2. Baseline: `dotnet build tests/Lzma.Core.Tests -c Release` (именно тестовый проект — см. ловушку
   `--no-build` в C3D §7), затем прогнать `SevenZipFolderDecoder*` и записать число.
3. Написать тесты §5 (кроме №1 можно все сразу) и RED-тест №1; снять RED **до** правки, привести
   фактический исход (дельта аллокаций или исключение).
4. Создать `SevenZipMemoryPolicy.cs` (§4) → unit-тесты политики GREEN.
5. Внести правку 1 → RED-тест №1 GREEN; прогнать `SevenZipFolderDecoder*` — новых падений нет.
6. Внести правку 2 → прогнать `SevenZipFolderDecoder*` и `SevenZipArchiveDecoder*`.
7. Точечная регрессия (interop и реальные архивы обязательны — они доказывают отсутствие ложных
   отказов): `dotnet test tests/Lzma.Core.Tests -c Release --no-build --filter "FullyQualifiedName~SevenZipFolderDecoder|FullyQualifiedName~SevenZipArchiveDecoder|FullyQualifiedName~SevenZipReal7z|FullyQualifiedName~Interop"`
8. Полный прогон: `dotnet test tests/Lzma.Core.Tests -c Release` → все зелёные, skipped = 5,
   число passed = 1804 + количество новых тестов (привести точное число из факта).
9. `dotnet test tests/Lzma.Ui.Tests -c Release --no-build` → 239 / 0 / 0.
10. `dotnet build -c Release -t:Rebuild` → 0 ошибок, предупреждений не больше 67.
11. `git status --short`, `git diff --numstat` → ровно три файла allowlist.
12. Отчёт `.agent/reports/C4_EXECUTOR_REPORT.md` (статус первым, инкрементально).
    НЕ коммитить, НЕ пушить.

## 7. Критерии приёмки тимлида

- `SevenZipMemoryPolicy` — internal, без ФС и потоков, в публичном API не виден
  (`grep -rn "SevenZipMemoryPolicy" src/Lzma.Core` → только Decoding и новые вызовы).
- RED-тест №1 показан фактическим исходом до правки (дельта аллокаций или исключение), а не
  «тест не написал»; значения выше `int.MaxValue` как RED не принимаются (они отклонялись и до фикса).
- Обе доминирующие проверки внесены (`DecodeFolderToArray` и `TryDecodeBcj2InputStreamsToArrays`);
  сигнатуры пяти приватных помощников не менялись.
- Все fixture `TestData/Real/*` и interop с настоящим 7-Zip зелёные — это доказательство отсутствия
  ложных отказов (наибольший легитимный распакованный файл в fixture — 70 МиБ, пол 256 МиБ его покрывает).
- Полный прогон зелёный, skipped = 5; `-t:Rebuild` 0 ошибок / ≤ 67 предупреждений.
- Отклонение от `ACCEPTANCE_C.md` §C4 (две доминирующие проверки вместо пяти поточечных;
  действие предела на не-LZMA2 потоковый маршрут) перенесено в отчёт дословно по смыслу §3.
- Числа политики в отчёте и в коде совпадают с утверждёнными: FLOOR 256 МиБ, K 1024, CAP 1 ГиБ.
