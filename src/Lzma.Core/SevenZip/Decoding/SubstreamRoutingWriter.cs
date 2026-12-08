using System.IO;

using Lzma.Core.Checksums;

namespace Lzma.Core.SevenZip;

/// <summary>
/// C8: выход folder'а превысил суммарный заявленный размер сегментов, и вызывающий включил
/// ранний останов. Исключение прерывает декодер изнутри write-колбэка, иначе он дорабатывал бы
/// весь packed-поток после отказа (затраты CPU). Перехватывается в SevenZipArchiveDecoder и
/// переводится в InvalidData. Тип internal, из публичного API не уходит.
/// </summary>
internal sealed class SubstreamRoutingOverflowException : Exception;

/// <summary>
/// Потоковый маршрутизатор: распределяет непрерывный поток декодированных байт одного folder-а
/// по его substream-файлам в заданном порядке, считая CRC32 каждого на лету, и пишет в целевые
/// потоки (обычно <see cref="FileStream"/>). Позволяет потоковому извлечению не буферизировать
/// весь folder/файл в памяти. Только запись.
/// </summary>
/// <remarks>
/// После завершения записи вызывающий проверяет <see cref="IsComplete"/> (все сегменты заполнены
/// ровно), <see cref="CrcMismatch"/> (несовпадение CRC какого-либо сегмента) и
/// <see cref="SizeOverflow"/> (пришло больше байт, чем суммарный размер сегментов).
/// </remarks>
internal sealed class SubstreamRoutingWriter : Stream
{
  /// <summary>
  /// Один целевой сегмент: поток-приёмник, ожидаемый размер и (опц.) ожидаемый CRC32.
  ///
  /// R1: ровно одно представление на сегмент и одно правило владения. Два конструктора без логики
  /// приоритета:
  /// - <see cref="Segment(Stream, long, bool, uint)"/> — фиксированный целевой поток, писатель его
  ///   НЕ владеет и никогда не закрывает;
  /// - <see cref="Segment(Func{Stream}, long, bool, uint)"/> — фабрика потока, писатель владеет:
  ///   открывает поток ровно один раз, когда сегмент становится текущим, и закрывает его при
  ///   завершении сегмента.
  ///
  /// Правило владения: «писатель закрывает только потоки, полученные из фабрики; фиксированный
  /// целевой поток не закрывается никогда». Это не даёт закрыть общий <see cref="Stream.Null"/>
  /// (единый синглет) и сохраняет безопасными все существующие потребители фиксированного пути.
  /// </summary>
  internal readonly struct Segment
  {
    /// <summary>Фиксированный целевой поток (не владеет писатель) или <see langword="null"/>, если
    /// сегмент владеет через <see cref="Open"/>.</summary>
    public Stream? Target { get; }

    /// <summary>Фабрика открытого потока (писатель владеет) или <see langword="null"/>, если
    /// сегмент фиксированный (<see cref="Target"/>).</summary>
    public Func<Stream>? Open { get; }

    /// <summary>Ожидаемый размер сегмента в байтах.</summary>
    public long Length { get; }

    /// <summary>Нужно ли проверять CRC32 этого сегмента.</summary>
    public bool HasCrc { get; }

    /// <summary>Ожидаемое значение CRC32 для данных сегмента.</summary>
    public uint ExpectedCrc { get; }

    /// <summary>
    /// Фиксированный целевой сегмент: писатель поток не владеет и не закрывает.
    /// </summary>
    public Segment(Stream target, long length, bool hasCrc, uint expectedCrc)
    {
      // MINOR-4 (C9 review): симметрия с конструктором фабрики — отказ на construction, а не
      // NullReferenceException посреди декодирования.
      ArgumentNullException.ThrowIfNull(target);

      Target = target;
      Open = null;
      Length = length;
      HasCrc = hasCrc;
      ExpectedCrc = expectedCrc;
    }

    /// <summary>
    /// Сегмент с фабрикой целевого потока: писатель владеет открытым потоком, открывает его ровно
    /// один раз и закрывает при завершении сегмента.
    /// </summary>
    /// <remarks>
    /// R3: фабрика должна захватывать только локальные переменные текущей итерации вызывающего
    /// (снимки: размер, путь, CRC). Запрещено ссылаться внутри лямбды на переменную цикла <c>i</c>,
    /// <c>plan[i]</c> или <c>fullPaths[i]</c> — в C# переменная цикла одна на всех и захватывается
    /// по ссылке, поэтому все фабрики открыли бы путь последней итерации (обрезание файлов).
    /// </remarks>
    public Segment(Func<Stream> open, long length, bool hasCrc, uint expectedCrc)
    {
      ArgumentNullException.ThrowIfNull(open);

      Target = null;
      Open = open;
      Length = length;
      HasCrc = hasCrc;
      ExpectedCrc = expectedCrc;
    }
  }

