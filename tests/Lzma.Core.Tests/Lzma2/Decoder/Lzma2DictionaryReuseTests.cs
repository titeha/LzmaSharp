using System.IO;
using System.Text;

using Lzma.Core.Lzma1;
using Lzma.Core.Lzma2;
using Lzma.Core.Tests.Helpers;

namespace Lzma.Core.Tests.Lzma2;

/// <summary>
/// Регресс-тесты для переиспользования словаря LZMA2 между folder'ами внутри одного экземпляра
/// <see cref="Lzma2IncrementalDecoder"/> (задача ALLOC-P3).
///
/// Эти потоки намеренно содержат несколько LZMA-чанков со сбросом словаря (control 0xE0..0xFF),
/// чтобы пройтись по ветке переиспользования декодера (<c>SetProperties + Reset(clearDictionary: true)</c>)
///
/// Все потоки детерминированны («ручная сборка»), поэтому тесты не зависят от внешнего энкодера.
/// </summary>
public sealed class Lzma2DictionaryReuseTests
{
  // --- 1. Отсутствие протечки словаря между folder'ами -------------------------------

  [Fact]
  public void Decode_TwoResetDictLzmaChunks_ChangedProps_ReuseDictionary_GivesExactOutput()
  {
    // Первый чанк: (lc=3,lp=0,pb=0). Второй чанк: (lc=2,lp=1,pb=1) — смена всех свойств И сбрасывание
    // словаря (control 0xE0..0xFF). Второй чанк попадает в ветку переиспользования: SetProperties +
    // Reset(clearDictionary: true). Если props не применены — литеральный декодер (lc/lp) и pos-state
    // таблицы (pb) неверны → вывод отличался бы. Если Reset не сделан — старое состояние модели.
    var props1 = new LzmaProperties(Lc: 3, Lp: 0, Pb: 0);
    var props2 = new LzmaProperties(Lc: 2, Lp: 1, Pb: 1);

    byte[] plain1 = Encoding.ASCII.GetBytes("FIRST-folder-literals-1234567890");
    byte[] plain2 = Encoding.ASCII.GetBytes("SECOND-folder-literals-0987654321");

    byte[] payload1 = LzmaTestLiteralOnlyEncoder.Encode(props1, plain1);
    byte[] payload2 = LzmaTestLiteralOnlyEncoder.Encode(props2, plain2);

    byte[] stream = Concat(
      ChunkLzmaResetDictProps(props1, payload1, plain1.Length),
      ChunkLzmaResetDictProps(props2, payload2, plain2.Length),
      EndMarker());

    var dec = new Lzma2IncrementalDecoder(dictionarySize: 1 << 20);
    byte[] dst = new byte[plain1.Length + plain2.Length];

    var res = dec.Decode(stream, dst, out int consumed, out int written);

    Assert.Equal(Lzma2DecodeResult.Finished, res);
    Assert.Equal(stream.Length, consumed);
    Assert.Equal(plain1.Length + plain2.Length, written);
    Assert.Equal(Concat(plain1, plain2), dst);
  }

  [Fact]
  public void Decode_TwoResetDictLzmaChunks_SameProps_SecondReliesOnCleanDictionary()
  {
    // Второй чанк снова сбрасывает словарь. Словарь должен быть чистым: литералы второго чанка
    // декодируются независимо и не «видят» данные первого чанка. Побайтовое сравнение это ловит.
    var props = new LzmaProperties(Lc: 3, Lp: 0, Pb: 0);

    byte[] plain1 = Repeat(0x41, 40); // "AAAA..."
    byte[] plain2 = Repeat(0x42, 40); // "BBBB..."

    byte[] payload1 = LzmaTestLiteralOnlyEncoder.Encode(props, plain1);
    byte[] payload2 = LzmaTestLiteralOnlyEncoder.Encode(props, plain2);

    byte[] stream = Concat(
      ChunkLzmaResetDictProps(props, payload1, plain1.Length),
      ChunkLzmaResetDictProps(props, payload2, plain2.Length),
      EndMarker());

    var dec = new Lzma2IncrementalDecoder(dictionarySize: 1 << 20);
    byte[] dst = new byte[plain1.Length + plain2.Length];

    var res = dec.Decode(stream, dst, out int consumed, out int written);

    Assert.Equal(Lzma2DecodeResult.Finished, res);
    Assert.Equal(stream.Length, consumed);
    Assert.Equal(Concat(plain1, plain2), dst);
  }

