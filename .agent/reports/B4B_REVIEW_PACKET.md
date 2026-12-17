# Review packet — шаг B4b (валидация отрицательных Zip64-размеров)

> Пакет собран тимлидом (`qwen3.8-max`) для кросс-семейного ревью. Исполнитель — мидл `qwen3.7-plus`.
> HEAD базы: `c2581a1`. Spec-pack: `.agent/tasks/B4B_SPEC_PACK.md`.

## 1. Требования к диффу

- Дефект: `ZipStreamReader.TryApplyZip64Extra` читал три значения из НЕДОВЕРЕННОГО заголовка
  архива и приводил `UInt64` к `long` без проверки знака, поэтому Zip64-значение >= 2^63
  (например `0xFFFFFFFFFFFFFFFF`) давало отрицательный размер/смещение, которое использовалось
  дальше (в `sizeAt` pre-flight проверки места и в сравнении `written != UncompressedSize`).
- Цель: отклонять такие значения НА ГРАНИЦЕ чтения каталога (`ZipReadResult.InvalidData`),
  как уже сделано в этом же файле для локатора (`:224–226`) и Zip64 EOCD (`:242–247`).
- Вызывающий код (`:112–113`) уже маппит `false` в `InvalidData`, поэтому новые коды результата
  НЕ добавляются; публичный API не меняется; enum не трогается.
- Стиль правки обязан совпадать с существующими проверками знака в этом же файле.
- Существующие тесты не изменяются (в диффе тестового файла не должно быть удалённых строк).

## 2. Факты верификации тимлида

```text
Rebuild: 0 ошибок, 67 уникальных предупреждений (baseline: CS1573 62, CS1570 52, xUnit1031 8,
         CS1734 8, CA2014 2, AVLN5001 2)
Lzma.Core.Tests: 1738 passed / 0 failed / 0 skipped (было 1735; добавлено 3 теста)
Lzma.Ui.Tests:   226 passed / 0 failed / 0 skipped
точечно ZIP64:   10 passed (7 существующих + 3 новых) — позитивный контроль не сломан
git diff --numstat: 4/0 production, 127/0 тесты (ноль удалённых строк ⇒ существующие тесты целы)
git diff -U0 -- src/Lzma.Core | grep -E "^\+.*(public |enum )" → пусто (API не изменён)
git diff --check → пусто; git diff --name-only → только 2 файла allowlist
Полнота: grep по всем `(long)BinaryPrimitives.ReadUInt64LittleEndian` в src/Lzma.Core/Zip даёт
         7 приведений — :224, :242, :243, :244 (защищены ранее), :284, :292, :300 (защищены этим
         шагом). Незащищённых приведений в ZIP-коде не осталось.
```

## 3. Дифф production-кода

```diff
diff --git a/src/Lzma.Core/Zip/ZipStreamReader.cs b/src/Lzma.Core/Zip/ZipStreamReader.cs
index 8176554..16931c0 100644
--- a/src/Lzma.Core/Zip/ZipStreamReader.cs
+++ b/src/Lzma.Core/Zip/ZipStreamReader.cs
@@ -252,6 +252,7 @@ public static class ZipStreamReader
   /// <summary>
   /// Разбирает ZIP64 extra-field (<c>0x0001</c>) записи каталога, подставляя 64-битные размеры/смещение
   /// для тех полей, что помечены сентинелом (порядок по APPNOTE: uncompressed, compressed, offset).
+  /// Значения, не помещающиеся в <see cref="long"/> (≥ 2^63), отклоняются как некорректные.
   /// </summary>
   private static bool TryApplyZip64Extra(
       ReadOnlySpan<byte> extra,
@@ -281,6 +282,7 @@ public static class ZipStreamReader
         {
           if (q + 8 > end) return false;
           uncompSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
+          if (uncompSize < 0) return false;   // Zip64-значение ≥ 2^63 не помещается в Int64
           q += 8;
         }
 
@@ -288,6 +290,7 @@ public static class ZipStreamReader
         {
           if (q + 8 > end) return false;
           compSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
+          if (compSize < 0) return false;     // Zip64-значение ≥ 2^63 не помещается в Int64
           q += 8;
         }
 
@@ -295,6 +298,7 @@ public static class ZipStreamReader
         {
           if (q + 8 > end) return false;
           localOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(extra.Slice(q, 8));
+          if (localOffset < 0) return false;  // Zip64-значение ≥ 2^63 не помещается в Int64
         }
 
         return true;
```

## 4. Дифф тестового файла

