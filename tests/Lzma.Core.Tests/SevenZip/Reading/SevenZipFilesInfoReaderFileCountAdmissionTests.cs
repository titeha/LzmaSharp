using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Проверка ограничения не доверенного <c>fileCount</c> из блока FilesInfo (AUDIT15-B1).
///
/// Дефект: <c>SevenZipFilesInfoReader</c> принимал произвольно большое число файлов, а аллокации
/// <c>bool[FileCount]</c> (пустой payload у kEmptyFile/kAnti без kEmptyStream) и <c>string[FileCount]</c>
/// (в декодере) происходили по этому счётчику. Точка удушения — единственный производитель
/// <see cref="SevenZipFilesInfo.FileCount"/>, поэтому защита работает на уровне reader: все
/// downstream-аллокации получают уже ограниченное значение.
///
/// Тесты 1-2 краснеют до правки (возвращали Ok с огромным FileCount / аллоцировали по счётчику),
/// зелёные после.
/// </summary>
public sealed class SevenZipFilesInfoReaderFileCountAdmissionTests
{
  // 10^8..10^9 — вражеский диапазон из пакета (AUDIT15-B1). 100 М даёт аллокацию bool[100M] ≈ 100 Мб
  // на дефектном пути (в декодере string[100M] ≈ 800 Мб): заметно больше бюджета, но ниже объектного
  // предела 2 Гб и без OOM — поэтому RED виден чисто.
  private const ulong HostileFileCount = 100_000_000UL;

  private const long AllocationBudget = 1_048_576; // 1 Мб — допустимая дельта аллокаций после правки.

  // 1. Огромный fileCount без имён и per-file векторов → отказ (точка удушения).
  [Fact]
  public void TryRead_ОгромныйСчётчик_БезДанных_Отказывается_НеПроизводяFilesInfo()
  {
    // NumFiles = 100M, никаких per-file свойств.
    byte[] bytes = BuildFilesInfo(HostileFileCount);

    var r = SevenZipFilesInfoReader.TryRead(bytes, out var filesInfo, out _);

    // До правки: Ok и filesInfo.FileCount == 100M (декодер затем аллоцировал string[100M] ≈ 800 Мб).
    // После: отказ до любой downstream-аллокации.
    Assert.Equal(SevenZipFilesInfoReadResult.NotSupported, r);
    Assert.Equal(0UL, filesInfo.FileCount);
  }

  // 2. Пустой payload у kEmptyFile без kEmptyStream + огромный fileCount → отказ, дельта мала.
  [Fact]
  public void TryRead_EmptyFileБезEmptyStream_ОгромныйСчётчик_НеАллоцирует_ИОтказывается()
  {
    // kEmptyFile (EmptyFile) с пустым payload и без kEmptyStream: единственный per-file «вектор»,
    // который admission не даёт. До правки аллоцируется bool[100M] ≈ 100 Мб в reader; после — отказ
    // до любой аллокации.
    byte[] bytes = BuildFilesInfo(HostileFileCount, emptyFileWithEmptyPayload: true);

    long before = GC.GetAllocatedBytesForCurrentThread();
    var r = SevenZipFilesInfoReader.TryRead(bytes, out _, out int consumed);
    long after = GC.GetAllocatedBytesForCurrentThread();

    Assert.Equal(SevenZipFilesInfoReadResult.NotSupported, r);
    Assert.Equal(0, consumed);
    long deltaAlloc = after - before;
    Assert.True(deltaAlloc < AllocationBudget, $"Аллокация {deltaAlloc} байт превышает допустимый предел {AllocationBudget}");
  }

  // 3. Легитимный архив с несколькими файлами без kName → читается (извлечение не блокируется).
  [Fact]
  public void TryRead_НесколькоФайловБезИмён_Читается()
  {
    byte[] bytes = BuildFilesInfo(3);

    var r = SevenZipFilesInfoReader.TryRead(bytes, out var filesInfo, out _);

    Assert.Equal(SevenZipFilesInfoReadResult.Ok, r);
    Assert.Equal(3UL, filesInfo.FileCount);
    // Без per-file свойств Names остаётся null — техническая обработка в декодере на месте.
    Assert.False(filesInfo.HasNames);
  }