  // --- 2. Смена props между folder'ами при сбросе словаря (ветка переиспользования) --
  //
  // Смена props происходит вместе со сбросом словаря (control 0xE0..0xFF): второй чанк попадает
  // в ветку переиспользования, где SetProperties применяет новые props, а Reset(clearDictionary:
  // true) полностью сбрасывает состояние. Это проверяет и смена Pb (пересоздание pos-state
  // таблиц), и смена Lc/Lp (пересоздание literal decoder) внутри моей правки.

  [Fact]
  public void Decode_TwoResetDictLzmaChunks_NewPropsPb_ReuseDictionary_RecreatesPosStateTables()
  {
    var props1 = new LzmaProperties(Lc: 3, Lp: 0, Pb: 0);
    var props2 = new LzmaProperties(Lc: 3, Lp: 0, Pb: 1);

    byte[] plain1 = Encoding.ASCII.GetBytes("pb0-literals-before-change-0123456789");
    byte[] plain2 = Encoding.ASCII.GetBytes("pb1-literals-after-change-9876543210");

    byte[] stream = Concat(
      ChunkLzmaResetDictProps(props1, LzmaTestLiteralOnlyEncoder.Encode(props1, plain1), plain1.Length),
      ChunkLzmaResetDictProps(props2, LzmaTestLiteralOnlyEncoder.Encode(props2, plain2), plain2.Length),
      EndMarker());

    var dec = new Lzma2IncrementalDecoder(dictionarySize: 1 << 20);
    byte[] dst = new byte[plain1.Length + plain2.Length];

    var res = dec.Decode(stream, dst, out int consumed, out int written);

    Assert.Equal(Lzma2DecodeResult.Finished, res);
    Assert.Equal(stream.Length, consumed);
    Assert.Equal(Concat(plain1, plain2), dst);
  }

  [Fact]
  public void Decode_TwoResetDictLzmaChunks_NewPropsLcLp_ReuseDictionary_RecreatesLiteralDecoder()
  {
    var props1 = new LzmaProperties(Lc: 3, Lp: 0, Pb: 0);
    var props2 = new LzmaProperties(Lc: 2, Lp: 1, Pb: 0);

    byte[] plain1 = Encoding.ASCII.GetBytes("lc0lp0-literals-before-1234567890abcdef");
    byte[] plain2 = Encoding.ASCII.GetBytes("lc2lp1-literals-after-abcdef0987654321");

    byte[] stream = Concat(
      ChunkLzmaResetDictProps(props1, LzmaTestLiteralOnlyEncoder.Encode(props1, plain1), plain1.Length),
      ChunkLzmaResetDictProps(props2, LzmaTestLiteralOnlyEncoder.Encode(props2, plain2), plain2.Length),
      EndMarker());

    var dec = new Lzma2IncrementalDecoder(dictionarySize: 1 << 20);
    byte[] dst = new byte[plain1.Length + plain2.Length];

    var res = dec.Decode(stream, dst, out int consumed, out int written);

    Assert.Equal(Lzma2DecodeResult.Finished, res);
    Assert.Equal(stream.Length, consumed);
    Assert.Equal(Concat(plain1, plain2), dst);
  }

  // --- 3. Несжатый (copy) чанк со сбросом словаря рядом с LZMA-чанками -------------

