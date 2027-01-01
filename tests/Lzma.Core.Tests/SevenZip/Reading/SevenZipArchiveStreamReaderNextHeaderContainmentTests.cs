using System.Collections.Generic;
using System.IO;

using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Регресс-тесты на сдерживание (containment) next-header в
/// <see cref="SevenZipArchiveStreamReader.ReadHeader(Stream, SevenZipDecodeOptions, out SevenZipHeader, out long)"/>.
/// Проверяют два факта.
/// Первый: проверка вложения next-header внутри архива не переполняется по long.
/// Второй: враждебный размер не приводит к аллокации гигантского буфера (AUDIT15-R1 / B3).
/// </summary>
public sealed class SevenZipArchiveStreamReaderNextHeaderContainmentTests
{
  // Враждебный поток: валидная сигнатура + StartHeader (CRC32 считается автоматически),
  // NextHeaderOffset близок к long.MaxValue, NextHeaderSize = int.MaxValue. Длина потока - 32 байта.
  private static byte[] AdversarialStream()
  {
    var sig = new SevenZipSignatureHeader(
        (ulong)(long.MaxValue - 64), // смещение next-header вблизи long.MaxValue
        (ulong)int.MaxValue,         // размер вблизи предела int
        0);                          // 0 -> StartHeader CRC32 вычисляется автоматически

    var buf = new byte[SevenZipSignatureHeader.Size];
    sig.Write(buf);
    return buf; // ровно 32 байта, real archive.Length == 32
  }

  [Fact]
  public void Враждебный_ОбратныйОфсет_РазмерИнМакс_InvalidData_ИМалаяАллокация()
  {
    byte[] data = AdversarialStream();

    long before = GC.GetAllocatedBytesForCurrentThread();
    using var stream = new MemoryStream(data);
    SevenZipArchiveDecodeResult result = SevenZipArchiveStreamReader.ReadHeader(
        stream, out _, out _);
    long after = GC.GetAllocatedBytesForCurrentThread();

    // Отказ - результат-код, а не исключение.
    Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, result);
    // Аллокация ~2 ГБ (new byte[int.MaxValue]) не должна происходить: дельта меньше 1 МиБ.
    Assert.True(
      after - before < 1 * 1024 * 1024,
      $"Аллокация при отказе слишком велика: {(after - before) / (1024.0 * 1024.0):F3} МиБ");
  }

  [Fact]
  public void ГраничныйВалидный_NextHeaderПомещается_НеРегрессия()
  {
    // Легитимный архив: next-header реально помещается в поток -> прежний результат Ok.
    byte[] a = System.Text.Encoding.UTF8.GetBytes("привет");
    var entries = new List<SevenZipStreamingEntry>
    {
      new("a.txt", a.LongLength, () => new MemoryStream(a)),
    };

    using var ms = new MemoryStream();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildLzma2ArchiveToStream(entries, ms, 1 << 20));
    byte[] archive = ms.ToArray();

    using var stream = new MemoryStream(archive);
    SevenZipArchiveDecodeResult result = SevenZipArchiveStreamReader.ReadHeader(
        stream, out _, out _);

    Assert.Equal(SevenZipArchiveDecodeResult.Ok, result);
  }

  [Fact]
  public void ГраничныйНевалидный_СуммаНаОдинБольшеДлины_InvalidData()
  {
    // nextHeaderPos = 32, size = 1 -> граница ровно на 1 больше длины потока (33 > 32).
    var sig = new SevenZipSignatureHeader(0UL, 1UL, 0);

    var buf = new byte[SevenZipSignatureHeader.Size];
    sig.Write(buf);

    using var stream = new MemoryStream(buf);
    SevenZipArchiveDecodeResult result = SevenZipArchiveStreamReader.ReadHeader(
        stream, out _, out _);

    Assert.Equal(SevenZipArchiveDecodeResult.InvalidData, result);
  }
}
