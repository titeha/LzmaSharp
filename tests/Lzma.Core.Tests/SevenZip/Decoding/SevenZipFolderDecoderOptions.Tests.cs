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

  // C10: in-memory линейный RES-002 (:434). На архиве, который декодируется в Ok при Default,
  // заниженная опция должна отклонить его как NotSupported — значит сайт читает оверрайд.
  [Fact]
  public void C10_InMemoryUnpackSite_HonoursLoweredLimit()
  {
    const long unpackBytes = 2L << 20; // 2 МиБ: > пониженного предела (1 МиБ), < Floor при Default
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildInMemoryLzma2Archive(unpackBytes);

    // Default: политика (Floor = 256 МиБ) выше заявленного -> Ok.
    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    // Заниженная опция: 2 МиБ > 1 МиБ -> NotSupported на валидном архиве.
    SevenZipDecodeOptions lowered = new() { MaxInMemoryFolderUnpackBytes = 1 << 20 };
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, 0, lowered, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // C10 (B2): BCJ2 RES-002 (:1462) через 5-аргументную перегрузку. То же свойство, но на BCJ2-форме,
  // которая без оверрайда возвращала бы NotSupported — тихий частичный рестор.
  [Fact]
  public void C10_Bcj2UnpackSite_HonoursLoweredLimit()
  {
    const long unpackBytes = 2L << 20; // 2 МиБ
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(unpackBytes);

    SevenZipFolderDecodeResult def = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[][] _);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, def);

    SevenZipDecodeOptions lowered = new() { MaxInMemoryFolderUnpackBytes = 1 << 20 };
    SevenZipFolderDecodeResult loweredResult = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, lowered, out byte[][] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, loweredResult);
  }

  // C10 (B2): старая 4-аргументная перегрузка делегирует с Default — тот же результат и те же байты.
  [Fact]
  public void C10_Bcj2LegacyOverload_MatchesDefault()
  {
    const long unpackBytes = 2L << 20; // 2 МиБ
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(unpackBytes);

    SevenZipFolderDecodeResult legacy = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, out byte[][] legacyBytes);

    SevenZipFolderDecodeResult withDefault = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[][] defaultBytes);

    Assert.Equal(legacy, withDefault);
    Assert.Equal(legacyBytes, defaultBytes);
  }

  // C10 (B2): публичная 5-аргументная перегрузка отбрасывает null как ArgumentNullException.
  [Fact]
  public void C10_Bcj2Overload_NullOptions_Throws()
  {
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildBcj2Archive(1 << 20);

    Assert.Throws<ArgumentNullException>(
        () => SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
            streamsInfo, packed, 0, null!, out byte[][] _));
  }

  // C10: повышение предела снимает отказ политики (RES-002). На fixture'е с заявной суммой выше
  // Floor (Default -> NotSupported), но ниже поднятой опции (1 ГиБ) — отказ должен пройти вратарь
  // политики дальше (result != NotSupported).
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

  // C10: чистая функция резолвера. Default = политика (GetMaxUnpackBytes(len)); заданное значение
  // ЗАМЕНЯет предел (ветвь усиления не применяется) независимо от длины.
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

  // C10: реальный LZMA2-архив с одним folder'ом, распаковка которого равна unpackBytes (несжимаемое
  // содержимое, чтобы заявленный объём точно совпал с длиной payload). Возвращает streamsInfo и
  // packed-слайс для прямого вызова DecodeFolderToArray (линейный RES-002 :434).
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

  // C10: реальный BCJ2-архив с одним folder'ом, распаровка которого равна unpackBytes. Возвращает
  // streamsInfo и packed-слайс для прямого вызова TryDecodeBcj2InputStreamsToArrays (BCJ2 RES-002 :1462).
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
}