  private readonly Segment[] _segments;
  private int _index;
  private long _remaining;
  private uint _crcState;
  private readonly bool _abortOnOverflow;

  // R2: кэш одного текущего открытого потока. Закрывается только если получен из фабрики
  // (_currentOwned), см. правило владения в Segment.
  private Stream? _current;
  private bool _currentOwned;
  private bool _disposed;

  /// <summary>Обнаружено несовпадение CRC хотя бы одного заполненного сегмента.</summary>
  public bool CrcMismatch { get; private set; }

  /// <summary>Пришло больше байт, чем суммарный размер всех сегментов.</summary>
  public bool SizeOverflow { get; private set; }

  /// <summary>
  /// R5: первая ошибка закрытия владеемого целевого потока (в том числе из <see cref="Dispose"/>),
  /// или <see langword="null"/>, если закрытие прошло без ошибок.
  /// </summary>
  public Exception? CloseError { get; private set; }

  public SubstreamRoutingWriter(Segment[] segments, bool abortOnOverflow = false)
  {
    ArgumentNullException.ThrowIfNull(segments);

    _segments = segments;
    _abortOnOverflow = abortOnOverflow;
    _index = 0;
    _crcState = Crc32.InitialState;
    _remaining = segments.Length > 0 ? segments[0].Length : 0;

    // Ведущие сегменты нулевой длины закрываем сразу (валидируя их CRC как CRC пустого).
    // R2: конструктор тоже идёт через единую точку открытия — сегмент 0 и каждый следующий
    // (в том числе нулевой длины) проходят один и тот же путь.
    AdvanceCompletedSegments();
  }

  /// <summary>Все ли сегменты полностью заполнены (после записи всего выхода folder-а).</summary>
  public bool IsComplete => _index >= _segments.Length;

  public override bool CanWrite => true;
  public override bool CanRead => false;
  public override bool CanSeek => false;
  public override long Length => throw new NotSupportedException();

  public override long Position
  {
    get => throw new NotSupportedException();
    set => throw new NotSupportedException();
  }

  public override void Write(ReadOnlySpan<byte> buffer)
  {
    // После Dispose писать нельзя: без этой проверки _current был бы null и вызов дал бы
    // NullReferenceException вместо отличимого ObjectDisposedException.
    ObjectDisposedException.ThrowIf(_disposed, this);

    while (!buffer.IsEmpty)
    {
      if (_index >= _segments.Length)
      {
        SizeOverflow = true; // лишние байты — писать больше некуда

        // C8: в строгом режиме прерываем декодер, а не возвращаемся молча. Флаг остаётся
        // выставленным, поэтому вызывающий, который проверяет SizeOverflow после декодирования,
        // видит ту же картину. Режим по умолчанию прежний — существующие потребители и тесты
        // не меняются.
        if (_abortOnOverflow)
          throw new SubstreamRoutingOverflowException();

        return;
      }

      int take = (int)Math.Min(buffer.Length, _remaining);
      ReadOnlySpan<byte> chunk = buffer[..take];

      // _current уже открыт через EnsureCurrentOpen (конструктор / AdvanceCompletedSegments).
      _current!.Write(chunk);
      _crcState = Crc32.Update(_crcState, chunk);
      _remaining -= take;
      buffer = buffer[take..];

      AdvanceCompletedSegments();
    }
  }

  public override void Write(byte[] buffer, int offset, int count)
      => Write(buffer.AsSpan(offset, count));

  public override void WriteByte(byte value)
  {
    Span<byte> one = [value];
    Write(one);
  }

