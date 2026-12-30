namespace Lzma.Core.Lzma2;

// Incremental LZMA2 decoder.
// At this step we support:
// - End marker (0x00)
// - Copy chunks (0x01/0x02)
// - LZMA chunks WITH properties byte (control >= 0xE0)
//   NOTE: continuation LZMA chunks without properties are still NotSupported.
public sealed class Lzma2IncrementalDecoder
{
  // Header buffer large enough for LZMA2 header with properties byte (max 6).
  private readonly byte[] _headerBuffer = new byte[6];
  private int _headerFilled;
  private int _headerExpected = -1;

  private uint _copyRemaining;

  // LZMA chunk state
  private const int _defaultLzmaDictionarySize = 1 << 23;
  private Lzma1.LzmaDecoder? _lzma;
  private uint _lzmaPackRemaining;
  private uint _lzmaUnpackRemaining;

  private Lzma1.LzmaProperties _lastLzmaProps;
  private bool _hasLastLzmaProps;

  private DecoderState _state = DecoderState.ReadingHeader;
  private bool _isTerminal;
  private Lzma2DecodeResult _terminalResult;

  private long _totalRead;
  private long _totalWritten;

  // НЕ readonly — ResetForNewFolder переназначает его на прогресс нового folder'а (иначе прогресс
  // folder-ов пошёл бы в объект первого folder'а из конструктора). См. ResetForNewFolder.
  private IProgress<LzmaProgress>? _progress;
  private readonly int _dictionarySize;
  private LzmaProgress _lastProgress;

  /// <summary>
  /// Создаёт декодер на основе LZMA2 properties byte (кодирует размер словаря).
  /// </summary>
  /// <remarks>
  /// Этот байт НЕ является частью LZMA2-потока. Обычно он хранится в контейнере.
  /// </remarks>
  /// <param name="lzma2PropertiesByte">Байт свойств LZMA2 (0..40).</param>
  /// <param name="progress">Приёмник прогресса (можно null).</param>
  public Lzma2IncrementalDecoder(byte lzma2PropertiesByte, IProgress<LzmaProgress>? progress = null)
    : this(progress, dictionarySize: GetDictionarySizeFromLzma2PropertiesByteOrThrow(lzma2PropertiesByte, nameof(lzma2PropertiesByte)))
  {
  }

  /// <summary>
  /// Создаёт декодер на основе разобранных свойств LZMA2.
  /// </summary>
  /// <param name="properties">Свойства LZMA2 (в первую очередь, размер словаря).</param>
  /// <param name="progress">Приёмник прогресса (можно null).</param>
  public Lzma2IncrementalDecoder(Lzma2Properties properties, IProgress<LzmaProgress>? progress = null)
    : this(progress, dictionarySize: GetDictionarySizeFromLzma2PropertiesOrThrow(properties))
  {
  }

  private static int GetDictionarySizeFromLzma2PropertiesByteOrThrow(byte value, string paramName)
  {
    if (!Lzma2Properties.TryParse(value, out var props))
      throw new ArgumentOutOfRangeException(paramName, "Некорректный байт свойств LZMA2. Допустимый диапазон: 0..40.");

    if (!props.TryGetDictionarySizeInt32(out int dictionarySize))
      throw new ArgumentOutOfRangeException(paramName, "Размер словаря, заданный LZMA2 properties byte, слишком большой для текущей реализации.");

    return dictionarySize;
  }

  private static int GetDictionarySizeFromLzma2PropertiesOrThrow(Lzma2Properties properties)
  {
    if (!properties.TryGetDictionarySizeInt32(out int dictionarySize))
      throw new ArgumentOutOfRangeException(nameof(properties), "Размер словаря слишком большой для текущей реализации.");

    return dictionarySize;
  }

