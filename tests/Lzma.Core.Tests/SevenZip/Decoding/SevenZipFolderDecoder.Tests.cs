using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

using Lzma.Core.Checksums;
using Lzma.Core.Lzma1;
using Lzma.Core.Lzma2;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

public class SevenZipFolderDecoderTests
{
  [Fact]
  public void DecodeFolderToStream_СовпадаетС_DecodeFolderToArray_Lzma2()
  {
    // Многочанковый (>64 КБ) сжимаемый файл → реальный LZMA2-folder.
    byte[] plain = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Folder в поток 0123456789 ", 6000)));

    Assert.Equal(SevenZipArchiveWriteResult.Ok, SevenZipArchiveWriter.BuildArchive(
        [new SevenZipArchiveWriterEntry("big.bin", plain)],
        SevenZipWriterCompressionMethod.Lzma2,
        out byte[] archive));

    var reader = new SevenZipArchiveReader();
    Assert.Equal(SevenZipArchiveReadResult.Ok, reader.Read(archive, out _));
    Assert.True(reader.Header.HasValue);

    SevenZipStreamsInfo streamsInfo = reader.Header.Value.StreamsInfo;
    ReadOnlySpan<byte> packed = reader.PackedStreams.Span;

    // Эталон — folder в массив.
    SevenZipFolderDecodeResult arrayResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packed, folderIndex: 0, out byte[] fromArray);
    Assert.Equal(SevenZipFolderDecodeResult.Ok, arrayResult);
    Assert.Equal(plain, fromArray);