  // Пока текущий сегмент заполнен (_remaining == 0), валидирует его CRC и переходит к следующему.
  // Итеративно (без рекурсии) обрабатывает и сегменты нулевой длины.
  //
  // R2: одна точка закрытия (CloseCurrent) и одна точка открытия (EnsureCurrentOpen). Закрытие —
  // сразу после валидации CRC и перед _index++; открытие — в конце метода, поэтому каждый
  // ставший текущим сегмент (в том числе нулевой длины) открывается ровно один раз. Инварианты:
  // - в любой момент открыт не более одного целевого потока;
  // - фабрика вызывается ровно один раз на сегмент, только когда он становится текущим;
  // - сегмент нулевой длины открывается и сразу закрывается (файл создаётся ровно один раз), его
  //   CRC всё равно валидируется как CRC пустого (Crc32.Finalize(InitialState) == 0 ==
  //   Crc32.Compute([]));
  // - фиксированный сегмент (в том числе Stream.Null) не вызывает фабрику и не создаёт файл.
  private void AdvanceCompletedSegments()
  {
    // Сперва открываем текущий сегмент (если ещё не открыт) — это место, где фабрика вызывается
    // ровно один раз. Без этого ведущий/средний нулевой сегмент был бы пропущен в цикле ниже и
    // его фабрика не сработала бы вообще.
    EnsureCurrentOpen();

    // Проходим все завершённые (в том числе нулевой длины) сегменты: валидация CRC, закрытие,
    // сдвиг индекса, повторное открытие только что ставшего текущим (чтобы и у нулевого сегмента
    // в середине/конце фабрика сработала до закрытия).
    while (_index < _segments.Length && _remaining == 0)
    {
      Segment seg = _segments[_index];

      if (seg.HasCrc && Crc32.Finalize(_crcState) != seg.ExpectedCrc)
        CrcMismatch = true;

      // R2: закрываем владеемый целевой поток завершённого сегмента до сдвига индекса. Ошибка
      // закрытия не гасится — распространяется, как и ошибка записи (R5).
      CloseCurrent();

      _index++;
      _crcState = Crc32.InitialState;
      _remaining = _index < _segments.Length ? _segments[_index].Length : 0;

      // Повторно открываем только что ставший текущим сегмент (фабрика — ровно один раз) перед
      // следующей проверкой завершённости.
      EnsureCurrentOpen();
    }
  }

  // R2: открывает текущий сегмент, если он ещё не открыт. Фабрика — владение (закрывается),
  // фиксированный поток — нет. Не вызывает фабрику повторно для уже открытого сегмента.
  private void EnsureCurrentOpen()
  {
    if (_current != null || _index >= _segments.Length)
      return;

    Segment seg = _segments[_index];
    if (seg.Open is not null)
    {
      _current = seg.Open();
      _currentOwned = true;
    }
    else
    {
      _current = seg.Target;
      _currentOwned = false;
    }
  }

  // R2/R1: закрывает только владеемый текущий поток (получен из фабрики). Фиксированный поток
  // (в том числе Stream.Null) не закрывается никогда. Вызов из AdvanceCompletedSegments: ошибка
  // закрытия распространяется (R5).
  private void CloseCurrent()
  {
    if (_current == null)
      return;

    Stream target = _current;
    bool owned = _currentOwned;

    // Ссылки сбрасываются ДО закрытия: если Dispose бросит, писатель не останется с ссылкой на
    // уже закрываемый поток и последующий Dispose не попытается закрыть его повторно.
    _current = null;
    _currentOwned = false;

    if (owned)
      target.Dispose();
  }

  public override void Flush()
  {
  }

  public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

  public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

  public override void SetLength(long value) => throw new NotSupportedException();

  // R5: идемпотентно и никогда не бросает. Закрывает владеемый текущий целевой поток (если есть)
  // и фиксирует первую ошибку закрытия в CloseError. Ошибки закрытия внутри Write/Advance (R5)
  // обрабатываются отдельно — там закрытие распространяется.
  //
  // ВАЖНО (исправление тимлида при приёмке C9a): это override стандартного паттерна Stream, а НЕ
  // новый public void Dispose(). Объявление public void Dispose() скрывало бы Stream.Dispose()
  // (CS0108), и вызов через Stream-ссылку — а писатель потребляется именно как Stream в
  // DecodeFolderToStream — закрыл бы базовый метод, оставив владеемый файл открытым. На Windows
  // это сделало бы откат невозможным (открытый .tmp не удаляется). Доказано регрессией
  // C9A_DisposeThroughStreamReference_ClosesOwnedTarget.
  protected override void Dispose(bool disposing)
  {
    if (_disposed)
    {
      base.Dispose(disposing);
      return;
    }

    _disposed = true;

    if (disposing && _currentOwned)
    {
      try
      {
        _current!.Dispose();
      }
      catch (Exception ex)
      {
        CloseError ??= ex;
      }
    }

    _current = null;
    _currentOwned = false;

    base.Dispose(disposing);
  }
}
