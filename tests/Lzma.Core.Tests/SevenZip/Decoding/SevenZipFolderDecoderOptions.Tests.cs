using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using Lzma.Core.Lzma1;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

public sealed class SevenZipFolderDecoderOptionsTests
{
  [Fact]
  public void DecodeFolderToArray_СтараяПерегрузка_ИспользуетПоведениеПоУмолчанию()
  {
    SevenZipStreamsInfo streamsInfo = CreateSingleCopyStreamsInfo(
        packSize: 3UL,
        unpackSize: 3UL);

    byte[] packedStreams = [0x10, 0x20, 0x30];

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(packedStreams, output);
  }

  [Fact]
  public void DecodeFolderToArray_НоваяПерегрузкаСDefaultOptions_СохраняетПоведение()
  {
    SevenZipStreamsInfo streamsInfo = CreateSingleCopyStreamsInfo(
        packSize: 3UL,
        unpackSize: 3UL);

    byte[] packedStreams = [0x10, 0x20, 0x30];

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        options: SevenZipDecodeOptions.Default,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(packedStreams, output);
  }

  [Fact]
  public void DecodeFolderToArray_НоваяПерегрузкаСПаролем_НеМеняетПоведениеОбычногоCopy()
  {
    SevenZipStreamsInfo streamsInfo = CreateSingleCopyStreamsInfo(
        packSize: 3UL,
        unpackSize: 3UL);

    byte[] packedStreams = [0x10, 0x20, 0x30];

    using SevenZipPassword password = SevenZipPassword.FromString("secret");
    SevenZipDecodeOptions options = SevenZipDecodeOptions.WithPassword(password);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        options: options,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(packedStreams, output);
  }

  [Fact]
  public void DecodeFolderToArray_НоваяПерегрузкаСNullOptions_БросаетArgumentNullException()
  {
    SevenZipStreamsInfo streamsInfo = CreateSingleCopyStreamsInfo(
        packSize: 3UL,
        unpackSize: 3UL);

    Assert.Throws<ArgumentNullException>(
        () => SevenZipFolderDecoder.DecodeFolderToArray(
            streamsInfo: streamsInfo,
            packedStreams: [0x10, 0x20, 0x30],
            folderIndex: 0,
            options: null!,
            output: out _));
  }

  [Fact]
  public void DecodeFolderToArray_AesБезПароля_ВозвращаетNotSupported()
  {
    SevenZipStreamsInfo streamsInfo = CreateSingleAesCoderStreamsInfo(
        aesProperties: []);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: [0x10, 0x20, 0x30],
        folderIndex: 0,
        options: SevenZipDecodeOptions.Default,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
    Assert.Empty(output);
  }

  // C10: in-memory linear RES-002 site (:434). On an archive that decodes Ok at Default, a lowered
  // option must refuse it as NotSupported — proving the site consults the override.
  [Fact]
  public void C10_InMemoryUnpackSite_HonoursLoweredLimit()
  {
    const long unpackBytes = 2L << 20; // 2 MiB: above the lowered limit (1 MiB), below Floor at Default
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildInMemoryLzma2Archive(unpackBytes);

    // Default: the policy (Floor = 256 MiB) is above the declared size -> Ok.
    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    // Lowered option: 2 MiB > 1 MiB -> NotSupported on a valid archive.
    SevenZipDecodeOptions lowered = new() { MaxInMemoryFolderUnpackBytes = 1 << 20 };
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, lowered, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // C10 (B2): BCJ2 RES-002 (:1462) through the 5-argument overload. Same property on the BCJ2 shape,
  // which without the override would return NotSupported — a silent partial restore.
  [Fact]
  public void C10_Bcj2UnpackSite_HonoursLoweredLimit()
  {
    const long unpackBytes = 2L << 20; // 2 MiB
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(unpackBytes);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[][] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxInMemoryFolderUnpackBytes = 1 << 20 };
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, lowered, out byte[][] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // C10 (B2): the legacy 4-argument overload delegates with Default — same result and same bytes.
  [Fact]
  public void C10_Bcj2LegacyOverload_MatchesDefault()
  {
    const long unpackBytes = 2L << 20; // 2 MiB
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(unpackBytes);

    SevenZipFolderDecodeResult legacy = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, out byte[][] legacyBytes);

    SevenZipFolderDecodeResult withDefault = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[][] defaultBytes);