    // Потоковый — folder напрямую в Stream (без накопления всего выхода).
    using var ms = new MemoryStream();
    SevenZipFolderDecodeResult streamResult = SevenZipFolderDecoder.DecodeFolderToStream(
        streamsInfo, packed, folderIndex: 0, SevenZipDecodeOptions.Default, ms, out long written);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, streamResult);
    Assert.Equal(fromArray.LongLength, written);
    Assert.Equal(fromArray, ms.ToArray());
  }

  [Fact]
  public void DecodeFolder_SingleFolder_Lzma2Copy_Returns_OriginalBytes()
  {
    byte[] plain =
    [
        0x41, 0x42, 0x43, 0x44, 0x45,
            0x00,
            0xFF,
            0x10, 0x20, 0x30,
            0x41, 0x42, 0x43, 0x44, 0x45,
        ];

    byte[] archive = Build7zArchive_SingleFile_SingleFolder_Lzma2Copy(
        plainFileBytes: plain,
        fileName: "file.bin",
        dictionarySize: 1 << 20);

    var reader = new SevenZipArchiveReader();
    SevenZipArchiveReadResult r = reader.Read(archive, out int bytesConsumed);

    Assert.Equal(SevenZipArchiveReadResult.Ok, r);
    Assert.Equal(archive.Length, bytesConsumed);

    Assert.True(reader.Header.HasValue);
    SevenZipHeader header = reader.Header.Value;

    SevenZipStreamsInfo streamsInfo = header.StreamsInfo;
    SevenZipFilesInfo filesInfo = header.FilesInfo;

    Assert.Equal(1UL, filesInfo.FileCount);
    Assert.True(filesInfo.HasNames);
    Assert.Equal("file.bin", filesInfo.Names![0]);

    ReadOnlySpan<byte> packedStreams = reader.PackedStreams.Span;

    SevenZipFolderDecodeResult decodeResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        output: out byte[] folderBytes);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, decodeResult);
    Assert.Equal(plain, folderBytes);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma2_InvalidDictionaryProp_ReturnsInvalidData()
  {
    // pack stream пустой — нам не важно: мы должны отвалиться ДО вызова LZMA2-декодера,
    // потому что properties битые (41 > 40).
    var packInfo = new SevenZipPackInfo(
        packPos: 0,
        packSizes: [0]);

    var coder = new SevenZipCoderInfo(
        methodId: [0x21],     // LZMA2
        properties: [41],     // invalid
        numInStreams: 1,
        numOutStreams: 1);

    var folder = new SevenZipFolder(
        Coders: [coder],
        BindPairs: [],
        PackedStreamIndices: [0],
        NumInStreams: 1,
        NumOutStreams: 1);

    var unpackInfo = new SevenZipUnpackInfo(
        folders: [folder],
        folderUnpackSizes: [[0]]);

    var streamsInfo = new SevenZipStreamsInfo(
        packInfo: packInfo,
        unpackInfo: unpackInfo,
        subStreamsInfo: null);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo,
        packedStreams: [],
        folderIndex: 0,
        out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma2_EmptyProperties_ReturnsInvalidData()
  {
    var coder = new SevenZipCoderInfo(
        methodId: [0x21], // LZMA2
        properties: [],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: [],
        expectedUnpackSize: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma2_DictionaryGreaterThanIntMaxValue_ReturnsNotSupported()
  {
    // p == 40 => dictionarySize = 0xFFFFFFFF, то есть больше Int32.MaxValue.
    var coder = new SevenZipCoderInfo(
        methodId: [0x21], // LZMA2
        properties: [40],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: [],
        expectedUnpackSize: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma2_НулевойХвостPackedStream_ВозвращаетOk()
  {
    // Здесь нам важно не то, какой именно вид LZMA2-чанка использован,
    // а то, что после корректного конца потока останется хвост,
    // который SevenZipFolderDecoder отдельно провалидирует.
    byte[] plain = [0x41, 0x42, 0x00, 0xFF, 0x10, 0x20];

    const int dictionarySize = 1 << 20;
    byte[] packedCore = Lzma2CopyEncoder.Encode(
        plain,
        dictionarySize,
        out byte lzma2PropertiesByte);

    byte[] packed = [.. packedCore, 0x00, 0x00, 0x00];

    var coder = new SevenZipCoderInfo(
        methodId: [0x21], // LZMA2
        properties: [lzma2PropertiesByte],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: packed,
        expectedUnpackSize: plain.Length,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(plain, output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma2_НенулевойХвостPackedStream_ВозвращаетInvalidData()
  {
    byte[] plain = [0x41, 0x42, 0x00, 0xFF, 0x10, 0x20];

    const int dictionarySize = 1 << 20;
    byte[] packedCore = Lzma2CopyEncoder.Encode(
        plain,
        dictionarySize,
        out byte lzma2PropertiesByte);

    byte[] packed = [.. packedCore, 0x00, 0x01];

    var coder = new SevenZipCoderInfo(
        methodId: [0x21], // LZMA2
        properties: [lzma2PropertiesByte],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: packed,
        expectedUnpackSize: plain.Length,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolder_SingleFolder_Lzma2LzmaChunkedLiteralOnly_Returns_OriginalBytes()
  {
    // Важно: вход больше maxUnpackChunkSize, чтобы гарантировать несколько LZMA-чанков.
    var plain = new byte[256];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i * 31 + 7);

    byte[] archive = Build7zArchive_SingleFile_SingleFolder_Lzma2LzmaChunkedLiteralOnly(
        plainFileBytes: plain,
        fileName: "file-lzma2.bin",
        dictionarySize: 1 << 20,
        maxUnpackChunkSize: 64);

    var reader = new SevenZipArchiveReader();
    SevenZipArchiveReadResult r = reader.Read(archive, out int bytesConsumed);

    Assert.Equal(SevenZipArchiveReadResult.Ok, r);
    Assert.Equal(archive.Length, bytesConsumed);

    Assert.True(reader.Header.HasValue);
    SevenZipHeader header = reader.Header.Value;

    SevenZipStreamsInfo streamsInfo = header.StreamsInfo;
    SevenZipFilesInfo filesInfo = header.FilesInfo;

    Assert.Equal(1UL, filesInfo.FileCount);
    Assert.True(filesInfo.HasNames);
    Assert.Equal("file-lzma2.bin", filesInfo.Names![0]);

    ReadOnlySpan<byte> packedStreams = reader.PackedStreams.Span;

    SevenZipFolderDecodeResult decodeResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        output: out byte[] folderBytes);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, decodeResult);
    Assert.Equal(plain, folderBytes);
  }

  [Fact]
  public void DecodeSingleFile_ОдинФайл_ОдинFolder_Lzma2LzmaChunkedLiteralOnly_ВозвращаетИсходныеБайты()
  {
    // Важно: вход больше maxUnpackChunkSize, чтобы гарантировать несколько LZMA-чанков.
    var plain = new byte[256];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i * 31 + 7);

    const string fileName = "file-lzma2.bin";

    byte[] archive = Build7zArchive_SingleFile_SingleFolder_Lzma2LzmaChunkedLiteralOnly(
      plainFileBytes: plain,
      fileName: fileName,
      dictionarySize: 1 << 20,
      maxUnpackChunkSize: 64);

    SevenZipArchiveDecodeResult r = SevenZipArchiveDecoder.DecodeSingleFileToArray(
      archive,
      out byte[] decoded,
      out string? decodedName,
      out int bytesConsumed);

    Assert.Equal(SevenZipArchiveDecodeResult.Ok, r);
    Assert.Equal(plain, decoded);
    Assert.Equal(fileName, decodedName);
    Assert.True(bytesConsumed > 0);
    Assert.True(bytesConsumed <= archive.Length);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma1_LiteralOnly_Returns_OriginalBytes()
  {
    var plain = new byte[256];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i * 17 + 3);

    var lzmaProps = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2);
    const int dictionarySize = 1 << 20;

    // Raw LZMA stream (без LZMA-Alone header).
    byte[] packed = new LzmaEncoder(lzmaProps, dictionarySize).EncodeLiteralOnly(plain);

    byte[] coderProps = new byte[5];
    coderProps[0] = lzmaProps.ToByteOrThrow();
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), (uint)dictionarySize);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [(ulong)packed.Length]);

    var coder = new SevenZipCoderInfo(
      methodId: [0x03, 0x01, 0x01], // LZMA
      properties: coderProps,
      numInStreams: 1,
      numOutStreams: 1);

    var folder = new SevenZipFolder(
      Coders: [coder],
      BindPairs: [],
      PackedStreamIndices: [0],
      NumInStreams: 1,
      NumOutStreams: 1);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [[(ulong)plain.Length]]);

    var streamsInfo = new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
      streamsInfo,
      packedStreams: packed,
      folderIndex: 0,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(plain, output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma_ZeroDictionary_ReturnsInvalidData()
  {
    byte[] coderProps = new byte[5];
    coderProps[0] = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2).ToByteOrThrow();
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), 0u);

    var coder = new SevenZipCoderInfo(
        methodId: [0x03, 0x01, 0x01], // LZMA
        properties: coderProps,
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: [],
        expectedUnpackSize: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma_DictionaryGreaterThanIntMaxValue_ReturnsNotSupported()
  {
    byte[] coderProps = new byte[5];
    coderProps[0] = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2).ToByteOrThrow();
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), 0x8000_0000u);

    var coder = new SevenZipCoderInfo(
        methodId: [0x03, 0x01, 0x01], // LZMA
        properties: coderProps,
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: [],
        expectedUnpackSize: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma_InvalidPropertiesLength_ReturnsInvalidData()
  {
    var coder = new SevenZipCoderInfo(
        methodId: [0x03, 0x01, 0x01], // LZMA
        properties: [0x5D, 0x00, 0x00, 0x10], // 4 байта вместо обязательных 5
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: [],
        expectedUnpackSize: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Lzma_InvalidPropertiesByte_ReturnsInvalidData()
  {
    byte[] coderProps = new byte[5];
    coderProps[0] = 0xE1; // 225 > 224, недопустимый байт свойств LZMA
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), 4u);

    var coder = new SevenZipCoderInfo(
        methodId: [0x03, 0x01, 0x01], // LZMA
        properties: coderProps,
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: [],
        expectedUnpackSize: 0,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_BcjArm64_BlInstruction_IsDecoded()
  {
    // Делаем буфер: 64 байта мусора + 1 инструкция BL (4 байта).
    // На вход подаём "фильтрованные" данные: imm26 хранит (target >> 2) = 64 => 0x94000040.
    // На выходе ожидаем "оригинал": imm26 должен стать (target>>2 - pc>>2).
    // pc = 64 => pc>>2 = 16. 64 - 16 = 48 => 0x94000030.

    byte[] packed = new byte[64 + 4];
    packed[64] = 0x40;
    packed[65] = 0x00;
    packed[66] = 0x00;
    packed[67] = 0x94;

    byte[] expected = new byte[64 + 4];
    expected[64] = 0x30;
    expected[65] = 0x00;
    expected[66] = 0x00;
    expected[67] = 0x94;

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [(ulong)packed.Length]);

    var copyCoder = new SevenZipCoderInfo(
      methodId: [0x00],      // Copy
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    var arm64Coder = new SevenZipCoderInfo(
      methodId: [0x0A],      // ARM64 BCJ
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    var folder = new SevenZipFolder(
      Coders: [copyCoder, arm64Coder],
      BindPairs: [new SevenZipBindPair(InIndex: 1, OutIndex: 0)], // out0 -> in1
      PackedStreamIndices: [0],                                   // packed = in0
      NumInStreams: 2,
      NumOutStreams: 2);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [[(ulong)packed.Length, (ulong)packed.Length]]);

    var streamsInfo = new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
      streamsInfo: streamsInfo,
      packedStreams: packed,
      folderIndex: 0,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(expected, output);
  }

  [Fact]
  public void DecodeFolderToArray_Bcj_LengthMismatch_ReturnsInvalidData()
  {
    // Для всех BCJ-фильтров размер не должен изменяться.
    byte[] packed = [0x00, 0x00, 0x00, 0x00];

    byte[][] methodIds =
    [
      [0x04], // x86
    [0x07], // ARM
    [0x08], // ARMT
    [0x05], // PPC
    [0x09], // SPARC
    [0x06], // IA64
    [0x0A], // ARM64
  ];

    foreach (byte[] methodId in methodIds)
    {
      var coder = new SevenZipCoderInfo(
          methodId: methodId,
          properties: [],
          numInStreams: 1,
          numOutStreams: 1);

      SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
          coder: coder,
          packed: packed,
          expectedUnpackSize: packed.Length - 1,
          output: out byte[] output);

      Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
      Assert.Empty(output);
    }
  }

  [Fact]
  public void DecodeFolderToArray_Swap2_ReturnsSwappedPairs()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40];

    var coder = new SevenZipCoderInfo(
      methodId: [0x02, 0x03, 0x02],
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(new byte[] { 0x20, 0x10, 0x40, 0x30 }, output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap2_OddTail_PreservesTail()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40, 0x55];

    var coder = new SevenZipCoderInfo(
      methodId: [0x02, 0x03, 0x02],
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(new byte[] { 0x20, 0x10, 0x40, 0x30, 0x55 }, output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap2_WithProperties_ReturnsInvalidData()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40];

    var coder = new SevenZipCoderInfo(
      methodId: [0x02, 0x03, 0x02],
      properties: [0x01],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap4_ReturnsWordsWithReversedByteOrder()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40, 0xAA, 0xBB, 0xCC, 0xDD];

    var coder = new SevenZipCoderInfo(
      methodId: [0x02, 0x03, 0x04],
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(new byte[] { 0x40, 0x30, 0x20, 0x10, 0xDD, 0xCC, 0xBB, 0xAA }, output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap4_TailShorterThanWord_PreservesTail()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40, 0x55, 0x66];

    var coder = new SevenZipCoderInfo(
      methodId: [0x02, 0x03, 0x04],
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(new byte[] { 0x40, 0x30, 0x20, 0x10, 0x55, 0x66 }, output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap4_WithProperties_ReturnsInvalidData()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40];

    var coder = new SevenZipCoderInfo(
      methodId: [0x02, 0x03, 0x04],
      properties: [0x01],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Delta_EmptyProperties_UsesDelta1()
  {
    // Для delta=1 поток хранит первый байт как есть,
    // а дальше — разности относительно предыдущего декодированного байта.
    byte[] packed = [0x10, 0x10, 0x10, 0x10];

    var coder = new SevenZipCoderInfo(
      methodId: [0x03],
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(new byte[] { 0x10, 0x20, 0x30, 0x40 }, output);
  }

  [Fact]
  public void DecodeFolderToArray_Delta_PropertyOne_UsesDelta2()
  {
    // properties[0] = delta - 1, поэтому 0x01 => delta = 2.
    byte[] packed = [0x10, 0x20, 0x20, 0x20, 0x20, 0x20];

    var coder = new SevenZipCoderInfo(
      methodId: [0x03],
      properties: [0x01],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(new byte[] { 0x10, 0x20, 0x30, 0x40, 0x50, 0x60 }, output);
  }

  [Fact]
  public void DecodeFolderToArray_Delta_InvalidPropertiesLength_ReturnsInvalidData()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40];

    var coder = new SevenZipCoderInfo(
      methodId: [0x03],
      properties: [0x00, 0x01],
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap2_НесовпадениеРазмера_ВозвращаетInvalidData()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40];

    var coder = new SevenZipCoderInfo(
        methodId: [0x02, 0x03, 0x02],
        properties: [],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: packed,
        expectedUnpackSize: packed.Length - 1,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Swap4_НесовпадениеРазмера_ВозвращаетInvalidData()
  {
    byte[] packed = [0x10, 0x20, 0x30, 0x40, 0xAA, 0xBB, 0xCC, 0xDD];

    var coder = new SevenZipCoderInfo(
        methodId: [0x02, 0x03, 0x04],
        properties: [],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: packed,
        expectedUnpackSize: packed.Length - 1,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_Delta_НесовпадениеРазмера_ВозвращаетInvalidData()
  {
    byte[] packed = [0x10, 0x10, 0x10, 0x10];

    var coder = new SevenZipCoderInfo(
        methodId: [0x03],
        properties: [],
        numInStreams: 1,
        numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: packed,
        expectedUnpackSize: packed.Length - 1,
        output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(output);
  }

  [Fact]
  public void DecodeFolderToArray_BcjArm64_WithStartOffset_UsesOffsetInProgramCounter()
  {
    // Та же BL-инструкция, что и в тесте без props,
    // но теперь pc начинается не с 64, а с 64 + startOffset.
    // startOffset = 4 => pc = 68 => pc>>2 = 17.
    // 64 - 17 = 47 => 0x9400002F.
    byte[] packed = new byte[64 + 4];
    packed[64] = 0x40;
    packed[65] = 0x00;
    packed[66] = 0x00;
    packed[67] = 0x94;

    byte[] properties = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(properties, 4u);

    var coder = new SevenZipCoderInfo(
      methodId: [0x0A],
      properties: properties,
      numInStreams: 1,
      numOutStreams: 1);

    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
      coder: coder,
      packed: packed,
      expectedUnpackSize: packed.Length,
      output: out byte[] output);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
    Assert.Equal(0x2F, output[64]);
    Assert.Equal(0x00, output[65]);
    Assert.Equal(0x00, output[66]);
    Assert.Equal(0x94, output[67]);
  }

  [Fact]
  public void DecodeFolderToArray_Bcj_InvalidPropertiesLength_ReturnsInvalidData()
  {
    byte[] packed = [0x00, 0x00, 0x00, 0x00];

    byte[][] methodIds =
    [
      [0x04], // x86
      [0x07], // ARM
      [0x08], // ARMT
      [0x05], // PPC
      [0x09], // SPARC
      [0x06], // IA64
      [0x0A], // ARM64
    ];

    foreach (byte[] methodId in methodIds)
    {
      var coder = new SevenZipCoderInfo(
        methodId: methodId,
        properties: [0x01],
        numInStreams: 1,
        numOutStreams: 1);

      SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder: coder,
        packed: packed,
        expectedUnpackSize: packed.Length,
        output: out byte[] output);

      Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
      Assert.Empty(output);
    }
  }

  private static SevenZipFolderDecodeResult DecodeSingleCoderFolderToArray(
    SevenZipCoderInfo coder,
    ReadOnlySpan<byte> packed,
    int expectedUnpackSize,
    out byte[] output)
  {
    var packInfo = new SevenZipPackInfo(
      packPos: 0,
      packSizes: [(ulong)packed.Length]);

    var folder = new SevenZipFolder(
      Coders: [coder],
      BindPairs: [],
      PackedStreamIndices: [0],
      NumInStreams: 1,
      NumOutStreams: 1);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [[(ulong)expectedUnpackSize]]);

    var streamsInfo = new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);

    return SevenZipFolderDecoder.DecodeFolderToArray(
      streamsInfo: streamsInfo,
      packedStreams: packed,
      folderIndex: 0,
      output: out output);
  }

  private static byte[] Build7zArchive_SingleFile_SingleFolder_Lzma2LzmaChunkedLiteralOnly(
      ReadOnlySpan<byte> plainFileBytes,
      string fileName,
      int dictionarySize,
      int maxUnpackChunkSize)
  {
    // Упакованные данные (LZMA2 stream с LZMA-чанками).
    var lzmaProps = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2);

    byte[] packedStream = Lzma2LzmaEncoder.EncodeLiteralOnlyChunked(
        data: plainFileBytes,
        lzmaProperties: lzmaProps,
        dictionarySize: dictionarySize,
        maxUnpackChunkSize: maxUnpackChunkSize,
        out _);

    // Байт properties для кодера LZMA2 в 7z — это кодировка dictionary size.
    // Чтобы не дублировать маппинг dictionarySize -> propertiesByte в тесте,
    // берём его из Lzma2CopyEncoder (для пустого ввода).
    _ = Lzma2CopyEncoder.Encode([], dictionarySize, out byte lzma2PropertiesByte);

    return Build7zArchive_SingleFile_SingleFolder_Lzma2PackedStream(
        packedStream: packedStream,
        lzma2PropertiesByte: lzma2PropertiesByte,
        plainFileBytesLength: plainFileBytes.Length,
        fileName: fileName);
  }

  private static byte[] Build7zArchive_SingleFile_SingleFolder_Lzma2PackedStream(
      ReadOnlySpan<byte> packedStream,
      byte lzma2PropertiesByte,
      int plainFileBytesLength,
      string fileName)
  {
    // ----- NextHeader ("Header") -----
    // 7z Header = [Header][MainStreamsInfo][FilesInfo][End]
    List<byte> headerPayload =
    [
      SevenZipNid.Header,
      // MainStreamsInfo
      SevenZipNid.MainStreamsInfo,
      // StreamsInfo = [PackInfo][UnpackInfo][SubStreamsInfo][End]
      SevenZipNid.PackInfo,
    ];
    // PackPos
    WriteU64(headerPayload, 0);
    // NumPackStreams
    WriteU64(headerPayload, 1);
    // Size
    headerPayload.Add(SevenZipNid.Size);
    WriteU64(headerPayload, (ulong)packedStream.Length);
    headerPayload.Add(SevenZipNid.End);

    headerPayload.Add(SevenZipNid.UnpackInfo);
    // Folder
    headerPayload.Add(SevenZipNid.Folder);
    WriteU64(headerPayload, 1); // NumFolders
    headerPayload.Add(0); // External = 0

    // Folder описывает цепочку кодеров.
    // NumCoders
    WriteU64(headerPayload, 1);

    // Coder info:
    //   MainByte:
    //     - IDSize = 1 (младшие 4 бита: 1 => 1 байт; 0 считается ошибкой)
    //     - IsSimple = 1 (один входной и один выходной поток)
    //     - HasProperties = 1 (есть свойства кодера)
    //     - HasAttributes = 0
    //     - MoreAlternativeMethods = 0
    //
    // Важно: в 7z флаг "simple" кодируется как (MainByte & 0x10) == 0.
    headerPayload.Add(0b0010_0001); // MainByte: idSize=1 (младшие 4 бита), hasProps=1
                                    // MethodID (LZMA2 = 0x21)
    headerPayload.Add(0x21);
    // Properties
    headerPayload.Add(1); // properties size
    headerPayload.Add(lzma2PropertiesByte);

    // BindPairs и PackedStreamIndices можно не писать:
    //  - при одном выходном потоке NumBindPairs == 0,
    //  - при NumPackedStreams == 1 индекс подразумевается равным 0.

    headerPayload.Add(SevenZipNid.CodersUnpackSize);
    WriteU64(headerPayload, (ulong)plainFileBytesLength);

    headerPayload.Add(SevenZipNid.End); // End of UnpackInfo

    // SubStreamsInfo
    headerPayload.Add(SevenZipNid.SubStreamsInfo);
    headerPayload.Add(SevenZipNid.NumUnpackStream);
    WriteU64(headerPayload, 1);
    headerPayload.Add(SevenZipNid.End);

    headerPayload.Add(SevenZipNid.End); // End of MainStreamsInfo

    // FilesInfo
    headerPayload.Add(SevenZipNid.FilesInfo);
    WriteU64(headerPayload, 1); // NumFiles

    // Name property.
    headerPayload.Add(SevenZipNid.Name);

    // Данные свойства "Name" идут как:
    //   Size (u64)
    //   External (byte)
    //   UTF-16LE null-terminated strings
    // Здесь: один файл.
    var nameBytes = Encoding.Unicode.GetBytes(fileName + "\0");
    WriteU64(headerPayload, (ulong)(1 + nameBytes.Length));
    headerPayload.Add(0); // External = 0
    headerPayload.AddRange(nameBytes);

    headerPayload.Add(SevenZipNid.End); // End of FilesInfo

    headerPayload.Add(SevenZipNid.End); // End of Header

    byte[] nextHeader = [.. headerPayload];
    uint nextHeaderCrc = Crc32.Compute(nextHeader);

    // ----- SignatureHeader -----
    // next header сразу после signature header
    ulong nextHeaderOffset = (ulong)packedStream.Length;
    ulong nextHeaderSize = (ulong)nextHeader.Length;

    SevenZipSignatureHeader sig = new(
        NextHeaderOffset: nextHeaderOffset,
        NextHeaderSize: nextHeaderSize,
        NextHeaderCrc: nextHeaderCrc);

    byte[] sigBytes = new byte[SevenZipSignatureHeader.TotalSize];
    sig.Write(sigBytes);

    // ----- Archive = [SignatureHeader][PackedStreams][NextHeader] -----
    var archive = new byte[sigBytes.Length + packedStream.Length + nextHeader.Length];
    sigBytes.CopyTo(archive, 0);
    packedStream.CopyTo(archive.AsSpan(sigBytes.Length));
    nextHeader.CopyTo(archive, sigBytes.Length + packedStream.Length);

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

  private static byte[] Build7zArchive_SingleFile_SingleFolder_Lzma2Copy(
      ReadOnlySpan<byte> plainFileBytes,
      string fileName,
      int dictionarySize)
  {
    // Упакованные данные (LZMA2 stream с COPY-чанками).
    byte[] packedHeader = Lzma2CopyEncoder.Encode(plainFileBytes, dictionarySize, out byte lzma2PropertiesByte);

    // ----- NextHeader ("Header") -----
    // 7z Header = [Header][MainStreamsInfo][FilesInfo][End]
    List<byte> headerPayload =
    [
      SevenZipNid.Header,
      // MainStreamsInfo
      SevenZipNid.MainStreamsInfo,
      // StreamsInfo = [PackInfo][UnpackInfo][SubStreamsInfo][End]
      SevenZipNid.PackInfo,
    ];
    // PackPos
    WriteU64(headerPayload, 0);
    // NumPackStreams
    WriteU64(headerPayload, 1);
    // Size
    headerPayload.Add(SevenZipNid.Size);
    WriteU64(headerPayload, (ulong)packedHeader.Length);
    headerPayload.Add(SevenZipNid.End);

    headerPayload.Add(SevenZipNid.UnpackInfo);
    // Folder
    headerPayload.Add(SevenZipNid.Folder);
    WriteU64(headerPayload, 1); // NumFolders
    headerPayload.Add(0); // External = 0

    // Folder описывает цепочку кодеров.
    // NumCoders
    WriteU64(headerPayload, 1);

    // Coder info:
    //   MainByte:
    //     - IDSize = 1 (младшие 4 бита: 1 => 1 байт; 0 считается ошибкой)
    //     - IsSimple = 1 (один входной и один выходной поток)
    //     - HasProperties = 1 (есть свойства кодера)
    //     - HasAttributes = 0
    //     - MoreAlternativeMethods = 0
    //
    // Важно: в 7z флаг "simple" кодируется как (MainByte & 0x10) == 0.
    headerPayload.Add(0b0010_0001); // MainByte: idSize=1 (младшие 4 бита), hasProps=1
                                    // MethodID (LZMA2 = 0x21)
    headerPayload.Add(0x21);
    // Properties
    headerPayload.Add(1); // properties size
    headerPayload.Add(lzma2PropertiesByte);

    // BindPairs и PackedStreamIndices можно не писать:
    //  - при одном выходном потоке NumBindPairs == 0,
    //  - при NumPackedStreams == 1 индекс подразумевается равным 0.

    headerPayload.Add(SevenZipNid.CodersUnpackSize);
    WriteU64(headerPayload, (ulong)plainFileBytes.Length);

    headerPayload.Add(SevenZipNid.End); // End of UnpackInfo

    // SubStreamsInfo
    headerPayload.Add(SevenZipNid.SubStreamsInfo);
    headerPayload.Add(SevenZipNid.NumUnpackStream);
    WriteU64(headerPayload, 1);
    headerPayload.Add(SevenZipNid.End);

    headerPayload.Add(SevenZipNid.End); // End of MainStreamsInfo

    // FilesInfo
    headerPayload.Add(SevenZipNid.FilesInfo);
    WriteU64(headerPayload, 1); // NumFiles

    // Name property.
    headerPayload.Add(SevenZipNid.Name);

    // Данные свойства "Name" идут как:
    //   Size (u64)
    //   External (byte)
    //   UTF-16LE null-terminated strings
    // Здесь: один файл.
    var nameBytes = Encoding.Unicode.GetBytes(fileName + "\0");
    WriteU64(headerPayload, (ulong)(1 + nameBytes.Length));
    headerPayload.Add(0); // External = 0
    headerPayload.AddRange(nameBytes);

    headerPayload.Add(SevenZipNid.End); // End of FilesInfo

    headerPayload.Add(SevenZipNid.End); // End of Header

    byte[] nextHeader = [.. headerPayload];
    uint nextHeaderCrc = Crc32.Compute(nextHeader);

    // ----- SignatureHeader -----
    // next header сразу после signature header
    ulong nextHeaderOffset = (ulong)packedHeader.Length;
    ulong nextHeaderSize = (ulong)nextHeader.Length;

    SevenZipSignatureHeader sig = new(
        NextHeaderOffset: nextHeaderOffset,
        NextHeaderSize: nextHeaderSize,
        NextHeaderCrc: nextHeaderCrc);

    byte[] sigBytes = new byte[SevenZipSignatureHeader.TotalSize];
    sig.Write(sigBytes);

    // ----- Archive = [SignatureHeader][PackedStreams][NextHeader] -----
    var archive = new byte[sigBytes.Length + packedHeader.Length + nextHeader.Length];
    sigBytes.CopyTo(archive, 0);
    packedHeader.CopyTo(archive, sigBytes.Length);
    nextHeader.CopyTo(archive, sigBytes.Length + packedHeader.Length);

    return archive;
  }

  // ----- RES-002: limit on in-memory folder unpack (C4) -----

  private static SevenZipCoderInfo CreateLzma1CoderForRed()
  {
    var lzmaProps = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2);
    const int dictionarySize = 1 << 20;

    // Raw LZMA stream (без LZMA-Alone header), маленький, но достаточный для старта декода.
    byte[] packed = new LzmaEncoder(lzmaProps, dictionarySize).EncodeLiteralOnly(new byte[256]);

    byte[] coderProps = new byte[5];
    coderProps[0] = lzmaProps.ToByteOrThrow();
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), (uint)dictionarySize);

    return new SevenZipCoderInfo(
      methodId: [0x03, 0x01, 0x01], // LZMA
      properties: coderProps,
      numInStreams: 1,
      numOutStreams: 1);
  }

  private static SevenZipStreamsInfo CreateSingleCoderStreamsInfo(
      SevenZipCoderInfo coder,
      ReadOnlySpan<byte> packed,
      ulong declaredUnpackSize)
  {
    var packInfo = new SevenZipPackInfo(
      packPos: 0,
      packSizes: [(ulong)packed.Length]);

    var folder = new SevenZipFolder(
      Coders: [coder],
      BindPairs: [],
      PackedStreamIndices: [0],
      NumInStreams: 1,
      NumOutStreams: 1);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [[declaredUnpackSize]]);

    return new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);
  }

  [Fact]
  public void C4_RED_DeclaredUnpack300MiB_SeveralPackedBytes_ReturnsNotSupportedWithoutAllocating()
  {
    // Главный RED: заявленный unpack 300 МиБ (> FLOOR 256 МиБ, < int.MaxValue), packed — несколько байт.
    // До правки декодер выделяет new byte[300 МиБ] → тест падает (дельта аллокаций велика, либо
    // результат не NotSupported). После правки: NotSupported и дельта аллокаций < 1 МиБ.
    const long declaredUnpack = 300L << 20;

    SevenZipCoderInfo coder = CreateLzma1CoderForRed();
    byte[] packedStreams = [0x01, 0x02, 0x03, 0x04, 0x05];
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(coder, packedStreams, (ulong)declaredUnpack);

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — ожидается меньше 1 МиБ после правки");
  }

  // ----- RES-003: предела размера буфера кодека (C5a) -----

  [Fact]
  public void C5A_Unit_MaxCodecBufferBytes_IsOneGiB()
  {
    // Фиксирует утверждённое владельцем значение 2026-10-27, чтобы его изменение было видно в диффе.
    Assert.Equal(1L << 30, SevenZipMemoryPolicy.MaxCodecBufferBytes);
  }

  private static SevenZipCoderInfo CreatePpmdCoderForRed(uint memSize)
  {
    // Свойства PPMd — 5 байт: [0] = order (2..64, чтобы пройти wire-проверку order),
    // [1..4] = memSize (UInt32 LE). Пacked-данные не нужны: аллокация модели происходит
    // до чтения данных, а декод короткого потока вернет не Ok.
    byte[] coderProps = new byte[5];
    coderProps[0] = 2; // order
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), memSize);

    return new SevenZipCoderInfo(
      methodId: [0x03, 0x04, 0x01], // PPMd
      properties: coderProps,
      numInStreams: 1,
      numOutStreams: 1);
  }

  private static SevenZipCoderInfo CreateLzma1CoderForRedDict(uint dictSize)
  {
    // Свойства LZMA — 5 байт: [0] = lc/lp/pb (проверяется TryParse), [1..4] = dictionarySize LE.
    // Пacked-данные произвольные: аллокация словаря происходит до чтения данных.
    byte[] coderProps = new byte[5];
    byte lzmaPropsByte = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2).ToByteOrThrow();
    coderProps[0] = lzmaPropsByte;
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), dictSize);

    return new SevenZipCoderInfo(
      methodId: [0x03, 0x01, 0x01], // LZMA
      properties: coderProps,
      numInStreams: 1,
      numOutStreams: 1);
  }

  private static SevenZipFolderDecodeResult DecodeSingleCoderFolderRed(
      SevenZipCoderInfo coder,
      ulong declaredUnpackSize)
  {
    byte[] packedStreams = [0x01, 0x02, 0x03, 0x04, 0x05];
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(coder, packedStreams, declaredUnpackSize);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    return result;
  }

  [Fact]
  public void C5A_RED_Ppmd_MemSizeOverOneGiB_ReturnsNotSupportedWithoutAllocating()
  {
    // memSize = 1 ГиБ + 1: выше предела политики, ниже int.MaxValue, входит в wire-границы
    // [2048 .. 4294967259]. До правки Ppmd7Model выделяет _alignOffset + memSize (~1 ГиБ) до
    // чтения данных → дельта аллокаций велика либо OutOfMemoryException. После правки —
    // NotSupported и дельта < 1 МиБ.
    const uint memSize = 1073741825; // (1L << 30) + 1

    SevenZipCoderInfo coder = CreatePpmdCoderForRed(memSize);

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderRed(coder, declaredUnpackSize: 16);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.True(
      result == SevenZipFolderDecodeResult.NotSupported,
      $"[RED до правки] результат {result}, дельта аллокаций {delta} байт (модель PPMd выделена до чтения данных)");
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — меньше 1 МиБ после правки");
  }

  [Fact]
  public void C5A_RED_Lzma1_DictionaryOverOneGiB_ReturnsNotSupportedWithoutAllocating()
  {
    // dictionarySize = 1 ГиБ + 1: выше предела политики, ниже int.MaxValue. До правки
    // LzmaDictionary выделяет _buffer = new byte[size] (~1 ГиБ) до чтения данных → дельта
    // аллокаций велика либо OutOfMemoryException. После правки — NotSupported и дельта < 1 МиБ.
    const uint dictSize = 1073741825; // (1L << 30) + 1

    SevenZipCoderInfo coder = CreateLzma1CoderForRedDict(dictSize);

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderRed(coder, declaredUnpackSize: 16);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.True(
      result == SevenZipFolderDecodeResult.NotSupported,
      $"[RED до правки] результат {result}, дельта аллокаций {delta} байт (словарь LZMA выделен до чтения данных)");
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — меньше 1 МиБ после правки");
  }

  // HeavyAlloc: this boundary test really allocates ~1 GiB (PPMd model). The trait lets CI
  // exclude it with --filter "Category!=HeavyAlloc"; it still runs by default so coverage is
  // not lost.
  [Trait("Category", "HeavyAlloc")]
  [Fact]
  public void C5A_Boundary_Ppmd_MemSizeExactlyOneGiB_IsNotRejectedByLimit()
  {
    // memSize ровно 1 ГиБ: предел «не больше» → проверка RES-003 не срабатывает. Фактический
    // результат декода может быть любым другим (данные не декодируются). Тест выделяет ~1 ГиБ,
    // поэтому запускать точечно (см. требования безопасности отчёта).
    const uint memSize = (uint)(1L << 30);

    SevenZipCoderInfo coder = CreatePpmdCoderForRed(memSize);
    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderRed(coder, declaredUnpackSize: 16);

    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, result);
  }

  [Trait("Category", "HeavyAlloc")]
  [Fact]
  public void C5A_Boundary_Lzma1_DictionaryExactlyOneGiB_IsNotRejectedByLimit()
  {
    // dictionarySize ровно 1 ГиБ: предел «не больше» → проверка RES-003 не срабатывает. Фактический
    // результат декода может быть любым другим. Тест выделяет ~1 ГиБ, поэтому запускать точечно.
    const uint dictSize = (uint)(1L << 30);

    SevenZipCoderInfo coder = CreateLzma1CoderForRedDict(dictSize);
    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderRed(coder, declaredUnpackSize: 16);

    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, result);
  }

  [Fact]
  public void C5A_Bcj2_LzmaProducer_DictionaryOverOneGiB_ReturnsNotSupportedWithoutAllocating()
  {
    // RES-003 точка §4.4: продюсер LZMA1 внутри BCJ2. Словарь выделяется целиком до чтения данных,
    // поэтому после правки — NotSupported и дельта аллокаций < 1 МиБ. Тест выделяет ~1 ГиБ только
    // если проверка не сработала, поэтому запускать точечно (см. требования безопасности отчёта).
    const uint dictSize = 1073741825; // (1L << 30) + 1

    SevenZipStreamsInfo streamsInfo = CreateBcj2FolderWithLzmaProducer(dictSize);
    byte[] packedStreams =
    [
      0xC0, 0xC1, 0xC2, // ord0 -> CopyC.in (global in=6)
      0xD0, 0xD1,       // ord1 -> raw BCJ2 slot1 (global in=2)
      0xB0,             // ord2 -> CopyB.in (global in=0)
      0xA0, 0xA1, 0xA2, 0xA3, // ord3 -> producer slot0 .in (global in=5)
    ];

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packedStreams, 0, out byte[][] _);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.True(
      result == SevenZipFolderDecodeResult.NotSupported,
      $"результат {result}, дельта аллокаций {delta} байт — ожидается NotSupported без аллокации словаря");
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — меньше 1 МиБ");
  }

  private static SevenZipCoderInfo CreateLzmaProducerCoderForRed(uint dictSize)
  {
    byte[] coderProps = new byte[5];
    coderProps[0] = new LzmaProperties(Lc: 3, Lp: 0, Pb: 2).ToByteOrThrow();
    BinaryPrimitives.WriteUInt32LittleEndian(coderProps.AsSpan(1, 4), dictSize);
    return new SevenZipCoderInfo(
      methodId: [0x03, 0x01, 0x01], // LZMA
      properties: coderProps,
      numInStreams: 1,
      numOutStreams: 1);
  }

  private static SevenZipStreamsInfo CreateBcj2FolderWithLzmaProducer(uint slot0DictSize)
  {
    // Глобальные inIndex: CopyB=0, BCJ2=1..4, slot0 producer=5, CopyC=6. outIndex: CopyB=0, BCJ2=1,
    // slot0 producer=2, CopyC=3. Повторяет шаблон построения folder'а для продюсеров BCJ2.
    var folder = new SevenZipFolder(
      Coders:
      [
        new SevenZipCoderInfo([0x00], [], 1, 1), // CopyB
        new SevenZipCoderInfo([0x1B], [], 4, 1), // BCJ2
        CreateLzmaProducerCoderForRed(slot0DictSize), // producer slot0
        new SevenZipCoderInfo([0x00], [], 1, 1), // CopyC
      ],
      BindPairs:
      [
        new SevenZipBindPair(InIndex: 1, OutIndex: 2), // BCJ2 slot0 <- producer.out2
        new SevenZipBindPair(InIndex: 3, OutIndex: 3), // BCJ2 slot2 <- CopyC.out3
        new SevenZipBindPair(InIndex: 4, OutIndex: 0), // BCJ2 slot3 <- CopyB.out0
      ],
      PackedStreamIndices: [6UL, 2UL, 0UL, 5UL],
      NumInStreams: 7,
      NumOutStreams: 4);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [3UL, 2UL, 1UL, 4UL]);
    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes:
      [
        [1UL, 123UL, 4UL, 3UL]
      ]);

    return new SevenZipStreamsInfo(packInfo: packInfo, unpackInfo: unpackInfo, subStreamsInfo: null);
  }

  private static SevenZipCoderInfo CreateCopyCoder()
  {
    return new SevenZipCoderInfo(
      methodId: [0x00], // Copy
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);
  }

  // Тесты самой политики (чистая функция, без ФС и потоков).
  [Fact]
  public void C4_Policy_ZeroPacked_ReturnsFloor()
  {
    Assert.Equal(SevenZipMemoryPolicy.FloorBytes, SevenZipMemoryPolicy.GetMaxUnpackBytes(0));
  }

  [Fact]
  public void C4_Policy_NegativePacked_TreatedAsZero_ReturnsFloor()
  {
    Assert.Equal(SevenZipMemoryPolicy.FloorBytes, SevenZipMemoryPolicy.GetMaxUnpackBytes(-1024));
  }

  [Fact]
  public void C4_Policy_AtCapDividedAmplification_ReturnsCap()
  {
    long packedLength = SevenZipMemoryPolicy.CapBytes / SevenZipMemoryPolicy.Amplification;
    Assert.Equal(SevenZipMemoryPolicy.CapBytes, SevenZipMemoryPolicy.GetMaxUnpackBytes(packedLength));
  }

  [Fact]
  public void C4_Policy_LongMaxValue_SaturatesToCapWithoutOverflow()
  {
    Assert.Equal(SevenZipMemoryPolicy.CapBytes, SevenZipMemoryPolicy.GetMaxUnpackBytes(long.MaxValue));
  }

  [Fact]
  public void C4_Policy_FloorBoundary_GetMaxUnpackBytesOne_ReturnsFloor()
  {
    Assert.Equal(SevenZipMemoryPolicy.FloorBytes, SevenZipMemoryPolicy.GetMaxUnpackBytes(1));
  }

  [Fact]
  public void C4_Policy_Monotonic_OnSamplePoints()
  {
    long a = SevenZipMemoryPolicy.GetMaxUnpackBytes(0);
    long[] points = [1L, 100L, 1000L, 4096L, 1 << 20, 3 << 20, 100 << 20,
      SevenZipMemoryPolicy.CapBytes / SevenZipMemoryPolicy.Amplification,
      SevenZipMemoryPolicy.CapBytes / SevenZipMemoryPolicy.Amplification + 1,
      long.MaxValue];
    foreach (long p in points)
    {
      long b = SevenZipMemoryPolicy.GetMaxUnpackBytes(p);
      Assert.True(b >= a, $"non-decreasing at {p}: {a} -> {b}");
      Assert.True(b <= SevenZipMemoryPolicy.CapBytes, $"within cap at {p}: {b}");
      a = b;
    }
  }

  // Граница: ровно на пределе. Пакет такой длины, что предел ровно равен заявленному размеру →
  // предел НЕ срабатывает (результат определяется данными, а не лимитом: Copy-кодер даёт InvalidData).
  [Fact]
  public void C4_Boundary_ExactlyAtLimit_IsNotRejected()
  {
    long packedLength = 5000L;
    long limit = SevenZipMemoryPolicy.GetMaxUnpackBytes(packedLength);

    byte[] packedStreams = new byte[packedLength];
    for (long i = 0; i < packedLength; i++)
      packedStreams[i] = (byte)i;

    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        CreateCopyCoder(), packedStreams, (ulong)limit);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // Граница: на один байт больше лимита → NotSupported.
  [Fact]
  public void C4_Boundary_OneByteOverLimit_IsRejected()
  {
    long packedLength = 5000L;
    long limit = SevenZipMemoryPolicy.GetMaxUnpackBytes(packedLength);

    byte[] packedStreams = new byte[packedLength];

    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        CreateCopyCoder(), packedStreams, (ulong)(limit + 1));

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // Пол (FLOOR). Пакет 1 байт, заявленный размер ровно 256 МиБ → предел не срабатывает;
  // 256 МиБ + 1 байт → NotSupported.
  [Fact]
  public void C4_Floor_256MiBAtFloorWithOnePackedByte_IsNotRejected()
  {
    const long declaredUnpack = 256L << 20; // == FloorBytes
    Assert.Equal(SevenZipMemoryPolicy.FloorBytes, SevenZipMemoryPolicy.GetMaxUnpackBytes(1));

    byte[] packedStreams = [0x42];
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        CreateCopyCoder(), packedStreams, (ulong)declaredUnpack);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, result);
  }

  [Fact]
  public void C4_Floor_256MiBPlusOneByte_IsRejected()
  {
    const long declaredUnpack = (256L << 20) + 1; // > FloorBytes

    byte[] packedStreams = [0x42];
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        CreateCopyCoder(), packedStreams, (ulong)declaredUnpack);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // ----- C4-аддендум (M3, M4, M5, M6) -----

  // Минимальная топология: один Copy-кодер. Проверка суммы RES-002 выполняется до валидации
  // топологии (до ветвления на BCJ2 и линейный конвейер), поэтому структура намеренно минимальна —
  // проверяется именно арифметика суммы folderUnpackSizes, а не декодирование. packedSize — длина
  // packed-региона (используется и для предела GetMaxUnpackBytes, и для чтения в линейном конвейере).
  private static SevenZipStreamsInfo CreateMinimalFolderStreamsInfo(
      ulong[] declaredUnpackSizes, ulong packedSize)
  {
    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [packedSize]);

    var folder = new SevenZipFolder(
      Coders: [CreateCopyCoder()],
      BindPairs: [],
      PackedStreamIndices: [0],
      NumInStreams: 1,
      NumOutStreams: 1);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [declaredUnpackSizes]);

    return new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);
  }

  // Валидная цепочка из двух Copy-кодеров (1 in/1 out), одна bind pair (InIndex=1, OutIndex=0),
  // NumInStreams=NumOutStreams=2, folderUnpackSizes из двух элементов (число == coderCount).
  // Нужна для M3/M6: после обхода проверки суммы топологические проверки не должны сами по себе
  // возвращать NotSupported — иначе они замаскируют проверяемое различие. Вместо NotSupported
  // линейный конвейер доходит до Copy-кодера и возвращает InvalidData (длина packed != объём).
  private static SevenZipStreamsInfo CreateTwoCoderChainStreamsInfo(
      ulong[] declaredUnpackSizes, ulong packedSize)
  {
    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [packedSize]);

    var folder = new SevenZipFolder(
      Coders:
      [
        new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // Copy
        new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // Copy
      ],
      BindPairs: [new SevenZipBindPair(InIndex: 1, OutIndex: 0)],
      PackedStreamIndices: [0],
      NumInStreams: 2,
      NumOutStreams: 2);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [declaredUnpackSizes]);

    return new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);
  }

  // Модельный BCJ2-folder (как в существующих тестах валидации BindPairs): 4 coder-а
  // (Copy, BCJ2, Copy, Copy), 3 bind pair, 4 packed stream. Сумма folderUnpackSizes здесь намеренно
  // превышает предел памяти — проверяется именно RES-002 во второй точке входа, а не декодирование.
  private static SevenZipStreamsInfo CreateBcj2StreamsInfo(ulong[] declaredUnpackSizes)
  {
    var folder = new SevenZipFolder(
      Coders:
      [
        new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // Copy
        new SevenZipCoderInfo(methodId: [0x1B], properties: [], numInStreams: 4, numOutStreams: 1), // BCJ2
        new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // Copy
        new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // Copy
      ],
      BindPairs:
      [
        new SevenZipBindPair(InIndex: 1, OutIndex: 3),
        new SevenZipBindPair(InIndex: 3, OutIndex: 3),
        new SevenZipBindPair(InIndex: 4, OutIndex: 0),
      ],
      PackedStreamIndices: [6UL, 2UL, 0UL, 5UL],
      NumInStreams: 7,
      NumOutStreams: 4);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [3UL, 2UL, 1UL, 4UL]);

    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [declaredUnpackSizes]);

    return new SevenZipStreamsInfo(
      packInfo: packInfo,
      unpackInfo: unpackInfo,
      subStreamsInfo: null);
  }

  // M4: вторая точка входа TryDecodeBcj2InputStreamsToArrays. Сумма folderUnpackSizes (>300 МиБ)
  // превышает предел GetMaxUnpackBytes(5 байт) (=256 МиБ, Floor) -> NotSupported.
  // Ловушка: удаление блока проверки :1385-:1398 -> метод пройдет дальше и вернет
  // InvalidData из TryGetFolderPackedStreamRanges (сумма packSizes [3,2,1,4]=10 > 5-byte packed),
  // а не NotSupported -> тест упадет.
  [Fact]
  public void C4_M4_TryDecodeBcj2InputStreamsToArrays_SumOverLimit_ReturnsNotSupported()
  {
    const ulong each = 300L << 20; // 300 МиБ; сумма с остальными > 256 МиБ (Floor для 5 байт)
    SevenZipStreamsInfo streamsInfo = CreateBcj2StreamsInfo([each, 123UL, 4UL, 3UL]);
    byte[] packedStreams = [0x01, 0x02, 0x03, 0x04, 0x05];

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        decodedInputStreams: out byte[][] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // M6: заявленный поток больше int.MaxValue (ulong.MaxValue). Недоверенный заголовок может указать
  // астрономический объём; декод должен отклонить его как NotSupported, без исключения
  // (OverflowException не допускается — сумма считается с насыщением, а размер каждого потока
  // отбракован проверкой «> int.MaxValue» в конвейере). Фактический результат: NotSupported.
  // Ловушка: если удалить проверку «folderUnpackSizes[i] > int.MaxValue» в линейном конвейере,
  // размер приведётся к int переполнением (-1) и конвейер пойдёт дальше -> InvalidData, а не
  // NotSupported -> тест падает.
  [Fact]
  public void C4_M6_FolderUnpackSizeOverIntMaxValue_ReturnsNotSupportedWithoutException()
  {
    byte[] packedStreams = [0x01, 0x02, 0x03, 0x04, 0x05];
    SevenZipStreamsInfo streamsInfo = CreateTwoCoderChainStreamsInfo(
        [ulong.MaxValue, ulong.MaxValue], packedSize: 5);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // M3: проверяется СУММА, а не максимум. Два потока по 200 МиБ: каждый по отдельности < предела
  // (256 МиБ для 5 байт packed), но сумма 400 МиБ > предела -> NotSupported. Валидная 2-кодерная
  // цепочка (folderUnpackSizes.Length == coderCount == 2): после обхода проверки суммы топологические
  // проверки (в т.ч. folderUnpackSizes.Length != coderCount) не возвращают NotSupported, а линейный
  // конвейер доходит до Copy-кодера и возвращает InvalidData (длина packed != заявленный объём), так что
  // замена суммы на максимум (max(200,200)=200 МиБ < 256 МиБ) делает тест падающим.
  [Fact]
  public void C4_M3_SumOfTwo200MiBStreams_ExceedsLimit_ReturnsNotSupported()
  {
    const ulong each = 200L << 20; // 200 МиБ < Floor(256 МиБ) по отдельности
    byte[] packedStreams = [0x01, 0x02, 0x03, 0x04, 0x05];
    SevenZipStreamsInfo streamsInfo = CreateTwoCoderChainStreamsInfo([each, each], packedSize: 5);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // M5: ветвь усиления политики на уровне декодера (не только пол). packed = Cap/Amplification - 1
  // = 1 048 575 байт -> предел = 1 048 575 * 1024 = 1 073 740 800.
  // 1) заявленая сумма == предел -> НЕ отклоняется (результат != NotSupported; фактический результат
  //    записан в отчёт — InvalidData, т.к. Copy-кодер не выдаст заявленный объём);
  // 2) заявленая сумма == предел + 1 -> NotSupported.
  // Ловушка: замена в декодере «>» на «>=» сделает равенство пределу отклонённым ->
  // утверждение 1 упадет.
  [Fact]
  public void C4_M5_AmplificationBranch_AtLimit_NotRejected_And_OverLimit_Rejected()
  {
    const int packedLength = 1_048_575; // Cap/Amplification - 1
    const long atLimit = 1_073_740_800L; // packedLength * Amplification
    const long overLimit = atLimit + 1;

    byte[] packed = new byte[packedLength];
    for (int i = 0; i < packedLength; i++)
      packed[i] = (byte)i;

    // 1) ровно на пределе -> не NotSupported.
    SevenZipStreamsInfo atLimitInfo = CreateMinimalFolderStreamsInfo(
        [(ulong)atLimit], packedSize: (ulong)packedLength);
    SevenZipFolderDecodeResult atResult = SevenZipFolderDecoder.DecodeFolderToArray(
        atLimitInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, atResult);

    // 2) на один байт больше -> NotSupported.
    SevenZipStreamsInfo overLimitInfo = CreateMinimalFolderStreamsInfo(
        [(ulong)overLimit], packedSize: (ulong)packedLength);
    SevenZipFolderDecodeResult overResult = SevenZipFolderDecoder.DecodeFolderToArray(
        overLimitInfo, packed, 0, SevenZipDecodeOptions.Default, out byte[] _);
    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, overResult);
  }

  // ----- C4b (M9 v2): вывод числа потоков folder'а из длин массивов -----

  // Макет BCJ2-folder: один BCJ2-кодер (4 in / 1 out), BindPairs = [] (0 bind pair),
  // PackedStreamIndices = [0,1,2,3] (4 packed stream). NumInStreams/NumOutStreams задаются вызовом —
  // это «заявленные» из недоверенного заголовка счётчики, которые до правки прямо шли в
  // new int[totalIn]/new int[totalOut].
  private static SevenZipStreamsInfo CreateBcj2FolderWithDeclaredCounts(
      ulong numInStreams, ulong numOutStreams)
  {
    var folder = new SevenZipFolder(
      Coders:
      [
        new SevenZipCoderInfo(methodId: [0x1B], properties: [], numInStreams: 4, numOutStreams: 1), // BCJ2
      ],
      BindPairs: [],
      PackedStreamIndices: [0UL, 1UL, 2UL, 3UL],
      NumInStreams: numInStreams,
      NumOutStreams: numOutStreams);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [1UL, 1UL, 1UL, 1UL]);
    var unpackInfo = new SevenZipUnpackInfo(folders: [folder], folderUnpackSizes: [[1UL]]);
    return new SevenZipStreamsInfo(packInfo: packInfo, unpackInfo: unpackInfo, subStreamsInfo: null);
  }

  // M9_in: заявленный NumInStreams огромен (30_000_000), NumOutStreams = 1. Сумма счётчиков
  // кодеров (4 + 1 = 5) не равна заявленному totalIn (30 млн), поэтому декод отклоняет структуру как
  // InvalidData — и до правки, и после. До правки в TryDecodeBcj2InputStreamsToArrays выделялись
  // in/out-таблицы размером totalIn/totalOut (int[30 млн] ≈ 114 МиБ); после M9-правки таблицы не
  // выделяются вовсе, но отказ остаётся тем же (InvalidData), потому что сумма инкрементов coder-ов
  // (inCursor/outCursor) не равна заявленному totalIn/totalOut. Тест фиксирует свойство безопасности —
  // отсутствие большой аллокации: дельта < 1 МиБ.
  [Fact]
  public void C4_M9_in_TryDecodeBcj2HugeNumInStreams_NoBigAllocation()
  {
    const ulong claimedIn = 30_000_000UL;
    SevenZipStreamsInfo streamsInfo = CreateBcj2FolderWithDeclaredCounts(claimedIn, numOutStreams: 1UL);
    byte[] packedStreams = [0x00, 0x00, 0x00, 0x00];

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        decodedInputStreams: out byte[][] _);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — ожидается меньше 1 МиБ (до правки ~114 МиБ: int[30 млн])");
  }

  // M9_out: заявлены NumOutStreams огромен (30_000_000), NumInStreams = 4. Сумма счётчиков кодеров
  // (4 + 1 = 5) не равна заявленному totalOut (30 млн), поэтому декод отклоняет структуру как
  // InvalidData — и до правки, и после. До правки в TryDecodeBcj2InputStreamsToArrays выделялись
  // in/out-таблицы размером totalIn/totalOut (int[30 млн] ≈ 114 МиБ); после M9-правки таблицы не
  // выделяются вовсе, но отказ остаётся тем же (InvalidData), потому что сумма инкрементов coder-ов
  // (inCursor/outCursor) не равна заявленному totalOut. Тот же принцип безопасности: дельта < 1 МиБ.
  [Fact]
  public void C4_M9_out_TryDecodeBcj2HugeNumOutStreams_NoBigAllocation()
  {
    const ulong claimedOut = 30_000_000UL;
    SevenZipStreamsInfo streamsInfo = CreateBcj2FolderWithDeclaredCounts(numInStreams: 4UL, numOutStreams: claimedOut);
    byte[] packedStreams = [0x00, 0x00, 0x00, 0x00];

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        decodedInputStreams: out byte[][] _);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — ожидается меньше 1 МиБ (до правки ~114 МиБ: int[30 млн])");
  }

  // №3 (согласованность, GREEN до и после): корректный BCJ2-folder — один BCJ2-кодер
  // (4 in / 1 out), BindPairs.Length = 0, PackedStreamIndices.Length = 4. totalIn = 0 + 4 = 4 =
  // NumInStreams, totalOut = 0 + 1 = 1 = NumOutStreams — тождество выполняется. Правка не
  // отклоняет структуру (образец — существующий BCJ2-тест файла).
  [Fact]
  public void C4_M9_3_SingleBcj2Folder_ValidCounts_DecodesOk()
  {
    SevenZipStreamsInfo streamsInfo = CreateBcj2FolderWithDeclaredCounts(numInStreams: 4UL, numOutStreams: 1UL);
    byte[] packedStreams = [0x10, 0x20, 0x30, 0x40];

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        decodedInputStreams: out byte[][] _);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
  }

  // №4 (согласованность, GREEN до и после): двухкодерная цепочка из C4-аддендума — 2 Copy-кодера,
  // BindPairs.Length = 1, PackedStreamIndices.Length = 1, NumInStreams = 2, NumOutStreams = 2.
  // totalIn = 1 + 1 = 2 = NumInStreams, totalOut = 1 + 1 = 2 = NumOutStreams — тождество. Маршрут —
  // линейный конвейер DecodeFolderToArray (не BCJ2), правка его не трогает; выводимые значения
  // совпадают с заявлеными (folderUnpackSizes [2,2] при packedSize 2).
  [Fact]
  public void C4_M9_4_TwoCoderChain_ValidCounts_DecodesOk()
  {
    byte[] packedStreams = [0xAA, 0xBB];
    SevenZipStreamsInfo streamsInfo = CreateTwoCoderChainStreamsInfo([2UL, 2UL], packedSize: 2);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.Ok, result);
  }

  // Предельное значение (добавляется после правки, §5.1): NumInStreams = int.MaxValue + 1.
  // Срабатывает сохранённый guard (> int.MaxValue → NotSupported); аллокация не начинается,
  // дельта < 1 МиБ. Тест проверяет, что правка M9 не устранил этот guard.
  [Fact]
  public void C4_M9_5_NumInStreamsOverIntMaxValue_ReturnsNotSupportedByGuard()
  {
    const ulong overMax = (ulong)int.MaxValue + 1UL;
    SevenZipStreamsInfo streamsInfo = CreateBcj2FolderWithDeclaredCounts(overMax, numOutStreams: 1UL);
    byte[] packedStreams = [0x00, 0x00, 0x00, 0x00];

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        decodedInputStreams: out byte[][] _);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — ожидается меньше 1 МиБ");
  }

  // №5 (новый, из кросс-семейного ревью, §4): дубликаты OutIndex в BindPairs. totalOut = 4, а
  // OutIndex всех BindPair'ов = {0, 2, 3, 2} (индекс 2 занят дважды). Число различных занятых
  // индексов = 3, значит свободный ровно один (индекс 1), и декод должен продолжить работу —
  // результат НЕ NotSupported. Ошибочная реализация «свободных = totalOut - BindPairs.Length»
  // вычислила бы 4 - 4 = 0 и вернула NotSupported -> тест падал бы. Именно этот случай, когда в
  // HashSet попадают дубликаты: важно РАЗЛИЧНЫЕ индексы (usedOutIndices.Count), а не длина
  // массивa BindPairs. Тест утверждает лишь absence NotSupported (точный код результата зависит
  // от дальнейшей раскладки BCJ2 и приведён в отчёте) и дельту аллокаций < 1 МиБ.
  [Fact]
  public void C4_M9_6_DuplicateOutIndex_BindPairs_UsesDistinctCount_NotNotSupported()
  {
    byte[] packedStreams =
    [
      0xC0, 0xC1, 0xC2,             // ord0 -> CopyC.in (global in=6)
      0xD0, 0xD1,                   // ord1 -> raw BCJ2 slot1 (global in=2)
      0xB0,                         // ord2 -> CopyB.in (global in=0)
      0xA0, 0xA1, 0xA2, 0xA3,       // ord3 -> CopyA.in (global in=5)
    ];

    SevenZipStreamsInfo streamsInfo = CreateBcj2DuplicateOutIndexStreamsInfo();

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    // Именно это свойство дискриминирует HashSet по различным индексам.
    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, result);
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — ожидается меньше 1 МиБ");
  }

  private static SevenZipStreamsInfo CreateBcj2DuplicateOutIndexStreamsInfo()
  {
    // Глобальные outIndex: CopyB=0, BCJ2=1, CopyA=2, CopyC=3.
    // Три BindPair собирают входа BCJ2 (slot0<-CopyA.out2, slot2<-CopyC.out3, slot3<-CopyB.out0).
    // Четвёрый BindPair (InIndex=5, не входящий в входа BCJ2) намеренно дублирует OutIndex=2:
    // в TryDecodeBcj2InputStreamsToArrays он не участвует, но верхний scan в DecodeFolderToArray
    // кладёт его в HashSet. В итоге Occupied = {0,2,3} (различных = 3), свободный один (1).
    var folder = new SevenZipFolder(
        Coders:
        [
          new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // coder 0 = CopyB
          new SevenZipCoderInfo(methodId: [0x1B], properties: [], numInStreams: 4, numOutStreams: 1), // coder 1 = BCJ2
          new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // coder 2 = CopyA
          new SevenZipCoderInfo(methodId: [0x00], properties: [], numInStreams: 1, numOutStreams: 1), // coder 3 = CopyC
        ],
        BindPairs:
        [
          new SevenZipBindPair(InIndex: 1, OutIndex: 2),
          new SevenZipBindPair(InIndex: 3, OutIndex: 3),
          new SevenZipBindPair(InIndex: 4, OutIndex: 0),
          new SevenZipBindPair(InIndex: 5, OutIndex: 2), // дубликат OutIndex
        ],
        PackedStreamIndices: [6UL, 2UL, 0UL, 5UL],
        NumInStreams: 7,
        NumOutStreams: 4);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [3UL, 2UL, 1UL, 4UL]);
    var unpackInfo = new SevenZipUnpackInfo(
        folders: [folder],
        folderUnpackSizes: [[1UL, 123UL, 4UL, 3UL]]);
    return new SevenZipStreamsInfo(packInfo: packInfo, unpackInfo: unpackInfo, subStreamsInfo: null);
  }

  // ----- RES-003: предел словаря LZMA2 (C5b) -----

  // Покрывает таблицу TryDecodeDictionarySize — на ней держится весь шаг: p=36 даёт ровно 1 ГиБ
  // (наибольшее допустимое), p=37 — 1,5 ГиБ (первое значение выше предела политики, но ниже
  // int.MaxValue, поэтому оно именно политически отклоняется, а не по представимости).
  [Fact]
  public void C5B_Unit_TryDecodeDictionarySize_Table()
  {
    // p = 36 → (2 | 0) << (18 + 11) = 2^29... проверка ниже фактическими числами.
    Assert.True(SevenZipLzma2Coder.TryDecodeDictionarySize(36, out uint d36));
    Assert.Equal(1073741824u, d36); // ровно 1 ГиБ

    Assert.True(SevenZipLzma2Coder.TryDecodeDictionarySize(37, out uint d37));
    Assert.Equal(1610612736u, d37); // 1,5 ГиБ — первое отклоняемое политикой

    Assert.True(SevenZipLzma2Coder.TryDecodeDictionarySize(40, out uint d40));
    Assert.Equal(0xFFFFFFFFu, d40);

    Assert.False(SevenZipLzma2Coder.TryDecodeDictionarySize(41, out _));
  }

  // Мусор, отваливающийся на парсинге заголовка LZMA2 (первый байт 0x03..0x7F — неиспользуемый
  // диапазон), без выделения словаря. Нужен, чтобы RED доказывался сменой кода отказа, а не
  // наблюдением аллокации (аллокация LZMA2 ленива — при первом чанке данных).
  private static byte[] Lzma2InvalidHeaderGarbage(int length)
  {
    byte[] garbage = new byte[length];
    if (garbage.Length > 0)
      garbage[0] = 0x03;
    return garbage;
  }

  // Свойства LZMA2 — ОДИН байт (в отличие от пяти байт LZMA1). propertiesByte = 37 => 1,5 ГиБ.
  private static SevenZipCoderInfo CreateLzma2CoderForRed(byte propertiesByte)
  {
    return new SevenZipCoderInfo(
      methodId: [0x21], // LZMA2
      properties: [propertiesByte],
      numInStreams: 1,
      numOutStreams: 1);
  }

  // RED №1 (§4.3, in-memory конвейер DecodeFolderToArray). До правки — InvalidData (мусор на
  // заголовке), после правки — NotSupported (словарь 1,5 ГиБ > предела политики до входа в кодекс).
  [Fact]
  public void C5B_RED_InMemory_Lzma2Dictionary1_5GiB_ReturnsNotSupported()
  {
    SevenZipCoderInfo coder = CreateLzma2CoderForRed(propertiesByte: 37);
    byte[] packedStreams = Lzma2InvalidHeaderGarbage(8);
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        coder, packedStreams, declaredUnpackSize: 16UL);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // RED №2 (§4.1, быстрый потоковый путь DecodeFolderToStream для одиночного LZMA2-folder).
  [Fact]
  public void C5B_RED_FastStream_Lzma2Dictionary1_5GiB_ReturnsNotSupported()
  {
    SevenZipCoderInfo coder = CreateLzma2CoderForRed(propertiesByte: 37);
    byte[] packedStreams = Lzma2InvalidHeaderGarbage(8);
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        coder, packedStreams, declaredUnpackSize: 16UL);

    using var output = new MemoryStream();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToStream(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, output, out long _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // RED №3 (§4.2, потоковый декод из архива-Stream). Архив-поток — тот же мусор, packStart/packSize
  // указывают на него (образец — существующие тесты DecodeFolderStreamToStream).
  [Fact]
  public void C5B_RedStreamFromArchive_Lzma2Dictionary1_5GiB_ReturnsNotSupported()
  {
    SevenZipCoderInfo coder = CreateLzma2CoderForRed(propertiesByte: 37);
    byte[] packed = Lzma2InvalidHeaderGarbage(8);
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        coder, packed, declaredUnpackSize: 16UL);

    using var archive = new MemoryStream(packed);
    using var output = new MemoryStream();
    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderStreamToStream(
        streamsInfo, archive, packedBaseOffset: 0, folderIndex: 0, SevenZipDecodeOptions.Default,
        output, out long _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // Продюсер LZMA2 внутри BCJ2 (пункт «продюсер BCJ2» в задании). Аналог CreateBcj2FolderWithLzmaProducer,
  // но producer-кодер — LZMA2 с однобайтовым свойствами. producer (coder index 2) отдаётся на slot0 BCJ2.
  private static SevenZipStreamsInfo CreateBcj2FolderWithLzma2Producer(byte propertiesByte)
  {
    var folder = new SevenZipFolder(
      Coders:
      [
        new SevenZipCoderInfo([0x00], [], 1, 1), // CopyB
        new SevenZipCoderInfo([0x1B], [], 4, 1), // BCJ2
        new SevenZipCoderInfo([0x21], [propertiesByte], 1, 1), // producer slot0 (LZMA2)
        new SevenZipCoderInfo([0x00], [], 1, 1), // CopyC
      ],
      BindPairs:
      [
        new SevenZipBindPair(InIndex: 1, OutIndex: 2), // BCJ2 slot0 <- producer.out2
        new SevenZipBindPair(InIndex: 3, OutIndex: 3), // BCJ2 slot2 <- CopyC.out3
        new SevenZipBindPair(InIndex: 4, OutIndex: 0), // BCJ2 slot3 <- CopyB.out0
      ],
      PackedStreamIndices: [6UL, 2UL, 0UL, 5UL],
      NumInStreams: 7,
      NumOutStreams: 4);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [3UL, 2UL, 1UL, 4UL]);
    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes:
      [
        [1UL, 123UL, 4UL, 3UL]
      ]);

    return new SevenZipStreamsInfo(packInfo: packInfo, unpackInfo: unpackInfo, subStreamsInfo: null);
  }

  // OVERLOAD for MINOR-2: lets the caller set the producer's packed length and its declared output
  // size. folderUnpackSizes[2] is the LZMA2 producer's own out-stream, so producerDeclaredSize
  // becomes expectedSize in the bounded call. Only those two values differ from the single-parameter
  // helper; the producer slice stays at offset 6 because the first three pack sizes stay 3, 2, 1.
  private static SevenZipStreamsInfo CreateBcj2FolderWithLzma2Producer(
      byte propertiesByte, byte[] producerPacked, int producerDeclaredSize)
  {
    var folder = new SevenZipFolder(
      Coders:
      [
        new SevenZipCoderInfo([0x00], [], 1, 1), // CopyB
        new SevenZipCoderInfo([0x1B], [], 4, 1), // BCJ2
        new SevenZipCoderInfo([0x21], [propertiesByte], 1, 1), // producer slot0 (LZMA2)
        new SevenZipCoderInfo([0x00], [], 1, 1), // CopyC
      ],
      BindPairs:
      [
        new SevenZipBindPair(InIndex: 1, OutIndex: 2), // BCJ2 slot0 <- producer.out2
        new SevenZipBindPair(InIndex: 3, OutIndex: 3), // BCJ2 slot2 <- CopyC.out3
        new SevenZipBindPair(InIndex: 4, OutIndex: 0), // BCJ2 slot3 <- CopyB.out0
      ],
      PackedStreamIndices: [6UL, 2UL, 0UL, 5UL],
      NumInStreams: 7,
      NumOutStreams: 4);

    var packInfo = new SevenZipPackInfo(packPos: 0, packSizes: [3UL, 2UL, 1UL, (ulong)producerPacked.Length]);
    var unpackInfo = new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes:
      [
        [1UL, 123UL, (ulong)producerDeclaredSize, 3UL]
      ]);

    return new SevenZipStreamsInfo(packInfo: packInfo, unpackInfo: unpackInfo, subStreamsInfo: null);
  }

  // RED №4 (продюсер LZMA2 внутри BCJ2). packed-регион 10 байт, producer-срез лежит по смещению 6,
  // поэтому packed[6] = 0x03 (валидный заголовок ломается на парсинге, без аллокации словаря).
  [Fact]
  public void C5B_RED_Bcj2Lzma2Producer_Lzma2Dictionary1_5GiB_ReturnsNotSupported()
  {
    SevenZipStreamsInfo streamsInfo = CreateBcj2FolderWithLzma2Producer(propertiesByte: 37);

    byte[] packedStreams = new byte[10];
    packedStreams[6] = 0x03; // срез producer-кодера (slot0) начинается со смещения 6

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
        streamsInfo, packedStreams, 0, out byte[][] _);

    Assert.Equal(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // Граничный тест (§5.3): propertiesByte = 36 => ровно 1 ГиБ. Предел строгий «>», поэтому на
  // границе отклонения не происходит — фактический код не NotSupported (на мусоре — InvalidData).
  [Trait("Category", "HeavyAlloc")]
  [Fact]
  public void C5B_Boundary_Lzma2DictionaryExactly1GiB_IsNotRejectedByLimit()
  {
    SevenZipCoderInfo coder = CreateLzma2CoderForRed(propertiesByte: 36);
    byte[] packedStreams = Lzma2InvalidHeaderGarbage(8);
    SevenZipStreamsInfo streamsInfo = CreateSingleCoderStreamsInfo(
        coder, packedStreams, declaredUnpackSize: 16UL);

    SevenZipFolderDecodeResult result = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo, packedStreams, 0, SevenZipDecodeOptions.Default, out byte[] _);

    Assert.NotEqual(SevenZipFolderDecodeResult.NotSupported, result);
  }

  // ============================================================
  // SEC-012a: фактический вывод LZMA2 in-memory маршрута ограничен заявленным размером.
  // ============================================================

  // §5.1 (главный RED): in-memory конвейер DecodeFolderToArray → TryDecodeLzma2Coder.
  // Настоящий LZMA2-поток (Lzma2CopyEncoder) распаковывается в N = 2 МиБ нулей, но в метаданных
  // folder'а заявлено 16 байт. Код результата НЕ меняется: до правки декод идёт до сверки длины и
  // тоже даёт InvalidData, поэтому красный статус до правки обеспечивается УТВЕРЖДЕНИЕМ ПРО ДЕЛЬТУ
  // аллокаций (мегабайты до правки), а не кодом отказа. После правки предел = 16 останавливает рост
  // выхода сразу: NeedMoreOutput → InvalidData, выход не материализуется, дельта < 1 МиБ
  // (буфер словаря 4 КиБ + служебные объекты).
  [Fact]
  public void SEC012A_RED_InMemory_Lzma2ActualGreaterThanDeclared_InvalidDataWithBoundedAllocation()
  {
    const int declaredUnpack = 16;
    const int actualOutput = 2 << 20; // 2 МиБ фактического вывода (нули → быстрое копирование).

    byte[] plain = new byte[actualOutput];
    byte[] packed = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte lzma2PropertiesByte);

    SevenZipCoderInfo coder = CreateLzma2CoderForRed(lzma2PropertiesByte);

    long before = GC.GetAllocatedBytesForCurrentThread();
    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder, packed, declaredUnpack, out byte[] decoded);
    long after = GC.GetAllocatedBytesForCurrentThread();
    long delta = after - before;

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(decoded);
    Assert.True(
      delta < 1_048_576,
      $"дельта аллокаций {delta} байт — ожидается меньше 1 МиБ после правки (предел = {declaredUnpack})");
  }

  // MINOR-1: declared size 0 while the stream legitimately decodes to 512 bytes. The payload is
  // all zeros, so the packed tail is all zeros and the zero-tail allowance
  // (SevenZipFolderDecoder.cs:1070-1081) would accept the folder: only the NeedMoreOutput branch
  // (SevenZipFolderDecoder.cs:1055) rejects it. Verified by the team lead: with that branch removed
  // this test fails with Actual: Ok, so the assertion is load-bearing.
  [Fact]
  public void SEC012A_DeclaredZero_Lzma2HasRealData_ReturnsInvalidData()
  {
    byte[] plain = new byte[512]; // all zeros -> packed tail is all zeros

    byte[] packed = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte lzma2PropertiesByte);

    SevenZipCoderInfo coder = CreateLzma2CoderForRed(lzma2PropertiesByte);
    SevenZipFolderDecodeResult result = DecodeSingleCoderFolderToArray(
        coder, packed, expectedUnpackSize: 0, out byte[] decoded);

    Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
    Assert.Empty(decoded);
  }

  // §5.3: прямая проверка внутреннего метода DecodeToArrayBounded на настоящем LZMA2-потоке
  // (через InternalsVisibleTo). Три случая: предел меньше вывода → NeedMoreOutput без материализации;
  // предел ровно равен выводу → Finished и полный выход (граница не откусывает последний байт);
  // предел 0 на потоке из одного маркера конца → Finished и пустой выход.
  [Fact]
  public void SEC012A_Bounded_UnderDeclared_ReturnsNeedMoreOutputWithEmptyOutput()
  {
    byte[] plain = new byte[100_000]; // actual output = 100000 bytes
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i * 7 + 3);
    byte[] packed = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte lzma2PropertiesByte);

    Lzma2DecodeResult result = Lzma2Decoder.DecodeToArrayBounded(
        packed, lzma2PropertiesByte, maxOutputBytes: 16, out byte[] output, out int bytesConsumed);

    Assert.Equal(Lzma2DecodeResult.NeedMoreOutput, result);
    Assert.Empty(output);
    // The first chunk header (and part of the payload) must be consumed before the limit refusal;
    // bytesConsumed is bounded by [0, packed.Length] and does not measure any allocation.
    Assert.True(bytesConsumed > 0, "the first chunk header must have been consumed before refusal");
    Assert.InRange(bytesConsumed, 0, packed.Length);
  }

  [Fact]
  public void SEC012A_Bounded_ExactlyDeclared_ReturnsFinishedWithFullOutput()
  {
    byte[] plain = new byte[100_000];
    for (int i = 0; i < plain.Length; i++)
      plain[i] = (byte)(i * 7 + 3);
    byte[] packed = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte lzma2PropertiesByte);

    Lzma2DecodeResult result = Lzma2Decoder.DecodeToArrayBounded(
        packed, lzma2PropertiesByte, maxOutputBytes: plain.Length, out byte[] output, out int _);

    Assert.Equal(Lzma2DecodeResult.Finished, result);
    Assert.Equal(plain.Length, output.Length);
    Assert.Equal(plain, output);
  }

  [Fact]
  public void SEC012A_Bounded_ZeroDeclared_EndMarkerOnly_ReturnsFinishedWithEmptyOutput()
  {
    // Пустой ввод → Lzma2CopyEncoder пишет ровно один байт маркера конца (0x00).
    byte[] packed = Lzma2CopyEncoder.Encode([], dictionarySize: 4096, out byte lzma2PropertiesByte);
    Assert.Single(packed);
    Assert.Equal(0x00, packed[0]);

    Lzma2DecodeResult result = Lzma2Decoder.DecodeToArrayBounded(
        packed, lzma2PropertiesByte, maxOutputBytes: 0, out byte[] output, out int _);

    Assert.Equal(Lzma2DecodeResult.Finished, result);
    Assert.Empty(output);
  }

  // §5.4 (MINOR-2): the BCJ2 producer limit path (SevenZipFolderDecoder.cs:1697-1710) has no test
  // for the NeedMoreOutput -> InvalidData mapping. Both producer sizes below are rejected by that
  // branch; with an all-zero payload the producer zero-tail allowance (:1718-1726) would otherwise
  // accept the folder. The existing RES-003 BCJ2 test (above) is left untouched and stays green.
  [Fact]
  public void SEC012B_Bcj2Lzma2Producer_BoundedLimit_ReturnsInvalidData()
  {
    // Two sub-cases in one test, both via the producer route (TryDecodeBcj2InputStreamsToArrays).
    foreach (int producerDeclaredSize in new[] { 16, 0 })
    {
      byte[] plain = new byte[4096]; // zeros -> cheap copy chunks
      byte[] producer = Lzma2CopyEncoder.Encode(plain, dictionarySize: 4096, out byte props);

      SevenZipStreamsInfo si =
          CreateBcj2FolderWithLzma2Producer(props, producer, producerDeclaredSize);

      byte[] packed = new byte[6 + producer.Length];
      producer.CopyTo(packed.AsSpan(6)); // first three pack streams stay garbage

      SevenZipFolderDecodeResult result = SevenZipFolderDecoder.TryDecodeBcj2InputStreamsToArrays(
          si, packed, 0, out byte[][] decodedInputStreams);

      Assert.Equal(SevenZipFolderDecodeResult.InvalidData, result);
      Assert.Empty(decodedInputStreams);
    }
  }
}
