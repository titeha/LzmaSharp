using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Проверка, что kCRC-ветвь <see cref="SevenZipSubStreamsInfoReader"/> проверяет доступный вход
/// ДО аллокации по недоверенному счётчику <c>NumUnpackStream</c> (AUDIT15-B2).
/// </summary>
public sealed class SevenZipSubStreamsInfoReaderCrcAdmissionTests
{
  private const ulong HostileStreams = 100_000_000UL; // ~100 М: bool[]+uint[] ≈ 500 Мб до правки,
                                                      // заметно больше 1 Мб (доказывают дефект),
                                                      // но ниже объектного предела 2 Гб и без OOM.
  private const long AllocationBudget = 1_048_576; // 1 Мб — допустимая дельта аллокаций после правки.

  [Fact]
  public void TryRead_Crc_ОгромныйСчётчик_БезДанных_НеАллоцирует_ИВозвращаетNeedMoreInput()
  {
    // kCRC без байт данных: един хвост 0x00 (End) читается как AllAreDefined=0, затем проверка
    // битовой карты ceil(Streams/8). До правки аллоцируется bool[100M]+uint[100M] ≈ 500 Мб;
    // после — отказ до любой аллокации.
    var unpackInfo = CreateSingleOutputUnpackInfo(folderUnpackSize: 10);

    var header = new List<byte> { SevenZipNid.SubStreamsInfo, SevenZipNid.NumUnpackStream };
    SevenZipEncodedUInt64.TryWrite(header, HostileStreams, out _);
    header.Add(SevenZipNid.Crc);
    header.Add(SevenZipNid.End); // End-байт штатно читается как AllAreDefined=0
    byte[] bytes = header.ToArray();

    long before = GC.GetAllocatedBytesForCurrentThread();
    var r = SevenZipSubStreamsInfoReader.TryRead(bytes, unpackInfo, out var sub, out int consumed);
    long after = GC.GetAllocatedBytesForCurrentThread();

    Assert.Equal(SevenZipSubStreamsInfoReadResult.NeedMoreInput, r);
    Assert.Equal(0, consumed);
    Assert.Null(sub);
    long deltaAlloc = after - before;
    Assert.True(deltaAlloc < AllocationBudget, $"Аллокация {deltaAlloc} байт превышает допустимый предел {AllocationBudget}");
  }

  [Fact]
  public void TryRead_Crc_ОгромныйСчётчик_AllAreDefined1_БезДанных_НеАллоцирует_ИВозвращаетNeedMoreInput()
  {
    // AllAreDefined=1, но CRC-байт нет: crcBytes = 4*Streams > доступных. До правки аллокация
    // bool[100M]+uint[100M] ≈ 500 Мб; после — отказ до любой аллокации.
    var unpackInfo = CreateSingleOutputUnpackInfo(folderUnpackSize: 10);

    var header = new List<byte> { SevenZipNid.SubStreamsInfo, SevenZipNid.NumUnpackStream };
    SevenZipEncodedUInt64.TryWrite(header, HostileStreams, out _);
    header.Add(SevenZipNid.Crc);
    header.Add(0x01); // AllAreDefined = 1 (все определённые)
    header.Add(SevenZipNid.End);
    byte[] bytes = header.ToArray();

    long before = GC.GetAllocatedBytesForCurrentThread();
    var r = SevenZipSubStreamsInfoReader.TryRead(bytes, unpackInfo, out var sub, out int consumed);
    long after = GC.GetAllocatedBytesForCurrentThread();

    Assert.Equal(SevenZipSubStreamsInfoReadResult.NeedMoreInput, r);
    Assert.Equal(0, consumed);
    Assert.Null(sub);
    long deltaAlloc = after - before;
    Assert.True(deltaAlloc < AllocationBudget, $"Аллокация {deltaAlloc} байт превышает допустимый предел {AllocationBudget}");
  }

