namespace Lzma.Core.Lzma1;

/// <summary>
/// Потоковый декодер формата LZMA-Alone (.lzma).
/// </summary>
/// <remarks>
/// <para>
/// Формат LZMA-Alone начинается с 13-байтового заголовка:
/// 1) properties (1 байт)
/// 2) dictionary size (4 байта, LE)
/// 3) uncompressed size (8 байт, LE)
/// </para>
/// <para>
/// На этом шаге поддерживается только случай, когда распакованный размер известен
/// (то есть <c>uncompressedSize != 0xFFFF_FFFF_FFFF_FFFF</c>).
/// </para>
/// <para>
/// Контракт Decode:
/// - метод можно вызывать многократно;
/// - декодер хранит состояние между вызовами;
/// - возвращает NeedMoreInput, если не хватает входа;
/// - возвращает NeedMoreOutput, если не хватает выхода;
/// - возвращает Finished, когда выдан весь ожидаемый распакованный вывод.
/// </para>
/// </remarks>
public sealed class LzmaAloneIncrementalDecoder
{
  private const int _headerSize = LzmaAloneHeader.HeaderSize;

  // C10: явный предел размера словаря от вызывающего (null — действующая политика). Фиксируется
  // при создании и не сбрасывается Reset().
  private readonly long? _maxDictionaryBytes;

  private readonly byte[] _headerBuffer = new byte[_headerSize];
  private int _headerFilled;

  private bool _headerParsed;
  private LzmaDecoder? _decoder;

  private long _remainingOutput;

  private bool _isTerminal;
  private LzmaAloneDecodeResult _terminalResult;

  private long _totalBytesRead;
  private long _totalBytesWritten;

  /// <summary>
  /// Сколько байт всего прочитано из входа (с начала потока).
  /// </summary>
  public long TotalBytesRead => _totalBytesRead;

  /// <summary>
  /// Сколько байт всего записано в выход (с начала потока).
  /// </summary>
  public long TotalBytesWritten => _totalBytesWritten;

  /// <summary>
  /// Создаёт декодер с действующей политикой предела словаря (1 ГиБ).
  /// </summary>
  public LzmaAloneIncrementalDecoder()
  {
  }

  /// <summary>
  /// Создаёт декодер с явным пределом размера словаря, байт.
  /// </summary>
  /// <param name="maxDictionaryBytes">
  /// Предел одной аллокации словаря. <see langword="null"/> — действующая политика (1 ГиБ).
  /// Значение должно быть больше нуля и не больше <see cref="int.MaxValue"/>.
  /// </param>
  /// <remarks>
  /// Если легитимный большой .lzma возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Восстанавливаются словари в диапазоне (1 ГиБ, 2 ГиБ): словарь 2 ГиБ и больше отклоняется
  /// независимо от этой опции guard'ом представимости в заголовке, потому что массивы индексируются int.
  /// Подъём предела — явный выбор вызывающего: он снимает защиту от неограниченной аллокации по
  /// недоверенному заголовку для этого значения. Предел фиксируется при создании и не сбрасывается
  /// методом <see cref="Reset"/>.
  /// </remarks>
  public LzmaAloneIncrementalDecoder(long? maxDictionaryBytes)
  {
    if (maxDictionaryBytes is <= 0 or > int.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(maxDictionaryBytes), maxDictionaryBytes,
        "Предел словаря должен быть больше нуля и не больше int.MaxValue.");

    _maxDictionaryBytes = maxDictionaryBytes;
  }

  /// <summary>
  /// Сбрасывает декодер для обработки нового .lzma потока.
  /// </summary>
  public void Reset()
  {
    _headerFilled = 0;
    _headerParsed = false;

    _decoder = null;
    _remainingOutput = 0;

    _isTerminal = false;
    _terminalResult = LzmaAloneDecodeResult.Finished;

    _totalBytesRead = 0;
    _totalBytesWritten = 0;
  }