  public Lzma2IncrementalDecoder(IProgress<LzmaProgress>? progress = null, int dictionarySize = _defaultLzmaDictionarySize)
  {
    if (dictionarySize <= 0)
      throw new ArgumentOutOfRangeException(nameof(dictionarySize), "Размер словаря должен быть > 0.");

    _progress = progress;
    _dictionarySize = dictionarySize;
  }

  public long TotalBytesRead => _totalRead;

  public long TotalBytesWritten => _totalWritten;

  public void Reset()
  {
    _headerFilled = 0;
    _headerExpected = -1;

    _copyRemaining = 0;

    _lzma = null;
    _lzmaPackRemaining = 0;
    _lzmaUnpackRemaining = 0;

    _lastLzmaProps = default;
    _hasLastLzmaProps = false;

    _state = DecoderState.ReadingHeader;
    _isTerminal = false;
    _terminalResult = default;

    _totalRead = 0;
    _totalWritten = 0;
    _lastProgress = default;
  }

  /// <summary>
  /// Размер словаря текущего декодера (байт), разобран из свойства LZMA2. Возвращает размер уже
  /// выделенного буфера словаря — используется для решения о переиспользовании декодером словаря
  /// между folder'ами одного архива (размеры словаря folder-ов могут отличаться).
  /// </summary>
  internal int DictionarySize => _dictionarySize;

  /// <summary>
  /// Сбрасывает состояние декодера перед началом нового folder'а одного архива, СОХРАНЯЯ экземпляр
  /// <see cref="_lzma"/> и его буфер словаря (и размер) — чтобы не выделять новый
  /// byte[_dictionarySize] на каждый folder. В отличие от <see cref="Reset"/>, который выбрасывает
  /// декодер вместе со словарём. Внутреннее состояние сохранённого <see cref="_lzma"/> сбрасывается
  /// логически (см. remarks), поэтому словарь предыдущего folder'а недоступен новому.
  /// </summary>
  /// <remarks>
  /// Сбрасывается всё, что сбрасывает <see cref="Reset"/>: headerFilled/headerExpected,
  /// copyRemaining, lzmaPack/UnpackRemaining, lastLzmaProps/hasLastLzmaProps, state,
  /// isTerminal/terminalResult, totalRead/totalWritten, lastProgress. Экземпляр _lzma и
  /// _dictionarySize НАМЕРЕННО остаются, но _lzma?.Reset(clearDictionary: false) обнуляет
  /// _totalWritten/_pos и состояние моделей: первый чанк folder'а не обязан сбрасывать словарь
  /// (валидны control 0xC0 и copy 0x02), и без этого сброса матчи нового folder'а читали бы байты
  /// предыдущего (BLOCKING-1 ревью ALLOC-P3B). Буфер при этом не обнуляется — обнуление выполняется
  /// отдельным вызов Reset(clearDictionary: true) в ветке reset-dict чанка (0xE0..0xFF), а не
  /// внутри SetProperties.
  /// Прогресс обновляется на <paramref name="progress"/>, потому что _progress захватывается в
  /// конструкторе, а у каждого folder'а свой folderProgress — иначе прогресс ушёл бы в объект
  /// первого folder'а (изменение поведения).
  /// </remarks>
  internal void ResetForNewFolder(IProgress<LzmaProgress>? progress)
  {
    _headerFilled = 0;
    _headerExpected = -1;

    _copyRemaining = 0;

    // _lzma и _dictionarySize НАМЕРЕННО не сбрасываем — словарь переиспользуется между folder'ами.
    // Но внутреннее состояние сохранённого декодера ОБЯЗАНО быть сброшено логически: первый чанк
    // folder'а не обязан сбрасывать словарь (валидны control 0xC0 и copy 0x02). Без этого сброса
    // _totalWritten и байты предыдущего folder'а остались бы доступны матчам нового folder'а
    // (fail-open на недоверенном архиве; BLOCKING-1 кросс-модельного ревью ALLOC-P3B).
    // clearDictionary: false — буфер не освобождаем и не обнуляем (в этом смысл переиспользования);
    // Reset обнуляет _totalWritten/_pos, поэтому старые байты недостижимы до перезаписи.
    _lzma?.Reset(clearDictionary: false);

    _lzmaPackRemaining = 0;
    _lzmaUnpackRemaining = 0;

    _lastLzmaProps = default;
    _hasLastLzmaProps = false;

    _state = DecoderState.ReadingHeader;
    _isTerminal = false;
    _terminalResult = default;

    _totalRead = 0;
    _totalWritten = 0;
    _lastProgress = default;

    _progress = progress;
  }

