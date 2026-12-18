using System.Runtime.CompilerServices;

using Lzma.Core.SevenZip;
using Lzma.Ui.Services;

namespace Lzma.Ui.Tests;

/// <summary>
/// UI1: the read route must accept explicitly raised memory limits and pass BOTH of them to the
/// core together with the password. Owner decision В2 (explicit-choice dialog), priority B.
/// Before this step LzmaArchiveService.WithOptions built Default/WithPassword internally, so the
/// public opt-in limits shipped in 1.4.0 were unreachable from the application.
/// </summary>
public sealed class LzmaArchiveServiceReadLimitsTests
{
  private static readonly LzmaArchiveService Service = new();

  // Default policy refuses the 1.5 GiB dictionary; a raised codec-buffer limit gets past it.
  [Fact]
  public async Task OpenAsync_RaisedCodecBufferLimit_ReachesCore()
  {
    byte[] archive = BuildEncodedHeaderArchive_Lzma2Properties37_EndMarkerOnly();

    ArchiveOpenOutcome byDefault = await Service.OpenAsync(archive, password: null);
    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, byDefault.Result);

    ArchiveOpenOutcome raised = await Service.OpenAsync(
        archive, password: null, maxCodecBufferBytes: int.MaxValue, maxInMemoryFolderUnpackBytes: null);
    Assert.NotEqual(SevenZipArchiveDecodeResult.NotSupported, raised.Result);
  }

  // The second knob must reach the core too: a lowered folder-unpack limit refuses an ordinary
  // small archive whose declared unpack size exceeds it.
  [Fact]
  public async Task OpenAsync_LoweredFolderUnpackLimit_ReachesCore()
  {
    byte[] archive = ReadRealArchive("hello_copy_mhc_off.7z");

    ArchiveOpenOutcome normal = await Service.OpenAsync(archive, password: null);
    Assert.Equal(SevenZipArchiveDecodeResult.Ok, normal.Result);

    ArchiveOpenOutcome lowered = await Service.OpenAsync(
        archive, password: null, maxCodecBufferBytes: null, maxInMemoryFolderUnpackBytes: 1);
    Assert.Equal(SevenZipArchiveDecodeResult.NotSupported, lowered.Result);
  }

  // Null limits must behave exactly like the two-argument overload (default policy unchanged).
  [Fact]
  public async Task OpenAsync_NullLimits_MatchTwoArgOverload()
  {
    byte[] archive = ReadRealArchive("solid_a_empty_b_lzma2_d1m_mhc.7z");

    ArchiveOpenOutcome twoArg = await Service.OpenAsync(archive, password: null);
    ArchiveOpenOutcome fourArg = await Service.OpenAsync(archive, null, null, null);

    Assert.Equal(twoArg.Result, fourArg.Result);
    Assert.Equal(twoArg.Entries.Length, fourArg.Entries.Length);
  }

  // A wrong password must still be rejected when limits are raised — raising a limit must not
  // silently accept a bad password.
  [Fact]
  public async Task OpenAsync_RaisedLimits_WrongPasswordStillRejected()
  {
    byte[] archive = ReadRealArchive("aes_lzma2_multifile_pwd_mhe_on.7z");

    ArchiveOpenOutcome outcome = await Service.OpenAsync(
        archive, "definitely-wrong-password", int.MaxValue, int.MaxValue);

    Assert.NotEqual(SevenZipArchiveDecodeResult.Ok, outcome.Result);
  }

  // Hand-built: [SignatureHeader][packed header stream = single LZMA2 end marker][EncodedHeader].
  // LZMA2 properties byte 37 => 1.5 GiB dictionary (> 1 GiB policy, <= int.MaxValue so the
  // representability guard passes and the POLICY refuses). NOT HeavyAlloc: the end marker does not
  // create the LZMA1 decoder, so the 1.5 GiB dictionary is never allocated.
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
    h.Add(0b0010_0001);
    h.Add(0x21);
    h.Add(1);
    h.Add(37);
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
        NextHeaderCrc: Crc32Ieee(outerNextHeader));

    byte[] sigBytes = new byte[SevenZipSignatureHeader.Size];
    sig.Write(sigBytes);

    byte[] archive = new byte[sigBytes.Length + packedHeaderStream.Length + outerNextHeader.Length];
    sigBytes.CopyTo(archive, 0);
    packedHeaderStream.CopyTo(archive, sigBytes.Length);
    outerNextHeader.CopyTo(archive, sigBytes.Length + packedHeaderStream.Length);
    return archive;
  }

  // Core's Crc32 is internal and not visible to the UI test assembly; the 7z header CRC is the
  // standard reflected IEEE CRC-32 (poly 0xEDB88320, init/xorout 0xFFFFFFFF).
  private static uint Crc32Ieee(byte[] data)
  {
    uint crc = 0xFFFFFFFFu;
    foreach (byte b in data)
    {
      crc ^= b;
      for (int k = 0; k < 8; k++)
        crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
    }
    return crc ^ 0xFFFFFFFFu;
  }

  // All numbers in this fixture are < 0x80, so the 7z variable-length encoding is a single byte.
  // SevenZipEncodedUInt64 is internal to the core and not visible to the UI test assembly.
  private static void WriteU64(List<byte> dst, ulong value)
  {
    Assert.True(value < 0x80, $"value {value} needs multi-byte encoding — extend this helper");
    dst.Add((byte)value);
  }

  private static byte[] ReadRealArchive(string fileName, [CallerFilePath] string caller = "")
  {
    string dir = Path.GetDirectoryName(caller)!;
    return File.ReadAllBytes(Path.GetFullPath(Path.Combine(
        dir, "../Lzma.Core.Tests/SevenZip/TestData/Real/", fileName)));
  }
}