```diff
diff --git a/tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs b/tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs
index 818ada1..484bba5 100644
--- a/tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs
+++ b/tests/Lzma.Core.Tests/Zip/ZipStreamReader.Tests.cs
@@ -211,6 +211,133 @@ public sealed class ZipStreamReaderTests
     Assert.Equal(0, entry.Method);
   }
 
+  // --- B4b: валидация отрицательных Zip64-размеров --------------------------------------------
+
+  // Строит ZIP-фикстуру с Zip64 extra по образцу теста выше, но с параметризованными значениями
+  // в extra-поле (uncomp, comp, offset). Используется для проверки отклонения значений ≥ 2^63.
+  private static byte[] BuildZip64FixtureWithExtraValues(ulong uncompExtra, ulong compExtra, ulong offsetExtra)
+  {
+    byte[] content = Encoding.UTF8.GetBytes("zip64 sign validation payload");
+    uint crc = Crc32.Compute(content);
+    byte[] name = Encoding.ASCII.GetBytes("z64sign.txt");
+
+    var buf = new List<byte>();
+
+    long localOffset = buf.Count; // 0
+    WriteU32(buf, 0x04034b50);                 // local file header
+    WriteU16(buf, 45);                         // version needed (ZIP64)
+    WriteU16(buf, 0);                          // flags
+    WriteU16(buf, 0);                          // method = store
+    WriteU16(buf, 0);                          // mod time
+    WriteU16(buf, 0x21);                       // mod date
+    WriteU32(buf, crc);
+    WriteU32(buf, (uint)content.Length);       // comp size (в локальном — реальные)
+    WriteU32(buf, (uint)content.Length);       // uncomp size
+    WriteU16(buf, (ushort)name.Length);
+    WriteU16(buf, 0);                          // extra len
+    buf.AddRange(name);
+    buf.AddRange(content);
+
+    long cdStart = buf.Count;
+    WriteU32(buf, 0x02014b50);                 // central header
+    WriteU16(buf, 45);                         // version made by
+    WriteU16(buf, 45);                         // version needed
+    WriteU16(buf, 0);                          // flags
+    WriteU16(buf, 0);                          // method
+    WriteU16(buf, 0);                          // mod time
+    WriteU16(buf, 0x21);                       // mod date
+    WriteU32(buf, crc);
+    WriteU32(buf, 0xFFFFFFFF);                 // comp size = сентинел → в extra
+    WriteU32(buf, 0xFFFFFFFF);                 // uncomp size = сентинел → в extra
+    WriteU16(buf, (ushort)name.Length);
+    WriteU16(buf, 28);                         // extra len (4 + 3×8)
+    WriteU16(buf, 0);                          // comment len
+    WriteU16(buf, 0);                          // disk start
+    WriteU16(buf, 0);                          // internal attrs
+    WriteU32(buf, 0);                          // external attrs
+    WriteU32(buf, 0xFFFFFFFF);                 // local offset = сентинел → в extra
+    buf.AddRange(name);
+    WriteU16(buf, 0x0001);                     // ZIP64 extra id
+    WriteU16(buf, 24);                         // размер данных extra
+    WriteU64(buf, uncompExtra);                // uncompressed (порядок по APPNOTE)
+    WriteU64(buf, compExtra);                  // compressed
+    WriteU64(buf, offsetExtra);                // offset
+    long cdSize = buf.Count - cdStart;
+
+    long zip64EocdOffset = buf.Count;
+    WriteU32(buf, 0x06064b50);                 // ZIP64 EOCD record
+    WriteU64(buf, 44);                         // размер записи (56 - 12)
+    WriteU16(buf, 45);
+    WriteU16(buf, 45);
+    WriteU32(buf, 0);                          // disk number
+    WriteU32(buf, 0);                          // disk with CD
+    WriteU64(buf, 1);                          // entries this disk
+    WriteU64(buf, 1);                          // total entries
+    WriteU64(buf, (ulong)cdSize);
+    WriteU64(buf, (ulong)cdStart);
+
+    WriteU32(buf, 0x07064b50);                 // ZIP64 EOCD locator
+    WriteU32(buf, 0);                          // disk with ZIP64 EOCD
+    WriteU64(buf, (ulong)zip64EocdOffset);
+    WriteU32(buf, 1);                          // total disks
+
+    WriteU32(buf, 0x06054b50);                 // EOCD
+    WriteU16(buf, 0);
+    WriteU16(buf, 0);
+    WriteU16(buf, 0xFFFF);                     // entries this disk = сентинел
+    WriteU16(buf, 0xFFFF);                     // total entries = сентинел
+    WriteU32(buf, 0xFFFFFFFF);                 // CD size = сентинел
+    WriteU32(buf, 0xFFFFFFFF);                 // CD offset = сентинел
+    WriteU16(buf, 0);                          // comment len
+
+    return buf.ToArray();
+  }
+
+  [Fact]
+  public void ZIP64_Extra_ОтрицательныйUncompressedSize_InvalidData()
+  {
+    byte[] fixture = BuildZip64FixtureWithExtraValues(
+        uncompExtra: ulong.MaxValue,                  // ≥ 2^63 → отрицательный long
+        compExtra: (ulong)29,                         // валидное
+        offsetExtra: 0);                              // валидное
+
+    using var ms = new MemoryStream(fixture, writable: false);
+    ZipReadResult result = ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries);
+
+    Assert.Equal(ZipReadResult.InvalidData, result);
+    Assert.Empty(entries);
+  }
+
+  [Fact]
+  public void ZIP64_Extra_ОтрицательныйCompressedSize_InvalidData()
+  {
+    byte[] fixture = BuildZip64FixtureWithExtraValues(
+        uncompExtra: (ulong)29,                         // валидное
+        compExtra: 1UL << 63,                           // ≥ 2^63 → отрицательный long
+        offsetExtra: 0);                                // валидное
+
+    using var ms = new MemoryStream(fixture, writable: false);
+    ZipReadResult result = ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries);
+
+    Assert.Equal(ZipReadResult.InvalidData, result);
+    Assert.Empty(entries);
+  }
+
+  [Fact]
+  public void ZIP64_Extra_ОтрицательныйLocalOffset_InvalidData()
+  {
+    byte[] fixture = BuildZip64FixtureWithExtraValues(
+        uncompExtra: (ulong)29,                         // валидное
+        compExtra: (ulong)29,                           // валидное
+        offsetExtra: ulong.MaxValue);                   // ≥ 2^63 → отрицательный long
+
+    using var ms = new MemoryStream(fixture, writable: false);
+    ZipReadResult result = ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries);
+
+    Assert.Equal(ZipReadResult.InvalidData, result);
+    Assert.Empty(entries);
+  }
+
   private static void WriteU16(List<byte> buf, ushort v)
   {
     buf.Add((byte)v);
```