  public Lzma2DecodeResult Decode(ReadOnlySpan<byte> input, Span<byte> output, out int bytesConsumed, out int bytesWritten)
  {
    bytesConsumed = 0;
    bytesWritten = 0;

    if (_isTerminal)
      return _terminalResult;

    while (true)
      switch (_state)
      {
        case DecoderState.ReadingHeader: // Need at least 1 byte to know the expected header size.
          if (input.IsEmpty)
            return ReturnWithProgress(Lzma2DecodeResult.NeedMoreInput);

          if (_headerExpected < 0)
          {
            _headerExpected = GetExpectedHeaderSize(input[0]);
            if (_headerExpected is < 1 or > 6)
              return SetError(Lzma2DecodeResult.InvalidData);
          }

          int need = _headerExpected - _headerFilled;
          int canTake = Math.Min(need, input.Length);

          input[..canTake].CopyTo(_headerBuffer.AsSpan(_headerFilled));
          _headerFilled += canTake;

          input = input[canTake..];
          bytesConsumed += canTake;
          _totalRead += canTake;

          if (_headerFilled < _headerExpected)
            return ReturnWithProgress(Lzma2DecodeResult.NeedMoreInput);

          var headerRead = Lzma2ChunkHeader.TryRead(
              _headerBuffer.AsSpan(0, _headerExpected),
              out var header,
              out var headerSize);

          if (headerRead == Lzma2ReadHeaderResult.NeedMoreInput)
            return ReturnWithProgress(Lzma2DecodeResult.NeedMoreInput);

          if (headerRead == Lzma2ReadHeaderResult.InvalidData || headerSize != _headerExpected)
            return SetError(Lzma2DecodeResult.InvalidData);

          _headerFilled = 0;
          _headerExpected = -1;

          if (header.Kind == Lzma2ChunkKind.End)
          {
            _state = DecoderState.Finished;
            _isTerminal = true;
            _terminalResult = Lzma2DecodeResult.Finished;
            return ReturnWithProgress(Lzma2DecodeResult.Finished);
          }

          if (header.Kind == Lzma2ChunkKind.Copy)
          {
            // Байты несжатого чанка должны попасть в словарь LZMA (для матчей из будущих
            // LZMA-чанков). Поэтому держим экземпляр декодера-владельца словаря.
            _lzma ??= new Lzma1.LzmaDecoder(new Lzma1.LzmaProperties(3, 0, 2), _dictionarySize);

            if (header.ResetDictionary)
              _lzma.ResetDictionaryForCopyChunk();

            _copyRemaining = (uint)header.UnpackSize;
            _state = DecoderState.CopyingPayload;
            continue;
          }

          if (header.Kind == Lzma2ChunkKind.Lzma)
          {
            // В LZMA2 properties могут быть не в каждом LZMA-чанке.
            // Если properties отсутствуют — используем последние известные из потока.
            //
            // - control 0xA0..0xBF: resetState=1, properties отсутствуют (сбрасываем модели/состояние).
            // - control 0x80..0x9F: resetState=0, properties отсутствуют (сохраняем модели/состояние).
            Lzma1.LzmaProperties props;

            if (header.HasProperties)
            {
              if (!header.Properties.HasValue || !Lzma1.LzmaProperties.TryParse(header.Properties.Value, out props))
                return SetError(Lzma2DecodeResult.InvalidData);

              _lastLzmaProps = props;
              _hasLastLzmaProps = true;
            }
            else
            {
              if (!_hasLastLzmaProps) // LZMA-чанк без properties до первого чанка с properties — это битый поток.
                return SetError(Lzma2DecodeResult.InvalidData);

              // LZMA-чанк без properties: используем последние известные properties из потока.
              //
              // Важно: в LZMA2 range coder всё равно переинициализируется на границе каждого LZMA-чанка.
              // Разница между control 0x80..0x9F и 0xA0..0xBF только в том, сбрасываем ли мы LZMA-состояние/модели.
              props = _lastLzmaProps;
            }

            // LZMA2 can keep the LZMA dictionary between chunks.
            // Create a new decoder only when the LZMA2 header explicitly resets the dictionary
            // (or when this is the first LZMA chunk we see).
            if (_lzma is null || header.ResetDictionary)
              try
              {
                if (_lzma is null)
                {
                  _lzma = new Lzma1.LzmaDecoder(props, _dictionarySize);
                }
                else
                {
                  // Словарь уже выделен на предыдущем чанке — переиспользуем его, чтобы не
                  // выделять новый byte[_dictionarySize] на каждый folder. SetProperties
                  // настраивает pos-state/literal-таблицы под новые props (если они сменились),
                  // а Reset(clearDictionary: true) полностью сбрасывает состояние декодера —
                  // это эквивалентно свежему объекту с теми же props и размером словаря и
                  // сохраняет обнуление буфера словаря (выходные байты не меняются).
                  _lzma.SetProperties(props);
                  _lzma.Reset(clearDictionary: true);
                }
              }
              catch (ArgumentOutOfRangeException)
              {
                return SetError(Lzma2DecodeResult.InvalidData);
              }
            else if (header.HasProperties) // Properties can be reset without resetting the dictionary.
              _lzma.SetProperties(props);

            // Each LZMA2 LZMA chunk starts a new range-coded stream, and may also reset LZMA state.
            _lzma.BeginNewChunk(resetState: header.ResetState, resetDictionary: header.ResetDictionary);

            _lzmaPackRemaining = (uint)header.PackSize;
            _lzmaUnpackRemaining = (uint)header.UnpackSize;

            _state = DecoderState.DecodingLzmaPayload;
            continue;
          }

          return SetError(Lzma2DecodeResult.NotSupported);
        case DecoderState.CopyingPayload:
          if (_copyRemaining == 0)
          {
            _state = DecoderState.ReadingHeader;
            continue;
          }

          if (output.IsEmpty)
            return ReturnWithProgress(Lzma2DecodeResult.NeedMoreOutput);

          if (input.IsEmpty)
            return ReturnWithProgress(Lzma2DecodeResult.NeedMoreInput);

          int copyNow = (int)Math.Min(_copyRemaining, (uint)Math.Min(input.Length, output.Length));

          // Пишем в выход И в словарь LZMA (через декодер-владельца словаря).
          int copyOutPos = 0;
          _lzma!.AppendUncompressed(input[..copyNow], output, ref copyOutPos);

          input = input[copyNow..];
          output = output[copyNow..];

          bytesConsumed += copyNow;
          bytesWritten += copyNow;

          _totalRead += copyNow;
          _totalWritten += copyNow;

          _copyRemaining -= (uint)copyNow;
          continue;
        case DecoderState.DecodingLzmaPayload: // If we're done producing output for this chunk, skip remaining compressed bytes.
          if (_lzmaUnpackRemaining == 0)
          {
            if (_lzmaPackRemaining > 0)
            {
              if (input.IsEmpty)
                return ReturnWithProgress(Lzma2DecodeResult.NeedMoreInput);

              int skip = (int)Math.Min(_lzmaPackRemaining, (uint)input.Length);
              input = input[skip..];

              bytesConsumed += skip;
              _totalRead += skip;

              _lzmaPackRemaining -= (uint)skip;
              continue;
            }

            _state = DecoderState.ReadingHeader;
            continue;
          }

          if (output.IsEmpty)
            return ReturnWithProgress(Lzma2DecodeResult.NeedMoreOutput);
          int inLimit = (int)Math.Min(_lzmaPackRemaining, (uint)input.Length);
          int outLimit = (int)Math.Min(_lzmaUnpackRemaining, (uint)output.Length);

          var lzRes = _lzma!.Decode(
              input[..inLimit],
              out int lzConsumed,
              output[..outLimit],
              out int lzWritten,
              out _);

          if (lzConsumed == 0 && lzWritten == 0)
          {
            // This can happen when the LZMA decoder needs more input, but we couldn't (or didn't) provide any
            // bytes to it (e.g. we're at the end of the current input chunk). In that case just propagate
            // NeedMoreInput. If the chunk has no packed bytes left, then the stream is truncated/invalid.
            if (lzRes == Lzma1.LzmaDecodeResult.NeedsMoreInput)
            {
              if (_lzmaPackRemaining == 0)
                return SetError(Lzma2DecodeResult.InvalidData);

              return ReturnWithProgress(Lzma2DecodeResult.NeedMoreInput);
            }

            return SetError(Lzma2DecodeResult.InvalidData);
          }

          input = input[lzConsumed..];
          output = output[lzWritten..];

          bytesConsumed += lzConsumed;
          bytesWritten += lzWritten;

          _totalRead += lzConsumed;
          _totalWritten += lzWritten;

          if ((uint)lzConsumed > _lzmaPackRemaining || (uint)lzWritten > _lzmaUnpackRemaining)
            return SetError(Lzma2DecodeResult.InvalidData);

          _lzmaPackRemaining -= (uint)lzConsumed;
          _lzmaUnpackRemaining -= (uint)lzWritten;

          if (lzRes == Lzma1.LzmaDecodeResult.InvalidData)
            return SetError(Lzma2DecodeResult.InvalidData);

          if (lzRes == Lzma1.LzmaDecodeResult.NotImplemented)
            return SetError(Lzma2DecodeResult.NotSupported);

          if (lzRes == Lzma1.LzmaDecodeResult.NeedsMoreInput && _lzmaPackRemaining == 0 && _lzmaUnpackRemaining > 0)
            return SetError(Lzma2DecodeResult.InvalidData);

          continue;
        case DecoderState.Finished:
          _isTerminal = true;
          _terminalResult = Lzma2DecodeResult.Finished;
          return ReturnWithProgress(Lzma2DecodeResult.Finished);
        default:
          _isTerminal = true;
          return _terminalResult;
      }
  }

  private Lzma2DecodeResult SetError(Lzma2DecodeResult result)
  {
    _isTerminal = true;
    _terminalResult = result;
    _state = DecoderState.Error;
    return ReturnWithProgress(result);
  }

  private Lzma2DecodeResult ReturnWithProgress(Lzma2DecodeResult result)
  {
    var prog = new LzmaProgress(_totalRead, _totalWritten);
    if (prog != _lastProgress)
    {
      _lastProgress = prog;
      _progress?.Report(prog);
    }

    return result;
  }

  private static int GetExpectedHeaderSize(byte control)
  {
    if (control == 0x00)
      return 1;

    if (control is 0x01 or 0x02)
      return 3;

    if ((control & 0x80) == 0)
      return 1; // invalid control -> TryRead will return InvalidData

    // Для LZMA-чанков (control с установленным битом 7) наличие properties байта
    // определяется битом 6 (mode 2/3 => props присутствует).
    bool hasProps = (control & 0x40) != 0;
    return hasProps ? 6 : 5;
  }

  private enum DecoderState
  {
    ReadingHeader,
    CopyingPayload,
    DecodingLzmaPayload,
    Finished,
    Error,
  }
}
