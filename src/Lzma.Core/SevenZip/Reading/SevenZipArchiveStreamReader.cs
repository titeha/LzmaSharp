using System.IO;

using Lzma.Core.Checksums;

namespace Lzma.Core.SevenZip;

/// <summary>
/// Читает СТРУКТУРУ 7z-архива (сигнатуру + next-header) из seekable <see cref="Stream"/>, НЕ загружая
/// packed-данные ФАЙЛОВ в память: метаданные — next-header, а для EncodedHeader также packed-регион
/// самого заголовка и распакованный заголовок — материализуются в памяти в пределах действующей
/// политики; packed-данные файлов декодируются отдельно, потоково (по offset/размеру из
/// <see cref="SevenZipHeader"/>). Это позволяет открывать архивы больше 2 ГиБ, пока метаданные
/// укладываются в действующий предел памяти.
/// </summary>
public static class SevenZipArchiveStreamReader
{
  /// <summary>
  /// То же с <see cref="SevenZipDecodeOptions.Default"/>; см. четырёхпараметрную перегрузку.
  /// Поддерживаются обычный Header и EncodedHeader (mhe). Packed-данные файлов начинаются со смещения
  /// <paramref name="packedBaseOffset"/> (сразу после сигнатуры).
  /// </summary>
  public static SevenZipArchiveDecodeResult ReadHeader(
      Stream archive,
      out SevenZipHeader header,
      out long packedBaseOffset)
      => ReadHeader(archive, SevenZipDecodeOptions.Default, out header, out packedBaseOffset);

  /// <summary>
  /// Читает сигнатуру и next-header из <paramref name="archive"/> с настройками
  /// <paramref name="options"/>. Packed-данные файлов начинаются со смещения
  /// <paramref name="packedBaseOffset"/> (сразу после сигнатуры). Поддерживаются обычный Header
  /// и EncodedHeader (mhe). Для EncodedHeader packed-регион заголовка читается из потока в память
  /// (размер берётся из недоверенного PackInfo, но ограничивается до аллокации: регион должен
  /// лежать внутри packed-области до next-header, размер представим в int и не превышает
  /// действующую политику in-memory распаковки folder'а, по умолчанию — до 1 ГиБ; предел
  /// поднимается <see cref="SevenZipDecodeOptions.MaxInMemoryFolderUnpackBytes"/>), после чего
  /// заголовок декодируется с учётом <paramref name="options"/> (включая пароль для
  /// зашифрованного EncodedHeader). Отказ по пределу — <see cref="SevenZipArchiveDecodeResult.NotSupported"/>
  /// до выделения памяти.
  /// </summary>
  /// <exception cref="ArgumentNullException"><paramref name="archive"/> или
  /// <paramref name="options"/> равны null.</exception>
  public static SevenZipArchiveDecodeResult ReadHeader(
      Stream archive,
      SevenZipDecodeOptions options,
      out SevenZipHeader header,
      out long packedBaseOffset)
  {
    ArgumentNullException.ThrowIfNull(archive);
    ArgumentNullException.ThrowIfNull(options);

    header = default;
    packedBaseOffset = SevenZipSignatureHeader.Size;

    if (!archive.CanSeek || !archive.CanRead)
      return SevenZipArchiveDecodeResult.NotSupported;

    // 1) Сигнатура (32 байта в начале).
    Span<byte> signatureBytes = stackalloc byte[SevenZipSignatureHeader.Size];
    archive.Position = 0;
    if (!TryReadFully(archive, signatureBytes))
      return SevenZipArchiveDecodeResult.NeedMoreData;

    if (SevenZipSignatureHeader.TryRead(signatureBytes, out SevenZipSignatureHeader signature)
        != SevenZipSignatureHeader.ReadResult.Ok)
      return SevenZipArchiveDecodeResult.InvalidData;

    // Метаданные (next-header) держим в памяти — они малы; гигантские не поддерживаем.
    if (signature.NextHeaderSize > int.MaxValue)
      return SevenZipArchiveDecodeResult.NotSupported;

    // 2) Next-header (по offset в конце файла).
    long nextHeaderPos = SevenZipSignatureHeader.Size + (long)signature.NextHeaderOffset;
    int nextHeaderSize = (int)signature.NextHeaderSize;

    // Сдерживание вычитанием, без переполнения long: сначала валидность позиции, затем размера.
    if (nextHeaderPos < SevenZipSignatureHeader.Size || nextHeaderPos > archive.Length)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (nextHeaderSize > archive.Length - nextHeaderPos)
      return SevenZipArchiveDecodeResult.InvalidData;

    byte[] nextHeader = new byte[nextHeaderSize];
    archive.Position = nextHeaderPos;
    if (!TryReadFully(archive, nextHeader))
      return SevenZipArchiveDecodeResult.NeedMoreData;

    if (Crc32.Compute(nextHeader) != signature.NextHeaderCrc)
      return SevenZipArchiveDecodeResult.InvalidData;

    // 3) Тип next-header.
    switch (SevenZipNextHeaderKindDetector.TryDetect(nextHeader, out SevenZipNextHeaderKind kind))
    {
      case SevenZipNextHeaderKindDetectResult.Ok:
        break;
      case SevenZipNextHeaderKindDetectResult.NeedMoreInput:
        return SevenZipArchiveDecodeResult.NeedMoreData;
      default:
        return SevenZipArchiveDecodeResult.InvalidData;
    }

    if (kind != SevenZipNextHeaderKind.Header)
      return ReadEncodedHeader(archive, nextHeader, nextHeaderPos, options, out header);

    // 4) Парсим обычный Header (StreamsInfo/FilesInfo).
    return SevenZipHeaderReader.TryRead(nextHeader, out header, out _) switch
    {
      SevenZipHeaderReadResult.Ok => SevenZipArchiveDecodeResult.Ok,
      SevenZipHeaderReadResult.NotSupported => SevenZipArchiveDecodeResult.NotSupported,
      SevenZipHeaderReadResult.NeedMoreInput => SevenZipArchiveDecodeResult.NeedMoreData,
      _ => SevenZipArchiveDecodeResult.InvalidData,
    };
  }

