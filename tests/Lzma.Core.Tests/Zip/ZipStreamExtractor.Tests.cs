using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

using Lzma.Core.SevenZip;
using Lzma.Core.Zip;

namespace Lzma.Core.Tests.Zip;

/// <summary>
/// Потоковое извлечение ZIP из <see cref="Stream"/> на диск (без загрузки архива в память):
/// чтение каталога <see cref="ZipStreamReader"/> → <see cref="ZipStreamExtractor"/> (Store-копия,
/// Deflate через потоковый декодер, CRC на лету, безопасная запись и откат).
/// </summary>
public sealed class ZipStreamExtractorTests
{
  private static string NewTempDir()
      => Path.Combine(Path.GetTempPath(), "lzs-zipsx-" + Guid.NewGuid().ToString("N"));

  [Fact]
  public void Извлечение_ФайлыИПапки_StoreИDeflate()
  {
    byte[] text = Encoding.UTF8.GetBytes("Hello streaming zip extractor!");
    byte[] compressible = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("repeat ", 4000))); // → Deflate
    var rnd = new Random(1234);
    byte[] incompressible = new byte[3000];
    rnd.NextBytes(incompressible); // → Store

    ZipWriter.Build(
    [
        new ZipWriterEntry("dir/", [], IsDirectory: true),
        new ZipWriterEntry("dir/readme.txt", text),
        new ZipWriterEntry("dir/sub/big.txt", compressible),
        new ZipWriterEntry("noise.bin", incompressible),
    ], out byte[] archive);

    ExtractAndAssert(archive, dest =>
    {
      Assert.True(Directory.Exists(Path.Combine(dest, "dir")));
      Assert.Equal(text, File.ReadAllBytes(Path.Combine(dest, "dir", "readme.txt")));
      Assert.Equal(compressible, File.ReadAllBytes(Path.Combine(dest, "dir", "sub", "big.txt")));
      Assert.Equal(incompressible, File.ReadAllBytes(Path.Combine(dest, "noise.bin")));
    });
  }

  [Fact]
  public void Извлечение_БольшойDeflate_ПотоковыйInflate()
  {
    // Выход заведомо больше окна инфлейтера (128 КБ) — проверяем потоковый декод сквозь извлечение.
    byte[] big = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Lorem ipsum dolor sit amet. ", 20_000)));
    Assert.True(big.Length > 300_000);

    ZipWriter.Build([new ZipWriterEntry("big/data.txt", big)], out byte[] archive);

    ExtractAndAssert(archive, dest =>
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(dest, "big", "data.txt"))));
  }

  [Fact]
  public void Извлечение_АрхиваBcl_ЧитаетИРаспаковывает()
  {
    // Независимый источник: ZIP, собранный BCL (Deflate).
    byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("bcl payload line\n", 10_000)));

    using var msArchive = new MemoryStream();
    using (var zip = new ZipArchive(msArchive, ZipArchiveMode.Create, leaveOpen: true))
    {
      using Stream s = zip.CreateEntry("folder/payload.txt", CompressionLevel.Optimal).Open();
      s.Write(payload, 0, payload.Length);
    }

    ExtractAndAssert(msArchive.ToArray(), dest =>
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dest, "folder", "payload.txt"))));
  }

  [Fact]
  public void Извлечение_ZipSlip_ОтклоняетсяИНичегоНеОстаётся()
  {
    ZipWriter.Build(
    [
        new ZipWriterEntry("ok.txt", Encoding.UTF8.GetBytes("safe")),
        new ZipWriterEntry("../evil.txt", Encoding.UTF8.GetBytes("escape")),
    ], out byte[] archive);

    string parent = NewTempDir();
    string dest = Path.Combine(parent, "out");
    Directory.CreateDirectory(parent);
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(ms, entries, dest);

      Assert.Equal(ZipExtractResult.InvalidData, result);
      Assert.False(Directory.Exists(dest));                        // откат целевой папки
      Assert.False(File.Exists(Path.Combine(parent, "evil.txt"))); // побега наружу не случилось
    }
    finally
    {
      if (Directory.Exists(parent))
        Directory.Delete(parent, recursive: true);
    }
  }

  [Fact]
  public void Извлечение_ПорченыеДанные_InvalidDataИОткат()
  {
    // Первый член — несжимаемый (Store), знаем расположение его данных: 30 + len("a.bin").
    var rnd = new Random(99);
    byte[] noise = new byte[400];
    rnd.NextBytes(noise);
    ZipWriter.Build(
    [
        new ZipWriterEntry("a.bin", noise),
        new ZipWriterEntry("b.txt", Encoding.UTF8.GetBytes("second")),
    ], out byte[] archive);

    archive[30 + 5 + 10] ^= 0xFF; // портим байт в данных первого файла → CRC не сойдётся

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(ms, entries, dest);

      Assert.Equal(ZipExtractResult.InvalidData, result);
      Assert.False(Directory.Exists(dest)); // на диске ничего не осталось
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  [Fact]
  public void Извлечение_РепортитПрогресс_МонотонноДоИтога()
  {
    byte[] a = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("alpha ", 20_000)));   // Deflate
    var rnd = new Random(7);
    byte[] b = new byte[50_000];
    rnd.NextBytes(b);                                                                          // Store

    ZipWriter.Build(
    [
        new ZipWriterEntry("a.txt", a),
        new ZipWriterEntry("b.bin", b),
    ], out byte[] archive);

    long total = a.LongLength + b.LongLength;
    var reports = new List<SevenZipProgress>();
    var progress = new SyncProgress(reports.Add);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      Assert.Equal(ZipExtractResult.Ok,
          ZipStreamExtractor.ExtractToDirectory(ms, entries, dest, overwrite: false, currentFile: null, token: default, progress));

      Assert.NotEmpty(reports);

      // Монотонность обработанного и корректный итог.
      for (int i = 1; i < reports.Count; i++)
        Assert.True(reports[i].BytesProcessed >= reports[i - 1].BytesProcessed);

      Assert.All(reports, r => Assert.Equal(total, r.TotalBytes));
      Assert.Equal(total, reports[^1].BytesProcessed);
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  // SEC-010 (остаток): заявленная сумма распакованных размеров переполняет Int64. До правки
  // перехватывается best-effort pre-flight места (InsufficientSpace, насыщение `required`);
  // после правки — контрольным накоплением суммы (InvalidData) ещё до вызова ExtractCore.
  [Fact]
  public void Извлечение_ПереполнениеСуммыUncompressedSize_ПослеПравки_InvalidData()
  {
    // Оба члена — Deflate (сжимаемые данные), чтобы метод был Deflate, а не Store.
    byte[] a = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("compressible payload line\n", 2000)));
    byte[] b = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("compressible payload line\n", 2000)));

    ZipWriter.Build(
    [
        new ZipWriterEntry("a.txt", a),
        new ZipWriterEntry("b.txt", b),
    ], out byte[] archive);

    var reports = new List<SevenZipProgress>();
    var progress = new SyncProgress(reports.Add);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      // Обе записи: заяшенный размер = long.MaxValue → сумма переполняет Int64.
      entries = [entries[0] with { UncompressedSize = long.MaxValue }, entries[1] with { UncompressedSize = long.MaxValue }];

      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(ms, entries, dest, progress: progress);

      // Контракт после правки (§0): переполнение суммы → InvalidData, отказ до ExtractCore.
      Assert.Equal(ZipExtractResult.InvalidData, result);
      Assert.False(Directory.Exists(dest));                 // отказ до создания staged-файлов
      Assert.DoesNotContain(reports, r => r.TotalBytes < 0); // репортов с отрицательным итогом нет
    }
    finally
    {
      if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
    }
  }

  // SEC-010 (остаток): отрицательный размер одной записи — ранняя проверка (WriteEntry до правки,
  // контрольное накопление после) классифицирует как InvalidData. Зелёный до и после правки.
  [Fact]
  public void Извлечение_ОтрицательныйРазмерЭлемента_InvalidData()
  {
    byte[] a = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("compressible payload line\n", 2000)));

    ZipWriter.Build([new ZipWriterEntry("a.txt", a)], out byte[] archive);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      entries = [entries[0] with { UncompressedSize = -1 }];

      Assert.Equal(ZipExtractResult.InvalidData,
          ZipStreamExtractor.ExtractToDirectory(ms, entries, dest));
      Assert.False(Directory.Exists(dest));
    }
    finally
    {
      if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
    }
  }

  // SEC-010 (остаток): сумма ровно long.MaxValue не перехватывается guard'ом — отказ остаётся
  // InsufficientSpace от pre-flight места (required насыщается до long.MaxValue). Граница не
  // подгоняется: guard проверяет строгое `>`, поэтому сумма == MaxValue проходит.
  [Fact]
  public void Извлечение_СуммаРовноLongMaxValue_GuardПропускает_InsufficientSpace()
  {
    byte[] a = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("compressible payload line\n", 2000)));
    byte[] b = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("compressible payload line\n", 2000)));

    ZipWriter.Build(
    [
        new ZipWriterEntry("a.txt", a),
        new ZipWriterEntry("b.txt", b),
    ], out byte[] archive);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      entries = [
        entries[0] with { UncompressedSize = long.MaxValue - 5 },
        entries[1] with { UncompressedSize = 5 }
      ];

      // Exact result code depends on whether the temporary volume is measurable: on an
      // unmeasurable volume the guard passes and a different code is returned. The strong
      // InsufficientSpace assertion lives in the pre-flight tests where the volume is controlled.
      // Here we only prove the overflow guard let the sum through instead of InvalidData.
      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(ms, entries, dest);
      Assert.NotEqual(ZipExtractResult.InvalidData, result);
    }
    finally
    {
      if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true);
    }
  }

  // C7: the member declares 16 bytes but really expands to ~1 MiB. The decoder must be interrupted
  // before any excess is written: the maximum reported BytesProcessed must stay <= 16 (in practice 0,
  // because the first deflate chunk already exceeds the allowance and TryWrite is all-or-nothing).
  // RED before the fix: the result is also InvalidData, but the maximum reported size is ~1 MiB.
  // The RED is carried by the progress reports, not by the result code (rollback hides the file length).
  [Fact]
  public void C7_RED_Deflate_ActualOverDeclared_MaxProgressBounded()
  {
    byte[] payload = new byte[1 << 20]; // ~1 MiB of zeros -> deflate compresses it to a few KiB

    ZipWriter.Build([new ZipWriterEntry("big.txt", payload)], out byte[] archive);
    PatchDeclaredUncompressedSize(archive, 16); // lower the declared size in the central directory

    var reports = new List<SevenZipProgress>();
    var progress = new SyncProgress(reports.Add);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(ms, entries, dest, progress: progress);

      Assert.Equal(ZipExtractResult.InvalidData, result);
      long maxReported = reports.Count == 0 ? 0L : reports.Max(r => r.BytesProcessed);
      Assert.True(maxReported <= 16, $"maximum reported BytesProcessed {maxReported} exceeds the declared 16");
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  // C7b (review m1): the budget must be CUMULATIVE. Declared 70000 with a 1 MiB member: the first
  // 64 KiB chunk fits and is accepted, the second does not fit and is refused, so the maximum
  // reported progress is exactly 65536 — not 0 (per-chunk refusal of everything) and not 1048576
  // (no budget). A wiring mistake that gave every chunk a fresh allowance would report more.
  [Fact]
  public void C7B_Deflate_BudgetIsCumulative_FirstChunkAcceptedThenRefused()
  {
    byte[] payload = new byte[1 << 20]; // ~1 MiB of zeros -> deflate compresses it to a few KiB

    ZipWriter.Build([new ZipWriterEntry("big.txt", payload)], out byte[] archive);
    PatchDeclaredUncompressedSize(archive, 70000); // lower the declared size in the central directory

    var reports = new List<SevenZipProgress>();
    var progress = new SyncProgress(reports.Add);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      ZipExtractResult result = ZipStreamExtractor.ExtractToDirectory(ms, entries, dest, progress: progress);

      Assert.Equal(ZipExtractResult.InvalidData, result);
      Assert.Single(reports); // exactly one report: the first 64 KiB chunk accepted, then refused
      long maxReported = reports.Count == 0 ? 0L : reports.Max(r => r.BytesProcessed);
      Assert.Equal(65536L, maxReported);
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }

  // C7: a legitimate member whose actual output exactly equals the declared size must not be refused
  // (the all-or-nothing boundary is inclusive), so extraction returns Ok. Explicit boundary check.
  [Fact]
  public void C7_Boundary_ActualExactlyDeclared_Ok()
  {
    byte[] payload = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("boundary line ", 100)));

    ZipWriter.Build([new ZipWriterEntry("exact.txt", payload)], out byte[] archive);

    ExtractAndAssert(archive, dest =>
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dest, "exact.txt"))));
  }

  // C7: lowers the declared uncompressed size (4 bytes LE) in the first central-directory record
  // (offset +24 from the 0x02014b50 signature). The deflate output is budgeted against this field,
  // so lowering it triggers the write refusal. The signature is located by scanning; the local
  // header is left untouched (WriteEntry reads only name/extra lengths from it).
  private static void PatchDeclaredUncompressedSize(byte[] archive, int declaredUncompressed)
  {
    int sig = FindCentralDirectorySignature(archive);
    Assert.True(sig >= 0, "central directory signature 0x02014b50 not found");
    BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(sig + 24, 4), (uint)declaredUncompressed);
  }

  private static int FindCentralDirectorySignature(byte[] data)
  {
    Span<byte> sig = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(sig, 0x02014b50);
    for (int i = 0; i + sig.Length <= data.Length; i++)
      if (data.AsSpan(i, sig.Length).SequenceEqual(sig))
        return i;
    return -1;
  }

  // Синхронный IProgress (не System.Progress) — чтобы отчёты пришли до проверок в тесте.
  private sealed class SyncProgress(Action<SevenZipProgress> onReport) : IProgress<SevenZipProgress>
  {
    public void Report(SevenZipProgress value) => onReport(value);
  }

  // Читает каталог + извлекает поток на диск, прогоняет проверки и чистит папку.
  private static void ExtractAndAssert(byte[] archive, Action<string> assert)
  {
    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(ZipReadResult.Ok, ZipStreamReader.ReadCentralDirectory(ms, out ZipStreamEntry[] entries));

      Assert.Equal(ZipExtractResult.Ok, ZipStreamExtractor.ExtractToDirectory(ms, entries, dest));

      assert(dest);
    }
    finally
    {
      if (Directory.Exists(dest))
        Directory.Delete(dest, recursive: true);
    }
  }
}
