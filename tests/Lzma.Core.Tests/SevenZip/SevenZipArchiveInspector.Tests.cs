using System.Runtime.CompilerServices;

using Lzma.Core.Checksums;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

public sealed class SevenZipArchiveInspectorTests
{
  [Fact]
  public void TryDescribeMethods_Bcj2Lzma2Архив_ПеречисляетBcj2ИLzma2()
  {
    byte[] archive = ReadTestData("bcj2_x86_lzma2_d1m_mhc_off.7z");

    bool ok = SevenZipArchiveInspector.TryDescribeMethods(archive, password: null, out string description);

    Assert.True(ok);
    Assert.Contains("BCJ2", description);
    Assert.Contains("LZMA2", description);
  }

  [Fact]
  public void TryDescribeMethods_AesАрхив_ПеречисляетAes()
  {
    byte[] archive = ReadTestData("aes_lzma2_singlefile_pwd_mhe_off.7z");

    bool ok = SevenZipArchiveInspector.TryDescribeMethods(
        archive, password: "LzmaSharp-AES-Stage15", out string description);

    Assert.True(ok);
    Assert.Contains("AES-256", description);
  }

  [Fact]
  public void TryDescribeMethods_CopyАрхив_ПеречисляетCopy()
  {
    byte[] archive = ReadTestData("hello_copy_mhc_off.7z");

    bool ok = SevenZipArchiveInspector.TryDescribeMethods(archive, password: null, out string description);

    Assert.True(ok);
    Assert.Contains("Copy", description);
  }

  [Fact]
  public void TryDescribeMethods_МноготомныйТом_СообщаетЧтоЗаголовокНеРазобран()
  {
    // Первый том многотомного архива — заголовок не разбирается из одного куска.
    byte[] volume = ReadTestData("hello_copy_split_v10k_mhc_off.7z.001");

    bool ok = SevenZipArchiveInspector.TryDescribeMethods(volume, password: null, out string description);

    Assert.False(ok);
    Assert.Contains("заголовок не разобран", description);
  }

  // m6 design review M5: positional null and the default literal are exactly the call forms that
  // become ambiguous (CS0121) if a same-arity options overload is ever added next to the string?
  // one. The existing tests use the NAMED argument password: null, which disambiguates and therefore
  // cannot catch that breakage. This test exists for compilation, not for runtime behaviour.
  [Fact]
  public void TryDescribeMethods_PositionalNullLiteral_StillCompiles()
  {
    byte[] archive = ReadTestData("hello_copy_mhc_off.7z");

    Assert.True(SevenZipArchiveInspector.TryDescribeMethods(archive, null, out string d1));
    Assert.True(SevenZipArchiveInspector.TryDescribeMethods(archive, default, out string d2));
    Assert.Contains("Copy", d1);
    Assert.Contains("Copy", d2);
  }

  // m6: the inspection route must honour a raised codec-buffer limit when the HEADER itself is
  // compressed with a > 1 GiB dictionary. Fixture is hand-built because SevenZipArchiveWriter never
  // writes EncodedHeader, and real *_mhc.7z fixtures use a small header dictionary.
  //
  // NOT marked HeavyAlloc on purpose: the packed header stream is ONLY the LZMA2 end marker (0x00),
  // so the decoder finishes without ever creating the LZMA1 decoder / allocating the 1.5 GiB
  // dictionary. Replacing the end marker with a Copy or LZMA chunk WOULD allocate 1.5 GiB
  // (Lzma2IncrementalDecoder creates _lzma for a Copy chunk) and turn this into a HeavyAlloc test.
  [Fact]
  public void TryDescribeMethods_OptionsOverload_RaisesCodecBufferLimitForCompressedHeader()
  {
    byte[] archive = BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly();

    // Default policy: RES-003 refuses the 1.5 GiB dictionary before any allocation.
    Assert.False(SevenZipArchiveInspector.TryDescribeMethods(archive, null, out string byDefault));
    Assert.Contains("(NotSupported)", byDefault);

    // Raised limit: the policy no longer blocks. The refusal now has a different cause (the packed
    // header stream holds only an end marker, so the declared unpack size is never reached).
    var raised = new SevenZipDecodeOptions { MaxCodecBufferBytes = int.MaxValue };
    Assert.False(SevenZipArchiveInspector.TryDescribeMethods(archive, null, raised, out string withRaised));
    Assert.DoesNotContain("(NotSupported)", withRaised);

    // The three-argument convenience overload keeps the default policy.
    Assert.False(SevenZipArchiveInspector.TryDescribeMethods(archive, null, out string legacy));
    Assert.Equal(byDefault, legacy);
  }

