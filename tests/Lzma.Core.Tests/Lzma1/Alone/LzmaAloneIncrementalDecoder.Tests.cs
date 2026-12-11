using Lzma.Core.Lzma1;

namespace Lzma.Core.Tests.Lzma1;

public sealed class LzmaAloneIncrementalDecoderTests
{
  [Fact]
  public void Decode_ТребуетЕщеВвода_КогдаЗаголовокНеПолный()
  {
    // Заголовок LZMA-Alone = 13 байт.
    Span<byte> header = stackalloc byte[13];

    // Заполним так, чтобы был валидный properties byte, но заголовок будет неполный.
    header[0] = 93; // lc=3, lp=0, pb=2

    var dec = new LzmaAloneIncrementalDecoder();

    // Дадим только первые 3 байта заголовка.
    var res = dec.Decode(header[..3], [], out int consumed, out int written);

    Assert.Equal(LzmaAloneDecodeResult.NeedMoreInput, res);
    Assert.Equal(3, consumed);
    Assert.Equal(0, written);
  }

  [Fact]
  public void Decode_НеверныеДанные_ЕслиPropertiesByteНекорректен()
  {
    // properties byte должен быть < 9*5*5 = 225
    Span<byte> header = stackalloc byte[13];
    header[0] = 255;

    var dec = new LzmaAloneIncrementalDecoder();

    var res = dec.Decode(header, [], out int consumed, out int written);

    Assert.Equal(LzmaAloneDecodeResult.InvalidData, res);
    Assert.Equal(13, consumed);
    Assert.Equal(0, written);
  }

  [Fact]
  public void Decode_НеПоддерживается_ЕслиUncompressedSizeНеИзвестен()
  {
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: 1 << 20,
      uncompressedSize: ulong.MaxValue);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    var dec = new LzmaAloneIncrementalDecoder();

    var res = dec.Decode(headerBytes, Span<byte>.Empty, out int consumed, out int written);