  [Fact]
  public void Decode_CopyChunkResetDictThenLzmaChunk_ReuseDictionary_CopyFillsDictionary()
  {
    // Copy-чанк (0x01, reset dictionary) пишет несжатые байты в словарь через AppendUncompressed,
    // затем LZMA-чанк (0xE0, reset dictionary) переиспользует тот же декодер/словарь. Проверяем,
    // что взаимодействие ResetDictionaryForCopyChunk + переиспользование даёт верный вывод.
    byte[] copyPayload = Repeat(0xAB, 24);
    var props = new LzmaProperties(Lc: 3, Lp: 0, Pb: 0);
    byte[] plain = Encoding.ASCII.GetBytes("after-copy-lzma-literals-0000000000");

    byte[] stream = Concat(
      CopyChunkResetDict(copyPayload),
      ChunkLzmaResetDictProps(props, LzmaTestLiteralOnlyEncoder.Encode(props, plain), plain.Length),
      EndMarker());

    var dec = new Lzma2IncrementalDecoder(dictionarySize: 1 << 20);
    byte[] dst = new byte[copyPayload.Length + plain.Length];

    var res = dec.Decode(stream, dst, out int consumed, out int written);

    Assert.Equal(Lzma2DecodeResult.Finished, res);
    Assert.Equal(stream.Length, consumed);
    Assert.Equal(copyPayload.Length + plain.Length, written);
    Assert.Equal(Concat(copyPayload, plain), dst);
  }

  // --- 4. Повторное использование одного экземпляра для нескольких потоков ----------

  [Fact]
  public void Decode_ReuseDecoderInstance_For_SequentialStreams_ResetsBetweenThem()
  {
    var props = new LzmaProperties(Lc: 3, Lp: 0, Pb: 0);

    byte[] plainA = Encoding.ASCII.GetBytes("stream-A-literals-000000000000000000");
    byte[] plainB = Encoding.ASCII.GetBytes("stream-B-literals-111111111111111111");

    byte[] streamA = ChunkLzmaResetDictProps(
      props, LzmaTestLiteralOnlyEncoder.Encode(props, plainA), plainA.Length, endMarker: true);
    byte[] streamB = ChunkLzmaResetDictProps(
      props, LzmaTestLiteralOnlyEncoder.Encode(props, plainB), plainB.Length, endMarker: true);

    var dec = new Lzma2IncrementalDecoder(dictionarySize: 1 << 20);

    byte[] dstA = new byte[plainA.Length];
    var resA = dec.Decode(streamA, dstA, out int consumedA, out int writtenA);

    dec.Reset();

    byte[] dstB = new byte[plainB.Length];
    var resB = dec.Decode(streamB, dstB, out int consumedB, out int writtenB);

    Assert.Equal(Lzma2DecodeResult.Finished, resA);
    Assert.Equal(streamA.Length, consumedA);
    Assert.Equal(plainA.Length, writtenA);
    Assert.Equal(plainA, dstA);

    Assert.Equal(Lzma2DecodeResult.Finished, resB);
    Assert.Equal(streamB.Length, consumedB);
    Assert.Equal(plainB.Length, writtenB);
    Assert.Equal(plainB, dstB);
  }

  // --- Raw LZMA2 chunk builders ---------------------------------------------------

  private static byte[] EndMarker() => [0x00];

  private static byte[] CopyChunkResetDict(byte[] payload)
  {
    // control 0x01 = copy + reset dictionary; unpackSize-1 (BE, 24 bit) + payload.
    int unpackMinus1 = payload.Length - 1;
    var chunk = new byte[3 + payload.Length];
    chunk[0] = 0x01;
    chunk[1] = (byte)((unpackMinus1 >> 8) & 0xFF);
    chunk[2] = (byte)(unpackMinus1 & 0xFF);
    payload.AsSpan().CopyTo(chunk.AsSpan(3));
    return chunk;
  }

