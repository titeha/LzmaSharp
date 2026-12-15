using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using Lzma.Core.Checksums;
using Lzma.Core.Lzma2;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Тесты извлечения архива из Stream/файла (SevenZipArchiveDecoder.ExtractToDirectoryFromStream): архив
/// НЕ загружается в память, folder-ы декодируются потоком по смещению → распаковка архивов больше 2 ГиБ.
/// </summary>
public sealed class SevenZipArchiveDecoderExtractFromStreamTests
{
  private static string TempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "LzmaExtractFromStream", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  private static void TryDeleteTree(string dir)
  {
    try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
  }

  private static string BuildArchiveFile(string dir, IReadOnlyList<SevenZipStreamingEntry> entries)
  {
    string archivePath = Path.Combine(dir, "in.7z");
    using var fs = new FileStream(archivePath, FileMode.Create, FileAccess.ReadWrite);
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildLzma2ArchiveToStream(entries, fs, 1 << 20));
    return archivePath;
  }

  [Fact]
  public void ИзвлекаетИзФайла_МногоФайлов_Вложенность_Пустые_БайтВБайт()
  {
    byte[] a = Encoding.UTF8.GetBytes("привет");
    byte[] big = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Из файла-архива 0123456789 ", 8000)));
    byte[] b = Encoding.UTF8.GetBytes("мир");

    var entries = new List<SevenZipStreamingEntry>
    {
      new("dir", 0, () => new MemoryStream([]), IsDirectory: true),
      new("a.txt", a.LongLength, () => new MemoryStream(a)),
      new("empty.txt", 0, () => new MemoryStream([])),
      new("dir/big.bin", big.LongLength, () => new MemoryStream(big)),
      new("b.txt", b.LongLength, () => new MemoryStream(b)),
    };

    string dir = TempDir();
    try
    {
      string archivePath = BuildArchiveFile(dir, entries);
      string outDir = Path.Combine(dir, "out");

      using (var archive = new FileStream(archivePath, FileMode.Open, FileAccess.Read))
      {
        Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
            archive, SevenZipDecodeOptions.Default, outDir, overwrite: false));
      }

      Assert.True(Directory.Exists(Path.Combine(outDir, "dir")));
      Assert.Equal(a, File.ReadAllBytes(Path.Combine(outDir, "a.txt")));
      Assert.Equal(b, File.ReadAllBytes(Path.Combine(outDir, "b.txt")));
      Assert.Equal(big, File.ReadAllBytes(Path.Combine(outDir, "dir", "big.bin")));
      Assert.True(File.Exists(Path.Combine(outDir, "empty.txt")));
      Assert.Empty(File.ReadAllBytes(Path.Combine(outDir, "empty.txt")));
    }
    finally
    {
      TryDeleteTree(dir);
    }
  }

  [Fact]
  public void СовпадаетСоSpanИзвлечением()
  {
    byte[] data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("сверка extract 0123 ", 6000)));
    var entries = new List<SevenZipStreamingEntry>
    {
      new("x.bin", data.LongLength, () => new MemoryStream(data)),
    };

    string dir = TempDir();
    try
    {
      string archivePath = BuildArchiveFile(dir, entries);
      byte[] archiveBytes = File.ReadAllBytes(archivePath);

      // span-извлечение (эталон).
      string spanDir = Path.Combine(dir, "span");
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectory(
          archiveBytes, SevenZipDecodeOptions.Default, spanDir, overwrite: false, out _));

      // stream-извлечение.
      string streamDir = Path.Combine(dir, "stream");
      using (var archive = new FileStream(archivePath, FileMode.Open, FileAccess.Read))
      {
        Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
            archive, SevenZipDecodeOptions.Default, streamDir, overwrite: false));
      }

      Assert.Equal(
          File.ReadAllBytes(Path.Combine(spanDir, "x.bin")),
          File.ReadAllBytes(Path.Combine(streamDir, "x.bin")));
      Assert.Equal(data, File.ReadAllBytes(Path.Combine(streamDir, "x.bin")));
    }
    finally
    {
      TryDeleteTree(dir);
    }
  }

  [Fact]
  public void ПорченыйАрхив_InvalidData_ИНичегоНеОстаётся()
  {
    byte[] big = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("целостность 0123456789 ", 8000)));
    var entries = new List<SevenZipStreamingEntry>
    {
      new("big.bin", big.LongLength, () => new MemoryStream(big)),
    };

    string dir = TempDir();
    try
    {
      string archivePath = BuildArchiveFile(dir, entries);

      // Портим байт в packed-области (после 32-байтной сигнатуры).
      byte[] bytes = File.ReadAllBytes(archivePath);
      bytes[40] ^= 0xFF;
      File.WriteAllBytes(archivePath, bytes);

      string outDir = Path.Combine(dir, "out");
      SevenZipArchiveDecodeResult r;
      using (var archive = new FileStream(archivePath, FileMode.Open, FileAccess.Read))
      {
        r = SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
            archive, SevenZipDecodeOptions.Default, outDir, overwrite: false);
      }

      Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, r);
      Assert.False(File.Exists(Path.Combine(outDir, "big.bin"))); // откат
      Assert.False(Directory.Exists(outDir));                     // целевая папка тоже
    }
    finally
    {
      TryDeleteTree(dir);
    }
  }

  // C8b: coverage of the strict-mode WIRING in ExtractHeaderToDirectory. The four C8 unit tests
  // construct SubstreamRoutingWriter directly, so removing `abortOnOverflow: true` at the call site
  // was invisible to the whole suite (measured by the team lead: 1902/5/1907 still passed). This test
  // drives the real extraction path with a single-LZMA2 folder whose declared unpack size (16) is far
  // below the actual output (256 KiB), so the incremental LZMA2 stream path writes through the routing
  // writer and the abort must interrupt the decoder.
  // Observable channel: the NUMBER of progress reports (measured 2 with the wiring, 7 without).
  // The caller clamps report VALUES to totalUnpackedBytes, so only the count distinguishes an
  // early abort from a full decode. Counting bytes read from the archive is a WEAK channel here:
  // this fixture's packed region is only ~153 bytes (256 KiB of zeros in LZMA2 copy chunks), so the
  // I/O difference is tiny; with an incompressible payload it would be large, but the report count
  // is deterministic and does not depend on payload compressibility.
  // A Copy coder cannot be used: TryDecodeCopyCoder rejects a length mismatch before any routing
  // write, so it can never overflow the routing.
  [Fact]
  public void C8B_Extraction_OverflowAbortsDecoderEarly_WiringEnabled()
  {
    byte[] archive = Build7zSingleLzma2Folder(declaredUnpackSize: 16, fileName: "big.bin");

    var reports = new List<SevenZipProgress>();
    string dest = TempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      SevenZipArchiveDecodeResult result = SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          ms, SevenZipDecodeOptions.Default, dest, overwrite: false,
          progress: new CollectingProgress(reports.Add));

      Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, result);
      // Measured by the team lead on this fixture: with the strict wiring enabled the decoder is
      // aborted at the first overflowing chunk and 2 reports arrive; with the wiring removed
      // (abortOnOverflow: false at the call site) the whole 256 KiB is decoded and 7 reports arrive.
      // The threshold 4 leaves margin on both sides of the measured 2 / 7 split.
      // Lower bound: a fixture rejected before decoding would report 0 and pass an upper-bound-only
      // assertion, so require at least one report (the initial 0/total report proves decoding started).
      Assert.True(reports.Count >= 1, $"reports={reports.Count}: the fixture must reach the decoder");
      Assert.True(reports.Count <= 4,
          $"reports={reports.Count}: strict wiring must abort the decoder early (measured 2 with wiring, 7 without)");
    }
    finally
    {
      TryDeleteTree(dest);
    }
  }

  // T1: the peak number of simultaneously OPEN output files during a 7z folder decode is bounded to
  // a constant (measured, not O(N)), WITHOUT a production seam. Channel: from inside the public
  // IProgress<SevenZipProgress> callback, count staged *.tmp files that CANNOT be re-opened with
  // FileShare.None (a sharing violation means the decoder still holds the handle).
  //
  // Counting *.tmp files ON DISK would be wrong: a closed-but-unpublished staged file still sits on
  // disk until the folder is published, so the on-disk count grows to N even after a correct lazy
  // fix. The contract's original wording described that weaker channel; the executor corrected it
  // and the team lead confirmed the correction. After the lazy fix: open <= 2 at every mid report;
  // before the fix (eager open of every substream up front) open == N from the first decode report.
  //
  // Fixture: a solid LZMA2 folder of N incompressible files (one folder, N substreams). Payloads are
  // >= the 64 KiB LZMA2 output chunk, so at most one segment completes per report and the count is
  // observed growing rather than jumping straight to N.
  // Deterministic, >=64 KiB payload (repeated phrase) so a single LZMA2 output chunk (64 KiB) cannot
  // complete a whole 256 KiB segment: at most one segment completes per decode progress report, which
  // keeps the *.tmp count observable as it grows. Distinct per file for byte-equality assertions.
  private static byte[] MakePayload(int index, int size)
  {
    string phrase = "C9b-payload-" + index + "-0123456789-";
    string repeated = string.Concat(Enumerable.Repeat(phrase, (size / phrase.Length) + 1));
    return Encoding.UTF8.GetBytes(repeated)[..size];
  }

  private static (byte[] Archive, string[] Names, byte[][] Data) BuildSolidFolder(int fileCount, int fileSize)
  {
    var names = new string[fileCount];
    var data = new byte[fileCount][];
    var entries = new SevenZipStreamingEntry[fileCount];
    // Snapshot of the index into a local: the lambda captures the variable by reference (the same
    // trap as B2 in the decoder), so i must be fixed per iteration.
    for (int i = 0; i < fileCount; i++)
    {
      int k = i;
      names[k] = "f" + k + ".bin";
      data[k] = MakePayload(k, fileSize);
      entries[k] = new SevenZipStreamingEntry(names[k], data[k].LongLength, () => new MemoryStream(data[k]));
    }
    using var ms = new MemoryStream();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildLzma2SolidArchiveToStream(entries, ms, 1 << 20));
    return (ms.ToArray(), names, data);
  }

  [Fact]
  public void PeakOpenOutputFiles_Bounded_SpanPath()
  {
    const int n = 16;
    const int size = 256 * 1024;
    (byte[] archive, string[] names, byte[][] data) = BuildSolidFolder(n, size);

    var midReports = new List<(long Processed, long Total, int Tmp)>();
    int maxTmp = 0;
    string dest = TempDir();
    try
    {
      SevenZipArchiveDecodeResult result = SevenZipArchiveDecoder.ExtractToDirectory(
          archive, SevenZipDecodeOptions.Default, dest, overwrite: false, out _,
          progress: new CollectingProgress(p =>
          {
            int tmp = CountOpenFiles(dest);
            maxTmp = Math.Max(maxTmp, tmp);
            if (p.BytesProcessed > 0 && p.BytesProcessed < p.TotalBytes)
              midReports.Add((p.BytesProcessed, p.TotalBytes, tmp));
          }),
          token: default);

      Assert.Equal(SevenZipArchiveDecodeResult.Ok, result);
      for (int i = 0; i < n; i++)
      {
        string path = Path.Combine(dest, names[i]);
        Assert.True(File.Exists(path), $"{names[i]} must exist");
        Assert.Equal(data[i], File.ReadAllBytes(path));
      }
      // T1 assertion: at every mid-decode report at most 2 output files are open at once.
      Assert.NotEmpty(midReports);
      foreach (var (processed, total, tmp) in midReports)
        Assert.True(tmp <= 2, $"mid-decode report processed={processed}/{total}: tmpCount={tmp}");
      // MINOR-1 (C9 review): maxTmp was accumulated but never asserted, leaving reports outside the
      // mid-decode window unbounded. Measured peak is 1; <= 2 keeps one unit of platform tolerance.
      // Opus 5.5 audit: the upper bound alone is VACUOUS when the probe detects nothing — 0 <= 2
      // passes and proves nothing. On kernel-Windows the FileShare.None probe is reliable, so also
      // require a LOWER bound: at least one staged output file must be seen open during decoding.
      // On POSIX the probe may legitimately detect nothing, so the lower bound is Windows-only
      // (repo convention: the FileShare.None skip in SevenZipExtractTransactional.Tests.cs).
      if (OperatingSystem.IsWindows())
        Assert.True(maxTmp >= 1, $"probe detected no open file at all (maxTmp={maxTmp}) — metric is not discriminating");
      Assert.True(maxTmp <= 2, $"max open tmp over ALL reports={maxTmp}");
    }
    finally { TryDeleteTree(dest); }
  }

  [Fact]
  public void PeakOpenOutputFiles_Bounded_StreamPath()
  {
    const int n = 8;
    const int size = 256 * 1024;
    (byte[] archive, string[] names, byte[][] data) = BuildSolidFolder(n, size);

    var midReports = new List<(long Processed, long Total, int Tmp)>();
    int maxTmp = 0;
    string dest = TempDir();
    try
    {
      using var archiveMs = new MemoryStream(archive, writable: false);
      SevenZipArchiveDecodeResult result = SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          archiveMs, SevenZipDecodeOptions.Default, dest, overwrite: false,
          progress: new CollectingProgress(p =>
          {
            int tmp = CountOpenFiles(dest);
            maxTmp = Math.Max(maxTmp, tmp);
            if (p.BytesProcessed > 0 && p.BytesProcessed < p.TotalBytes)
              midReports.Add((p.BytesProcessed, p.TotalBytes, tmp));
          }),
          token: default);

      Assert.Equal(SevenZipArchiveDecodeResult.Ok, result);
      for (int i = 0; i < n; i++)
      {
        string path = Path.Combine(dest, names[i]);
        Assert.True(File.Exists(path), $"{names[i]} must exist");
        Assert.Equal(data[i], File.ReadAllBytes(path));
      }
      Assert.NotEmpty(midReports);
      foreach (var (processed, total, tmp) in midReports)
        Assert.True(tmp <= 2, $"mid-decode report processed={processed}/{total}: tmpCount={tmp}");
      // MINOR-1 (C9 review): maxTmp was accumulated but never asserted, leaving reports outside the
      // mid-decode window unbounded. Measured peak is 1; <= 2 keeps one unit of platform tolerance.
      // Opus 5.5 audit: lower bound added so a probe that detects nothing cannot pass vacuously.
      // Windows-only for the same reason as in PeakOpenOutputFiles_Bounded_SpanPath.
      if (OperatingSystem.IsWindows())
        Assert.True(maxTmp >= 1, $"probe detected no open file at all (maxTmp={maxTmp}) — metric is not discriminating");
      Assert.True(maxTmp <= 2, $"max open tmp over ALL reports={maxTmp}");
    }
    finally { TryDeleteTree(dest); }
  }

  // T2: close-before-rollback residue check. Solid 4-substream folder, one byte flipped inside the
  // packed region, then extract. On success of the abort path the destination must not exist and no
  // *.tmp/*.bak residue may remain anywhere (rollback removes the closed staged files).
  //
  // Honest limitation: on Linux/macOS `unlink` of an OPEN file succeeds, so Rollback removes the
  // staged file even if it had NOT been closed first. This test therefore only BITES on
  // windows-latest (CI covers ubuntu/windows/macos, so the guard is real but not universal). Do not
  // read it as proving close-before-rollback on every platform.
  [Fact]
  public void CorruptedSolidFolder_RollbackLeavesNoResidue()
  {
    (byte[] archive, string[] names, byte[][] data) = BuildSolidFolder(4, 32 * 1024);

    // MAJOR-1 (C9 review): the offset must land INSIDE the packed region, not in the next-header.
    // A magic 256 on this 327-byte fixture hit the header, so extraction never started and the test
    // was vacuous (proven by the reviewer with an offset sweep and a leak mutation). Half the archive
    // length is measured to reach the folder loop. The non-vacuity guard below pins that.
    byte[] bytes = archive;
    int corruptAt = bytes.Length / 2;
    if (corruptAt >= bytes.Length - 1)
      corruptAt = bytes.Length - 2;
    bytes[corruptAt] ^= 0xFF;

    // dest должен НЕ существовать до извлечения (как в существующем тесте «ПорченыйАрхив»): тогда
    // root-каталог трекается журналом и удаляется откатом. Предсуществующий каталог откат не удаляет.
    string parent = TempDir();
    string dest = Path.Combine(parent, "out");
    try
    {
      int filesReported = 0;
      using var archiveMs = new MemoryStream(bytes, writable: false);
      SevenZipArchiveDecodeResult result = SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          archiveMs, SevenZipDecodeOptions.Default, dest, overwrite: false,
          currentFile: new CollectingFileProgress(_ => filesReported++));

      Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, result);
      // Non-vacuity guard: a header rejection also yields InvalidData, so require that the folder
      // decode actually started. Without this the test passes without exercising rollback at all.
      Assert.True(filesReported >= 1, "the fixture must reach the folder decode, not fail in the header");
      Assert.False(Directory.Exists(dest), "destination must be rolled back");

      // MINOR-2 (C9 review): the residue check used to sit inside `if (Directory.Exists(dest))` AFTER
      // Assert.False(Directory.Exists(dest)) — unreachable. Assert on the surviving parent instead.
      Assert.Empty(Directory.GetFiles(parent, "*.tmp", SearchOption.AllDirectories));
      Assert.Empty(Directory.GetFiles(parent, "*.bak", SearchOption.AllDirectories));
    }
    finally { TryDeleteTree(parent); }
  }

  private sealed class CollectingProgress(Action<SevenZipProgress> onReport) : IProgress<SevenZipProgress>
  {
    public void Report(SevenZipProgress value) => onReport(value);
  }

  // Считает, сколько *.tmp-файлов ОТКРЫТО под дескриптором в момент вызова (R4: не более 2
  // выходных файлов открыто одновременно).
  // Проверка через FileShare.None: если декодер держит файл открытым, kernel не даёт открыть его
  // повторно (нарушение обмена => «открыто»). Это прямо измеряет уязвимость (Windows EPERM на
  // перенос открытого файла), в отличие от подсчёта *.tmp на диске, куда попадают уже закрытые,
  // но ещё не опубликованные файлы.
  // Ограничение: на pure-linux FileShare.None не всегда ловит совместное открытие, поэтому
  // метрика надёжна на kernel-Windows (здесь); для универсальности — аналогично T2, тест «кушает»
  // в первую очередь на windows-latest.
  private static int CountOpenFiles(string root)
  {
    // MINOR-3 (C9 review): a bare catch counted ANY exception as "open" (missing directory, access
    // denied, a third-party sharing violation from AV/indexer under %TEMP%), which could flake T1.
    if (!Directory.Exists(root))
      return 0;

    int open = 0;
    foreach (string f in Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories))
    {
      try
      {
        using var _ = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None);
      }
      catch (IOException) { open++; }
      catch (UnauthorizedAccessException) { open++; }
    }
    return open;
  }

  private sealed class CollectingFileProgress(Action<string> onReport) : IProgress<string>
  {
    public void Report(string value) => onReport(value);
  }

  // Fixture: a VALID archive produced by the project writer, then the declared unpack size in the
  // raw next-header is lowered, keeping the header length identical (3-byte encoding -> 3-byte
  // encoding) so only the two CRCs need recomputing. This avoids hand-building a header that the
  // reader might reject for unrelated structural reasons.
  private static byte[] Build7zSingleLzma2Folder(ulong declaredUnpackSize, string fileName)
  {
    byte[] plain = new byte[256 * 1024];
    using var ms = new MemoryStream();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildLzma2ArchiveToStream([new SevenZipStreamingEntry(fileName, plain.LongLength, () => new MemoryStream(plain))], ms, 1 << 20));
    byte[] archive = ms.ToArray();

    // Read the start header to locate the next header.
    Assert.Equal(SevenZipSignatureHeader.ReadResult.Ok,
        SevenZipSignatureHeader.TryRead(archive.AsSpan(0, SevenZipSignatureHeader.TotalSize), out var sigHeader));
    long nhOffset = SevenZipSignatureHeader.TotalSize + (long)sigHeader.NextHeaderOffset;
    int nhSize = (int)sigHeader.NextHeaderSize;
    byte[] nh = archive.AsSpan((int)nhOffset, nhSize).ToArray();

    // Find the 3-byte encoding of the real size (262144 = C4 00 00) and replace it with a 3-byte
    // encoding of 16, keeping the header length identical. 7z numbers are NOT varint: the leading
    // ones of the first byte count the extra LITTLE-ENDIAN bytes (SevenZipEncodedUInt64.cs:44-83),
    // so 16 in 3-byte form is C0 10 00, not C0 00 10 (which would be 4096).
    byte[] from = [0xC4, 0x00, 0x00];
    byte[] to = [0xC0, 0x10, 0x00];
    int hits = 0;
    for (int i = 0; i + 3 <= nh.Length; i++)
    {
      if (nh[i] == from[0] && nh[i + 1] == from[1] && nh[i + 2] == from[2])
      {
        nh[i] = to[0]; nh[i + 1] = to[1]; nh[i + 2] = to[2];
        hits++;
      }
    }
    Assert.Equal(1, hits); // exactly one declared-size field must be patched

    nh.CopyTo(archive.AsSpan((int)nhOffset));
    uint nhCrc = Crc32.Compute(nh);
    var newSig = sigHeader with { NextHeaderCrc = nhCrc };
    newSig = newSig with { StartHeaderCrc = Crc32.Compute(newSig.GetStartHeaderBytes()) };
    Span<byte> sigBuf = stackalloc byte[SevenZipSignatureHeader.TotalSize];
    newSig.Write(sigBuf);
    sigBuf.CopyTo(archive.AsSpan(0));
    return archive;
  }


}