  // m6 design review M2: supplying the password both as the parameter and inside options is a
  // conflict surfaced through the public route, not a silent priority.
  [Fact]
  public void TryDescribeMethods_PasswordInParameterAndOptions_Throws()
  {
    byte[] archive = ReadTestData("hello_copy_mhc_off.7z");
    using SevenZipPassword password = SevenZipPassword.FromString("m6");
    var options = new SevenZipDecodeOptions { Password = password };

    Assert.Throws<ArgumentException>(() =>
        SevenZipArchiveInspector.TryDescribeMethods(archive, "m6", options, out _));
  }

  [Fact]
  public void TryDescribeMethods_NullOptions_Throws()
  {
    byte[] archive = ReadTestData("hello_copy_mhc_off.7z");

    Assert.Throws<ArgumentNullException>(() =>
        SevenZipArchiveInspector.TryDescribeMethods(archive, null, null!, out _));
  }

  // m6 follow-up: when the codec-buffer limit is what refused, the diagnostic must name that cause.
  // The previous wording pointed only at multi-volume/truncated archives and sent the user the wrong
  // way. The result code alone cannot distinguish the causes (all arrive as NotSupported), so the
  // message lists them; this test pins that the actionable one is present. The existing multi-volume
  // test keeps passing because the "заголовок не разобран" substring is preserved.
  [Fact]
  public void TryDescribeMethods_CodecBufferLimitRefusal_NamesTheLimitInDiagnostic()
  {
    byte[] archive = BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly();

    Assert.False(SevenZipArchiveInspector.TryDescribeMethods(archive, null, out string description));
    Assert.Contains("заголовок не разобран", description);
    Assert.Contains("(NotSupported)", description);
    Assert.Contains("предел буфера кодека", description);
  }

  // Hand-built archive: [SignatureHeader][packed header stream = single LZMA2 end marker][EncodedHeader].
  // The header folder is LZMA2 with properties byte 37 => 1.5 GiB dictionary (> 1 GiB policy, but
  // <= int.MaxValue so the representability guard passes and the POLICY is what refuses).
  private static byte[] BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly()
  {
    byte[] packedHeaderStream = [0x00]; // LZMA2 end marker only — no dictionary allocation
    const ulong declaredUnpackSize = 16; // never reached: the stream decodes to zero bytes

    List<byte> h =
    [
        SevenZipNid.EncodedHeader,
        SevenZipNid.PackInfo,
    ];
    WriteU64(h, 0);  // PackPos
    WriteU64(h, 1);  // NumPackStreams
    h.Add(SevenZipNid.Size);
    WriteU64(h, (ulong)packedHeaderStream.Length);
    h.Add(SevenZipNid.End); // End PackInfo

    h.Add(SevenZipNid.UnpackInfo);
    h.Add(SevenZipNid.Folder);
    WriteU64(h, 1); // NumFolders
    h.Add(0);       // External = 0
    WriteU64(h, 1); // NumCoders
    h.Add(0b0010_0001); // LZMA2 method id, properties size 1
    h.Add(0x21);
    h.Add(1);
    h.Add(37);      // properties byte 37 => 1.5 GiB dictionary
    h.Add(SevenZipNid.CodersUnpackSize);
    WriteU64(h, declaredUnpackSize);
    h.Add(SevenZipNid.End); // End UnpackInfo

    h.Add(SevenZipNid.SubStreamsInfo);
    h.Add(SevenZipNid.NumUnpackStream);
    WriteU64(h, 1);
    h.Add(SevenZipNid.End); // End SubStreamsInfo
    h.Add(SevenZipNid.End); // End StreamsInfo

    byte[] outerNextHeader = [.. h];

    var sig = new SevenZipSignatureHeader(
        NextHeaderOffset: (ulong)packedHeaderStream.Length,
        NextHeaderSize: (ulong)outerNextHeader.Length,
        NextHeaderCrc: Crc32.Compute(outerNextHeader));

    byte[] sigBytes = new byte[SevenZipSignatureHeader.TotalSize];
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
    var r = SevenZipEncodedUInt64.TryWrite(value, tmp, out int written);
    Assert.Equal(SevenZipEncodedUInt64.WriteResult.Ok, r);

    for (int i = 0; i < written; i++)
      dst.Add(tmp[i]);
  }

  private static byte[] ReadTestData(string fileName, [CallerFilePath] string caller = "")
  {
    string dir = Path.GetDirectoryName(caller)!;
    string path = Path.GetFullPath(Path.Combine(dir, "TestData/Real/", fileName));
    return File.ReadAllBytes(path);
  }
}
