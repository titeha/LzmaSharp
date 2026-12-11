using System.Buffers.Binary;
using System.Text;
using Lzma.Core.Checksums;
using Lzma.Core.SevenZip;
using Xunit;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Частичное извлечение 7z (предикат shouldExtract): на диск пишутся только выбранные записи. Solid-folder
/// декодируется целиком, но невыбранные подпотоки уходят в Stream.Null; folder без выбранных не декодируется.
/// </summary>
public sealed class SevenZipArchiveDecoderPartialExtractTests
{
  private static string NewTempDir() => Path.Combine(Path.GetTempPath(), "lzs-partial-" + Guid.NewGuid().ToString("N"));

  private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

  private static byte[] BuildLzma2(params (string Name, byte[] Data)[] files)
  {
    var entries = files.Select(f => new SevenZipArchiveWriterEntry(f.Name, f.Data)).ToArray();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildArchive(entries, SevenZipWriterCompressionMethod.Lzma2, out byte[] bytes));
    return bytes;
  }

  private static byte[] BuildSolid(params (string Name, byte[] Data)[] files)
  {
    var entries = files.Select(f => new SevenZipStreamingEntry(f.Name, f.Data.Length, () => new MemoryStream(f.Data))).ToArray();
    using var ms = new MemoryStream();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildLzma2SolidArchiveToStream(entries, ms, 1 << 20));
    return ms.ToArray();
  }

  private static void ExtractPartialSpan(byte[] archive, Func<string, bool> filter, string dest)
      => Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectory(
          archive, SevenZipDecodeOptions.Default, dest, overwrite: false, out _, null, default, null, filter));

  private static void Run(byte[] archive, Func<string, bool> filter, Action<string> assert)
  {
    string dest = NewTempDir();
    try { ExtractPartialSpan(archive, filter, dest); assert(dest); }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true); }
  }

  [Fact]
  public void Solid_ИзвлекаетТолькоВыбранные_ОстальныеВNull()
  {
    byte[] a = Text("first file content"), b = Text("SECOND file — selected"), c = Text("third file content");
    byte[] archive = BuildSolid(("a.txt", a), ("b.txt", b), ("c.txt", c));

    Run(archive, name => name == "b.txt", dest =>
    {
      Assert.True(File.Exists(Path.Combine(dest, "b.txt")));
      Assert.Equal(b, File.ReadAllBytes(Path.Combine(dest, "b.txt")));
      Assert.False(File.Exists(Path.Combine(dest, "a.txt")));
      Assert.False(File.Exists(Path.Combine(dest, "c.txt")));
    });
  }

  [Fact]
  public void Solid_ВыборНесколькихИзСередины()
  {
    byte[] a = Text("AAAA"), b = Text("BBBB"), c = Text("CCCC"), d = Text("DDDD");
    byte[] archive = BuildSolid(("a", a), ("b", b), ("c", c), ("d", d));
    var pick = new HashSet<string> { "b", "d" };

    Run(archive, pick.Contains, dest =>
    {
      Assert.Equal(b, File.ReadAllBytes(Path.Combine(dest, "b")));
      Assert.Equal(d, File.ReadAllBytes(Path.Combine(dest, "d")));
      Assert.False(File.Exists(Path.Combine(dest, "a")));
      Assert.False(File.Exists(Path.Combine(dest, "c")));
    });
  }

  [Fact]
  public void NonSolid_ПропускаетFolderБезВыбранных()
  {
    byte[] archive = BuildLzma2(("a.txt", Text("alpha")), ("b.txt", Text("bravo")), ("c.txt", Text("charlie")));

    Run(archive, name => name == "a.txt", dest =>
    {
      Assert.Equal(Text("alpha"), File.ReadAllBytes(Path.Combine(dest, "a.txt")));
      Assert.False(File.Exists(Path.Combine(dest, "b.txt")));
      Assert.False(File.Exists(Path.Combine(dest, "c.txt")));
    });
  }

  [Fact]
  public void ВыборПапки_ИзвлекаетПоддерево()
  {
    byte[] x = Text("doc x"), y = Text("doc y"), z = Text("other z");
    byte[] archive = BuildSolid(("docs/x.txt", x), ("docs/y.txt", y), ("other/z.txt", z));

    Run(archive, name => name.StartsWith("docs/", StringComparison.Ordinal), dest =>
    {
      Assert.Equal(x, File.ReadAllBytes(Path.Combine(dest, "docs", "x.txt")));
      Assert.Equal(y, File.ReadAllBytes(Path.Combine(dest, "docs", "y.txt")));
      Assert.False(File.Exists(Path.Combine(dest, "other", "z.txt")));
      Assert.False(Directory.Exists(Path.Combine(dest, "other")));
    });
  }

  [Fact]
  public void ФильтрВсегдаИстина_ИзвлекаетВсё_КакБезФильтра()
  {
    byte[] a = Text("one"), b = Text("two");
    byte[] archive = BuildSolid(("a", a), ("b", b));

    Run(archive, _ => true, dest =>
    {
      Assert.Equal(a, File.ReadAllBytes(Path.Combine(dest, "a")));
      Assert.Equal(b, File.ReadAllBytes(Path.Combine(dest, "b")));
    });
  }

  [Fact]
  public void НичегоНеВыбрано_НичегоНеПишет_НоOk()
  {
    byte[] archive = BuildSolid(("a", Text("x")), ("b", Text("y")));
    Run(archive, _ => false, dest =>
    {
      Assert.False(File.Exists(Path.Combine(dest, "a")));
      Assert.False(File.Exists(Path.Combine(dest, "b")));
    });
  }

  [Fact]
  public void Stream_ЧастичноеИзвлечениеИзФайла()
  {
    // Потоковый writer пишет одиночные LZMA2-folder-ы (по файлу) → stream-извлечение их поддерживает.
    var entries = new[]
    {
        new SevenZipStreamingEntry("keep.txt", 5, () => new MemoryStream(Text("keep!"))),
        new SevenZipStreamingEntry("drop.txt", 5, () => new MemoryStream(Text("drop!"))),
    };
    using var archiveMs = new MemoryStream();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildLzma2ArchiveToStream(entries, archiveMs, 1 << 20));
    archiveMs.Position = 0;

    string dest = NewTempDir();
    try
    {
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          archiveMs, SevenZipDecodeOptions.Default, dest, overwrite: false, null, default, null,
          name => name == "keep.txt"));

      Assert.Equal(Text("keep!"), File.ReadAllBytes(Path.Combine(dest, "keep.txt")));
      Assert.False(File.Exists(Path.Combine(dest, "drop.txt")));
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true); }
  }

  // T1b: multi-substream coverage that did not exist before (B2). A solid LZMA2 folder with >=3
  // substreams extracted via the STREAM path. This is the test that would catch the closure-over-the
  // for-loop-variable bug (B2): with that bug N-1 staged files never open, segment 0's bytes land in
  // the last file, and publication throws -> the extracted files would be missing/truncated.
  [Fact]
  public void Solid_MultiSubstream_StreamPath_AllByteEqual()
  {
    byte[] a = Text("alpha payload"), b = Text("beta payload selected"), c = Text("gamma payload"), d = Text("delta payload");
    byte[] archive = BuildSolid(("a", a), ("b", b), ("c", c), ("d", d));

    string dest = NewTempDir();
    try
    {
      using var archiveMs = new MemoryStream(archive, writable: false);
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          archiveMs, SevenZipDecodeOptions.Default, dest, overwrite: false));

      Assert.Equal(a, File.ReadAllBytes(Path.Combine(dest, "a")));
      Assert.Equal(b, File.ReadAllBytes(Path.Combine(dest, "b")));
      Assert.Equal(c, File.ReadAllBytes(Path.Combine(dest, "c")));
      Assert.Equal(d, File.ReadAllBytes(Path.Combine(dest, "d")));
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true); }
  }

  // T1b: partial extract with N>1 SELECTED and >=1 UNSELECTED substream in the SAME folder. The
  // selected files are byte-equal and the unselected ones do not exist.
  // HONEST SCOPE (C9 review MAJOR-2): this does NOT pin R4 end-to-end. The reviewer disabled CRC
  // validation for fixed targets in a scratch copy and this test stayed green; only the writer-level
  // T0_StreamNull_CrcStillValidated_R4 catches that. The caller-side R4 regression is covered by
  // Solid_UnselectedSubstreamCrcCorrupted_StreamPath_InvalidData below (T4-2).
  [Fact]
  public void Solid_MixedSelection_StreamPath_SelectedByteEqual_UnselectedAbsent()
  {
    byte[] a = Text("first"), b = Text("second"), c = Text("third"), d = Text("fourth");
    byte[] archive = BuildSolid(("a", a), ("b", b), ("c", c), ("d", d));

    string dest = NewTempDir();
    try
    {
      using var archiveMs = new MemoryStream(archive, writable: false);
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          archiveMs, SevenZipDecodeOptions.Default, dest, overwrite: false,
          null, default, null, name => name == "b" || name == "d"));

      Assert.Equal(b, File.ReadAllBytes(Path.Combine(dest, "b")));
      Assert.Equal(d, File.ReadAllBytes(Path.Combine(dest, "d")));
      Assert.False(File.Exists(Path.Combine(dest, "a")));
      Assert.False(File.Exists(Path.Combine(dest, "c")));
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true); }
  }

  // T4-2 (C9 review follow-up): caller-side R4 regression. The declared CRC of an UNSELECTED
  // substream is corrupted, so the folder still decodes and the selected files are still routed to
  // disk, but the Stream.Null segment must fail its CRC check and the whole extraction must refuse
  // with InvalidData. Both header CRCs are recomputed after the edit, so the refusal cannot come
  // from a signature/NextHeader guard — only from the substream CRC check in the caller
  // (SevenZipArchiveDecoder: routing.CrcMismatch). The untouched control proves the fixture is valid.
  [Fact]
  public void Solid_UnselectedSubstreamCrcCorrupted_StreamPath_InvalidData()
  {
    byte[] a = Text("alpha payload"), b = Text("beta payload selected"), c = Text("gamma payload"), d = Text("delta payload");
    byte[][] data = [a, b, c, d];
    byte[] archive = BuildSolid(("a", a), ("b", b), ("c", c), ("d", d));

    string control = NewTempDir();
    try
    {
      using var controlMs = new MemoryStream(archive, writable: false);
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          controlMs, SevenZipDecodeOptions.Default, control, overwrite: false,
          null, default, null, name => name == "b" || name == "d"));
      Assert.Equal(b, File.ReadAllBytes(Path.Combine(control, "b")));
      Assert.Equal(d, File.ReadAllBytes(Path.Combine(control, "d")));
    }
    finally { if (Directory.Exists(control)) Directory.Delete(control, recursive: true); }

    // Corrupt the declared CRC of "a" (index 0) — an UNSELECTED substream routed to Stream.Null.
    byte[] corrupted = CorruptSubstreamCrc(archive, data, corruptIndex: 0);

    string dest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(corrupted, writable: false);
      Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          ms, SevenZipDecodeOptions.Default, dest, overwrite: false,
          null, default, null, name => name == "b" || name == "d"));
    }
    finally { if (Directory.Exists(dest)) Directory.Delete(dest, recursive: true); }
  }

  // Finds the SubStreamsInfo CRC array (kCRC + AllAreDefined=1 + one UINT32 LE per substream),
  // verifies it against the real per-file CRCs, flips one entry, then recomputes NextHeaderCrc and
  // StartHeaderCrc so the archive stays structurally valid and only the declared substream CRC is wrong.
  private static byte[] CorruptSubstreamCrc(byte[] archive, byte[][] fileData, int corruptIndex)
  {
    uint[] expected = fileData.Select(x => Crc32.Compute(x)).ToArray();
    int crcBytes = expected.Length * 4;

    int found = -1;
    for (int i = 0; i + 2 + crcBytes <= archive.Length; i++)
    {
      if (archive[i] != SevenZipNid.Crc || archive[i + 1] != 0x01)
        continue;
      bool match = true;
      for (int k = 0; k < expected.Length; k++)
        if (BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(i + 2 + k * 4, 4)) != expected[k])
        {
          match = false;
          break;
        }
      if (match)
      {
        found = i + 2;
        break;
      }
    }
    Assert.True(found >= 0, "SubStreamsInfo CRC array not found — fixture layout changed.");

    byte[] result = (byte[])archive.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(
        result.AsSpan(found + corruptIndex * 4, 4), expected[corruptIndex] ^ 0xFFFFFFFFu);

    // Signature header: NextHeaderOffset at 12, NextHeaderSize at 20, NextHeaderCrc at 28,
    // StartHeaderCrc at 8 (CRC of bytes 12..31).
    ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(result.AsSpan(12, 8));
    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(result.AsSpan(20, 8));
    int headerStart = SevenZipSignatureHeader.Size + (int)offset;
    BinaryPrimitives.WriteUInt32LittleEndian(
        result.AsSpan(28, 4), Crc32.Compute(result.AsSpan(headerStart, (int)size)));
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), Crc32.Compute(result.AsSpan(12, 20)));
    return result;
  }
}