  [Fact]
  public void TryRead_Crc_ВсеОпределённые_ЧитаетЗначенияCRC()
  {
    // 2 stream'а, все CRC заданы (AllAreDefined=1), CRC на уровне stream (без folder-CRC).
    var unpackInfo = CreateSingleOutputUnpackInfo(folderUnpackSize: 10);

    byte[] src =
    [
      SevenZipNid.SubStreamsInfo,
      SevenZipNid.NumUnpackStream,
      0x02,
      SevenZipNid.Size,
      0x03, // size[0]=3, size[1]=folderTotal-sum=7
      SevenZipNid.Crc,
      0x01, // AllAreDefined = 1
      0x11, 0x22, 0x33, 0x44, // CRC stream 0
      0x55, 0x66, 0x77, 0x88, // CRC stream 1
      SevenZipNid.End,
    ];

    var r = SevenZipSubStreamsInfoReader.TryRead(src, unpackInfo, out var sub, out int consumed);

    Assert.Equal(SevenZipSubStreamsInfoReadResult.Ok, r);
    Assert.Equal(src.Length, consumed);
    Assert.NotNull(sub);
    Assert.Equal([2UL], sub!.NumUnpackStreamsPerFolder);
    Assert.Equal([3UL, 7UL], sub!.UnpackSizesPerFolder[0]);
    Assert.Equal([true, true], sub!.UnpackCrcDefinedPerFolder![0]);
    Assert.Equal(0x44332211u, sub!.UnpackCrcPerFolder![0][0]);
    Assert.Equal(0x88776655u, sub!.UnpackCrcPerFolder![0][1]);
  }

  [Fact]
  public void TryRead_Crc_ЧастичноОпределённые_ЧитаетЗначенияCRC()
  {
    // 2 stream'а: определён только stream 0 (бит 0 = 0x80), stream 1 — не определён.
    var unpackInfo = CreateSingleOutputUnpackInfo(folderUnpackSize: 10);

    byte[] src =
    [
      SevenZipNid.SubStreamsInfo,
      SevenZipNid.NumUnpackStream,
      0x02,
      SevenZipNid.Size,
      0x03,
      SevenZipNid.Crc,
      0x00, // AllAreDefined = 0 (нужна битовая карта)
      0x80, // stream 0 определён, stream 1 — нет
      0xAA, 0xBB, 0xCC, 0xDD, // CRC stream 0
      SevenZipNid.End,
    ];

    var r = SevenZipSubStreamsInfoReader.TryRead(src, unpackInfo, out var sub, out int consumed);

    Assert.Equal(SevenZipSubStreamsInfoReadResult.Ok, r);
    Assert.Equal(src.Length, consumed);
    Assert.NotNull(sub);
    Assert.Equal([true, false], sub!.UnpackCrcDefinedPerFolder![0]);
    Assert.Equal(0xDDCCBBAAu, sub!.UnpackCrcPerFolder![0][0]);
    // stream 1 не определён — значение по умолчанию 0.
    Assert.Equal(0u, sub!.UnpackCrcPerFolder![0][1]);
  }

  [Fact]
  public void TryRead_Crc_ОдинПотокСFolderCRC_СохраняетSeedИзUnpackInfo()
  {
    // 1 stream + CRC на уровне folder: CRC в SubStreamsInfo не кодируется (unknown streams = 0).
    // kCRC присутствует, но данных CRC нет — семантика должна сохраниться.
    const uint folderCrc = 0x11223344u;
    var unpackInfo = CreateSingleOutputUnpackInfo(
      folderUnpackSize: 10,
      folderCrcDefined: [true],
      folderCrc: [folderCrc]);

    byte[] src =
    [
      SevenZipNid.SubStreamsInfo,
      SevenZipNid.Crc,
      0x01, // AllAreDefined = 1 (unknown streams = 0, байт CRC не требуется)
      SevenZipNid.End,
    ];

    var r = SevenZipSubStreamsInfoReader.TryRead(src, unpackInfo, out var sub, out int consumed);

    Assert.Equal(SevenZipSubStreamsInfoReadResult.Ok, r);
    Assert.Equal(src.Length, consumed);
    Assert.NotNull(sub);
    Assert.Equal([1UL], sub!.NumUnpackStreamsPerFolder);
    Assert.Equal([10UL], sub!.UnpackSizesPerFolder[0]);
    Assert.Equal([true], sub!.UnpackCrcDefinedPerFolder![0]);
    Assert.Equal([folderCrc], sub!.UnpackCrcPerFolder![0]);
  }

  private static SevenZipUnpackInfo CreateSingleOutputUnpackInfo(
    ulong folderUnpackSize,
    bool[]? folderCrcDefined = null,
    uint[]? folderCrc = null)
  {
    var coder = new SevenZipCoderInfo(
      methodId: [0x21],
      properties: [],
      numInStreams: 1,
      numOutStreams: 1);

    var folder = new SevenZipFolder(
      Coders: [coder],
      BindPairs: [],
      PackedStreamIndices: [0],
      NumInStreams: 1,
      NumOutStreams: 1);

    return new SevenZipUnpackInfo(
      folders: [folder],
      folderUnpackSizes: [[folderUnpackSize]],
      folderCrcDefined: folderCrcDefined,
      folderCrc: folderCrc);
  }
}
