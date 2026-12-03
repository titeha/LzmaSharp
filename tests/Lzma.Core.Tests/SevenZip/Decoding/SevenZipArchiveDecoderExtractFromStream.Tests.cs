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

  private sealed class CollectingProgress(Action<SevenZipProgress> onReport) : IProgress<SevenZipProgress>
  {
    public void Report(SevenZipProgress value) => onReport(value);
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
