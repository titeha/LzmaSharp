using System.Runtime.CompilerServices;

using Lzma.Core.Checksums;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// RH2/RH3: the caller's SevenZipDecodeOptions must reach the compressed-header (EncodedHeader)
/// decoding on the streaming routes. Before RH2 ExtractToDirectoryFromStream validated options but
/// never passed them to ReadHeader, so opt-in did not apply to the header itself.
/// Design: .agent/reports/READHEADER_DESIGN_REVIEW_deepseek-flash.md §6 steps 2-3.
/// </summary>
public sealed class SevenZipStreamingEncodedHeaderOptionsTests
{
  // ExtractToDirectoryFromStream: Default refuses on the 1.5 GiB dictionary (RES-003); a raised
  // codec-buffer limit gets past the policy, so the refusal has a different cause.
  [Fact]
  public void ExtractToDirectoryFromStream_EncodedHeader_OptionsReachHeaderDecoding()
  {
    byte[] archive = BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly();

    string destDefault = NewTempDir();
    string destRaised = NewTempDir();
    try
    {
      using var a = new MemoryStream(archive, writable: false);
      Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          a, SevenZipDecodeOptions.Default, destDefault, overwrite: false));

      var raised = new SevenZipDecodeOptions { MaxCodecBufferBytes = int.MaxValue };
      using var b = new MemoryStream(archive, writable: false);
      var result = SevenZipArchiveDecoder.ExtractToDirectoryFromStream(
          b, raised, destRaised, overwrite: false);

      // The invariant is "the limit no longer blocks"; the exact code depends on the empty output.
      Assert.NotEqual(SevenZipArchiveDecodeResult.NotSupported, result);
    }
    finally
    {
      TryDeleteTree(destDefault);
      TryDeleteTree(destRaised);
    }
  }

  // RH3: the additive options overload must behave like the two-argument form with Default, and a
  // raised limit must get past the header policy.
  [Fact]
  public void ListEntriesFromStream_EncodedHeader_OptionsOverloadReachesHeaderDecoding()
  {
    byte[] archive = BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly();

    using var a = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported,
        SevenZipArchiveDecoder.ListEntriesFromStream(a, out _));

    using var b = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported,
        SevenZipArchiveDecoder.ListEntriesFromStream(b, SevenZipDecodeOptions.Default, out _));

    var raised = new SevenZipDecodeOptions { MaxCodecBufferBytes = int.MaxValue };
    using var c = new MemoryStream(archive, writable: false);
    Assert.NotEqual(SevenZipArchiveDecodeResult.NotSupported,
        SevenZipArchiveDecoder.ListEntriesFromStream(c, raised, out _));
  }

  [Fact]
  public void ListEntriesFromStream_RealMheFixture_OptionsOverloadMatchesTwoArg()
  {
    byte[] archive = ReadTestDataBytes("../TestData/Real/solid_a_empty_b_lzma2_d1m_mhc.7z");

    using var a = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveDecoder.ListEntriesFromStream(a, out SevenZipListedEntry[] twoArg));

    using var b = new MemoryStream(archive, writable: false);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok,
        SevenZipArchiveDecoder.ListEntriesFromStream(b, SevenZipDecodeOptions.Default, out SevenZipListedEntry[] withOptions));

    Assert.NotEmpty(twoArg);
    Assert.Equal(twoArg.Length, withOptions.Length);
    for (int i = 0; i < twoArg.Length; i++)
      Assert.Equal(twoArg[i].Name, withOptions[i].Name);
  }

  [Fact]
  public void ListEntriesFromStream_NullOptions_Throws()
  {
    byte[] archive = ReadTestDataBytes("../TestData/Real/solid_a_empty_b_lzma2_d1m_mhc.7z");
    using var ms = new MemoryStream(archive, writable: false);

    Assert.Throws<ArgumentNullException>(() =>
        SevenZipArchiveDecoder.ListEntriesFromStream(ms, null!, out _));
  }

  // Hand-built archive: [SignatureHeader][packed header stream = single LZMA2 end marker][EncodedHeader].
  // The header folder is LZMA2 with properties byte 37 => 1.5 GiB dictionary (> 1 GiB policy, but
  // <= int.MaxValue so the representability guard passes and the POLICY is what refuses).
  //
  // NOT HeavyAlloc on purpose: the packed header stream is ONLY the LZMA2 end marker (0x00), so the
  // decoder finishes without creating the LZMA1 decoder / allocating the 1.5 GiB dictionary.
  // Replacing the marker with a Copy or LZMA chunk WOULD allocate 1.5 GiB.
  private static byte[] BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly()
  {
    byte[] packedHeaderStream = [0x00];
    const ulong declaredUnpackSize = 16;

    List<byte> h =
    [
        SevenZipNid.EncodedHeader,
        SevenZipNid.PackInfo,
    ];
    WriteU64(h, 0);
    WriteU64(h, 1);
    h.Add(SevenZipNid.Size);
    WriteU64(h, (ulong)packedHeaderStream.Length);
    h.Add(SevenZipNid.End);

    h.Add(SevenZipNid.UnpackInfo);
    h.Add(SevenZipNid.Folder);
    WriteU64(h, 1);
    h.Add(0);
    WriteU64(h, 1);
    h.Add(0b0010_0001); // LZMA2 method id, properties size 1
    h.Add(0x21);
    h.Add(1);
    h.Add(37);          // properties byte 37 => 1.5 GiB dictionary
    h.Add(SevenZipNid.CodersUnpackSize);
    WriteU64(h, declaredUnpackSize);
    h.Add(SevenZipNid.End);

    h.Add(SevenZipNid.SubStreamsInfo);
    h.Add(SevenZipNid.NumUnpackStream);
    WriteU64(h, 1);
    h.Add(SevenZipNid.End);
    h.Add(SevenZipNid.End);

    byte[] outerNextHeader = [.. h];

    var sig = new SevenZipSignatureHeader(
        NextHeaderOffset: (ulong)packedHeaderStream.Length,
        NextHeaderSize: (ulong)outerNextHeader.Length,
        NextHeaderCrc: Crc32.Compute(outerNextHeader));

    byte[] sigBytes = new byte[SevenZipSignatureHeader.Size];
    sig.Write(sigBytes);

    byte[] archive = new byte[sigBytes.Length + packedHeaderStream.Length + outerNextHeader.Length];
    sigBytes.CopyTo(archive, 0);
    packedHeaderStream.CopyTo(archive, sigBytes.Length);
    outerNextHeader.CopyTo(archive, sigBytes.Length + packedHeaderStream.Length);
    return archive;
  }

  private static void WriteU64(List<byte> dst, ulong value)
  {
    Span<byte> tmp = stackalloc byte[10];
    Assert.Equal(SevenZipEncodedUInt64.WriteResult.Ok, SevenZipEncodedUInt64.TryWrite(value, tmp, out int written));
    for (int i = 0; i < written; i++)
      dst.Add(tmp[i]);
  }

  private static string NewTempDir()
      => Path.Combine(Path.GetTempPath(), "lzs-rh2-" + Guid.NewGuid().ToString("N"));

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
    return File.ReadAllBytes(Path.GetFullPath(Path.Combine(dir, relativePathFromSevenZipFolder)));
  }
}