    Assert.Equal(legacy, withDefault);
    Assert.Equal(legacyBytes, defaultBytes);
  }

  // C10 (B2): the public 5-argument overload rejects null with ArgumentNullException.
  [Fact]
  public void C10_Bcj2Overload_NullOptions_Throws()
  {
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(1 << 20);

    Assert.Throws<ArgumentNullException>(
        () => SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
            streamsInfo, packed, 0, null!, out byte[][] _));
  }

  // C10: raising the limit lifts the policy refusal (RES-002). On a fixture whose declared sum is
  // above Floor (Default -> NotSupported) but below the raised option (1 GiB), the refusal must move
  // past the policy gate (result != NotSupported).
  [Fact]
  public void C10_InMemoryUnpackSite_RaisedLimitRestoresRefusal()
  {
    const ulong declared = 300UL << 20; // 300 МиБ > Floor(256 МиБ) при Default, < 1 ГиБ при опции
    SevenZipStreamsInfo streamsInfo = CreateSingleCopyStreamsInfo(packSize: 5UL, unpackSize: declared);
    byte[] packed = [0x01, 0x02, 0x03, 0x04, 0x05];

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, def);

    SevenZipDecodeOptions raised = new() { MaxInMemoryFolderUnpackBytes = 1L << 30 };
    SevenZipFolderDecodeResult raisedResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, raised, out byte[] _);
    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, raisedResult);
  }

  // C10: the resolver is a pure function. Default = policy (GetMaxUnpackBytes(len)); a supplied value
  // REPLACES the limit (the amplification branch is bypassed) regardless of length.
  [Fact]
  public void C10_ResolveMaxUnpackBytes_NullMeansPolicy_And_ValueOverrides()
  {
    long[] lengths = [0, 1, 4096, 1 << 20, 100 << 20];
    foreach (long len in lengths)
      Assert.Equal(
          SevenZipMemoryPolicy.GetMaxUnpackBytes(len),
          SevenZipMemoryPolicy.ResolveMaxUnpackBytes(len, SevenZipDecodeOptions.Default));

    long overrideValue = 5L << 20; // 5 МиБ — произольно, не совпадает ни с одной ветью политики
    SevenZipDecodeOptions withOverride = new() { MaxInMemoryFolderUnpackBytes = overrideValue };
    foreach (long len in lengths)
      Assert.Equal(
          overrideValue,
          SevenZipMemoryPolicy.ResolveMaxUnpackBytes(len, withOverride));
  }

  private static SevenZipStreamsInfo CreateSingleCopyStreamsInfo(
      ulong packSize,
      ulong unpackSize)
  {
    var coder = new SevenZipCoderInfo(
        methodId: [0x00],
        properties: [],
        numInStreams: 1,
        numOutStreams: 1);

    var folder = new SevenZipFolder(
        Coders: [coder],
        BindPairs: [],
        PackedStreamIndices: [0UL],
        NumInStreams: 1,
        NumOutStreams: 1);

    var packInfo = new SevenZipPackInfo(
        packPos: 0,
        packSizes: [packSize]);

    var unpackInfo = new SevenZipUnpackInfo(
        folders: [folder],
        folderUnpackSizes:
        [
          [unpackSize],
        ]);

    return new SevenZipStreamsInfo(
        packInfo: packInfo,
        unpackInfo: unpackInfo,
        subStreamsInfo: null);
  }

  // C10: a real LZMA2 archive with one folder whose unpacked size equals unpackBytes (incompressible
  // content so the declared size matches the payload length exactly). Returns streamsInfo and the
  // packed slice for a direct DecodeFolderToArray call (linear RES-002 :434).
  private static (SevenZipStreamsInfo StreamsInfo, byte[] Packed) BuildInMemoryLzma2Archive(long unpackBytes)
  {
    byte[] plain = new byte[unpackBytes];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i & 0xFF);

    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildArchive(
            [new SevenZipArchiveWriterEntry("f.bin", plain)],
            SevenZipWriterCompressionMethod.Lzma2,
            out byte[] archive));

    var reader = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
    Assert.True(reader.Header.HasValue);
    SevenZipHeader header = reader.Header.Value;
    SevenZipStreamsInfo streamsInfo = header.StreamsInfo;
    return (streamsInfo, (byte[])reader.PackedStreams.ToArray());
  }

  // C10: a real BCJ2 archive with one folder whose unpacked size equals unpackBytes. Returns
  // streamsInfo and the packed slice for a direct TryDecodeBcj2InputStreamsToArrays call (BCJ2 RES-002 :1462).
  private static (SevenZipStreamsInfo StreamsInfo, byte[] Packed) BuildBcj2Archive(long unpackBytes)
  {
    byte[] plain = new byte[unpackBytes];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)((i * 2654435761u) & 0xFF);

    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildBcj2Archive(
            [new SevenZipArchiveWriterEntry("f.bin", plain)],
            out byte[] archive));

    var reader = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
    Assert.True(reader.Header.HasValue);
    SevenZipHeader header = reader.Header.Value;
    SevenZipStreamsInfo streamsInfo = header.StreamsInfo;
    return (streamsInfo, (byte[])reader.PackedStreams.ToArray());
  }

  // ============================================================
  // C10a3: codec-buffer limit (MaxCodecBufferBytes) wiring at the seven sites.
  // ============================================================

  // Site 1 (fast LZMA2 stream, DecodeFolderToStream): a real LZMA2 archive whose dictionary is above
  // the lowered limit must be refused as NotSupported, while it decodes Ok at Default.
  [Fact]
  public void C10_FastStreamSite_HonoursLoweredCodecLimit()
  {
    const long dictBytes = 8L << 20; // 8 MiB dictionary: > lowered (1 MiB), <= Default (1 GiB)
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildLzma2ArchiveWithDictionary(
        unpackBytes: 256 * 1024, dictSize: (int)dictBytes);

    using var outDefault = new MemoryStream();
    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToStream(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, outDefault, out long _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxCodecBufferBytes = 1 << 20 }; // 1 MiB
    using var outLowered = new MemoryStream();
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToStream(
        streamsInfo, packed, 0, lowered, outLowered, out long _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // Site 2 (LZMA2 stream-from-archive, DecodeFolderStreamToStream): same fixture as site 1, fed
  // through a Stream archive. Default -> Ok, lowered -> NotSupported.
  [Fact]
  public void C10_StreamFromArchiveSite_HonoursLoweredCodecLimit()
  {
    const long dictBytes = 8L << 20; // 8 MiB dictionary
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildLzma2ArchiveWithDictionary(
        unpackBytes: 256 * 1024, dictSize: (int)dictBytes);

    using var archive = new MemoryStream(packed);
    using var outDefault = new MemoryStream();
    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archive, packedBaseOffset: 0, folderIndex: 0,
        SevenZipDecodeOptions.Default, outDefault, out long _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxCodecBufferBytes = 1 << 20 }; // 1 MiB
    using var archive2 = new MemoryStream(packed);
    using var outLowered = new MemoryStream();
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archive2, packedBaseOffset: 0, folderIndex: 0,
        lowered, outLowered, out long _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // Site 3 (PPMd memSize, DecodeFolderToArray pipeline): PPMd model memory (16 MiB from the writer)
  // is above the lowered 1 MiB limit -> NotSupported, while it decodes Ok at Default.
  [Fact]
  public void C10_PpmdSite_HonoursLoweredCodecLimit()
  {
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildPpmdArchive(256 * 1024);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxCodecBufferBytes = 1 << 20 }; // 1 MiB
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, lowered, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // Site 4 (LZMA2 dictionary, in-memory pipeline DecodeFolderToArray -> TryDecodeLzma2Coder).
  [Fact]
  public void C10_Lzma2PipelineSite_HonoursLoweredCodecLimit()
  {
    const long dictBytes = 8L << 20; // 8 MiB dictionary
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildLzma2ArchiveWithDictionary(
        unpackBytes: 256 * 1024, dictSize: (int)dictBytes);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxCodecBufferBytes = 1 << 20 }; // 1 MiB
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, lowered, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // Site 5 (LZMA1 dictionary, in-memory pipeline DecodeFolderToArray -> TryDecodeLzmaCoder). Real
  // LZMA1 folder (literal-only stream) with a 2 MiB dictionary: decodes Ok at Default, refused when
  // the codec-buffer limit is lowered below the dictionary.
  [Fact]
  public void C10_Lzma1PipelineSite_HonoursLoweredCodecLimit()
  {
    const int dictBytes = 2 << 20; // 2 MiB dictionary: > lowered (1 MiB), <= Default (1 GiB)
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildLzma1Folder(plainLength: 256 * 1024, dictSize: dictBytes);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxCodecBufferBytes = 1 << 20 }; // 1 MiB
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, lowered, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // Mandatory (section 3.4): sites 6/7 (BCJ2 producer dictionaries) reached THROUGH DecodeFolderToArray.
  // A real BCJ2 folder (LZMA2 producers at 64 KiB) decodes Ok at Default and is refused when the
  // codec-buffer limit is lowered below the producers' dictionary. This proves the caller's options
  // actually reach the producer checks inside DecodeFolderToArray.
  [Fact]
  public void C10_Bcj2ProducerSite_HonoursLoweredCodecLimit_ThroughDecodeFolderToArray()
  {
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(256 * 1024);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxCodecBufferBytes = 1 << 15 }; // 32 KiB < 64 KiB producers
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, lowered, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // Raised limit restores the refusal: on the garbage fixture (LZMA2 properties byte 37 => 1.5 GiB
  // dictionary) Default refuses (NotSupported), while a raised limit (int.MaxValue, ~2 GiB) crosses
  // the gate and the payload is rejected at the LZMA2 header (InvalidData) WITHOUT allocating a
  // dictionary (the LZMA2 dictionary is lazy).
  [Fact]
  public void C10_RaisedCodecLimitRestoresRefusal()
  {
    SevenZipCoderInfo coder = CreateLzma2CoderForRed(propertiesByte: 37); // 1.5 GiB dictionary
    byte[] packed = Lzma2EndMarkerGarbage(); // valid LZMA2 end-marker: decodes to 0 bytes
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        coder, packed, declaredUnpackSize: 16UL);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, def);

    SevenZipDecodeOptions raised = new() { MaxCodecBufferBytes = int.MaxValue };
    SevenZipFolderDecodeResult raisedResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, raised, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, raisedResult);
  }

  // Representability guard is independent of the option: with the largest settable limit
  // (int.MaxValue), a dictionary >= 2 GiB (properties byte 38) is still refused (NotSupported) by the
  // `dictionarySize > int.MaxValue` guard, which fires before the codec-buffer check.
  [Fact]
  public void C10_RepresentabilityGuardStillRejects()
  {
    SevenZipCoderInfo coder = CreateLzma2CoderForRed(propertiesByte: 38); // dictionary > int.MaxValue
    byte[] packed = Lzma2InvalidHeaderGarbage(8);
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        coder, packed, declaredUnpackSize: 16UL);

    SevenZipDecodeOptions raised = new() { MaxCodecBufferBytes = int.MaxValue };
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, raised, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  private static (SevenZipStreamsInfo StreamsInfo, byte[] Packed) BuildLzma2ArchiveWithDictionary(
      long unpackBytes, int dictSize)
  {
    byte[] plain = new byte[unpackBytes];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i & 0xFF);

    var options = new SevenZipCompressionOptions
    {
      Method = SevenZipWriterCompressionMethod.Lzma2,
      Lzma2DictionarySize = dictSize,
    };

    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildArchive(
            [new SevenZipArchiveWriterEntry("f.bin", plain)],
            options, out byte[] archive));

    var reader = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
    Assert.True(reader.Header.HasValue);
    SevenZipHeader header = reader.Header.Value;
    return (header.StreamsInfo, (byte[])reader.PackedStreams.ToArray());
  }

  private static (SevenZipStreamsInfo StreamsInfo, byte[] Packed) BuildPpmdArchive(long contentBytes)
  {
    byte[] plain = new byte[contentBytes];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i & 0xFF);

    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildArchive(
            [new SevenZipArchiveWriterEntry("f.bin", plain)],
            SevenZipWriterCompressionMethod.Ppmd, out byte[] archive));

    var reader = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
    Assert.True(reader.Header.HasValue);
    SevenZipHeader header = reader.Header.Value;
    return (header.StreamsInfo, (byte[])reader.PackedStreams.ToArray());
  }

  private static (SevenZipStreamsInfo StreamsInfo, byte[] Packed) BuildLzma1Folder(int plainLength, int dictSize)
  {
    byte[] plain = new byte[plainLength];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i * 17 + 3);

    var lzmaProps = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2);
    byte[] packed = new LzmaEncoder(lzmaProps, dictSize).EncodeLiteralOnly(plain);

    byte[] coderProps = new byte[5];
    coderProps[0] = lzmaProps.ToByteOrThrow();
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), (uint)dictSize);

    var coder = new SevenZipCoderInfo(
        methodId: [0x03, 0x01, 0x01], // LZMA
        properties: coderProps,
        numInStreams: 1,
        numOutStreams: 1);

    return (CreateSingleCoderStreamsInfo(coder, packed, (ulong)plain.Length), packed);
  }

  private static SevenZipCoderInfo CreateLzma2CoderForRed(byte propertiesByte)
  {
    return new SevenZipCoderInfo(
        methodId: [0x21], // LZMA2
        properties: [propertiesByte],
        numInStreams: 1,
        numOutStreams: 1);
  }

  private static byte[] Lzma2InvalidHeaderGarbage(int length)
  {
    byte[] garbage = new byte[length];
    if (garbage.Length > 0)
      garbage[0] = 0x03;
    return garbage;
  }

  // Valid LZMA2 end-of-stream marker (0x00). It decodes to 0 bytes, so the LZMA2 header rejects it
  // for a non-zero declared unpack size (InvalidData) once the codec-buffer gate is crossed — WITHOUT
  // allocating the (1.5 GiB) dictionary, which is lazy.
  private static byte[] Lzma2EndMarkerGarbage()
  {
    return [0x00];
  }

  private static SevenZipStreamsInfo CreateSingleCoderStreamsInfo(
      SevenZipCoderInfo coder,
      ReadOnlySpan<byte> packed,
      ulong declaredUnpackSize)
  {
    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [(ulong)packed.Length]);
    var folder = new SevenZipFolder(
        Coders: [coder],
        BindPairs: [],
        PackedStreamIndices: [0],
        NumInStreams: 1,
        NumOutStreams: 1);
    var unpackInfo = new SevenZipUnpackInfo(
        folders: [folder],
        folderUnpackSizes: [[declaredUnpackSize]]);
    return new SevenZipStreamsInfo(packInfo: packInfo, unpackInfo: unpackInfo, subStreamsInfo: null);
  }

  private static SevenZipStreamsInfo CreateSingleAesCoderStreamsInfo(
      byte[] aesProperties)
  {
    var coder = new SevenZipCoderInfo(
        methodId: [0x06, 0xF1, 0x07, 0x01],
        properties: aesProperties,
        numInStreams: 1,
        numOutStreams: 1);

    var folder = new SevenZipFolder(
        Coders: [coder],
        BindPairs: [],
        PackedStreamIndices: [0UL],
        NumInStreams: 1,
        NumOutStreams: 1);

    var packInfo = new SevenZipPackInfo(
        packPos: 0,
        packSizes: [3UL]);

    var unpackInfo = new SevenZipUnpackInfo(
        folders: [folder],
        folderUnpackSizes:
        [
          [3UL],
        ]);

    return new SevenZipStreamsInfo(
        packInfo: packInfo,
        unpackInfo: unpackInfo,
        subStreamsInfo: null);
  }

  // C10 (review M1): the BCJ2 **LZMA1** producer gate (:1770) was mutation-silent — the C10a3 test
  // builds its fixture with SevenZipArchiveWriter.BuildBcj2Archive, which emits ONLY LZMA2 producers,
  // so :1711 was exercised and :1770 never was. This test reuses a REAL 7-Zip fixture whose BCJ2
  // folder has three LZMA1 producers (method 03-01-01), the shape 7-Zip produces for
  // -m0=BCJ2 -m1=LZMA. Verified by the reviewer in both directions: passes on pristine HEAD, and
  // fails (Expected NotSupported / Actual Ok) when :1770 is mutated back to the raw constant.
  [Fact]
  public void C10_Bcj2Lzma1ProducerSite_HonoursLoweredCodecLimit()
  {
    byte[] archive = ReadTestDataBytes("../TestData/Real/bcj2_solid_a_empty_b_lzma_d1m_mhc.7z");
    var reader = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
    SevenZipStreamsInfo streamsInfo = reader.Header!.Value.StreamsInfo;
    byte[] packed = reader.PackedStreams.ToArray();

    Assert.Equal(SevenZipFolderDecodeResult.Ok, SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out _));

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, new SevenZipDecodeOptions { MaxCodecBufferBytes = 8 * 1024 }, out _));
  }

  private static byte[] ReadTestDataBytes(
      string relativePathFromThisFolder,
      [CallerFilePath] string callerFile = "")
  {
    string dir = Path.GetDirectoryName(callerFile)!;
    return File.ReadAllBytes(Path.GetFullPath(Path.Combine(dir, relativePathFromThisFolder)));
  }
}