  // 4. Позитивный с vectors: kEmptyStream/kEmptyFile → поведение не изменилось.
  [Fact]
  public void TryRead_EmptyStreamEmptyFile_СохраняетЗначения()
  {
    // NumFiles = 3; EmptyStream [true,false,true]; EmptyFile [false,true]; Anti [true,false].
    byte[] bytes =
    [
      SevenZipNid.FilesInfo,
      0x03,

      SevenZipNid.EmptyStream,
      0x01,
      0xA0,

      SevenZipNid.EmptyFile,
      0x01,
      0x40,

      SevenZipNid.Anti,
      0x01,
      0x80,

      SevenZipNid.End,
    ];

    var r = SevenZipFilesInfoReader.TryRead(bytes, out var filesInfo, out _);

    Assert.Equal(SevenZipFilesInfoReadResult.Ok, r);
    Assert.Equal([true, false, true], filesInfo.EmptyStreams!);
    Assert.Equal([false, false, true], filesInfo.EmptyFiles!);
    Assert.Equal([true, false, false], filesInfo.Anti!);
  }

  // 5. Граница лимита: ровно в пределах — ок; на единицу больше — отказ.
  [Fact]
  public void TryRead_ГраницаЛимита_ВПределеОк_ЗаПределомОтказ()
  {
    // Ровно MaxFileEntries, без per-file данных: архив легитимный (в пределах лимита).
    byte[] atCap = BuildFilesInfo(SevenZipFilesInfoReader.MaxFileEntries);
    var capRes = SevenZipFilesInfoReader.TryRead(atCap, out var capFiles, out _);
    Assert.Equal(SevenZipFilesInfoReadResult.Ok, capRes);
    Assert.Equal((ulong)SevenZipFilesInfoReader.MaxFileEntries, capFiles.FileCount);

    // На единицу больше лимита, без per-file данных: отказ.
    byte[] overCap = BuildFilesInfo(SevenZipFilesInfoReader.MaxFileEntries + 1);
    var overRes = SevenZipFilesInfoReader.TryRead(overCap, out _, out _);
    Assert.Equal(SevenZipFilesInfoReadResult.NotSupported, overRes);
  }

  // 6 (доп.). kEmptyStream с валидными данными и большим числом файлов ведёт себя как раньше
  // (admission по вектору, а не политический лимит): здесь проверяем мелкий легитимный случай, что
  // присутствие kEmptyStream не ломается лимитом.
  [Fact]
  public void TryRead_ПустыеФайлыСEmptyStream_Читается_БезВлиянияЛимита()
  {
    // NumFiles = 5; EmptyStream для всех 5 → payload ceil(5/8) = 1 байт = 0xFF.
    byte[] bytes =
    [
      SevenZipNid.FilesInfo,
      0x05,

      SevenZipNid.EmptyStream,
      0x01,
      0xFF,

      SevenZipNid.End,
    ];

    var r = SevenZipFilesInfoReader.TryRead(bytes, out var filesInfo, out _);

    Assert.Equal(SevenZipFilesInfoReadResult.Ok, r);
    Assert.Equal([true, true, true, true, true], filesInfo.EmptyStreams!);
  }

  private static byte[] BuildFilesInfo(ulong fileCount, bool emptyFileWithEmptyPayload = false)
  {
    var bytes = new System.Collections.Generic.List<byte> { SevenZipNid.FilesInfo };
    SevenZipEncodedUInt64.TryWrite(bytes, fileCount, out _);

    if (emptyFileWithEmptyPayload)
    {
      // EmptyFile с пустым payload (0 sub-properties) — как у дефектного сценария.
      bytes.Add(SevenZipNid.EmptyFile);
      bytes.Add(0x00);
    }

    bytes.Add(SevenZipNid.End);
    return bytes.ToArray();
  }
}
