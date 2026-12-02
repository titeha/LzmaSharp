using System.IO;

using Lzma.Core.Checksums;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Тесты потокового маршрутизатора substream-ов: раскладка непрерывного потока по файлам-сегментам
/// в заданном порядке, инкрементальный CRC32, обнаружение несовпадения CRC и переполнения.
/// </summary>
public sealed class SubstreamRoutingWriterTests
{
  private static SubstreamRoutingWriter.Segment Seg(Stream target, byte[] expectedContent, bool withCrc = true)
      => new(target, expectedContent.LongLength, withCrc, Crc32.Compute(expectedContent));

  [Fact]
  public void РаскладываетПоСегментам_ИПроверяетCrc()
  {
    byte[] a = [1, 2, 3];
    byte[] b = [10, 20, 30, 40, 50];
    byte[] c = [99];

    using var sa = new MemoryStream();
    using var sb = new MemoryStream();
    using var sc = new MemoryStream();

    var writer = new SubstreamRoutingWriter([Seg(sa, a), Seg(sb, b), Seg(sc, c)]);

    // Пишем весь конкатенированный поток кусками разной длины (проверяем разбиение через границы).
    byte[] all = [.. a, .. b, .. c];
    writer.Write(all, 0, 4);
    writer.Write(all, 4, 2);
    writer.Write(all, 6, all.Length - 6);

    Assert.True(writer.IsComplete);
    Assert.False(writer.CrcMismatch);
    Assert.False(writer.SizeOverflow);
    Assert.Equal(a, sa.ToArray());
    Assert.Equal(b, sb.ToArray());
    Assert.Equal(c, sc.ToArray());
  }

  [Fact]
  public void НесовпадениеCrc_Помечается()
  {
    byte[] a = [1, 2, 3];

    using var sa = new MemoryStream();
    // Сегмент ожидает CRC пустого массива, а придут реальные байты → несовпадение.
    var seg = new SubstreamRoutingWriter.Segment(sa, a.LongLength, hasCrc: true, expectedCrc: Crc32.Compute([]));
    var writer = new SubstreamRoutingWriter([seg]);

    writer.Write(a, 0, a.Length);

    Assert.True(writer.IsComplete);
    Assert.True(writer.CrcMismatch);
    Assert.Equal(a, sa.ToArray()); // данные всё равно записаны (валидацию делает вызывающий)
  }

  [Fact]
  public void ЛишниеБайты_ПомечаютПереполнение()
  {
    byte[] a = [1, 2, 3];

    using var sa = new MemoryStream();
    var writer = new SubstreamRoutingWriter([Seg(sa, a)]);

    byte[] tooMuch = [1, 2, 3, 4, 5];
    writer.Write(tooMuch, 0, tooMuch.Length);

    Assert.True(writer.SizeOverflow);
    Assert.Equal(a, sa.ToArray()); // записан ровно первый сегмент, лишнее отброшено
  }

  [Fact]
  public void НедописанныйПоток_НеComplete()
  {
    byte[] a = [1, 2, 3, 4, 5];

    using var sa = new MemoryStream();
    var writer = new SubstreamRoutingWriter([Seg(sa, a)]);

    writer.Write(a, 0, 2); // записали только часть

    Assert.False(writer.IsComplete);
    Assert.False(writer.SizeOverflow);
  }

  [Fact]
  public void СегментБезCrc_НеПроверяется()
  {
    byte[] a = [7, 7, 7];

    using var sa = new MemoryStream();
    var seg = new SubstreamRoutingWriter.Segment(sa, a.LongLength, hasCrc: false, expectedCrc: 0xDEADBEEF);
    var writer = new SubstreamRoutingWriter([seg]);

    writer.Write(a, 0, a.Length);

    Assert.True(writer.IsComplete);
    Assert.False(writer.CrcMismatch); // CRC not set — not checked
  }

  // C8: strict mode (abortOnOverflow: true) must abort the caller on overflow instead of
  // returning silently. Legacy behaviour (default ctor) is pinned by C8_LegacyMode_Overflow_DoesNotThrow.
  [Fact]
  public void C8_StrictMode_Overflow_ThrowsAndSetsFlag()
  {
    byte[] a = [1, 2, 3];      // N bytes for one segment
    byte[] extra = [9, 9];     // M excess bytes

    using var sa = new MemoryStream();
    var writer = new SubstreamRoutingWriter([Seg(sa, a)], abortOnOverflow: true);

    SubstreamRoutingOverflowException? caught = null;
    try
    {
      writer.Write([.. a, .. extra], 0, a.Length + extra.Length);
    }
    catch (SubstreamRoutingOverflowException ex)
    {
      caught = ex;
    }

    Assert.NotNull(caught);              // decoder abort fired from the write callback
    Assert.True(writer.SizeOverflow);    // flag stays set even after the throw
    Assert.Equal(a, sa.ToArray());       // target received exactly N bytes
  }

  [Fact]
  public void C8_LegacyMode_Overflow_DoesNotThrow()
  {
    byte[] a = [1, 2, 3];
    byte[] extra = [9, 9];

    using var sa = new MemoryStream();
    var writer = new SubstreamRoutingWriter([Seg(sa, a)]); // default ctor -> legacy behaviour

    writer.Write([.. a, .. extra], 0, a.Length + extra.Length); // must not throw

    Assert.True(writer.SizeOverflow);
    Assert.False(writer.CrcMismatch);
    Assert.Equal(a, sa.ToArray()); // exactly N bytes written, excess discarded
  }

  [Fact]
  public void C8_StrictMode_ExactFill_DoesNotThrow()
  {
    byte[] a = [1, 2, 3];

    using var sa = new MemoryStream();
    var writer = new SubstreamRoutingWriter([Seg(sa, a)], abortOnOverflow: true);

    writer.Write(a, 0, a.Length); // exact fit

    Assert.True(writer.IsComplete);
    Assert.False(writer.SizeOverflow);
    Assert.False(writer.CrcMismatch);
    Assert.Equal(a, sa.ToArray());
  }

  [Fact]
  public void C8_StrictMode_MultipleSegments_OverflowAfterLast()
  {
    byte[] a = [1, 2, 3];
    byte[] b = [4, 5];

    using var sa = new MemoryStream();
    using var sb = new MemoryStream();
    var writer = new SubstreamRoutingWriter([Seg(sa, a), Seg(sb, b)], abortOnOverflow: true);

    SubstreamRoutingOverflowException? caught = null;
    try
    {
      // fill both segments exactly, then one more byte -> abort at the segment-list end
      writer.Write([.. a, .. b, 7], 0, a.Length + b.Length + 1);
    }
    catch (SubstreamRoutingOverflowException ex)
    {
      caught = ex;
    }

    Assert.NotNull(caught);
    Assert.True(writer.SizeOverflow);
    Assert.Equal(a, sa.ToArray());
    Assert.Equal(b, sb.ToArray());
  }
}