  // RH1: чтение EncodedHeader потоковым маршрутом. Порядок проверок предписан дизайн-ревью
  // (.agent/reports/READHEADER_DESIGN_REVIEW_deepseek-flash.md §2.2) и обязателен: все отказы по
  // недоверенным размерам наступают ДО аллокации и ДО чтения packed-региона из потока.
  private static SevenZipArchiveDecodeResult ReadEncodedHeader(
      Stream archive,
      byte[] nextHeader,
      long nextHeaderPos,
      SevenZipDecodeOptions options,
      out SevenZipHeader header)
  {
    header = default;

    // 1) Разбор раскладки без чтения packed-данных — общий helper с in-memory маршрутом,
    //    чтобы политика разбора не дублировалась.
    SevenZipArchiveReadResult layout = SevenZipEncodedHeaderDecoder.TryParseLayout(
        nextHeader, out SevenZipStreamsInfo streamsInfo, out ulong packPos, out ulong packSize);
    if (layout != SevenZipArchiveReadResult.Ok)
      return MapHeaderReadResult(layout);

    // 2) Containment против длины packed-области (точный эквивалент in-memory PackedStreams.Length),
    //    вычитанием — без переполнения. НЕ против archive.Length: иначе недоверенный заголовок смог бы
    //    указать регион в области next-header, и паритет результатов двух маршрутов нарушился бы.
    long packedLength = nextHeaderPos - SevenZipSignatureHeader.Size;
    ulong packedLen = (ulong)packedLength;
    if (packPos > packedLen)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (packSize > packedLen - packPos)
      return SevenZipArchiveDecodeResult.InvalidData;

    // 3) Представимость int нужна только для РАЗМЕРА аллокации. packPos НЕ ограничиваем int.MaxValue:
    //    регион читается по long-смещению, а в декодер передаётся уже вырезанный регион с PackPos = 0.
    //    Во всех измеренных фикстурах packed-регион заголовка лежит В КОНЦЕ packed-области, поэтому
    //    у легитимного архива > 2 ГиБ packPos почти наверняка > int.MaxValue — копирование in-memory
    //    guard'а оставило бы дефект для тех самых больших архивов, ради которых маршрут существует.
    if (packSize > int.MaxValue)
      return SevenZipArchiveDecodeResult.NotSupported;

    // 4) Предел памяти — действующая политика RES-002 (эффективный потолок по умолчанию 1 ГиБ),
    //    opt-in MaxInMemoryFolderUnpackBytes. Новой константы не вводим.
    if ((long)packSize > SevenZipMemoryPolicy.ResolveMaxUnpackBytes((long)packSize, options))
      return SevenZipArchiveDecodeResult.NotSupported;

    // 5) Форма заголовка — дешёвые O(1) проверки только по next-header, до аллокации.
    SevenZipArchiveReadResult shape = SevenZipEncodedHeaderDecoder.ValidateFolderShape(streamsInfo);
    if (shape != SevenZipArchiveReadResult.Ok)
      return MapHeaderReadResult(shape);

    // 6) Только теперь аллокация и чтение региона. Смещение безопасно: packPos <= packedLength,
    //    значит 32 + packPos <= nextHeaderPos.
    byte[] packedRegion = new byte[(int)packSize];
    archive.Position = SevenZipSignatureHeader.Size + (long)packPos;
    if (!TryReadFully(archive, packedRegion))
      return SevenZipArchiveDecodeResult.NeedMoreData;

    // 7) Декодирование с options; пределы RES-002/RES-003 и opt-in C10 применяются внутри.
    SevenZipArchiveReadResult decoded = SevenZipEncodedHeaderDecoder.TryDecodePackedRegion(
        streamsInfo, packedRegion, options, out _, out header);
    return MapHeaderReadResult(decoded);
  }

  private static SevenZipArchiveDecodeResult MapHeaderReadResult(SevenZipArchiveReadResult result) => result switch
  {
    SevenZipArchiveReadResult.Ok => SevenZipArchiveDecodeResult.Ok,
    SevenZipArchiveReadResult.NotSupported => SevenZipArchiveDecodeResult.NotSupported,
    SevenZipArchiveReadResult.NeedMoreInput => SevenZipArchiveDecodeResult.NeedMoreData,
    _ => SevenZipArchiveDecodeResult.InvalidData,
  };

  private static bool TryReadFully(Stream stream, Span<byte> buffer)
  {
    int offset = 0;
    while (offset < buffer.Length)
    {
      int got = stream.Read(buffer[offset..]);
      if (got <= 0)
        return false;
      offset += got;
    }

    return true;
  }

  private static bool TryReadFully(Stream stream, byte[] buffer) => TryReadFully(stream, buffer.AsSpan());
}
