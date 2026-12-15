namespace Lzma.Core.SevenZip;

internal static class SevenZipEncodedHeaderDecoder
{
  // M11 (дизайн-ревью m6): удобная перегрузка без параметра настроек удалена. Она молча использовала
  // SevenZipDecodeOptions.Default, поэтому любой будущий вызывающий, выбравший её, получил бы маршрут
  // без opt-in — ровно тот дефект, который m6 закрыл на SevenZipArchiveInspector. Настройки теперь
  // обязательны.

  /// <summary>
  /// In-memory маршрут: <paramref name="packedStreams"/> — вся packed-область архива, регион заголовка
  /// вырезается по <c>PackPos</c> внутри <c>SevenZipFolderDecoder.DecodeFolderToArray</c>.
  /// Порядок проверок и результаты сохранены после выделения helper'ов (RH1).
  /// </summary>
  public static SevenZipArchiveReadResult TryDecode(
    ReadOnlySpan<byte> nextHeaderBytes,
    ReadOnlySpan<byte> packedStreams,
    SevenZipDecodeOptions options,
    out byte[] decodedHeaderBytes,
    out SevenZipHeader decodedHeader)
  {
    ArgumentNullException.ThrowIfNull(options);

    decodedHeaderBytes = [];
    decodedHeader = default;

    SevenZipArchiveReadResult layout = TryParseLayout(
        nextHeaderBytes, out SevenZipStreamsInfo streamsInfo, out ulong packPos, out ulong packSize);
    if (layout != SevenZipArchiveReadResult.Ok)
      return layout;

    if (packPos > (ulong)packedStreams.Length)
      return SevenZipArchiveReadResult.InvalidData;

    if (packSize > (ulong)packedStreams.Length - packPos)
      return SevenZipArchiveReadResult.InvalidData;

    if (packPos > int.MaxValue || packSize > int.MaxValue || packPos + packSize > int.MaxValue)
      return SevenZipArchiveReadResult.NotSupported;

    SevenZipArchiveReadResult shape = ValidateFolderShape(streamsInfo);
    if (shape != SevenZipArchiveReadResult.Ok)
      return shape;

    return FinishDecode(streamsInfo, packedStreams, options, out decodedHeaderBytes, out decodedHeader);
  }

  /// <summary>
  /// RH1: разбор раскладки EncodedHeader ДО чтения packed-данных. Не делает containment, int-guard,
  /// проверку формы folder'а и декодирование — это обязанности вызывающего маршрута, потому что
  /// in-memory и потоковый маршрут проверяют регион против разных длин и по-разному ограничивают
  /// смещение. Выделено, чтобы политика разбора не дублировалась в потоковом маршруте.
  /// </summary>
  internal static SevenZipArchiveReadResult TryParseLayout(
      ReadOnlySpan<byte> nextHeaderBytes,
      out SevenZipStreamsInfo streamsInfo,
      out ulong packPos,
      out ulong packSize)
  {
    streamsInfo = null!;
    packPos = 0;
    packSize = 0;

    if (nextHeaderBytes.IsEmpty)
      return SevenZipArchiveReadResult.InvalidData;

    if (nextHeaderBytes[0] != SevenZipNid.EncodedHeader)
      return SevenZipArchiveReadResult.InvalidData;

    const int offset = 1;

    var streamsInfoRead = SevenZipStreamsInfoReader.TryRead(
        nextHeaderBytes[offset..],
        out SevenZipStreamsInfo parsed,
        out _);

    switch (streamsInfoRead)
    {
      case SevenZipStreamsInfoReadResult.Ok:
        break;
      case SevenZipStreamsInfoReadResult.NeedMoreInput:
        return SevenZipArchiveReadResult.NeedMoreInput;
      case SevenZipStreamsInfoReadResult.NotSupported:
        return SevenZipArchiveReadResult.NotSupported;
      default:
        return SevenZipArchiveReadResult.InvalidData;
    }

    if (parsed.PackInfo is null || parsed.UnpackInfo is null)
      return SevenZipArchiveReadResult.InvalidData;

    SevenZipPackInfo packInfo = parsed.PackInfo.Value;

    if (packInfo.PackSizes.Length == 0)
      return SevenZipArchiveReadResult.InvalidData;

    if (packInfo.PackSizes.Length != 1)
      return SevenZipArchiveReadResult.NotSupported;

    streamsInfo = parsed;
    packPos = packInfo.PackPos;
    packSize = packInfo.PackSizes[0];
    return SevenZipArchiveReadResult.Ok;
  }