    Assert.Equal(LzmaAloneDecodeResult.NotSupported, res);
    Assert.Equal(LzmaAloneHeader.HeaderSize, consumed);
    Assert.Equal(0, written);
  }

  [Fact]
  public void Decode_RoundTrip_OneShot_ДаетТочныйРезультат()
  {
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    byte[] plain = [65, 66, 67, 0, 255];
    const int dictionarySize = 1 << 20;

    // Собираем .lzma: header + payload(LZMA stream)
    byte[] encoded = BuildLzmaAloneLiteralOnly(props, dictionarySize, plain);

    var dec = new LzmaAloneIncrementalDecoder();

    byte[] dst = new byte[plain.Length];

    var res = dec.Decode(encoded, dst, out int consumed, out int written);

    Assert.Equal(LzmaAloneDecodeResult.Finished, res);
    Assert.Equal(plain.Length, written);
    Assert.Equal(plain, dst);

    // Важно: мы НЕ обязаны "съедать" весь вход (range encoder мог дописать хвост).
    Assert.InRange(consumed, 13, encoded.Length);
  }

  [Fact]
  public void Decode_РаботаетПриПотоковойПодаче_КрошечнымиКусками()
  {
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    byte[] plain = [65, 66, 67, 0, 255, 10, 11, 12, 13, 14, 15, 16];
    const int dictionarySize = 1 << 20;

    byte[] encoded = BuildLzmaAloneLiteralOnly(props, dictionarySize, plain);

    var dec = new LzmaAloneIncrementalDecoder();

    byte[] dst = DecodeAllStreamed(dec, encoded, expectedOutputSize: plain.Length, maxInChunk: 2, maxOutChunk: 1);

    Assert.Equal(plain, dst);
  }

  [Fact]
  public void SEC016_RED_DataDrivenDictionaryOverCodecLimit_NotSupportedWithoutAllocating()
  {
    // SEC-016: размер словаря пришёл из заголовка (данные). Заголовок строим без энкодера,
    // чтобы не аллоцировать словарь внутри самого теста (BuildLzmaAloneLiteralOnly аллоцирует
    // LzmaEncoder -> словарь). uncompressedSize = 0: аллокация окна всё равно идёт на :147
    // (defect-точка), до возврата Finished.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: unchecked((int)0x7FFFFFFF),
      uncompressedSize: 0UL);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    // несколько байтов payload — аллокации словаря не происходит (только в декодере)
    var data = new byte[LzmaAloneHeader.HeaderSize + 5];
    headerBytes.CopyTo(data);

    var dec = new LzmaAloneIncrementalDecoder();

    long before = GC.GetAllocatedBytesForCurrentThread();
    var res = dec.Decode(data, Span<byte>.Empty, out int consumed, out int written);
    long after = GC.GetAllocatedBytesForCurrentThread();

    Assert.Equal(LzmaAloneDecodeResult.NotSupported, res);
    // Потребляется только заголовок (13 байт) — payload в отказе не обрабатывается, как и в
    // соседних проверках NotSupported в этом же методе.
    Assert.Equal(LzmaAloneHeader.HeaderSize, consumed);
    Assert.Equal(0, written);
    // Предел кодека (1 ГиБ) не должен приводить к аллокации ~2 ГБ: дельта заметно меньше 1 МиБ.
    Assert.True(
      after - before < 1 * 1024 * 1024,
      $"Аллокация при отказе слишком велика: {(after - before) / (1024.0 * 1024.0):F3} МиБ");
  }

  [Fact]
  public void SEC016_DictionaryOneByteOverOneGiB_NotSupported()
  {
    // Граничный случай «ровно 1 ГиБ» — тяжёлый (аллоцирует 1 ГБ окно) и в постоянные тесты не
    // идёт; проверяем (1 << 30) + 1 -> NotSupported. Дельта аллокации мала.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    const int dictionarySize = (1 << 30) + 1;

    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: dictionarySize,
      uncompressedSize: 0UL);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    var data = new byte[LzmaAloneHeader.HeaderSize + 5];
    headerBytes.CopyTo(data);

    var dec = new LzmaAloneIncrementalDecoder();

    long before = GC.GetAllocatedBytesForCurrentThread();
    var res = dec.Decode(data, Span<byte>.Empty, out int consumed, out int written);
    long after = GC.GetAllocatedBytesForCurrentThread();

    Assert.Equal(LzmaAloneDecodeResult.NotSupported, res);
    Assert.Equal(LzmaAloneHeader.HeaderSize, consumed);
    Assert.Equal(0, written);
    Assert.True(
      after - before < 1 * 1024 * 1024,
      $"Аллокация при отказе слишком велика: {(after - before) / (1024.0 * 1024.0):F3} МиБ");
  }

  [Fact]
  public void SEC016_TinyDictionary16Bytes_RoundTripStillWorks()
  {
    // SEC-016: нижний кламп не вводим — маленькие словари (от 1 байта) должны круг замывать.
    // Это защищает от случайного клампа вниз в будущем.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    byte[] plain = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
    const int dictionarySize = 16;

    byte[] encoded = LzmaAloneEncoder.Encode(plain, props, dictionarySize);

    var dec = new LzmaAloneIncrementalDecoder();
    byte[] dst = new byte[plain.Length];

    var res = dec.Decode(encoded, dst, out int consumed, out int written);

    Assert.Equal(LzmaAloneDecodeResult.Finished, res);
    Assert.Equal(plain, dst);
  }

  // C10: opt-in dictionary limit for the LZMA-Alone decoder.

  [Fact]
  public void C10_Alone_LoweredLimitRefusesControlFile()
  {
    // A control file with a small dictionary (1 MiB) decodes Finished with the default policy,
    // but is refused when the caller lowers the per-allocation limit below the dictionary size.
    // No large allocation: the refusal happens at the pre-allocation gate.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    byte[] plain = [65, 66, 67, 0, 255];
    const int dictionarySize = 1 << 20;
    byte[] encoded = BuildLzmaAloneLiteralOnly(props, dictionarySize, plain);

    var data = new byte[encoded.Length];
    Array.Copy(encoded, data, encoded.Length);

    var def = new LzmaAloneIncrementalDecoder();
    var dstDef = new byte[plain.Length];
    Assert.Equal(LzmaAloneDecodeResult.Finished, def.Decode(data, dstDef, out _, out _));

    var lowered = new LzmaAloneIncrementalDecoder((long)(512 << 10));
    long before = GC.GetAllocatedBytesForCurrentThread();
    var res = lowered.Decode(data, Span<byte>.Empty, out int consumed, out int written);
    long after = GC.GetAllocatedBytesForCurrentThread();

    Assert.Equal(LzmaAloneDecodeResult.NotSupported, res);
    Assert.Equal(LzmaAloneHeader.HeaderSize, consumed);
    Assert.Equal(0, written);
    Assert.True(
      after - before < 1 * 1024 * 1024,
      $"Allocation on refusal too large: {(after - before) / (1024.0 * 1024.0):F3} MiB");
  }

  [Fact]
  public void C10_Alone_RaisedLimitCrossesTheGate()
  {
    // Reconciliation of the C10 card §4.2: the card describes this test as "raise to 2 GiB -> the
    // gate is crossed and the result becomes InvalidData, no 2 GiB allocation because the dictionary
    // is allocated lazily and the garbage payload fails first". That path is impossible for the raw
    // LZMA-Alone codec, so the actual result is asserted here.
    //
    // Facts about the raw LZMA-Alone codec (this test verifies them):
    // - LzmaDictionary(int size) allocates its buffer eagerly in the constructor; the dictionary is
    //   NOT allocated lazily, so the gate is not the only place the size matters.
    // - The largest limit the constructor accepts is int.MaxValue (arrays are int-indexed); a value
    //   of 2 GiB is rejected at construction, and the SEC-016 dictionary 0x7FFFFFFF *is* int.MaxValue.
    // So raising the limit to int.MaxValue crosses the codec-buffer gate (0x7FFFFFFF is not >
    // int.MaxValue), the codec reaches the dictionary allocation, and that allocation exceeds the
    // array-size representability ceiling -> OutOfMemoryException. This proves the option is
    // consulted: the default policy returns NotSupported at the gate, the raised limit crosses it.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    const int dictionarySize = unchecked((int)0x7FFFFFFF); // == int.MaxValue
    const int declaredOutput = 16;

    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: dictionarySize,
      uncompressedSize: (ulong)declaredOutput);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    var data = new byte[headerBytes.Length + declaredOutput];
    headerBytes.CopyTo(data);
    new Random(12345).NextBytes(data.AsSpan(headerBytes.Length));

    var def = new LzmaAloneIncrementalDecoder();
    Assert.Equal(LzmaAloneDecodeResult.NotSupported, def.Decode(data, Span<byte>.Empty, out _, out _));

    // The maximum valid limit (int.MaxValue) is >= the 0x7FFFFFFF dictionary, so it crosses the
    // codec-buffer gate; the codec then tries to allocate the int-indexed dictionary array, which
    // exceeds the array-size representability ceiling on this runtime and throws OutOfMemoryException.
    var raised = new LzmaAloneIncrementalDecoder(int.MaxValue);
    Assert.Throws<OutOfMemoryException>(() => raised.Decode(data, Span<byte>.Empty, out _, out _));
  }

  [Fact]
  public void C10_Alone_RepresentabilityGuardStillRejects()
  {
    // A header declaring a dictionary above int.MaxValue is rejected by the header representability
    // guard (InvalidData) even when the caller passes a large maxDictionaryBytes: the option does
    // not bypass the fact that arrays are int-indexed.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: 1 << 20,
      uncompressedSize: 0UL);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    // Overwrite the 4 dictionary-size bytes with 0xFF 0xFF 0xFF 0xFF (0xFFFFFFFF > int.MaxValue).
    headerBytes[1] = 0xFF;
    headerBytes[2] = 0xFF;
    headerBytes[3] = 0xFF;
    headerBytes[4] = 0xFF;

    var data = new byte[headerBytes.Length + 5];
    headerBytes.CopyTo(data);

    // int.MaxValue is the largest limit the constructor accepts; it cannot bypass the header
    // representability guard that rejects a dictionary above int.MaxValue.
    var big = new LzmaAloneIncrementalDecoder(int.MaxValue);
    var res = big.Decode(data, Span<byte>.Empty, out int consumed, out int written);

    Assert.Equal(LzmaAloneDecodeResult.InvalidData, res);
  }

  [Fact]
  public void C10_Alone_ValidationAtConstruction()
  {
    // null means "current policy" and is accepted; positive values up to int.MaxValue are accepted;
    // out-of-range values throw ArgumentOutOfRangeException at construction.
    // Accepted values: construction does not throw. null means "current policy" (1 GiB).
    AssertConstructs(null);
    AssertConstructs(1L);
    AssertConstructs(1L << 20);
    AssertConstructs(1L << 30);
    AssertConstructs(int.MaxValue);

    // Out-of-range values throw at construction.
    Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaAloneIncrementalDecoder(0));
    Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaAloneIncrementalDecoder(-1));
    Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaAloneIncrementalDecoder(long.MinValue));
    Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaAloneIncrementalDecoder((long)int.MaxValue + 1));
    Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaAloneIncrementalDecoder(long.MaxValue));
  }

  [Fact]
  public void C10_Alone_ResetPreservesLimit()
  {
    // The limit is a construction-time choice: it survives Reset(). A lowered limit keeps refusing
    // the same control file after a reset.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    byte[] plain = [65, 66, 67, 0, 255];
    const int dictionarySize = 1 << 20;
    byte[] encoded = BuildLzmaAloneLiteralOnly(props, dictionarySize, plain);

    var data = new byte[encoded.Length];
    Array.Copy(encoded, data, encoded.Length);

    var lowered = new LzmaAloneIncrementalDecoder((long)(512 << 10));
    Assert.Equal(LzmaAloneDecodeResult.NotSupported, lowered.Decode(data, Span<byte>.Empty, out _, out _));

    lowered.Reset();
    Assert.Equal(LzmaAloneDecodeResult.NotSupported, lowered.Decode(data, Span<byte>.Empty, out _, out _));
  }

  [Fact]
  public void C10_Alone_ParameterlessCtorExists()
  {
    // R6 binary-compatibility guard: the parameterless ctor exists and still applies the default
    // codec-buffer policy, so it refuses the oversized-dictionary SEC-016 garbage fixture.
    Assert.True(LzmaProperties.TryCreate(lc: 3, lp: 0, pb: 2, out var props));

    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: unchecked((int)0x7FFFFFFF),
      uncompressedSize: 0UL);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    var data = new byte[LzmaAloneHeader.HeaderSize + 5];
    headerBytes.CopyTo(data);

    var dec = new LzmaAloneIncrementalDecoder();
    Assert.Equal(LzmaAloneDecodeResult.NotSupported, dec.Decode(data, Span<byte>.Empty, out _, out _));
  }

  private static byte[] BuildLzmaAloneLiteralOnly(Lzma.Core.Lzma1.LzmaProperties props, int dictionarySize, byte[] plain)
  {
    var header = new LzmaAloneHeader(
      properties: props,
      dictionarySize: dictionarySize,
      uncompressedSize: (ulong)plain.Length);

    Span<byte> headerBytes = stackalloc byte[LzmaAloneHeader.HeaderSize];
    Assert.True(header.TryWrite(headerBytes, out _));

    var enc = new LzmaEncoder(props, dictionarySize);
    byte[] payload = enc.EncodeLiteralOnly(plain);

    var result = new byte[headerBytes.Length + payload.Length];
    headerBytes.CopyTo(result);
    payload.CopyTo(result, headerBytes.Length);
    return result;
  }

  private static byte[] DecodeAllStreamed(
    LzmaAloneIncrementalDecoder decoder,
    byte[] encoded,
    int expectedOutputSize,
    int maxInChunk,
    int maxOutChunk)
  {
    byte[] output = new byte[expectedOutputSize];

    int inPos = 0;
    int outPos = 0;

    while (true)
    {
      ReadOnlySpan<byte> inChunk = encoded.AsSpan(inPos, Math.Min(maxInChunk, encoded.Length - inPos));
      Span<byte> outChunk = output.AsSpan(outPos, Math.Min(maxOutChunk, output.Length - outPos));

      var res = decoder.Decode(inChunk, outChunk, out int consumed, out int written);

      if (consumed == 0 && written == 0)
        throw new InvalidOperationException("Декодер не продвинулся: не потребил ввод и не записал вывод.");

      inPos += consumed;
      outPos += written;

      if (res == LzmaAloneDecodeResult.Finished)
      {
        Assert.Equal(output.Length, outPos);
        break;
      }

      if (res == LzmaAloneDecodeResult.InvalidData)
        throw new InvalidOperationException("Получили InvalidData на корректном тестовом потоке.");

      if (res == LzmaAloneDecodeResult.NotSupported)
        throw new InvalidOperationException("Получили NotSupported на корректном тестовом потоке.");

      // Если ввод закончился, а декодер просит ещё — это ошибка (мы строим корректный поток).
      if (res == LzmaAloneDecodeResult.NeedMoreInput && inPos == encoded.Length)
        throw new InvalidOperationException("Вход закончился раньше, чем мы получили весь ожидаемый выход.");

      // Если вывод закончился, а декодер всё ещё не завершился — это ошибка.
      if (res == LzmaAloneDecodeResult.NeedMoreOutput && outPos == output.Length)
        throw new InvalidOperationException("Выход закончился, но декодер не завершился.");

      if (inPos == encoded.Length && outPos == output.Length)
        throw new InvalidOperationException("Декодер не завершился, хотя ввод закончился и место под вывод кончилось.");
    }

    return output;
  }

  private static void AssertConstructs(long? value)
  {
    try
    {
      _ = new LzmaAloneIncrementalDecoder(value);
    }
    catch (Exception ex)
    {
      throw new InvalidOperationException(
        $"new LzmaAloneIncrementalDecoder({value}) threw {ex.GetType().Name}", ex);
    }
  }
}
