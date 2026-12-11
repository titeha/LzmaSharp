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
    Assert.False(writer.CrcMismatch); // CRC не задан — не сверяем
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

  // ---- C9a: T0 tests. Test-local TrackingStream (no production seam). ----

  // Shared recorder for TrackingStream instances: event log + current/max open counters + factory
  // invocation count. Lives only in this test file.
  private sealed class Recorder
  {
    public List<string> Events { get; } = new();
    public int CurrentOpen { get; set; }
    public int MaxOpen { get; set; }
    public int FactoriesInvoked { get; set; }
  }

  // Test-local Stream. Records Open/Write/Close events, counts currently-open instances, and can
  // throw on Dispose. Lives only in this test file; there is no production seam here.
  private sealed class TrackingStream : Stream
  {
    private readonly Recorder _r;
    private readonly bool _throwOnDispose;

    public int Writes { get; private set; }
    public bool Disposed { get; private set; }

    public TrackingStream(Recorder r, bool throwOnDispose = false)
    {
      _r = r;
      _throwOnDispose = throwOnDispose;
      _r.Events.Add("open");
      _r.CurrentOpen++;
      if (_r.CurrentOpen > _r.MaxOpen)
        _r.MaxOpen = _r.CurrentOpen;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
      _r.Events.Add("write");
      Writes++;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
      Write(buffer.AsSpan(offset, count));
    }

    public override bool CanRead => false;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
      get => throw new NotSupportedException();
      set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() { }

    protected override void Dispose(bool disposing)
    {
      if (!Disposed)
      {
        Disposed = true;
        _r.CurrentOpen--;
        _r.Events.Add("close");
        if (_throwOnDispose)
          throw new IOException("deliberate TrackingStream dispose failure");
      }
      base.Dispose(disposing);
    }
  }

  private static Func<Stream> Factory(Recorder r, bool throwOnDispose = false)
    => () =>
    {
      r.FactoriesInvoked++;
      return new TrackingStream(r, throwOnDispose);
    };

  private static System.Collections.Generic.IReadOnlyList<string> Core(Recorder r)
    => r.Events.Where(e => e != "write").ToList();

  // C9a/T0: factory segments are opened exactly once each, one at a time, in order, then closed.
  [Fact]
  public void T0_ExactlyOnce_OneAtATime_ThreeFactorySegments()
  {
    var r = new Recorder();
    using var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r), 3, hasCrc: true, expectedCrc: Crc32.Compute([1, 2, 3])),
      new SubstreamRoutingWriter.Segment(Factory(r), 5, hasCrc: true, expectedCrc: Crc32.Compute([10, 20, 30, 40, 50])),
      new SubstreamRoutingWriter.Segment(Factory(r), 1, hasCrc: true, expectedCrc: Crc32.Compute([99])),
    ]);
    w.Write([1, 2, 3, 10, 20, 30, 40, 50, 99]);
    Assert.True(w.IsComplete);
    Assert.False(w.CrcMismatch);
    Assert.Equal(3, r.FactoriesInvoked);
    Assert.Equal(1, r.MaxOpen);
    Assert.Equal(new[] { "open", "close", "open", "close", "open", "close" }, Core(r));
  }

  // C9a/T0: a fixed target (Stream.Null) never triggers a factory, yet its CRC is still validated
  // (R4: fixed target is not exempt from CRC checks).
  [Fact]
  public void T0_StreamNull_CrcStillValidated_R4()
  {
    using var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Stream.Null, 3, hasCrc: true, expectedCrc: Crc32.Compute([]))]);
    w.Write([1, 2, 3]);   // expected an empty CRC, but 3 bytes were written
    Assert.True(w.IsComplete);
    Assert.True(w.CrcMismatch);
    Assert.False(w.SizeOverflow);
  }

  // C9a/T0: a length-0 factory segment is opened and immediately closed (file created exactly once),
  // its CRC is validated, and IsComplete is true before any write. A wrong expected CRC flips
  // CrcMismatch but keeps the open-then-close shape and exactly-once factory invocation.
  [Fact]
  public void T0_LeadingZeroLengthFactory_OpensClosedBeforeWrite()
  {
    var r = new Recorder();
    using (var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r), 0, hasCrc: true, expectedCrc: Crc32.Compute([]))]))
    {
      Assert.True(w.IsComplete);   // immediately, before any write
      Assert.Equal(1, r.FactoriesInvoked);
      Assert.Equal(new[] { "open", "close" }, Core(r));
      Assert.False(w.CrcMismatch);
    }

    r.Events.Clear();
    r.FactoriesInvoked = 0;
    using (var w2 = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r), 0, hasCrc: true, expectedCrc: 0xDEADBEEF)]))
    {
      Assert.True(w2.IsComplete);
      Assert.Equal(1, r.FactoriesInvoked);
      Assert.Equal(new[] { "open", "close" }, Core(r));
      Assert.True(w2.CrcMismatch);
    }
  }

  // C9a/T0: trailing zero-length factory segments each fire their factory once and are opened then
  // closed; the whole thing completes with no CRC mismatch.
  [Fact]
  public void T0_TrailingZeroLengthSegments_FactoryFiresEach()
  {
    var r = new Recorder();
    using var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r), 3, hasCrc: true, expectedCrc: Crc32.Compute([1, 2, 3])),
      new SubstreamRoutingWriter.Segment(Factory(r), 0, hasCrc: true, expectedCrc: Crc32.Compute([])),
      new SubstreamRoutingWriter.Segment(Factory(r), 0, hasCrc: true, expectedCrc: Crc32.Compute([])),
    ]);
    w.Write([1, 2, 3]);
    Assert.True(w.IsComplete);
    Assert.False(w.CrcMismatch);
    Assert.Equal(3, r.FactoriesInvoked);
    Assert.Equal(1, r.MaxOpen);
    Assert.Equal(new[] { "open", "close", "open", "close", "open", "close" }, Core(r));
  }

  // C9a/T0: in strict mode, overflow at the end of the segment list leaves no tracking stream open
  // (all completed segments were closed first), and the strict-mode overflow exception propagates
  // from the write callback.
  [Fact]
  public void T0_Overflow_StrictMode_LeavesNoOpenTrackingStream()
  {
    var r = new Recorder();
    using var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r), 3, hasCrc: true, expectedCrc: Crc32.Compute([1, 2, 3])),
      new SubstreamRoutingWriter.Segment(Factory(r), 3, hasCrc: true, expectedCrc: Crc32.Compute([4, 5, 6]))], abortOnOverflow: true);
    SubstreamRoutingOverflowException? caught = null;
    try
    {
      w.Write([1, 2, 3, 4, 5, 6, 9]);   // 7th byte overflows the segment list end
    }
    catch (SubstreamRoutingOverflowException ex)
    {
      caught = ex;
    }
    Assert.NotNull(caught);
    Assert.True(w.SizeOverflow);
    Assert.Equal(0, r.CurrentOpen);
    Assert.Equal(new[] { "open", "close", "open", "close" }, Core(r));
  }

  // C9a/T0: close-on-completion failure propagates out of Write like a write IOException and is
  // NOT recorded in CloseError (only Dispose() records CloseError, R5). The stream is closed.
  [Fact]
  public void T0_CloseError_PropagatesOnCompletion()
  {
    var r = new Recorder();
    using var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r, throwOnDispose: true), 2, hasCrc: true, expectedCrc: Crc32.Compute([1, 2]))]);
    IOException? caught = null;
    try
    {
      w.Write([1, 2]);   // exactly fills the segment -> completion closes the throwing stream
    }
    catch (IOException ex)
    {
      caught = ex;
    }
    Assert.NotNull(caught);
    Assert.Null(w.CloseError);
    Assert.Equal(0, r.CurrentOpen);
  }

  // C9a/T0: Dispose() records the first close failure in CloseError and never throws, even if the
  // owned current stream's Dispose throws. It is idempotent and never re-invokes a factory.
  [Fact]
  public void T0_Dispose_ThrowsOnDisposeRecordsCloseError_AndIdempotent()
  {
    var r = new Recorder();
    var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r, throwOnDispose: true), 2, hasCrc: true, expectedCrc: 0)]);
    w.Write([1]);   // partial write: segment not complete, owned stream stays open
    Assert.False(w.IsComplete);
    Assert.Equal(1, r.CurrentOpen);
    Assert.Null(w.CloseError);

    w.Dispose();   // owned current stream disposed here -> throws, recorded in CloseError
    Assert.True(w.CloseError is IOException);
    Assert.Equal(0, r.CurrentOpen);
    Assert.Equal(new[] { "open", "close" }, Core(r));

    w.Dispose();   // idempotent: no throw, no re-open, no extra close
    Assert.Equal(1, r.FactoriesInvoked);
    Assert.Equal(new[] { "open", "close" }, Core(r));
  }

  // C9a/T0: a fixed target (here a TrackingStream used as a fixed target) is never disposed by the
  // writer, even after the writer is disposed, and CloseError is never set.
  [Fact]
  public void T0_FixedTarget_NeverDisposed()
  {
    var r = new Recorder();
    var fixedStream = new TrackingStream(r);
    var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(fixedStream, 3, hasCrc: true, expectedCrc: Crc32.Compute([1, 2, 3]))]);
    w.Write([1, 2, 3]);
    Assert.True(w.IsComplete);
    Assert.False(w.CrcMismatch);
    Assert.False(fixedStream.Disposed);
    Assert.Equal(1, r.MaxOpen);
    Assert.Null(w.CloseError);

    w.Dispose();
    Assert.False(fixedStream.Disposed);   // still not disposed after the writer is disposed
    Assert.Null(w.CloseError);
  }

  // C9a/T0: legacy mode (default ctor) does not throw on overflow; the segment lifecycle events and
  // the no-open-leftover invariant are unaffected by the mode.
  [Fact]
  public void T0_Overflow_LegacyMode_DoesNotThrow()
  {
    var r = new Recorder();
    using var w = new SubstreamRoutingWriter([
      new SubstreamRoutingWriter.Segment(Factory(r), 3, hasCrc: true, expectedCrc: Crc32.Compute([1, 2, 3])),
      new SubstreamRoutingWriter.Segment(Factory(r), 3, hasCrc: true, expectedCrc: Crc32.Compute([4, 5, 6]))]);
    w.Write([1, 2, 3, 4, 5, 6, 9]);   // legacy: last byte dropped, no throw
    Assert.True(w.SizeOverflow);
    Assert.Equal(0, r.CurrentOpen);
    Assert.Equal(new[] { "open", "close", "open", "close" }, Core(r));
  }

  // C9a regression (team lead): the writer is consumed as a Stream (DecodeFolderToStream takes
  // Stream output), so disposing through a Stream-typed reference MUST close the owned target.
  // Declaring `public void Dispose()` hides Stream.Dispose() (CS0108) and silently skips the close,
  // leaving the staged file open -> Windows rollback cannot delete it. The correct shape is
  // `protected override void Dispose(bool disposing)`.
  [Fact]
  public void C9A_DisposeThroughStreamReference_ClosesOwnedTarget()
  {
    var r = new Recorder();
    // Length 10 but only 3 bytes written: the segment stays CURRENT, so the owned target is still
    // open and only Dispose can close it. (A completed segment closes during Write, which would make
    // this assertion vacuous.)
    var w = new SubstreamRoutingWriter([new SubstreamRoutingWriter.Segment(() => new TrackingStream(r), 10, false, 0)]);
    w.Write([1, 2, 3]);
    Assert.Equal(1, r.CurrentOpen);

    Stream asStream = w;
    asStream.Dispose();

    Assert.Single(r.Events.FindAll(e => e == "close"));
    Assert.Equal(0, r.CurrentOpen);
  }

  // C9a (team lead): writing after Dispose must throw ObjectDisposedException, not
  // NullReferenceException from the null current-stream cache.
  [Fact]
  public void C9A_WriteAfterDispose_ThrowsObjectDisposed()
  {
    var r = new Recorder();
    var w = new SubstreamRoutingWriter([new SubstreamRoutingWriter.Segment(() => new TrackingStream(r), 10, false, 0)]);
    w.Dispose();

    Assert.Throws<ObjectDisposedException>(() => w.Write([1]));
  }
}