  /// <summary>
  /// RH1: дешёвая O(1) проверка формы заголовка только по next-header, до аллокации packed-региона.
  /// </summary>
  internal static SevenZipArchiveReadResult ValidateFolderShape(SevenZipStreamsInfo streamsInfo)
  {
    SevenZipUnpackInfo unpackInfo = streamsInfo.UnpackInfo!;

    if (unpackInfo.Folders.Length != 1 || unpackInfo.FolderUnpackSizes.Length != 1)
      return SevenZipArchiveReadResult.NotSupported;

    ulong[]? folderUnpackSizes = unpackInfo.FolderUnpackSizes[0];
    if (folderUnpackSizes is null || folderUnpackSizes.Length == 0)
      return SevenZipArchiveReadResult.InvalidData;

    return SevenZipArchiveReadResult.Ok;
  }

  /// <summary>
  /// RH1: потоковый маршрут — регион заголовка уже вырезан вызывающим и начинается с нуля, поэтому
  /// строится синтетический <see cref="SevenZipStreamsInfo"/> с <c>PackPos = 0</c> (прецедент
  /// <c>DecodeNonLzma2FolderFromStream</c>). Вызывающий обязан выполнить <see cref="ValidateFolderShape"/>
  /// и свои проверки региона до вызова: повторная проверка здесь не делается, чтобы не было двойного
  /// ограничения смещения.
  /// </summary>
  internal static SevenZipArchiveReadResult TryDecodePackedRegion(
      SevenZipStreamsInfo streamsInfo,
      ReadOnlySpan<byte> packedRegion,
      SevenZipDecodeOptions options,
      out byte[] decodedHeaderBytes,
      out SevenZipHeader decodedHeader)
  {
    ArgumentNullException.ThrowIfNull(options);

    SevenZipPackInfo packInfo = streamsInfo.PackInfo!.Value;
    var synthPack = new SevenZipPackInfo(0, packInfo.PackSizes, packInfo.CrcDefined, packInfo.Crc);
    var synthStreams = new SevenZipStreamsInfo(synthPack, streamsInfo.UnpackInfo, streamsInfo.SubStreamsInfo);

    return FinishDecode(synthStreams, packedRegion, options, out decodedHeaderBytes, out decodedHeader);
  }

  /// <summary>
  /// RH1: общая хвостовая часть — декодирование folder'а и разбор распакованного заголовка.
  /// Пределы RES-002/RES-003 и opt-in C10 применяются внутри DecodeFolderToArray.
  /// </summary>
  private static SevenZipArchiveReadResult FinishDecode(
      SevenZipStreamsInfo streamsInfo,
      ReadOnlySpan<byte> packedStreams,
      SevenZipDecodeOptions options,
      out byte[] decodedHeaderBytes,
      out SevenZipHeader decodedHeader)
  {
    decodedHeader = default;

    SevenZipFolderDecodeResult folderDecodeResult = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packedStreams,
        folderIndex: 0,
        options: options,
        output: out decodedHeaderBytes);

    if (folderDecodeResult != SevenZipFolderDecodeResult.Ok)
    {
      decodedHeaderBytes = [];
      return folderDecodeResult == SevenZipFolderDecodeResult.NotSupported
          ? SevenZipArchiveReadResult.NotSupported
          : SevenZipArchiveReadResult.InvalidData;
    }

    switch (SevenZipHeaderReader.TryRead(decodedHeaderBytes, out decodedHeader, out int headerBytesConsumed))
    {
      case SevenZipHeaderReadResult.Ok:
        break;
      case SevenZipHeaderReadResult.NeedMoreInput:
        return SevenZipArchiveReadResult.InvalidData;
      case SevenZipHeaderReadResult.NotSupported:
        return SevenZipArchiveReadResult.NotSupported;
      default:
        return SevenZipArchiveReadResult.InvalidData;
    }

    if (headerBytesConsumed != decodedHeaderBytes.Length)
      return SevenZipArchiveReadResult.InvalidData;

    return SevenZipArchiveReadResult.Ok;
  }
}
