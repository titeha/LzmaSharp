using System.Buffers.Binary;
using System.Runtime.CompilerServices;

using Lzma.Core.Checksums;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// RH1: streaming ReadHeader must read EncodedHeader (compressed header), with the packed header
/// region bounded BEFORE allocation. Design: .agent/reports/READHEADER_DESIGN_REVIEW_deepseek-flash.md.
/// </summary>
public sealed class SevenZipArchiveStreamReaderEncodedHeaderTests
{
  private const string MheFixture = "../TestData/Real/solid_a_empty_b_lzma2_d1m_mhc.7z";

  // The fixture name is not trusted: assert the in-memory reader really reports EncodedHeader.
  [Fact]
  public void ReadHeader_EncodedHeader_RealFixture_MatchesInMemory()
  {
    byte[] archive = ReadTestDataBytes(MheFixture);

    var inMemory = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, inMemory.Read(archive, out _));
    Assert.Equal(SevenZipNextHeaderKind.EncodedHeader, inMemory.NextHeaderKind);

    using var ms = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveStreamReader.ReadHeader(ms, out SevenZipHeader streamed, out long packedBase));
    Assert.Equal(SevenZipSignatureHeader.Size, packedBase);

    Assert.Equal(inMemory.Header!.Value.FilesInfo.FileCount, streamed.FilesInfo.FileCount);
    Assert.Equal(inMemory.Header.Value.FilesInfo.Names, streamed.FilesInfo.Names);

    // The options overload with Default gives the same result.
    using var ms2 = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveStreamReader.ReadHeader(
        ms2, SevenZipDecodeOptions.Default, out SevenZipHeader viaOptions, out long packedBase2));
    Assert.Equal(packedBase, packedBase2);
    Assert.Equal(streamed.FilesInfo.FileCount, viaOptions.FilesInfo.FileCount);
    Assert.Equal(streamed.FilesInfo.Names, viaOptions.FilesInfo.Names);
  }

  [Fact]
  public void ExtractToDirectoryFromStream_EncodedHeader_RealFixture_BytesEqualInMemory()
  {
    byte[] archive = ReadTestDataBytes(MheFixture);

    string streamDest = NewTempDir();
    string memoryDest = NewTempDir();
    try
    {
      using var ms = new MemoryStream(archive, writable: false);
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          ms, SevenZipDecodeOptions.Default, streamDest, overwrite: false));
      Assert.Equal(SevenZipArchiveDecodeResult.Ok, SevenZipArchiveDecoder.ExtractToDirectory(
          archive, SevenZipDecodeOptions.Default, memoryDest, overwrite: false));

      string[] streamFiles = Directory.GetFiles(streamDest, "*", SearchOption.AllDirectories);
      string[] memoryFiles = Directory.GetFiles(memoryDest, "*", SearchOption.AllDirectories);
      Assert.Equal(memoryFiles.Length, streamFiles.Length);
      Assert.NotEmpty(streamFiles);

      foreach (string memFile in memoryFiles)
      {
        string rel = Path.GetRelativePath(memoryDest, memFile);
        string streamFile = Path.Combine(streamDest, rel);
        Assert.True(File.Exists(streamFile), $"{rel} must exist on the streaming route");
        Assert.Equal(File.ReadAllBytes(memFile), File.ReadAllBytes(streamFile));
      }
    }
    finally
    {
      TryDeleteTree(streamDest);
      TryDeleteTree(memoryDest);
    }
  }

  // The in-memory guard "packPos > int.MaxValue" must NOT be copied to the streaming route: the
  // region is read at a long offset and handed to the decoder already sliced with PackPos = 0.
  // In every measured real fixture the header's packed region sits at the END of the packed area,
  // so a legitimate archive over 2 GiB has packPos beyond int.MaxValue. A sparse stream keeps this
  // test cheap: no multi-gigabyte allocation.
  [Fact]
  public void ReadHeader_EncodedHeader_HighPackPosBeyondIntMax_Ok()
  {
    byte[] innerHeader = [SevenZipNid.Header, SevenZipNid.End];
    const long packPos = (long)int.MaxValue + 100;
    long packSize = innerHeader.Length;
    long nextHeaderPos = SevenZipSignatureHeader.Size + packPos + packSize;

    byte[] nextHeader = BuildEncodedHeaderNextHeader((ulong)packPos, (ulong)packSize, (ulong)innerHeader.Length);
    long length = nextHeaderPos + nextHeader.Length;

    using var stream = new SparseArchiveStream(length,
        (0, SignatureBytes((ulong)(nextHeaderPos - SevenZipSignatureHeader.Size), (ulong)nextHeader.Length, nextHeader)),
        (SevenZipSignatureHeader.Size + packPos, innerHeader),
        (nextHeaderPos, nextHeader));

    long before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveStreamReader.ReadHeader(stream, out SevenZipHeader header, out long packedBase));
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.Equal(SevenZipSignatureHeader.Size, packedBase);
    // The inner header is the empty archive [Header, End]: parsing it proves the region was decoded.
    Assert.Equal(0UL, header.FilesInfo.FileCount);
    // Allocation must follow packSize (2 bytes), not packPos (~2 GiB).
    Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes — packPos drove the allocation");
  }

  // The packed-region limit must refuse BEFORE allocating and BEFORE reading the region. A small
  // explicit option keeps this cheap even in RED (4 MiB, not ~1 GiB), so it is NOT HeavyAlloc.
  [Fact]
  public void ReadHeader_EncodedHeader_PackedRegionOverLimit_RefusedBeforeAllocation()
  {
    const uint packSize = 4u << 20; // 4 MiB claimed
    const long packPos = 64;
    long nextHeaderPos = SevenZipSignatureHeader.Size + packPos + packSize;

    byte[] nextHeader = BuildEncodedHeaderNextHeader((ulong)packPos, packSize, packSize);
    long length = nextHeaderPos + nextHeader.Length;

    using var stream = new SparseArchiveStream(length,
        (0, SignatureBytes((ulong)(nextHeaderPos - SevenZipSignatureHeader.Size), (ulong)nextHeader.Length, nextHeader)),
        (nextHeaderPos, nextHeader));
    // The packed region is deliberately NOT served: reading it must not happen at all.
    stream.ForbidRange(SevenZipSignatureHeader.Size + packPos, packSize);

    var lowered = new SevenZipDecodeOptions { MaxInMemoryFolderUnpackBytes = 1 << 20 };

    long before = GC.GetAllocatedBytesForCurrentThread();
    var result = SevenZipArchiveStreamReader.ReadHeader(stream, lowered, out _, out _);
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, result);
    Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes — refusal came after allocation");
    Assert.False(stream.ForbiddenRangeTouched, "the packed region was read despite the refusal");
  }

  // Containment must be checked against the PACKED AREA length (nextHeaderPos - 32), the exact
  // equivalent of in-memory PackedStreams.Length — not against archive.Length. Otherwise an untrusted
  // header could point into the next-header region and the two routes would disagree on the same
  // archive. Discriminating by result code: correct containment gives InvalidData, while checking
  // against archive.Length lets the claim through to the int-representability guard (NotSupported).
  // A sparse stream keeps it cheap; the refusal happens before any allocation.
  [Fact]
  public void ReadHeader_EncodedHeader_RegionBeyondPackedArea_InvalidDataNotNotSupported()
  {
    const long packPos = 0;
    const ulong packSize = 2147483648UL; // 2 GiB: beyond int.MaxValue, but inside a 4 GiB file
    const long packedAreaLength = 64;
    long nextHeaderPos = SevenZipSignatureHeader.Size + packedAreaLength;

    byte[] nextHeader = BuildEncodedHeaderNextHeader(packPos, packSize, packSize);
    // Declared file length is far larger than the packed area, so a containment check against
    // archive.Length would accept the claim.
    long length = 4L << 30;

    using var stream = new SparseArchiveStream(length,
        (0, SignatureBytes((ulong)(nextHeaderPos - SevenZipSignatureHeader.Size), (ulong)nextHeader.Length, nextHeader)),
        (nextHeaderPos, nextHeader));

    long before = GC.GetAllocatedBytesForCurrentThread();
    var result = SevenZipArchiveStreamReader.ReadHeader(stream, out _, out _);
    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, result);
    Assert.True(allocated < 1024 * 1024, $"allocated {allocated} bytes — refusal came after allocation");
  }

  [Fact]
  public void ReadHeader_OptionsOverload_NullOptions_Throws()
  {
    byte[] archive = ReadTestDataBytes(MheFixture);
    using var ms = new MemoryStream(archive, writable: false);

    Assert.Throws<ArgumentNullException>(() =>
        SevenZipArchiveStreamReader.ReadHeader(ms, null!, out _, out _));
  }

  // Compile guard: the existing three-argument call forms must keep compiling next to the new
  // four-argument overload (different arity, so no CS0121 — measured by the design review).
  [Fact]
  public void ReadHeader_ExistingThreeArgCallForms_StillCompile()
  {
    byte[] archive = ReadTestDataBytes("../TestData/Real/hello_copy_mhc_off.7z");

    using var a = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveStreamReader.ReadHeader(a, out SevenZipHeader h1, out long b1));

    using var b = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveStreamReader.ReadHeader(archive: b, header: out SevenZipHeader h2, packedBaseOffset: out long b2));

    using var c = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveStreamReader.ReadHeader(c, options: SevenZipDecodeOptions.Default, out SevenZipHeader h3, out long b3));

    Assert.Equal(b1, b2);
    Assert.Equal(b1, b3);
    Assert.Equal(SevenZipSignatureHeader.Size, b1);
    Assert.Equal(h1.FilesInfo.FileCount, h2.FilesInfo.FileCount);
    Assert.Equal(h1.FilesInfo.FileCount, h3.FilesInfo.FileCount);
  }

  // EncodedHeader next-header with a single Copy coder: the packed region IS the plain inner header,
  // so no dictionary is allocated and the fixture stays cheap.
  private static byte[] BuildEncodedHeaderNextHeader(ulong packPos, ulong packSize, ulong unpackSize)
  {
    List<byte> h =
    [
        SevenZipNid.EncodedHeader,
        SevenZipNid.PackInfo,
    ];
    WriteU64(h, packPos);
    WriteU64(h, 1); // NumPackStreams
    h.Add(SevenZipNid.Size);
    WriteU64(h, packSize);
    h.Add(SevenZipNid.End); // End PackInfo

    h.Add(SevenZipNid.UnpackInfo);
    h.Add(SevenZipNid.Folder);
    WriteU64(h, 1); // NumFolders
    h.Add(0);       // External = 0
    WriteU64(h, 1); // NumCoders
    h.Add(0x01);    // flags: method id size 1, no attributes
    h.Add(0x00);    // Copy method id
    h.Add(SevenZipNid.CodersUnpackSize);
    WriteU64(h, unpackSize);
    h.Add(SevenZipNid.End); // End UnpackInfo

    h.Add(SevenZipNid.SubStreamsInfo);
    h.Add(SevenZipNid.NumUnpackStream);
    WriteU64(h, 1);
    h.Add(SevenZipNid.End); // End SubStreamsInfo
    h.Add(SevenZipNid.End); // End StreamsInfo

    return [.. h];
  }

  private static byte[] SignatureBytes(ulong nextHeaderOffset, ulong nextHeaderSize, byte[] nextHeader)
  {
    var sig = new SevenZipSignatureHeader(
        NextHeaderOffset: nextHeaderOffset,
        NextHeaderSize: nextHeaderSize,
        NextHeaderCrc: Crc32.Compute(nextHeader));
    byte[] bytes = new byte[SevenZipSignatureHeader.Size];
    sig.Write(bytes);
    return bytes;
  }

  private static void WriteU64(List<byte> dst, ulong value)
  {
    Span<byte> tmp = stackalloc byte[10];
    Assert.Equal(SevenZipEncodedUInt64.WriteResult.Ok, SevenZipEncodedUInt64.TryWrite(value, tmp, out int written));
    for (int i = 0; i < written; i++)
      dst.Add(tmp[i]);
  }

  // Seekable stream of a declared (possibly huge) length that serves only the listed segments and
  // zeros elsewhere. Lets a test place the header's packed region beyond int.MaxValue without
  // allocating gigabytes. Optionally forbids a range and records whether it was read.
  private sealed class SparseArchiveStream(long length, params (long Offset, byte[] Data)[] segments) : Stream
  {
    private readonly (long Offset, byte[] Data)[] _segments = segments;
    private long _position;
    private long _forbiddenStart = -1;
    private long _forbiddenLength;

    public bool ForbiddenRangeTouched { get; private set; }

    public void ForbidRange(long start, long length)
    {
      _forbiddenStart = start;
      _forbiddenLength = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
      get => _position;
      set => _position = value;
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
      if (_position >= length)
        return 0;

      int toRead = (int)Math.Min(count, length - _position);
      if (_forbiddenStart >= 0 && _position < _forbiddenStart + _forbiddenLength && _position + toRead > _forbiddenStart)
        ForbiddenRangeTouched = true;

      Array.Clear(buffer, offset, toRead);
      foreach ((long segOffset, byte[] data) in _segments)
      {
        long segEnd = segOffset + data.Length;
        long from = Math.Max(_position, segOffset);
        long until = Math.Min(_position + toRead, segEnd);
        if (until > from)
          Array.Copy(data, from - segOffset, buffer, offset + (from - _position), (int)(until - from));
      }

      _position += toRead;
      return toRead;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
      _position = origin switch
      {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        SeekOrigin.End => length + offset,
        _ => throw new ArgumentOutOfRangeException(nameof(origin)),
      };
      return _position;
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
  }

  private static string NewTempDir()
      => Path.Combine(Path.GetTempPath(), "lzs-rh1-" + Guid.NewGuid().ToString("N"));

  private static void TryDeleteTree(string path)
  {
    try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
  }

  private static byte[] ReadTestDataBytes(
      string relativePathFromSevenZipFolder,
      [CallerFilePath] string callerFile = "")
  {
    string dir = Path.GetDirectoryName(callerFile)!;
    string fullPath = Path.GetFullPath(Path.Combine(dir, relativePathFromSevenZipFolder));
    return File.ReadAllBytes(fullPath);
  }
}