## 5. На что тимлид просит обратить особое внимание

1. Полнота: действительно ли защищены ВСЕ приведения `UInt64 -> long` в ZIP-коде, или остались
   места вне `ZipStreamReader.cs` (например, в `ZipReader.cs` для in-memory маршрута), где та же
   проблема сохраняется. Если остались — указать file:line и оценить, относится ли это к данному
   шагу или к отдельной задаче.
2. Корректность границы: проверка `< 0` после приведения эквивалентна отвержению значений >= 2^63;
   нет ли случая, когда валидное значение ошибочно отвергается (например, ровно 2^63 - 1).
3. Не изменилась ли семантика `TryApplyZip64Extra` в остальном (порядок чтения полей по APPNOTE,
   проверки `q + 8 > end`, состояние `q` после проверок, частичное применение значений до отказа:
   важно ли, что `ref`-параметры уже могли быть изменены к моменту `return false`).
4. Тесты: действительно ли они строят архив побайтово с Zip64 extra (id 0x0001), покрывают ли все
   три поля независимо, утверждают ли `InvalidData` и отсутствие частично прочитанного каталога;
   не дублируют ли существующий позитивный тест; не правили ли существующие тесты.
5. Достаточность: нужно ли дополнительно проверять, что отрицательное значение не приводит
   к другим последствиям (например, к арифметике с `archive.Length`), или отказ на границе чтения
   каталога полностью закрывает сценарий.
6. Гигиена: отсутствие подавлений предупреждений, соответствие allowlist, отсутствие коммита.

ФОРМАТ ОТВЕТА (текстом, на русском):
```
VERDICT: APPROVE | APPROVE_WITH_COMMENTS | REQUEST_CHANGES
BLOCKING: <с file:line и сценарием, либо «нет»>
MAJOR: <...>
MINOR: <...>
ПРОВЕРКИ 1–6: <по одному-два предложения с file:line>
ЧТО НЕ ПОКРЫТО ТЕСТАМИ: <с рекомендацией, в какой шаг отнести>
СОМНЕНИЯ/НЕЯСНОСТИ: <что не смог проверить и почему>
```
Каждое утверждение подкрепляй `file:line` из фактического кода; не выдавай предположения за факты;
запрещённые формулировки («атомарно», «полностью безопасно», «SEC-001 закрыт») не использовать.
Режим READ-ONLY: ничего не менять, сборку и тесты не запускать, файлы в репозитории не создавать
(в прошлый раз shell-редирект ревьюера создал файл `nul` в корне — на Windows это зарезервированное
имя устройства).
