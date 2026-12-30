using System.IO;

using Lzma.Core.Lzma2;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Регресс на порядок проверки RES-003 при переиспользовании декодера LZMA2 между folder'ами
/// (задача ALLOC-P3B, замечание m6 кросс-модельного ревью): предел словаря проверяется ДО решения
/// о переиспользовании, и отказ по политике не подменяет и не изменяет держатель.
/// Существующий тест C10_StreamFromArchiveSite_HonoursLoweredCodecLimit идёт через публичную
/// перегрузку без держателя и этот порядок не покрывает.
/// </summary>
public sealed class SevenZipFolderDecoderHolderPolicyTests
{
  [Fact]
  public void Holder_LoweredCodecLimit_NotSupported_AndHolderUnchanged()
  {
    const int dict = 8 << 20; // 8 MiB: выше пониженного предела (1 MiB), но <= Default (1 GiB)
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildLzma2Archive(dict);

    var holder = new Lzma2DecoderHolder();

    // Первый проход с Default проходит и наполняет держатель декодером.
    using var archiveOk = new MemoryStream(packed);
    using var outOk = new MemoryStream();
    Assert.Equal(SevenZipFolderDecodeResult.Ok, SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archiveOk, packedBaseOffset: 0, folderIndex: 0,
        SevenZipDecodeOptions.Default, outOk, out _, holder));
    Lzma2IncrementalDecoder? decoderAfterFirst = holder.Decoder;
    Assert.NotNull(decoderAfterFirst);

    // Тот же folder с пониженным пределом: отказ ДО переиспользования.
    var lowered = new SevenZipDecodeOptions { MaxCodecBufferBytes = 1 << 20 };
    using var archiveLimited = new MemoryStream(packed);
    using var outLimited = new MemoryStream();
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archiveLimited, packedBaseOffset: 0, folderIndex: 0,
        lowered, outLimited, out _, holder));

    // Держатель не подменён и не изменён отказом; вывод не писался.
    Assert.Same(decoderAfterFirst, holder.Decoder);
    Assert.Equal(0, outLimited.Length);
  }

  [Fact]
  public void Holder_DefaultLimit_StillOk_AfterLoweredRefusal()
  {
    const int dict = 8 << 20;
    (SevenZipStreamsInfo streamsInfo, byte[] packed) = BuildLzma2Archive(dict);

    var holder = new Lzma2DecoderHolder();
    var lowered = new SevenZipDecodeOptions { MaxCodecBufferBytes = 1 << 20 };

    using var archiveLimited = new MemoryStream(packed);
    using var outLimited = new MemoryStream();
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archiveLimited, 0, 0, lowered, outLimited, out _, holder));
    Assert.Null(holder.Decoder);

    // После отказа держатель пуст, и проход с Default по-прежнему успешен.
    using var archiveOk = new MemoryStream(packed);
    using var outOk = new MemoryStream();
    Assert.Equal(SevenZipFolderDecodeResult.Ok, SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archiveOk, 0, 0, SevenZipDecodeOptions.Default, outOk, out _, holder));
    Assert.NotNull(holder.Decoder);
    Assert.True(outOk.Length > 0);
  }

  private static (SevenZipStreamsInfo StreamsInfo, byte[] Packed) BuildLzma2Archive(int dictSize)
  {
    byte[] plain = new byte[256 * 1024];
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
}
