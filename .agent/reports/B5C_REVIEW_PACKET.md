# Review packet — шаг B5c (обёртка HasFileOnPath/HasFileOnDirectoryPath, SEC-001)

Дата: 2026-10-18. Тимлид: qwen3.8-max (он же исполнитель — мелкий шаг по режиму экономии).
Режим ревью: READ-ONLY (без сборки/тестов/создания файлов/shell-редиректов).

## 1. Требования к шагу

- Снять ограничение, созданное B3b-2b и задокументированное в `docs/SDL.md`: проверки конфликтов
  `HasFileOnPath`/`HasFileOnDirectoryPath` не были переведены на расширенную форму путей,
  поэтому на Windows без long-path opt-in хоста конфликт промежуточного сегмента на длинном
  пути давал отказ на уровне ОС (`IOException` → `InternalError` в 7z; `IOError` — только в ZIP) вместо отличимого
  `InvalidData` (откат корректен, данные не теряются).
- Контракт: поддержка длинных путей НЕ зависит от opt-in хоста (реестр `LongPathsEnabled`
  и манифест потребителя) — `B1_AMENDMENT_DECISIONS.md` §3.2; механизм —
  `StagedExtractionJournal.ToFileSystemPath` (префикс `\\?\`/`\\?\UNC\` при длине от 259).
- Allowlist: `src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs`
  (общий helper; call sites: 7z `SevenZipArchiveDecoder.cs:920/:1005/:1016/:1107/:1118`,
  ZIP `ZipExtractor.cs:84/:181/:193` — не менялись) + один тестовый файл
  `tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs` (секция (c)).
- ЗАПРЕЩЕНО: менять call sites, журнал, ZIP/7z-маршруты, UI, docs, публичный API.

## 2. Факты верификации (тимлид, 2026-10-18; не доверять — перепроверять по коду)

- Ветка `fix/sec002-multivolume-transaction`, базовый HEAD `2ffa05d`, изменения НЕ закоммичены.
- `git diff --numstat`: 8/3 `SevenZipArchiveDecoder.SafeExtraction.cs` + 51/1 тестовый файл.
- Прогон тимлида после фикса: Build — 0 ошибок, 0 предупреждений из изменённых файлов
  (baseline 67); `Lzma.Core.Tests` 1752/0/0; `Lzma.Ui.Tests` 226/0/0; точечно
  Preflight + Transactional + ZipExtractPathLength — 33 passed.
- **ЧЕСТНО ПРО RED**: новый тест `ExtractToDirectory_КонфликтСегментаНаДлинномПути_ВозвращаетInvalidData`
  ЗЕЛЁНЫЙ и ДО фикса на хосте разработки: `LongPathsEnabled=1` маскирует дефект —
  `File.Exists` на сыром пути ~281 символ работает, конфликт обнаруживается и без обёртки.
  Наблюдаемого RED на этом хосте нет; воспроизведение дефекта требует хоста без opt-in
  (прецедент B3b-2b: «поведение на хосте с LongPathsEnabled=0 подтверждено кодом и ревью,
  но не измерено»). Корректность причины прохождения подтверждена рассуждением: в этом
  сценарии `InvalidData` может возникнуть только из проверки конфликта
  (`SevenZipArchiveDecoder.cs:1016`, `includeSelf: false`, обход от каталога члена вверх).
  Тест остаётся валидной регрессией: он зелёный на любом хосте после фикса и стал бы красным
  при реверте обёртки на хосте без opt-in.

## 3. Дифф (production)

diff --git a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
index 4c90c46..666b48c 100644
--- a/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
+++ b/src/Lzma.Core/SevenZip/Decoding/SevenZipArchiveDecoder.SafeExtraction.cs
@@ -220,6 +220,9 @@ public static partial class SevenZipArchiveDecoder
   /// которые уже существуют как файл.
   /// Для каталогов includeSelf=true, чтобы поймать случай
   /// "в архиве каталог, а на диске по тому же пути уже файл".
+  /// FS-вызовы переводятся на расширенную форму
+  /// (<see cref="StagedExtractionJournal.ToFileSystemPath"/>), поэтому конфликт распознаётся
+  /// и на путях длиннее MAX_PATH независимо от long-path opt-in хоста (B5c).
   /// </summary>
   internal static bool HasFileOnPath(
       string root,
@@ -234,7 +237,7 @@ public static partial class SevenZipArchiveDecoder
       if (string.Equals(current, root, comparison))
         return false;
 
-      if (File.Exists(current))
+      if (File.Exists(StagedExtractionJournal.ToFileSystemPath(current)))
         return true;
 
       string? parent = Path.GetDirectoryName(current);
@@ -251,6 +254,8 @@ public static partial class SevenZipArchiveDecoder
   /// Проверяет, что путь каталога не совпадает с файлом
   /// и что среди его родительских сегментов нет файлов.
   /// Если по пути уже встречается существующий каталог, дальше вверх можно не идти.
+  /// FS-вызовы переводятся на расширенную форму
+  /// (<see cref="StagedExtractionJournal.ToFileSystemPath"/>) — см. <see cref="HasFileOnPath"/>.
   /// </summary>
   internal static bool HasFileOnDirectoryPath(string fullDirectoryPath, StringComparison comparison)
   {
@@ -258,10 +263,10 @@ public static partial class SevenZipArchiveDecoder
 
     while (current is not null)
     {
-      if (File.Exists(current))
+      if (File.Exists(StagedExtractionJournal.ToFileSystemPath(current)))
         return true;
 
-      if (Directory.Exists(current))
+      if (Directory.Exists(StagedExtractionJournal.ToFileSystemPath(current)))
         return false;
 
       string? parent = Path.GetDirectoryName(current);

## 4. Тест шага

`tests/Lzma.Core.Tests/SevenZip/SevenZipExtractPreflight.Tests.cs`, секция (c) — читать с диска:
`ExtractToDirectory_КонфликтСегментаНаДлинномПути_ВозвращаетInvalidData` — dest в `%TEMP%`
(~60 символов) + сегмент из 220 `d` (итоговый путь конфликтующего ФАЙЛА ~281 ≥ 259);
файл-конфликт создаётся/читается/удаляется через `StagedExtractionJournal.ToFileSystemPath`
(не зависит от opt-in хоста); член архива `longSegment + "/member.txt"` (фикстура штатным
`SevenZipArchiveWriter.BuildArchive`, LZMA2); ожидания: `InvalidData` + байты конфликтующего
файла не изменены.

## 5. На что обратить особое внимание

1. **Полнота обёртки**: все ли FS-вызовы внутри обоих helper'ов переведены на
   `ToFileSystemPath`; не осталось ли в них других необёрнутых обращений к ФС.
2. **Отсутствие утечки расширенной формы**: `Path.GetDirectoryName`, сравнения с `root`
   и обход сегментов работают с обычной формой (префикс добавляется только в точке FS-вызова);
   `current`/`parent` не передаются в расширенной форме наружу или в сравнения.
3. **Короткие пути**: `ToFileSystemPath` — no-op при длине < 259 и на не-Windows ⇒ поведение
   коротких путей и POSIX не изменилось (подтвердить по коду журнала).
4. **UNC и литеральность**: корректность с `\?\UNC\`;известный побочный эффект — — расширенная форма литеральна
   (сегменты с завершающей точкой/пробелом перестают нормализовываться) — не создаёт ли это
   НОВОГО расхождения между проверкой конфликта и остальными вызовами маршрута (они уже
   обёрнуты с B3b-2b/B5a, т.е. асимметрия устраняется, а не создаётся).
5. **Влияние на ZIP-route**: call sites `ZipExtractor.cs:84/:181/:193` не менялись, но поведение
   helper'а изменилось — нет ли регресса (прогон ZipExtractPathLength зелёный — 33 точечно).
6. **Тест**: достаточен ли как регрессия с учётом честной границы RED (см. §2); корректна ли
   очистка фикстуры (File.Delete в расширенной форме, Directory.Delete recursive для dest);
   нет ли зависимости от хоста; утверждение «байты конфликтующего файла не изменены» —
   подтверждает ли оно «данные не теряются».
7. **XML-доки helper'ов**: не обещают ли больше, чем реализация (формулировки про
   «независимо от opt-in» — корректны ли с учётом порогов ToFileSystemPath).
8. **Границы шага**: нет изменений вне allowlist (numstat §2), публичный API не затронут,
   возвращаемые коды и граница ошибок не изменены.

ФОРМАТ ОТВЕТА (текстом, на русском; код/пути/идентификаторы — в оригинале):
```
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING: <нумерованный список с file:line и сценарием отказа, либо «нет»>
MAJOR: <...>
MINOR: <...>
ПРОВЕРКИ 1–8: <по одному-два предложения на пункт, с file:line>
ЧТО НЕ ПОКРЫТО ТЕСТАМИ: <список с рекомендацией, в какой шаг отнести>
СОМНЕНИЯ/НЕЯСНОСТИ: <что не смог проверить и почему>
```
Качество: каждое утверждение с file:line из фактического кода; предположения не выдавать за факты
(хост Windows с LongPathsEnabled=1; Linux/macOS не измерены); запрещённые формулировки
(«атомарно», «полностью безопасно», «SEC-001 закрыт») не использовать.