  /// <summary>LZMA-чанк с props, reset state + reset dictionary (control 0xE0..0xFF).</summary>
  private static byte[] ChunkLzmaResetDictProps(
      LzmaProperties props, byte[] payload, int unpackSize, bool endMarker = false)
  {
    byte control = 0xE0; // unpackSize < 2^16 → старшие 5 бит (unpackSize-1) == 0
    byte u1 = (byte)((unpackSize - 1) >> 8);
    byte u0 = (byte)((unpackSize - 1) & 0xFF);
    byte p1 = (byte)((payload.Length - 1) >> 8);
    byte p0 = (byte)((payload.Length - 1) & 0xFF);

    var data = new byte[6 + payload.Length + (endMarker ? 1 : 0)];
    int i = 0;
    data[i++] = control;
    data[i++] = u1;
    data[i++] = u0;
    data[i++] = p1;
    data[i++] = p0;
    data[i++] = props.ToByteOrThrow();
    payload.AsSpan().CopyTo(data.AsSpan(i));
    i += payload.Length;
    if (endMarker)
      data[i++] = 0x00;
    return data;
  }

  private static byte[] Repeat(byte value, int count)
  {
    var arr = new byte[count];
    for (int i = 0; i < count; i++)
      arr[i] = value;
    return arr;
  }

  private static byte[] Concat(params byte[][] arrays)
  {
    int total = 0;
    foreach (var a in arrays)
      total += a.Length;

    var result = new byte[total];
    int pos = 0;
    foreach (var a in arrays)
    {
      a.CopyTo(result, pos);
      pos += a.Length;
    }
    return result;
  }
}

/// <summary>
/// Регресс-тесты для переиспользования декодера LZMA2 между folder'ами через
/// <see cref="Lzma2DecoderHolder"/> (задача ALLOC-P3B). Проверяют, что держатель переиспользует один
/// и тот же декодер, когда размеры словаря folder'ов совпадают, и выделяет новый декодер при
/// несовпадении размеров, запоминая его для следующих folder'ов того же размера. Потоки собраны
/// реальным энкодером <see cref="Lzma2LzmaEncoder"/>, поэтому корректность вывода гарантирована;
/// факт переиспользования проверяется по идентичности экземпляра (<see cref="object.Same"/>).
/// </summary>
public sealed class Lzma2DecoderHolderReuseTests
{
  private static byte[] Encode(byte[] data, int dict)
  {
    Assert.True(LzmaProperties.TryCreate(3, 0, 2, out var props));
    return Lzma2LzmaEncoder.Encode(data, props, dict);
  }

  private static Lzma2Properties Props(int dict) =>
      Lzma2Properties.TryCreateFromDictionarySize((uint)dict, out var p2) ? p2 : default;