  /// <summary>
  /// Декодирует данные из <paramref name="input"/> в <paramref name="output"/>.
  /// </summary>
  public LzmaAloneDecodeResult Decode(
    ReadOnlySpan<byte> input,
    Span<byte> output,
    out int bytesConsumed,
    out int bytesWritten)
  {
    bytesConsumed = 0;
    bytesWritten = 0;

    if (_isTerminal)
      return _terminalResult;

    int inPos = 0;
    int outPos = 0;

    // 1) Добираем заголовок (13 байт)
    if (!_headerParsed)
    {
      int need = _headerSize - _headerFilled;
      int take = Math.Min(need, input.Length - inPos);
      if (take > 0)
      {
        input.Slice(inPos, take).CopyTo(_headerBuffer.AsSpan(_headerFilled, take));
        _headerFilled += take;
        inPos += take;
      }

      if (_headerFilled < _headerSize)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return LzmaAloneDecodeResult.NeedMoreInput;
      }

      // Заголовок собран — парсим
      if (LzmaAloneHeader.TryRead(_headerBuffer, out var header, out _) != LzmaAloneHeader.ReadResult.Ok)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.InvalidData);
      }

      // В LZMA-Alone "неизвестный распакованный размер" задаётся как 0xFF..FF.
      // На уровне нашего парсера это превращается в null (см. LzmaAloneHeader.TryRead).
      if (header.UncompressedSize is null)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.NotSupported);
      }

      if (header.DictionarySize == 0)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.InvalidData);
      }

      if (header.DictionarySize > int.MaxValue)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.NotSupported);
      }

      // SEC-016: размер словаря пришёл из данных, поэтому действует наш предел буфера кодека
      // (RES-003, 1 ГиБ) — тот же, что уже применяется в 7z-маршрутах до входа в кодек. Оригинал
      // LZMA SDK верхнего предела не имеет (LzmaDec.c LzmaProps_Decode клампит только снизу),
      // поэтому это наше осознанное отклонение: библиотека открывает недоверенные архивы, и
      // словарь 0x7FFFFFFF в заголовке на 29 байт не должен приводить к аллокации 2 ГиБ и
      // OutOfMemoryException наружу из публичного API. Размер, который явно передаёт вызывающий
      // в LzmaDecoder/Lzma2Decoder, этим пределом НЕ ограничивается — там выбор потребителя.
      // C10: предел словаря с учётом явной опции вызывающего; null — действующая политика.
      if (header.DictionarySize > (_maxDictionaryBytes
            ?? Lzma.Core.SevenZip.SevenZipMemoryPolicy.MaxCodecBufferBytes))
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.NotSupported);
      }

      if (header.UncompressedSize > long.MaxValue)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.NotSupported);
      }

      _decoder = new LzmaDecoder(header.Properties, header.DictionarySize);
      _remainingOutput = (long)header.UncompressedSize.Value;
      _headerParsed = true;

      // Если распакованный размер = 0, то мы уже закончили.
      if (_remainingOutput == 0)
      {
        bytesConsumed = inPos;
        _totalBytesRead += bytesConsumed;
        return SetTerminal(LzmaAloneDecodeResult.Finished);
      }
    }

    // 2) Декодируем полезную нагрузку (LZMA-поток) через LzmaDecoder.
    if (_decoder is null)
      return SetTerminal(LzmaAloneDecodeResult.InvalidData);

    if (_remainingOutput <= 0)
      return SetTerminal(LzmaAloneDecodeResult.Finished);

    // Ограничиваем выход ожидаемым остатком.
    int outLimit = output.Length - outPos;
    if (_remainingOutput < outLimit)
      outLimit = (int)_remainingOutput;

    // Если выходного места нет, просим больше output.
    if (outLimit <= 0)
    {
      bytesConsumed = inPos;
      bytesWritten = outPos;
      _totalBytesRead += bytesConsumed;
      _totalBytesWritten += bytesWritten;
      return LzmaAloneDecodeResult.NeedMoreOutput;
    }

    // Прогоняем декодер. Важно: передаём именно Slice(outPos, outLimit)
    // чтобы не выдать больше ожидаемого.
    var res = _decoder.Decode(
      input.Slice(inPos),
      out int innerConsumed,
      output.Slice(outPos, outLimit),
      out int innerWritten,
      out _);

    inPos += innerConsumed;
    outPos += innerWritten;
    _remainingOutput -= innerWritten;

    bytesConsumed = inPos;
    bytesWritten = outPos;

    _totalBytesRead += bytesConsumed;
    _totalBytesWritten += bytesWritten;

    if (_remainingOutput == 0)
      return SetTerminal(LzmaAloneDecodeResult.Finished);

    // Если за вызов не было прогресса, корректно возвращаем "нужно больше".
    // Это защищает от бесконечных циклов в тестах/вызывающем коде.
    if (innerConsumed == 0 && innerWritten == 0)
      return input.Length == bytesConsumed ? LzmaAloneDecodeResult.NeedMoreInput : SetTerminal(LzmaAloneDecodeResult.InvalidData);

    return res switch
    {
      LzmaDecodeResult.Ok => LzmaAloneDecodeResult.NeedMoreOutput,
      LzmaDecodeResult.NeedsMoreInput => LzmaAloneDecodeResult.NeedMoreInput,
      LzmaDecodeResult.InvalidData => SetTerminal(LzmaAloneDecodeResult.InvalidData),
      LzmaDecodeResult.NotImplemented => SetTerminal(LzmaAloneDecodeResult.NotSupported),
      _ => SetTerminal(LzmaAloneDecodeResult.InvalidData),
    };
  }

  private LzmaAloneDecodeResult SetTerminal(LzmaAloneDecodeResult result)
  {
    _isTerminal = true;
    _terminalResult = result;
    return result;
  }
}