  [Fact]
  public void Holder_ReusesDecoder_WhenFolderDictSizesMatch()
  {
    const int dict = 1 << 20;
    byte[] a = Encoding.UTF8.GetBytes("first-folder-literals-0123456789");
    byte[] b = Encoding.UTF8.GetBytes("second-folder-literals-9876543210");

    var holder = new Lzma2DecoderHolder();
    byte[] packedA = Encode(a, dict);
    byte[] packedB = Encode(b, dict);

    using var outA = new MemoryStream();
    var r1 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedA), packedA.Length, Props(dict), outA, out var w1, holder: holder);
    Assert.Equal(Lzma2DecodeResult.Finished, r1);
    Assert.Equal(a, outA.ToArray());
    var dec1 = holder.Decoder;
    Assert.NotNull(dec1);

    using var outB = new MemoryStream();
    var r2 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedB), packedB.Length, Props(dict), outB, out var w2, holder: holder);
    Assert.Equal(Lzma2DecodeResult.Finished, r2);
    Assert.Equal(b, outB.ToArray());

    // Словарь того же размера — декодер переиспользован (тот же экземпляр, тот же буфер).
    Assert.Same(dec1, holder.Decoder);
  }

  [Fact]
  public void Holder_AllocsNewDecoder_WhenFolderDictSizesDiffer()
  {
    const int dictA = 1 << 20;
    const int dictC = 1 << 16;
    byte[] a = Encoding.UTF8.GetBytes("big-dict-folder-0123456789");
    byte[] c = Encoding.UTF8.GetBytes("small-dict-folder-9876543210");

    var holder = new Lzma2DecoderHolder();
    byte[] packedA = Encode(a, dictA);
    byte[] packedC = Encode(c, dictC);

    using var outA = new MemoryStream();
    var r1 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedA), packedA.Length, Props(dictA), outA, out _, holder: holder);
    Assert.Equal(Lzma2DecodeResult.Finished, r1);
    Assert.Equal(a, outA.ToArray());
    var dec1 = holder.Decoder;

    using var outC = new MemoryStream();
    var r2 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedC), packedC.Length, Props(dictC), outC, out _, holder: holder);
    Assert.Equal(Lzma2DecodeResult.Finished, r2);
    Assert.Equal(c, outC.ToArray());

    // Разный размер между folder'ами — новый декодер (не тот же экземпляр).
    Assert.NotSame(dec1, holder.Decoder);
  }

  [Fact]
  public void Holder_RemembersNewDecoder_ForFollowingSameSizeFolder()
  {
    const int dictA = 1 << 20;
    const int dictB = 1 << 16;
    byte[] a = Encoding.UTF8.GetBytes("folder-a-dict20-0123456789");
    byte[] b1 = Encoding.UTF8.GetBytes("folder-b-dict16-0123456789");
    byte[] b2 = Encoding.UTF8.GetBytes("folder-b-dict16-9876543210");
    byte[] aLate = Encoding.UTF8.GetBytes("folder-a-dict20-late-abcdef098765");

    var holder = new Lzma2DecoderHolder();
    byte[] packedA = Encode(a, dictA);
    byte[] packedB1 = Encode(b1, dictB);
    byte[] packedB2 = Encode(b2, dictB);
    byte[] packedALate = Encode(aLate, dictA);

    using var outA = new MemoryStream();
    Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedA), packedA.Length, Props(dictA), outA, out _, holder: holder);
    var decA = holder.Decoder;

    using var outB1 = new MemoryStream();
    Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedB1), packedB1.Length, Props(dictB), outB1, out _, holder: holder);
    var decB = holder.Decoder;
    Assert.NotSame(decA, decB); // разный размер — выделен новый декодер

    using var outB2 = new MemoryStream();
    Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedB2), packedB2.Length, Props(dictB), outB2, out _, holder: holder);
    Assert.Equal(b2, outB2.ToArray());
    Assert.Same(decB, holder.Decoder); // держатель запомнил декодер размера B → переиспользован

    // Folder размера A после смены на B: держатель пока держит декодер размера B, поэтому
    // для размера A выделяется новый декодер (держатель не кеширует все размеры).
    using var outALate = new MemoryStream();
    Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedALate), packedALate.Length, Props(dictA), outALate, out _, holder: holder);
    Assert.Equal(aLate, outALate.ToArray());
    Assert.NotSame(decB, holder.Decoder);
  }

  [Fact]
  public void NoHolder_DecodesEachFolder_WithFreshDecoder_StillCorrect()
  {
    const int dict = 1 << 20;
    byte[] a = Encoding.UTF8.GetBytes("no-holder-folder-a-0123456789");
    byte[] b = Encoding.UTF8.GetBytes("no-holder-folder-b-9876543210");

    byte[] packedA = Encode(a, dict);
    byte[] packedB = Encode(b, dict);

    using var outA = new MemoryStream();
    var r1 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedA), packedA.Length, Props(dict), outA, out _);
    Assert.Equal(Lzma2DecodeResult.Finished, r1);
    Assert.Equal(a, outA.ToArray());

    using var outB = new MemoryStream();
    var r2 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedB), packedB.Length, Props(dict), outB, out _);
    Assert.Equal(Lzma2DecodeResult.Finished, r2);
    Assert.Equal(b, outB.ToArray());
  }

  /// <summary>
  /// Протечка словаря между folder'ами: данные повторяющиеся, поэтому реальный энкодер выдаёт
  /// матчи (чтение из словаря), а не только литералы. Если переиспользованный словарь не сброшен
  /// полностью, матчи второго folder'а скопируют не те байты и вывод разойдётся с ожидаемым.
  /// Литерал-only тесты такую протечку обнаружить не способны.
  /// </summary>
  [Fact]
  public void Holder_ReusedAcrossFolders_WithMatches_OutputExact()
  {
    const int dict = 1 << 20;
    byte[] a = Pattern(0xA5, 32, 64 * 1024);
    byte[] b = Pattern(0x5A, 17, 48 * 1024);

    byte[] packedA = Encode(a, dict);
    byte[] packedB = Encode(b, dict);

    // Повторяющийся шаблон обязан сжаться заметно — значит в потоке есть матчи.
    Assert.True(packedA.Length < a.Length / 2);
    Assert.True(packedB.Length < b.Length / 2);

    var holder = new Lzma2DecoderHolder();

    using var outA = new MemoryStream();
    var r1 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedA), packedA.Length, Props(dict), outA, out _, holder: holder);
    Assert.Equal(Lzma2DecodeResult.Finished, r1);
    Assert.Equal(a, outA.ToArray());
    var dec1 = holder.Decoder;

    using var outB = new MemoryStream();
    var r2 = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedB), packedB.Length, Props(dict), outB, out _, holder: holder);
    Assert.Equal(Lzma2DecodeResult.Finished, r2);
    Assert.Equal(b, outB.ToArray());

    Assert.Same(dec1, holder.Decoder);
  }

  /// <summary>
  /// Прогресс каждого folder'а уходит в свой IProgress, а не в объект первого folder'а:
  /// ResetForNewFolder обновляет _progress (иначе поведение изменилось бы).
  /// </summary>
  [Fact]
  public void Holder_ProgressPerFolder_ReportsToOwnProgress()
  {
    const int dict = 1 << 20;
    byte[] a = Pattern(0x11, 16, 32 * 1024);
    byte[] b = Pattern(0x22, 24, 24 * 1024);

    byte[] packedA = Encode(a, dict);
    byte[] packedB = Encode(b, dict);

    var recA = new ListProgress();
    var recB = new ListProgress();
    var holder = new Lzma2DecoderHolder();

    using var outA = new MemoryStream();
    Assert.Equal(Lzma2DecodeResult.Finished, Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedA), packedA.Length, Props(dict), outA, out _, holder, recA));
    int countAAfterFolderA = recA.Items.Count;

    using var outB = new MemoryStream();
    Assert.Equal(Lzma2DecodeResult.Finished, Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packedB), packedB.Length, Props(dict), outB, out _, holder, recB));

    // Первый рекордер не получил НИ ОДНОГО нового отчёта во время второго folder'а.
    Assert.Equal(countAAfterFolderA, recA.Items.Count);
    Assert.NotEmpty(recA.Items);
    Assert.NotEmpty(recB.Items);
    Assert.Equal(a.Length, recA.Items[^1].BytesWritten);
    Assert.Equal(b.Length, recB.Items[^1].BytesWritten);
    // Ни один отчёт первого рекордера не выходит за объём первого folder'а.
    Assert.All(recA.Items, p => Assert.True(p.BytesWritten <= a.Length));
    Assert.All(recB.Items, p => Assert.True(p.BytesWritten <= b.Length));
  }

  private static byte[] Pattern(byte seed, int period, int count)
  {
    var arr = new byte[count];
    for (int i = 0; i < count; i++)
      arr[i] = (byte)(seed + (i % period));
    return arr;
  }

  private static byte[] Concat(params byte[][] arrays)
  {
    int total = 0;
    foreach (var a in arrays)
      total += a.Length;

    var result = new byte[total];
    int pos = 0;
    foreach (var a in arrays)
    {
      a.CopyTo(result, pos);
      pos += a.Length;
    }

    return result;
  }

  private sealed class ListProgress : IProgress<LzmaProgress>
  {
    public List<LzmaProgress> Items { get; } = [];

    public void Report(LzmaProgress value) => Items.Add(value);
  }

  // --- Регресс на BLOCKING-1 кросс-модельного ревью ALLOC-P3B ---
  // Первый чанк folder'а НЕ обязан сбрасывать словарь: control 0xC0 (props + reset state,
  // без reset dict) и copy 0x02 валидны по формату. Если переиспользованный декодер сохраняет
  // словарь предыдущего folder'а (_totalWritten и байты), матч в таком чанке прочитает ЧУЖИЕ данные.
  // До правки P3B такой поток отклонялся (свежий декодер, TotalWritten=0 → InvalidDistance).
  // Требуется паритет holder-маршрута с маршрутом без holder и отсутствие Finished с чужими байтами.

  /// <summary>Copy-чанк: control 0x01 (со сбросом словаря) или 0x02 (без сброса).</summary>
  private static byte[] CopyChunk(byte[] payload, bool resetDict)
  {
    var chunk = new byte[3 + payload.Length];
    chunk[0] = resetDict ? (byte)0x01 : (byte)0x02;
    chunk[1] = (byte)((payload.Length - 1) >> 8);
    chunk[2] = (byte)((payload.Length - 1) & 0xFF);
    payload.CopyTo(chunk, 3);
    return chunk;
  }

  /// <summary>LZMA-чанк control 0xC0: props + reset state, БЕЗ сброса словаря.</summary>
  private static byte[] LzmaChunkNoDictReset(LzmaProperties props, byte[] payload, int unpackSize)
  {
    var data = new byte[6 + payload.Length + 1];
    data[0] = 0xC0;
    data[1] = (byte)((unpackSize - 1) >> 8);
    data[2] = (byte)((unpackSize - 1) & 0xFF);
    data[3] = (byte)((payload.Length - 1) >> 8);
    data[4] = (byte)((payload.Length - 1) & 0xFF);
    data[5] = props.ToByteOrThrow();
    payload.CopyTo(data, 6);
    data[^1] = 0x00; // end marker
    return data;
  }

  private static byte[] Folder1FillsDictionary()
  {
    // Валидный folder: copy-чанк со сбросом словаря наполняет его байтами 'A'.
    var payload = new byte[64];
    Array.Fill(payload, (byte)'A');
    return Concat(CopyChunk(payload, resetDict: true), [0x00]);
  }

  private static byte[] Folder2MatchOnlyNoDictReset()
  {
    Assert.True(LzmaProperties.TryCreate(3, 0, 2, out var props));
    // Матч distance=1 без литералов: ссылается на последний байт словаря.
    byte[] payload = LzmaTestSimpleMatchEncoder.Encode_MatchOnly_Distance1_MatchLen5_9(props, pos: 0, matchLen: 5);
    return LzmaChunkNoDictReset(props, payload, unpackSize: 5);
  }

  private static (Lzma2DecodeResult Result, byte[] Output) DecodeFolder(byte[] packed, int dict, Lzma2DecoderHolder? holder)
  {
    using var output = new MemoryStream();
    var result = Lzma2Decoder.DecodeStreamToStream(
        new MemoryStream(packed), packed.Length, Props(dict), output, out _, holder);
    return (result, output.ToArray());
  }

  [Fact]
  public void Holder_SecondFolderFirstChunkNoDictReset_DoesNotLeakPreviousFolder()
  {
    const int dict = 1 << 20;
    byte[] folder1 = Folder1FillsDictionary();
    byte[] folder2 = Folder2MatchOnlyNoDictReset();

    // Эталон: маршрут без holder (свежий декодер на folder) — прежнее поведение.
    var baseline1 = DecodeFolder(folder1, dict, holder: null);
    var baseline2 = DecodeFolder(folder2, dict, holder: null);
    Assert.Equal(Lzma2DecodeResult.Finished, baseline1.Result);

    var holder = new Lzma2DecoderHolder();
    var withHolder1 = DecodeFolder(folder1, dict, holder);
    var withHolder2 = DecodeFolder(folder2, dict, holder);

    Assert.Equal(Lzma2DecodeResult.Finished, withHolder1.Result);
    Assert.Equal(baseline1.Output, withHolder1.Output);

    // Паритет с маршрутом без holder и никакого Finished с байтами folder 1.
    Assert.Equal(baseline2.Result, withHolder2.Result);
    Assert.Equal(baseline2.Output, withHolder2.Output);
    // Явное ожидание (m-b повторного ревью): словарь логически пуст, матч distance=1 при
    // TotalWritten=0 обязан быть отклонён. Без этого паритет прошёл бы и при одинаковой
    // деградации обеих веток (например, если обе начнут принимать поток).
    Assert.Equal(Lzma2DecodeResult.InvalidData, baseline2.Result);
    Assert.Equal(Lzma2DecodeResult.InvalidData, withHolder2.Result);
    Assert.Empty(withHolder2.Output);
  }

  /// <summary>
  /// Smoke/parity-тест пути «copy-чанк 0x02 без сброса словаря — первый чанк folder'а»:
  /// holder-маршрут обязан совпадать с маршрутом без holder.
  /// ВАЖНО (m-a повторного ревью): это НЕ регресс на протечку. При distance=1 матч читает
  /// последний записанный байт ('B' из copy-чанка этого же folder'а), поэтому тест прошёл бы
  /// и на коде до исправления BLOCKING-1. Чтобы ловить протечку на этом пути, нужен матч с
  /// distance больше длины copy-префикса (например, copy 3 байта + distance ≥ 4): тогда эталон
  /// (TotalWritten=3) дал бы InvalidDistance, а протечный декодер прочитал бы 'A' из folder 1.
  /// Хелпер LzmaTestSimpleMatchEncoder поддерживает только distance=1, поэтому регресс на
  /// протечку обеспечен тестом Holder_SecondFolderFirstChunkNoDictReset_DoesNotLeakPreviousFolder.
  /// </summary>
  [Fact]
  public void Holder_SecondFolderFirstChunkCopyNoDictReset_ParityWithFreshDecoder()
  {
    const int dict = 1 << 20;
    byte[] folder1 = Folder1FillsDictionary();

    // Folder 2 начинается copy-чанком БЕЗ сброса словаря, затем матч-чанк 0xC0.
    Assert.True(LzmaProperties.TryCreate(3, 0, 2, out var props));
    byte[] matchPayload = LzmaTestSimpleMatchEncoder.Encode_MatchOnly_Distance1_MatchLen5_9(props, pos: 0, matchLen: 5);
    byte[] copyPayload = [(byte)'B', (byte)'B', (byte)'B'];
    byte[] folder2 = Concat(
        CopyChunk(copyPayload, resetDict: false),
        LzmaChunkNoDictReset(props, matchPayload, unpackSize: 5));

    var baseline2 = DecodeFolder(folder2, dict, holder: null);

    var holder = new Lzma2DecoderHolder();
    Assert.Equal(Lzma2DecodeResult.Finished, DecodeFolder(folder1, dict, holder).Result);
    var withHolder2 = DecodeFolder(folder2, dict, holder);

    Assert.Equal(baseline2.Result, withHolder2.Result);
    Assert.Equal(baseline2.Output, withHolder2.Output);
    // Вывод не должен содержать байты folder 1 ('A'), если поток отклонён или декодирован иначе.
    if (withHolder2.Result == Lzma2DecodeResult.Finished)
      Assert.DoesNotContain((byte)'A', withHolder2.Output);
  }
}
