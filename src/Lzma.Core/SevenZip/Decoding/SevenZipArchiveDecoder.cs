using Lzma.Core.Checksums;

using Lzma.Core.Lzma2;

namespace Lzma.Core.SevenZip;

/// <summary>
/// Декодирует 7z-архив в памяти и возвращает распакованные файлы или записи архива.
/// </summary>
/// <remarks>
/// Поддерживаемый decoder-path постепенно расширяется и сейчас включает:
/// <list type="bullet">
/// <item>
/// <description>обычные незашифрованные folder-ы с линейным конвейером coder-ов;</description>
/// </item>
/// <item>
/// <description>часть multi-stream сценариев, включая специальную ветку BCJ2;</description>
/// </item>
/// <item>
/// <description>AES-256-CBC для файловых потоков и зашифрованного заголовка;</description>
/// </item>
/// <item>
/// <description>
/// экспериментальные private GOST coder-ы LzmaSharp для decoder-path.
/// </description>
/// </item>
/// </list>
/// Реализация остаётся decoder-only: writer 7z-архивов здесь не реализован.
/// </remarks>
/// <remarks>
/// Класс разбит на partial-файлы: основной decode/extract — здесь, хелперы безопасной
/// записи на диск (валидация путей, device-имена, конфликты) — в
/// <c>SevenZipArchiveDecoder.SafeExtraction.cs</c>.
/// </remarks>
public static partial class SevenZipArchiveDecoder
{
  /// <summary>
  /// Декодирует 7z-архив, содержащий ровно один файл.
  /// </summary>
  public static SevenZipArchiveDecodeResult DecodeSingleFileToArray(
      ReadOnlySpan<byte> archiveBytes,
      out byte[] fileBytes,
      out string fileName)
  {
    return DecodeSingleFileToArray(
        archiveBytes: archiveBytes,
        options: SevenZipDecodeOptions.Default,
        fileBytes: out fileBytes,
        fileName: out fileName,
        bytesConsumed: out _);
  }

  /// <summary>
  /// Декодирует 7z-архив, содержащий ровно один файл.
  /// </summary>
  public static SevenZipArchiveDecodeResult DecodeSingleFileToArray(
      ReadOnlySpan<byte> archiveBytes,
      SevenZipDecodeOptions options,
      out byte[] fileBytes,
      out string fileName)
  {
    return DecodeSingleFileToArray(
        archiveBytes: archiveBytes,
        options: options,
        fileBytes: out fileBytes,
        fileName: out fileName,
        bytesConsumed: out _);
  }

  /// <summary>
  /// Декодирует 7z-архив, содержащий ровно один файл.
  /// </summary>
  /// <remarks>
  /// Этот перегруженный метод оставлен для совместимости с тестами/внешним кодом,
  /// которому важно знать, сколько байт входа было обработано.
  /// </remarks>
  public static SevenZipArchiveDecodeResult DecodeSingleFileToArray(
      ReadOnlySpan<byte> archiveBytes,
      out byte[] fileBytes,
      out string fileName,
      out int bytesConsumed)
  {
    return DecodeSingleFileToArray(
        archiveBytes: archiveBytes,
        options: SevenZipDecodeOptions.Default,
        fileBytes: out fileBytes,
        fileName: out fileName,
        bytesConsumed: out bytesConsumed);
  }

  /// <summary>
  /// Декодирует 7z-архив, содержащий ровно один файл.
  /// </summary>
  /// <remarks>
  /// Этот перегруженный метод оставлен для совместимости с тестами/внешним кодом,
  /// которому важно знать, сколько байт входа было обработано.
  /// </remarks>
  public static SevenZipArchiveDecodeResult DecodeSingleFileToArray(
      ReadOnlySpan<byte> archiveBytes,
      SevenZipDecodeOptions options,
      out byte[] fileBytes,
      out string fileName,
      out int bytesConsumed)
  {
    ArgumentNullException.ThrowIfNull(options);

    SevenZipArchiveDecodeResult r = DecodeToEntries(
        archive: archiveBytes,
        options: options,
        entries: out SevenZipDecodedEntry[] decodedEntries,
        bytesConsumed: out bytesConsumed);

    if (r != SevenZipArchiveDecodeResult.Ok)
    {
      fileBytes = [];
      fileName = string.Empty;
      return r;
    }

    if (decodedEntries.Length != 1 || decodedEntries[0].IsDirectory)
    {
      fileBytes = [];
      fileName = string.Empty;
      return SevenZipArchiveDecodeResult.NotSupported;
    }

    fileBytes = decodedEntries[0].Bytes;
    fileName = decodedEntries[0].Name;
    return SevenZipArchiveDecodeResult.Ok;
  }

  /// <summary>
  /// Декодирует 7z-архив и возвращает все файлы.
  /// </summary>
  public static SevenZipArchiveDecodeResult DecodeAllFilesToArray(ReadOnlySpan<byte> archiveBytes, out SevenZipDecodedFile[] files)
    => DecodeToArray(archiveBytes, out files);

  public static SevenZipArchiveDecodeResult DecodeToArray(
    ReadOnlySpan<byte> archive,
    out SevenZipDecodedFile[] files) => DecodeToArray(
        archive: archive,
        options: SevenZipDecodeOptions.Default,
        files: out files,
        bytesConsumed: out _);

  public static SevenZipArchiveDecodeResult DecodeToArray(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      out SevenZipDecodedFile[] files) => DecodeToArray(
        archive: archive,
        options: options,
        files: out files,
        bytesConsumed: out _);

  public static SevenZipArchiveDecodeResult DecodeToArray(
      ReadOnlySpan<byte> archive,
      out SevenZipDecodedFile[] files,
      out int bytesConsumed) => DecodeToArray(
        archive: archive,
        options: SevenZipDecodeOptions.Default,
        files: out files,
        bytesConsumed: out bytesConsumed);

  // Лёгкий синхронный адаптер IProgress из делегата. В отличие от System.Progress<T>
  // (постит отчёты асинхронно через SynchronizationContext) — вызывает делегат на месте,
  // что нужно для перевода folder-local отчётов в глобальные внутри цикла декодирования.
  private sealed class DelegateProgress<T>(Action<T> report) : IProgress<T>
  {
    public void Report(T value) => report(value);
  }

  public static SevenZipArchiveDecodeResult DecodeToArray(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      out SevenZipDecodedFile[] files,
      out int bytesConsumed,
      IProgress<SevenZipProgress>? progress = null,
      System.Threading.CancellationToken token = default)
  {
    ArgumentNullException.ThrowIfNull(options);

    files = [];
    bytesConsumed = 0;

    SevenZipArchiveReader reader = new();
    SevenZipArchiveReadResult read = reader.Read(input: archive, options: options, bytesConsumed: out bytesConsumed);

    if (read == SevenZipArchiveReadResult.NeedMoreInput)
      return SevenZipArchiveDecodeResult.NeedMoreData;
    if (read == SevenZipArchiveReadResult.InvalidData)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (read == SevenZipArchiveReadResult.NotSupported)
      return SevenZipArchiveDecodeResult.NotSupported;
    if (read != SevenZipArchiveReadResult.Ok)
      return SevenZipArchiveDecodeResult.InternalError;

    // В разных шагах эволюции проекта Header встречался и как SevenZipHeader,
    // и как SevenZipHeader? — приводим к nullable, чтобы код оставался устойчивым.
    SevenZipHeader? header = reader.Header;
    if (!header.HasValue)
      return SevenZipArchiveDecodeResult.InvalidData;

    SevenZipFilesInfo filesInfo = header.Value.FilesInfo;

    // Пустой архив: файлов нет, потоков может не быть.
    if (filesInfo.FileCount == 0)
    {
      files = [];
      return SevenZipArchiveDecodeResult.Ok;
    }

    if (filesInfo.FileCount > int.MaxValue)
      return SevenZipArchiveDecodeResult.NotSupported;

    int fileCount = (int)filesInfo.FileCount;

    string[] names;
    if (filesInfo.Names is null)
    {
      // В 7z kName может отсутствовать. Чтобы не падать на валидных архивах,
      // генерируем технические имена.
      names = new string[fileCount];
      for (int i = 0; i < fileCount; i++)
        names[i] = $"file_{i}";
    }
    else
    {
      if (filesInfo.Names.Length != fileCount)
        return SevenZipArchiveDecodeResult.InvalidData;

      names = filesInfo.Names;
    }

    // kEmptyStream уже распарсен в FilesInfoReader; здесь только валидируем длину.
    bool[]? emptyStreams = filesInfo.EmptyStreams;
    if (emptyStreams is not null && emptyStreams.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    // kAnti: элементы "удаления" из update-архивов пока не поддерживаются.
    bool[]? anti = filesInfo.Anti;
    if (anti is not null && anti.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (anti is not null)
    {
      for (int i = 0; i < fileCount; i++)
      {
        if (!anti[i])
          continue;

        // Anti допустим только для EmptyStream элементов.
        if (emptyStreams?[i] != true)
          return SevenZipArchiveDecodeResult.InvalidData;

        return SevenZipArchiveDecodeResult.NotSupported;
      }
    }

    // FilesInfo.kCRC: CRC32 по файлам (нужно для EmptyStream)
    bool[]? fileCrcDefined = filesInfo.CrcDefined;
    uint[]? fileCrc = filesInfo.Crc;

    if ((fileCrcDefined is null) != (fileCrc is null))
      return SevenZipArchiveDecodeResult.InvalidData;

    if (fileCrcDefined is not null && fileCrcDefined.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (fileCrc is not null && fileCrc.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    uint emptyStreamCrc = Crc32.Compute([]);

    // Считаем количество НЕ-пустых файлов.
    int nonEmptyFilesCount = fileCount;
    if (emptyStreams is not null)
    {
      int cnt = 0;
      for (int i = 0; i < fileCount; i++)
        if (!emptyStreams[i])
          cnt++;

      nonEmptyFilesCount = cnt;
    }

    if (nonEmptyFilesCount == 0)
    {
      var decodedEmpty = new SevenZipDecodedFile[fileCount];

      for (int i = 0; i < fileCount; i++)
      {
        if (fileCrcDefined?[i] == true && fileCrc![i] != emptyStreamCrc)
          return SevenZipArchiveDecodeResult.InvalidData;

        decodedEmpty[i] = new SevenZipDecodedFile(names[i], []);
      }

      files = decodedEmpty;
      return SevenZipArchiveDecodeResult.Ok;
    }

    SevenZipStreamsInfo streamsInfo = header.Value.StreamsInfo;
    if (streamsInfo is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    SevenZipUnpackInfo? unpackInfo = streamsInfo.UnpackInfo;
    if (streamsInfo.PackInfo is null || unpackInfo is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    // ---- Подготавливаем «карту» потоков распаковки: folder -> набор unpack-стримов и их размеры.

    int folderCount = unpackInfo.Folders.Length;
    if (folderCount <= 0)
      return SevenZipArchiveDecodeResult.InvalidData;

    SevenZipSubStreamsInfo? sub = streamsInfo.SubStreamsInfo;

    ulong[] numUnpackStreamsPerFolder;
    ulong[][] unpackSizesPerFolder;

    if (sub is not null)
    {
      numUnpackStreamsPerFolder = sub.NumUnpackStreamsPerFolder;
      unpackSizesPerFolder = sub.UnpackSizesPerFolder;

      if (numUnpackStreamsPerFolder.Length != folderCount)
        return SevenZipArchiveDecodeResult.InvalidData;
      if (unpackSizesPerFolder.Length != folderCount)
        return SevenZipArchiveDecodeResult.InvalidData;
    }
    else
    {
      // Если SubStreamsInfo отсутствует, считаем что на каждый folder приходится ровно 1 распакованный поток
      // с размером = общий размер распаковки folder'а.
      numUnpackStreamsPerFolder = new ulong[folderCount];
      unpackSizesPerFolder = new ulong[folderCount][];

      if (unpackInfo.FolderUnpackSizes.Length != folderCount)
        return SevenZipArchiveDecodeResult.InvalidData;

      for (int i = 0; i < folderCount; i++)
      {
        numUnpackStreamsPerFolder[i] = 1;

        ulong[] folderSizes = unpackInfo.FolderUnpackSizes[i];
        if (folderSizes is null || folderSizes.Length == 0)
          return SevenZipArchiveDecodeResult.InvalidData;

        SevenZipFolder folder = unpackInfo.Folders[i];

        SevenZipArchiveDecodeResult sizeRes = TryGetFolderFinalOutSize(folder, folderSizes, out ulong finalSize);
        if (sizeRes != SevenZipArchiveDecodeResult.Ok)
          return sizeRes;

        unpackSizesPerFolder[i] = [finalSize];
      }
    }

    // CRC: folder-level (UnpackInfo.kCRC)
    bool[]? folderCrcDefined = unpackInfo.FolderCrcDefined;
    uint[]? folderCrc = unpackInfo.FolderCrc;

    if (folderCrcDefined is null != folderCrc is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (folderCrcDefined is not null && folderCrcDefined.Length != folderCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (folderCrc is not null && folderCrc.Length != folderCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    // CRC: stream-level (SubStreamsInfo.kCRC)
    bool[][]? unpackCrcDefinedPerFolder = sub?.UnpackCrcDefinedPerFolder;
    uint[][]? unpackCrcPerFolder = sub?.UnpackCrcPerFolder;

    if (unpackCrcDefinedPerFolder is null != unpackCrcPerFolder is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (unpackCrcDefinedPerFolder is not null && unpackCrcDefinedPerFolder.Length != folderCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    if (unpackCrcPerFolder is not null && unpackCrcPerFolder.Length != folderCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    // В 7z количество unpack-стримов обычно НЕ равно количеству файлов:
    // kEmptyStream описывает файлы без потока данных.
    ulong totalUnpackStreamsU64 = 0;
    for (int i = 0; i < folderCount; i++)
      totalUnpackStreamsU64 += numUnpackStreamsPerFolder[i];

    if (totalUnpackStreamsU64 > int.MaxValue)
      return SevenZipArchiveDecodeResult.NotSupported;

    int totalUnpackStreams = (int)totalUnpackStreamsU64;

    if (totalUnpackStreams != nonEmptyFilesCount)
      return SevenZipArchiveDecodeResult.NotSupported;

    ReadOnlySpan<byte> packed = reader.PackedStreams.Span;

    // PackInfo.kCRC: CRC32 по packed stream'ам (если задано).
    if (streamsInfo.PackInfo is not { } packInfo)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[]? packCrcDefined = packInfo.CrcDefined;
    uint[]? packCrc = packInfo.Crc;

    if ((packCrcDefined is null) != (packCrc is null))
      return SevenZipArchiveDecodeResult.InvalidData;

    if (packCrcDefined is not null)
    {
      if (packCrcDefined.Length != packInfo.PackSizes.Length)
        return SevenZipArchiveDecodeResult.InvalidData;

      if (packCrc!.Length != packInfo.PackSizes.Length)
        return SevenZipArchiveDecodeResult.InvalidData;

      ulong start = packInfo.PackPos;

      for (int i = 0; i < packInfo.PackSizes.Length; i++)
      {
        ulong sizeU64 = packInfo.PackSizes[i];

        if (start > (ulong)packed.Length)
          return SevenZipArchiveDecodeResult.InvalidData;

        if (sizeU64 > (ulong)packed.Length - start)
          return SevenZipArchiveDecodeResult.InvalidData;

        if (packCrcDefined[i])
        {
          if (start > int.MaxValue || sizeU64 > int.MaxValue)
            return SevenZipArchiveDecodeResult.NotSupported;

          uint actual = Crc32.Compute(packed.Slice((int)start, (int)sizeU64));
          if (actual != packCrc[i])
            return SevenZipArchiveDecodeResult.InvalidData;
        }

        start += sizeU64;
      }
    }

    // C14b: потолок ОПЕРАЦИИ — сумма заявленных распакованных размеров всех folder'ов проверяется
    // ДО аллокации списка результатов и до декодирования. null — потолок не задан (действующее
    // поведение: каждый folder ограничен своей политикой, суммарный объём операции не ограничен).
    // Учёт здесь ЗАЯВЛЕННОГО объёма до декодирования (на успешном декодировании фактический равен
    // заявленному — инвариант IsComplete/SizeOverflow), не путать с фактическим учётом C7.
    // ExtractionBudget.TryWrite — «всё или ничего»: переполнение long исключено, частичного
    // списания нет. Размер больше long.MaxValue отказывает сразу (представимость).
    if (options.MaxOperationUnpackBytes is { } operationLimit)
    {
      var operationBudget = new ExtractionBudget(operationLimit, long.MaxValue);
      for (int f = 0; f < folderCount; f++)
      {
        ulong[]? folderSizes = unpackSizesPerFolder[f];
        if (folderSizes is null)
          continue;

        for (int s = 0; s < folderSizes.Length; s++)
        {
          ulong sizeU64 = folderSizes[s];
          if (sizeU64 > (ulong)long.MaxValue || !operationBudget.TryWrite((long)sizeU64))
            return SevenZipArchiveDecodeResult.NotSupported;
        }
      }
    }

    List<SevenZipDecodedFile> decoded = new(fileCount);

    int fileIndex = 0;

    // Суммарный размер распаковки (для отчёта прогресса). Считаем заранее по метаданным.
    long totalUnpackedBytes = 0;
    if (progress is not null)
    {
      for (int f = 0; f < folderCount; f++)
      {
        ulong[]? folderSizes = unpackSizesPerFolder[f];
        if (folderSizes is not null)
          for (int s = 0; s < folderSizes.Length; s++)
          {
            // SEC-010/C2b: размеры приходят из недоверенного заголовка как ulong. Приведение к long
            // значения больше long.MaxValue дало бы отрицательное слагаемое, а сумма нескольких
            // больших размеров переполнила бы long — знаменатель прогресса стал бы отрицательным.
            // Насыщение вместо переполнения (тот же приём, что в ComputeRequiredSpace и в RES-002);
            // код результата не меняется: прогресс — справочная величина.
            ulong sizeU64 = folderSizes[s];
            long size = sizeU64 > long.MaxValue ? long.MaxValue : (long)sizeU64;
            totalUnpackedBytes = size > long.MaxValue - totalUnpackedBytes
              ? long.MaxValue
              : totalUnpackedBytes + size;
          }
      }

      progress.Report(new SevenZipProgress(0, totalUnpackedBytes));
    }

    long processedUnpackedBytes = 0;

    for (int folderIndex = 0; folderIndex < folderCount; folderIndex++)
    {
      token.ThrowIfCancellationRequested(); // кооперативная отмена между folder-ами

      // Within-folder прогресс: транслируем folder-local BytesWritten (накопленный выход
      // текущего folder) в глобальный отчёт = (обработано в предыдущих folder-ах + local).
      // Clamp на total — защита от возможного перелёта (напр. промежуточные размеры в цепочке).
      long processedBefore = processedUnpackedBytes;
      IProgress<LzmaProgress>? folderProgress = progress is null ? null
          : new DelegateProgress<LzmaProgress>(lp => progress.Report(new SevenZipProgress(
              Math.Min(processedBefore + lp.BytesWritten, totalUnpackedBytes), totalUnpackedBytes)));

      SevenZipFolderDecodeResult folderRes = SevenZipFolderDecoder.DecodeFolderToArray(
        streamsInfo: streamsInfo,
        packedStreams: packed,
        folderIndex: folderIndex,
        options: options,
        output: out byte[] folderUnpacked,
        progress: folderProgress,
        token: token);

      if (folderRes == SevenZipFolderDecodeResult.InvalidData)
        return SevenZipArchiveDecodeResult.InvalidData;
      if (folderRes == SevenZipFolderDecodeResult.NotSupported)
        return SevenZipArchiveDecodeResult.NotSupported;
      if (folderRes != SevenZipFolderDecodeResult.Ok)
        return SevenZipArchiveDecodeResult.InternalError;

      if (progress is not null)
      {
        processedUnpackedBytes += folderUnpacked.Length;
        progress.Report(new SevenZipProgress(processedUnpackedBytes, totalUnpackedBytes));
      }

      if (folderCrcDefined?[folderIndex] == true)
      {
        uint actualFolderCrc = Crc32.Compute(folderUnpacked.AsSpan());
        if (actualFolderCrc != folderCrc![folderIndex])
          return SevenZipArchiveDecodeResult.InvalidData;
      }

      ulong expectedStreamsU64 = numUnpackStreamsPerFolder[folderIndex];
      if (expectedStreamsU64 > int.MaxValue)
        return SevenZipArchiveDecodeResult.NotSupported;
      int expectedStreams = (int)expectedStreamsU64;

      ulong[] sizes = unpackSizesPerFolder[folderIndex];
      if (sizes is null || sizes.Length != expectedStreams)
        return SevenZipArchiveDecodeResult.InvalidData;

      int cursor = 0;

      for (int s = 0; s < expectedStreams; s++)
      {
        // Пропускаем файлы без потока (kEmptyStream).
        while (emptyStreams is not null && fileIndex < fileCount && emptyStreams[fileIndex])
        {
          if (fileCrcDefined?[fileIndex] == true && fileCrc![fileIndex] != emptyStreamCrc)
            return SevenZipArchiveDecodeResult.InvalidData;

          decoded.Add(new SevenZipDecodedFile(names[fileIndex], []));
          fileIndex++;
        }

        if (fileIndex >= fileCount)
          return SevenZipArchiveDecodeResult.InvalidData;

        ulong sizeU64 = sizes[s];
        if (sizeU64 > int.MaxValue)
          return SevenZipArchiveDecodeResult.NotSupported;
        int size = (int)sizeU64;

        if (size > folderUnpacked.Length - cursor)
          return SevenZipArchiveDecodeResult.InvalidData;

        // Валидация CRC32 (если задана).
        bool hasExpectedCrc = false;
        uint expectedCrc = 0;

        // 1) CRC на уровне unpack-stream (SubStreamsInfo.kCRC)
        if (unpackCrcDefinedPerFolder is not null)
        {
          bool[] def = unpackCrcDefinedPerFolder[folderIndex];
          uint[] crc = unpackCrcPerFolder![folderIndex];

          if (def is null || crc is null || def.Length != expectedStreams || crc.Length != expectedStreams)
            return SevenZipArchiveDecodeResult.InvalidData;

          if (def[s])
          {
            hasExpectedCrc = true;
            expectedCrc = crc[s];
          }
        }

        // 2) Fallback: CRC на уровне folder (UnpackInfo.kCRC), только для 1-stream folder
        if (!hasExpectedCrc && expectedStreams == 1 && folderCrcDefined?[folderIndex] == true)
        {
          if (folderCrc is null)
            return SevenZipArchiveDecodeResult.InvalidData;

          hasExpectedCrc = true;
          expectedCrc = folderCrc[folderIndex];
        }

        bool hasFileCrc = fileCrcDefined?[fileIndex] == true;
        uint expectedFileCrc = hasFileCrc ? fileCrc![fileIndex] : 0;

        if (hasExpectedCrc || hasFileCrc)
        {
          ReadOnlySpan<byte> span = folderUnpacked.AsSpan(cursor, size);
          uint actualCrc = Crc32.Compute(span);

          // 1) CRC на уровне unpack-stream (SubStreamsInfo.kCRC) / fallback на folder CRC.
          if (hasExpectedCrc && actualCrc != expectedCrc)
            return SevenZipArchiveDecodeResult.InvalidData;

          // 2) CRC на уровне файла (FilesInfo.kCRC).
          if (hasFileCrc && actualCrc != expectedFileCrc)
            return SevenZipArchiveDecodeResult.InvalidData;
        }

        byte[] fileBytes = new byte[size];
        Array.Copy(folderUnpacked, cursor, fileBytes, 0, size);
        cursor += size;

        decoded.Add(new SevenZipDecodedFile(names[fileIndex], fileBytes));
        fileIndex++;
      }

      // Лишние байты после разбиения по SubStreamsInfo считаем ошибкой формата.
      if (cursor != folderUnpacked.Length)
        return SevenZipArchiveDecodeResult.InvalidData;
    }

    while (emptyStreams is not null && fileIndex < fileCount && emptyStreams[fileIndex])
    {
      if (fileCrcDefined?[fileIndex] == true && fileCrc![fileIndex] != emptyStreamCrc)
        return SevenZipArchiveDecodeResult.InvalidData;

      decoded.Add(new SevenZipDecodedFile(names[fileIndex], []));
      fileIndex++;
    }

    if (fileIndex != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    files = [.. decoded];
    return SevenZipArchiveDecodeResult.Ok;
  }

  public static SevenZipArchiveDecodeResult DecodeToEntries(
    ReadOnlySpan<byte> archive,
    out SevenZipDecodedEntry[] entries)
  {
    return DecodeToEntries(
        archive: archive,
        options: SevenZipDecodeOptions.Default,
        entries: out entries,
        bytesConsumed: out _);
  }

  public static SevenZipArchiveDecodeResult DecodeToEntries(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      out SevenZipDecodedEntry[] entries)
  {
    return DecodeToEntries(
        archive: archive,
        options: options,
        entries: out entries,
        bytesConsumed: out _);
  }

  public static SevenZipArchiveDecodeResult DecodeToEntries(
      ReadOnlySpan<byte> archive,
      out SevenZipDecodedEntry[] entries,
      out int bytesConsumed)
  {
    return DecodeToEntries(
        archive: archive,
        options: SevenZipDecodeOptions.Default,
        entries: out entries,
        bytesConsumed: out bytesConsumed);
  }

  public static SevenZipArchiveDecodeResult DecodeToEntries(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      out SevenZipDecodedEntry[] entries,
      out int bytesConsumed,
      IProgress<SevenZipProgress>? progress = null,
      System.Threading.CancellationToken token = default)
  {
    ArgumentNullException.ThrowIfNull(options);

    entries = [];
    bytesConsumed = 0;

    // 1) Сначала делаем обычную распаковку (чтобы не трогать уже стабилизированный код).
    SevenZipArchiveDecodeResult r = DecodeToArray(archive, options, out SevenZipDecodedFile[] files, out bytesConsumed, progress, token);
    if (r != SevenZipArchiveDecodeResult.Ok)
      return r;

    // 2) Повторно читаем только header, чтобы получить EmptyStream/EmptyFile и вычислить IsDirectory.
    SevenZipArchiveReader reader = new();
    SevenZipArchiveReadResult read = reader.Read(input: archive, options: options, bytesConsumed: out _);

    if (read == SevenZipArchiveReadResult.NeedMoreInput)
      return SevenZipArchiveDecodeResult.NeedMoreData;
    if (read == SevenZipArchiveReadResult.InvalidData)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (read == SevenZipArchiveReadResult.NotSupported)
      return SevenZipArchiveDecodeResult.NotSupported;
    if (read != SevenZipArchiveReadResult.Ok)
      return SevenZipArchiveDecodeResult.InternalError;

    SevenZipHeader? header = reader.Header;
    if (!header.HasValue)
      return SevenZipArchiveDecodeResult.InvalidData;

    SevenZipFilesInfo fi = header.Value.FilesInfo;

    if (fi.FileCount > int.MaxValue)
      return SevenZipArchiveDecodeResult.NotSupported;

    int fileCount = (int)fi.FileCount;
    if (files.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[]? emptyStreams = fi.EmptyStreams;
    bool[]? emptyFiles = fi.EmptyFiles;

    var result = new SevenZipDecodedEntry[fileCount];

    for (int i = 0; i < fileCount; i++)
    {
      // Если kEmptyFile отсутствует, то все EmptyStream считаем директориями.
      bool isDirectory = emptyStreams?[i] == true && emptyFiles?[i] != true;
      result[i] = new SevenZipDecodedEntry(files[i].Name, files[i].Bytes, isDirectory);
    }

    entries = result;
    return SevenZipArchiveDecodeResult.Ok;
  }

  public static SevenZipArchiveDecodeResult ExtractToDirectory(
    ReadOnlySpan<byte> archive,
    string destinationDirectory,
    bool overwrite = false)
  {
    return ExtractToDirectory(
        archive: archive,
        options: SevenZipDecodeOptions.Default,
        destinationDirectory: destinationDirectory,
        overwrite: overwrite,
        bytesConsumed: out _);
  }

  public static SevenZipArchiveDecodeResult ExtractToDirectory(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      string destinationDirectory,
      bool overwrite = false)
  {
    return ExtractToDirectory(
        archive: archive,
        options: options,
        destinationDirectory: destinationDirectory,
        overwrite: overwrite,
        bytesConsumed: out _);
  }

  public static SevenZipArchiveDecodeResult ExtractToDirectory(
      ReadOnlySpan<byte> archive,
      string destinationDirectory,
      bool overwrite,
      out int bytesConsumed)
  {
    return ExtractToDirectory(
        archive: archive,
        options: SevenZipDecodeOptions.Default,
        destinationDirectory: destinationDirectory,
        overwrite: overwrite,
        bytesConsumed: out bytesConsumed);
  }

  public static SevenZipArchiveDecodeResult ExtractToDirectory(
      ReadOnlySpan<byte> archive,
      SevenZipDecodeOptions options,
      string destinationDirectory,
      bool overwrite,
      out int bytesConsumed,
      IProgress<SevenZipProgress>? progress = null,
      System.Threading.CancellationToken token = default,
      IProgress<string>? currentFile = null,
      Func<string, bool>? shouldExtract = null)
  {
    ArgumentNullException.ThrowIfNull(options);
    bytesConsumed = 0;

    if (destinationDirectory is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    // Читаем header ОДИН раз (без декодирования данных). Дальше — общее ядро ExtractHeaderToDirectory;
    // span-путь декодирует каждый folder из packed-спана в памяти (замыкание ниже).
    SevenZipArchiveReader reader = new();
    SevenZipArchiveReadResult read = reader.Read(input: archive, options: options, bytesConsumed: out bytesConsumed);

    if (read == SevenZipArchiveReadResult.NeedMoreInput)
      return SevenZipArchiveDecodeResult.NeedMoreData;
    if (read == SevenZipArchiveReadResult.InvalidData)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (read == SevenZipArchiveReadResult.NotSupported)
      return SevenZipArchiveDecodeResult.NotSupported;
    if (read != SevenZipArchiveReadResult.Ok)
      return SevenZipArchiveDecodeResult.InternalError;

    if (!reader.Header.HasValue)
      return SevenZipArchiveDecodeResult.InvalidData;

    SevenZipHeader header = reader.Header.Value;
    SevenZipStreamsInfo? streamsInfo = header.StreamsInfo;
    ReadOnlyMemory<byte> packed = reader.PackedStreams; // Memory, а не Span — захватываемо в замыкание.

    return ExtractHeaderToDirectory(header, options, destinationDirectory, overwrite,
        (folder, routing, folderProgress, tok) =>
        {
          SevenZipFolderDecodeResult r = SevenZipFolderDecoder.DecodeFolderToStream(
              streamsInfo!, packed.Span, folder, options, routing, out long w, folderProgress, tok);
          return (r, w);
        },
        progress, token, currentFile, shouldExtract);
  }

  // Делегат декода одного folder-а в маршрутизатор: span- и stream-пути извлечения отличаются
  // ТОЛЬКО им (и способом чтения header). Возвращает результат декода и число распакованных байт.
  private delegate (SevenZipFolderDecodeResult Result, long Written) DecodeFolderToRouting(
      int folderIndex,
      SubstreamRoutingWriter routing,
      IProgress<LzmaProgress>? progress,
      System.Threading.CancellationToken token);

  // Общее ядро извлечения на диск: из ГОТОВОГО header строит план, валидирует пути/метаданные,
  // создаёт каталоги/пустые файлы и потоково пишет данные folder-за-folder-ом (декод — через
  // decodeFolder), с откатом всей операции через журнал стадии и применением времён/атрибутов.
  // Едино для span- и stream-путей; различаются только чтение header и реализация decodeFolder.
  private static SevenZipArchiveDecodeResult ExtractHeaderToDirectory(
      SevenZipHeader header,
      SevenZipDecodeOptions options,
      string destinationDirectory,
      bool overwrite,
      DecodeFolderToRouting decodeFolder,
      IProgress<SevenZipProgress>? progress,
      System.Threading.CancellationToken token,
      IProgress<string>? currentFile,
      Func<string, bool>? shouldExtract = null)
  {
    if (destinationDirectory is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    SevenZipFilesInfo filesInfo = header.FilesInfo;

    SevenZipArchiveDecodeResult planRes = TryBuildExtractionPlan(header, out ExtractPlanEntry[] plan, out int folderCount);
    if (planRes != SevenZipArchiveDecodeResult.Ok)
      return planRes;

    // Синтетические entries (имя + признак каталога, без данных) — чтобы вся нижележащая
    // валидация путей и применение метаданных остались без изменений.
    var entries = new SevenZipDecodedEntry[plan.Length];
    for (int pi = 0; pi < plan.Length; pi++)
      entries[pi] = new SevenZipDecodedEntry(plan[pi].Name, [], plan[pi].Kind == ExtractEntryKind.Directory);

    // Частичное извлечение: shouldExtract != null → пишем на диск только записи, для которых предикат
    // истинен. Folder с солид-подпотоками ДЕКОДИРУЕТСЯ ЦЕЛИКОМ (нельзя вытащить один файл из склейки),
    // но невыбранные подпотоки маршрутизируются в Stream.Null; folder без единого выбранного файла
    // не декодируется вовсе. Структурная валидация архива идёт по ВСЕМ записям, ФС-эффекты
    // (конфликты/создание/метаданные) — только для выбранных.
    bool filterActive = shouldExtract is not null;
    bool[] selected = new bool[plan.Length];
    bool[] folderHasSelected = new bool[folderCount];
    for (int pi = 0; pi < plan.Length; pi++)
    {
      selected[pi] = !filterActive || shouldExtract!(entries[pi].Name);
      if (selected[pi] && plan[pi].Kind == ExtractEntryKind.DataFile)
        folderHasSelected[plan[pi].FolderIndex] = true;
    }

    // C14c: потолок ОПЕРАЦИИ при извлечении — сумма заявленных объёмов ДЕКОДИРУЕМЫХ folder'ов
    // проверяется ДО первой мутации файловой системы (создание root, staged-файлы). null — потолок
    // не задан (no-op). Учитываются только folder'ы, которые будут декодированы: при частичном
    // извлечении folder без выбранных не декодируется, а невыбранные подпотоки выбранного folder'а
    // учитываются (folder декодируется целиком). Тот же источник и то же правило отбора, что у
    // знаменателя прогресса ниже. ExtractionBudget.TryWrite — «всё или ничего», переполнение long
    // исключено; учитывается ЗАЯВЛЕННЫЙ объём до декодирования, не фактическая запись.
    if (options.MaxOperationUnpackBytes is { } operationLimit)
    {
      var operationBudget = new ExtractionBudget(operationLimit, long.MaxValue);
      for (int i = 0; i < plan.Length; i++)
      {
        if (filterActive && plan[i].Kind == ExtractEntryKind.DataFile
            && !folderHasSelected[plan[i].FolderIndex])
          continue;

        if (!operationBudget.TryWrite(plan[i].Size))
          return SevenZipArchiveDecodeResult.NotSupported;
      }
    }

    int fileCount = entries.Length;
    if (filesInfo.FileCount != (ulong)fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[]? mTimeDefined = filesInfo.MTimeDefined;
    ulong[]? mTime = filesInfo.MTime;
    if (mTimeDefined is null != mTime is null)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (mTimeDefined is not null && mTimeDefined.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (mTime is not null && mTime.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[]? winAttribDefined = filesInfo.WinAttribDefined;
    uint[]? winAttrib = filesInfo.WinAttrib;
    if (winAttribDefined is null != winAttrib is null)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (winAttribDefined is not null && winAttribDefined.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (winAttrib is not null && winAttrib.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[]? cTimeDefined = filesInfo.CTimeDefined;
    ulong[]? cTime = filesInfo.CTime;
    if (cTimeDefined is null != cTime is null)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (cTimeDefined is not null && cTimeDefined.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (cTime is not null && cTime.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[]? aTimeDefined = filesInfo.ATimeDefined;
    ulong[]? aTime = filesInfo.ATime;
    if (aTimeDefined is null != aTime is null)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (aTimeDefined is not null && aTimeDefined.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;
    if (aTime is not null && aTime.Length != fileCount)
      return SevenZipArchiveDecodeResult.InvalidData;

    // Валидируем FILETIME до начала записи на диск, чтобы не оставлять
    // частично извлечённые файлы при битых metadata.
    for (int i = 0; i < fileCount; i++)
    {
      if (cTimeDefined?[i] == true && !IsValidFileTime(cTime![i]))
        return SevenZipArchiveDecodeResult.InvalidData;

      if (aTimeDefined?[i] == true && !IsValidFileTime(aTime![i]))
        return SevenZipArchiveDecodeResult.InvalidData;

      if (mTimeDefined?[i] == true && !IsValidFileTime(mTime![i]))
        return SevenZipArchiveDecodeResult.InvalidData;
    }

    try
    {
      string root = Path.GetFullPath(destinationDirectory);

      StringComparison cmp = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

      // destinationDirectory должен быть каталогом, а не существующим файлом.
      if (File.Exists(StagedExtractionJournal.ToFileSystemPath(root)))
        return SevenZipArchiveDecodeResult.InvalidData;

      // destinationDirectory должен быть каталогом.
      // Если сам путь или любой его родительский сегмент уже существует как файл,
      // считаем это ошибкой входных данных, а не InternalError.
      if (HasFileOnDirectoryPath(root, cmp))
        return SevenZipArchiveDecodeResult.InvalidData;

      // Нормализуем так, чтобы проверка StartsWith была корректной (root обязательно с разделителем).
      string rootWithSep = root;
      if (!rootWithSep.EndsWith(Path.DirectorySeparatorChar))
        rootWithSep += Path.DirectorySeparatorChar;

      // Журнал staged-извлечения: временные файлы рядом с назначением, публикация только после
      // успешной проверки folder-а и Dispose потоков, откат с восстановлением прежних байт при сбое.
      var journal = new StagedExtractionJournal();

      // G4: длина пути назначения проверяется ДО создания root-каталога. Иначе слишком длинное
      // destination отказывает на уровне ОС (Directory.CreateDirectory), и потребитель получает
      // общий InternalError вместо отличимого PathTooLong; журнал при этом пуст, откат не нужен.
      if (StagedExtractionJournal.IsPathTooLong(root, 0))
        return SevenZipArchiveDecodeResult.PathTooLong;

      if (!Directory.Exists(StagedExtractionJournal.ToFileSystemPath(root)))
      {
        Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(root));
        journal.TrackCreatedDirectory(root);
      }

      StringComparer pathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

      // SEC-003: кэш проверенных компонентов пути — один на операцию извлечения, чтобы
      // обнаружение reparse-компонентов не добавляло файловые вызовы на каждый элемент.
      var reparseChecked = new HashSet<string>(pathComparer);

      string[] fullPaths = new string[fileCount];

      HashSet<string> seenOutputPaths = new(pathComparer);

      // Сначала считаем и валидируем ВСЕ итоговые пути.
      // Это нужно, чтобы не получить частичное извлечение,
      // если две записи архива схлопываются в один путь на текущей ОС
      // (например, A.bin и a.bin на Windows).
      for (int i = 0; i < entries.Length; i++)
      {
        if (!TryBuildSafePath(rootWithSep, entries[i].Name, cmp, out string fullPath))
          return SevenZipArchiveDecodeResult.InvalidData;

        if (!seenOutputPaths.Add(fullPath))
          return SevenZipArchiveDecodeResult.InvalidData;

        fullPaths[i] = fullPath;
      }

      HashSet<string> plannedFilePaths = new(pathComparer);
      for (int i = 0; i < entries.Length; i++)
      {
        if (!entries[i].IsDirectory)
          plannedFilePaths.Add(fullPaths[i]);
      }

      // Если один entry архива является файлом, а другой лежит "под ним"
      // (например, "dir" и "dir/file.bin"), отказываем ДО начала записи.
      for (int i = 0; i < entries.Length; i++)
      {
        string? current = Path.GetDirectoryName(fullPaths[i]);

        while (current is not null)
        {
          if (string.Equals(current, root, cmp))
            break;

          if (plannedFilePaths.Contains(current))
            return SevenZipArchiveDecodeResult.InvalidData;

          string? parent = Path.GetDirectoryName(current);
          if (parent is null || string.Equals(parent, current, cmp))
            break;

          current = parent;
        }
      }

      // Дополнительно заранее валидируем конфликты с уже существующей ФС,
      // чтобы не получить частичное извлечение после записи ранних файлов.
      for (int i = 0; i < entries.Length; i++)
      {
        if (filterActive && !selected[i])
          continue; // невыбранное на диск не пишем — ФС-конфликты для него не проверяем

        string fullPath = fullPaths[i];
        if (fullPath.Length == 0)
          return SevenZipArchiveDecodeResult.InvalidData;

        if (entries[i].IsDirectory)
        {
          // Каталог нельзя создавать, если он сам
          // или любой его родитель уже существует как файл.
          if (HasFileOnPath(root, fullPath, includeSelf: true, cmp))
            return SevenZipArchiveDecodeResult.InvalidData;

          continue;
        }

        string? dir = Path.GetDirectoryName(fullPath);
        if (dir is null)
          return SevenZipArchiveDecodeResult.InvalidData;

        // Родительские каталоги файла не должны конфликтовать с существующими файлами.
        if (HasFileOnPath(root, fullPath, includeSelf: false, cmp))
          return SevenZipArchiveDecodeResult.InvalidData;

        // Если на месте файла уже есть каталог — это конфликт.
        if (Directory.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
          return SevenZipArchiveDecodeResult.InvalidData;

        // Если файл уже существует и overwrite=false — это тоже конфликт.
        if (File.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)) && !overwrite)
          return SevenZipArchiveDecodeResult.InvalidData;
      }

      // Создаём каталоги/пустые файлы и пишем данные потоково с ОТКАТОМ при сбое: если декод
      // какого-либо folder-а не удался (неверный пароль / неподдерживаемый метод / битый CRC),
      // операция откатывается журналом стадии: созданное удаляется, заменённое возвращается из
      // backup (прежние байты и атрибуты) — назначение остаётся в состоянии до операции.
      // Атомарности набора имён на уровне ОС нет, восстановление после обесточивания не
      // обеспечивается (при аварии остатки .tmp/.bak могут сохраниться).
      // Флаг committed объявлен здесь (до pre-flight проверок), чтобы при раннем return из
      // pre-flight finally вызвал journal.Rollback() и удалил root-каталог.
      bool committed = false;

      // Создаёт недостающие уровни каталога, запоминая каждый созданный (для отката).
      void CreateDirsTracked(string directory)
      {
        if (string.IsNullOrEmpty(directory) || Directory.Exists(StagedExtractionJournal.ToFileSystemPath(directory)))
          return;

        var missing = new Stack<string>();
        for (string? cur = directory; cur is not null && !Directory.Exists(StagedExtractionJournal.ToFileSystemPath(cur)); cur = Path.GetDirectoryName(cur))
          missing.Push(cur);

        while (missing.Count > 0)
        {
          string d = missing.Pop();
          Directory.CreateDirectory(StagedExtractionJournal.ToFileSystemPath(d));
          journal.TrackCreatedDirectory(d);
        }
      }

      try
      {
        // Pre-flight: достаточно ли свободного места на томе назначения. Проверка выполняется
        // до первой мутации (кроме root-каталога, созданного ранее и отслеживаемого журналом)
        // и носит best-effort характер (квоты, резерв ФС, параллельные процессы), поэтому откат
        // при IOException в середине записи остаётся обязательным.
        {
          long required = ComputeRequiredSpace(plan, selected);
          if (Lzma.Core.Zip.ZipExtractor.HasInsufficientSpace(root, required))
            return SevenZipArchiveDecodeResult.InsufficientSpace;
        }

        // Pre-flight: длина пути выбранных записей. Длина root проверена выше — до создания
        // каталога назначения (G4), поэтому здесь остаются только пути элементов.
        // Каталоги проверяются без суффикса стадии (он добавляется только к именам файлов),
        // потому что Directory.CreateDirectory на длинном пути тоже отказывает.

        // Невыбранные записи не стадируются и не публикуются, поэтому в проверке длины они
        // не участвуют: частичное извлечение не должно отклоняться из-за длинного имени,
        // которое не извлекается. Известная граница: промежуточные компоненты пути выбранного
        // файла (создаваемые CreateDirsTracked) этой проверкой не покрываются — при превышении
        // лимита отказ придёт на уровне ОС как InternalError (откат корректен; долг отдельного
        // шага проверки компонентов-предков).
        for (int i = 0; i < entries.Length; i++)
        {
          if (!selected[i])
            continue;

          int extra = entries[i].IsDirectory ? 0 : StagedExtractionJournal.StagedSuffixLength;
          if (StagedExtractionJournal.IsPathTooLong(fullPaths[i], extra))
            return SevenZipArchiveDecodeResult.PathTooLong;
        }

        // Пустые файлы: данных для проверки нет (empty-stream CRC проверен на этапе плана),
        // поэтому отдельная проверка не нужна, но публикация выполняется вместе с остальными —
        // после успешного декодирования всех folder-ов.
        var emptyStaged = new List<(string Staged, string Final)>();

        // Каталоги и пустые файлы; для файлов с данными проверяем конфликты/overwrite здесь,
        // а сами данные пишем потоково ниже.
        for (int i = 0; i < entries.Length; i++)
        {
          if (filterActive && !selected[i])
            continue; // невыбранное не создаём

          string fullPath = fullPaths[i];
          if (fullPath.Length == 0)
            return SevenZipArchiveDecodeResult.InvalidData;

          // SEC-003 профиль B: обнаружение reparse-компонентов (ссылки/junction) в цепочке пути
          // назначения до первой мутации ФС — иначе запись уходит сквозь ссылку вне root.
          if (HasReparsePointOnPath(root, fullPath, reparseChecked, pathComparer))
            return SevenZipArchiveDecodeResult.InvalidData;

          if (entries[i].IsDirectory)
          {
            if (HasFileOnPath(root, fullPath, includeSelf: true, cmp))
              return SevenZipArchiveDecodeResult.InvalidData;

            CreateDirsTracked(fullPath);
            continue;
          }

          string? dir = Path.GetDirectoryName(fullPath);
          if (dir is null)
            return SevenZipArchiveDecodeResult.InvalidData;

          if (HasFileOnPath(root, fullPath, includeSelf: false, cmp))
            return SevenZipArchiveDecodeResult.InvalidData;

          CreateDirsTracked(dir);

          if (Directory.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
            return SevenZipArchiveDecodeResult.InvalidData;

          if (File.Exists(StagedExtractionJournal.ToFileSystemPath(fullPath)))
          {
            if (!overwrite)
              return SevenZipArchiveDecodeResult.InvalidData;
          }

          // Пустой файл: создаём staged рядом с назначением, публикация — после commit.
          if (plan[i].Kind == ExtractEntryKind.EmptyFile)
          {
            string stagedEmpty = journal.CreateStagedPath(fullPath);
            journal.TrackUnpublishedStaged(stagedEmpty);
            File.WriteAllBytes(StagedExtractionJournal.ToFileSystemPath(stagedEmpty), []);
            emptyStaged.Add((stagedEmpty, fullPath));
          }
        }

        // Потоковая запись файлов с данными folder-за-folder-ом: выход каждого folder-а
        // маршрутизируется по его файлам (SubstreamRoutingWriter) с проверкой CRC на лету.
        long totalUnpackedBytes = 0;
        for (int i = 0; i < plan.Length; i++)
        {
          // При частичном извлечении учитываем только folder-ы, которые будут декодированы
          // (включая их невыбранные подпотоки — folder декодируется целиком).
          if (filterActive && plan[i].Kind == ExtractEntryKind.DataFile
              && !folderHasSelected[plan[i].FolderIndex])
            continue;

          // SEC-010/C2b: насыщение вместо переполнения — знаменатель прогресса не должен
          // становиться отрицательным. Обычно сумму опережает pre-flight свободного места
          // (ComputeRequiredSpace насыщается так же), но измерение места best-effort и на UNC
          // или неготовом томе пропускается.
          long planSize = plan[i].Size;
          totalUnpackedBytes = planSize > long.MaxValue - totalUnpackedBytes
            ? long.MaxValue
            : totalUnpackedBytes + planSize;
        }

        progress?.Report(new SevenZipProgress(0, totalUnpackedBytes));

        long processedUnpackedBytes = 0;

        for (int folder = 0; folder < folderCount; folder++)
        {
          token.ThrowIfCancellationRequested();

          // Folder без единого выбранного файла не декодируем вовсе.
          if (filterActive && !folderHasSelected[folder])
            continue;

          // R6: фабрика открывает ТОЛЬКО снимки итерации (R3 — нет ссылки на i/plan[i]/fullPaths[i]);
          // journal-трекинг — в начале (откат сможет удалить любой созданный staged-файл), а
          // folderStaged.Add и factory-Segment — в той же итерации, чтобы списки не разойшлись.
          // Инвариант: «IsComplete ⇒ каждый выбранный сегмент стал текущим ⇒ каждый путь из
          // folderStaged существует на диске».
          var segments = new List<SubstreamRoutingWriter.Segment>();
          var folderStaged = new List<(string Staged, string Final)>();

          // R5: объявляем ДО try, чтобы finally мог потерпеть бросок из конструктора.
          SubstreamRoutingWriter? routing = null;

          try
          {
            string? folderFirstName = null;
            for (int i = 0; i < plan.Length; i++)
            {
              if (plan[i].Kind != ExtractEntryKind.DataFile || plan[i].FolderIndex != folder)
                continue;

              // Выбранный подпоток → фабрика открывает staged-файл лениво, когда сегмент станет
              // текущим; невыбранный → Stream.Null (folder всё равно декодируется целиком, но
              // невыбранные данные отбрасываются). Все подпотоки folder-а ОБЯЗАНЫ присутствовать
              // в сегментах по порядку, иначе раскладка не сойдётся.
              if (!filterActive || selected[i])
              {
                folderFirstName ??= plan[i].Name;
                string stagedPath = journal.CreateStagedPath(fullPaths[i]);
                journal.TrackUnpublishedStaged(stagedPath);
                // R3: снимки итерации — фабрика захватывает их по ссылке, но они фиксированы на
                // этой итерации, поэтому все N фабрик открывают СВОИ пути, а не последний.
                string openedPath = StagedExtractionJournal.ToFileSystemPath(stagedPath);
                long size = plan[i].Size;
                bool hasCrc = plan[i].HasCrc;
                uint expectedCrc = plan[i].ExpectedCrc;
                folderStaged.Add((stagedPath, fullPaths[i]));
                segments.Add(new SubstreamRoutingWriter.Segment(
                    () => new FileStream(openedPath, FileMode.Create, FileAccess.Write),
                    size, hasCrc, expectedCrc));
              }
              else
              {
                segments.Add(new SubstreamRoutingWriter.Segment(Stream.Null, plan[i].Size, plan[i].HasCrc, plan[i].ExpectedCrc));
              }
            }

            if (folderFirstName is not null)
              currentFile?.Report(folderFirstName);

            // C8: ранний останов — при переполнении раскладки декодер прерывается, а не
            // дорабатывает весь packed-поток. Код результата прежний (InvalidData).
            routing = new SubstreamRoutingWriter([.. segments], abortOnOverflow: true);

            // within-folder прогресс → глобальный (как в DecodeToArray).
            long processedBefore = processedUnpackedBytes;
            IProgress<LzmaProgress>? folderProgress = progress is null ? null
                : new DelegateProgress<LzmaProgress>(lp => progress.Report(new SevenZipProgress(
                    Math.Min(processedBefore + lp.BytesWritten, totalUnpackedBytes), totalUnpackedBytes)));

            (SevenZipFolderDecodeResult fr, long written) frWritten;
            try
            {
              frWritten = decodeFolder(folder, routing, folderProgress, token);
            }
            catch (SubstreamRoutingOverflowException)
            {
              // C8: выход превысил заявленные размеры сегментов — повреждённый или враждебный
              // архив. Отказ тот же, что и при проверке SizeOverflow ниже, но без лишней работы.
              return SevenZipArchiveDecodeResult.InvalidData;
            }

            (SevenZipFolderDecodeResult fr, long written) = frWritten;

            if (fr == SevenZipFolderDecodeResult.InvalidData)
              return SevenZipArchiveDecodeResult.InvalidData;
            if (fr == SevenZipFolderDecodeResult.NotSupported)
              return SevenZipArchiveDecodeResult.NotSupported;
            if (fr != SevenZipFolderDecodeResult.Ok)
              return SevenZipArchiveDecodeResult.InternalError;

            // Раскладка должна ровно заполнить все сегменты, CRC — совпасть.
            if (!routing.IsComplete || routing.SizeOverflow || routing.CrcMismatch)
              return SevenZipArchiveDecodeResult.InvalidData;

            processedUnpackedBytes += written;
            progress?.Report(new SevenZipProgress(
                Math.Min(processedUnpackedBytes, totalUnpackedBytes), totalUnpackedBytes));
          }
          finally
          {
            // R5: закрываем владеемую цель folder'а (лениво открытый staged-файл), если он есть.
            // Dispose идемпотентен и никогда не бросает (C9a), фиксируя первую ошибку в CloseError.
            // Закрываем ПЕРЕД публикацией и откатом: на Windows открытый .tmp не удаляется,
            // поэтому закрытие — обязательное условие чистого отката.
            routing?.Dispose();
          }

          // R5: если закрытие цели завершилось ошибкой, возвращаем InternalError, а не гасим
          // исходный сбой ошибкой disposal (как было до этого шага). Все пути уже прошли finally.
          if (routing is not null && routing.CloseError is not null)
            return SevenZipArchiveDecodeResult.InternalError;

          // Публикация folder-а: все временные потоки закрыты (R1 — Windows не позволяет
          // переносить открытый файл), раскладка и CRC проверены.
          // При return внутри try этот код не выполняется — откат делает журнал.
          foreach ((string stagedPath, string finalPath) in folderStaged)
          {
            journal.Publish(stagedPath, finalPath);
            journal.RemoveUnpublishedStaged(stagedPath);
          }
        }

        // Публикация пустых файлов: данных для проверки нет, публикация вместе с остальными.
        foreach ((string stagedEmpty, string finalEmpty) in emptyStaged)
        {
          journal.Publish(stagedEmpty, finalEmpty);
          journal.RemoveUnpublishedStaged(stagedEmpty);
        }

        journal.Commit();
        committed = true;

        // Best-effort удаление backup-файлов; отказ очистки не отменяет успех операции.
        // MINOR-5 (ревью B5a): внешние catch IOException/UnauthorizedAccessException удалены —
        // CleanupAfterCommit сам глушит эти исключения внутри (плюс NotSupportedException,
        // ArgumentException, SecurityException), поэтому внешние catch были недостижимы.
        journal.CleanupAfterCommit();
      }
      finally
      {
        // При любом сбое до commit — откат всей операции с восстановлением прежних байт.
        if (!committed)
          journal.Rollback();
      }

      for (int i = 0; i < fileCount; i++)
      {
        if (filterActive && !selected[i])
          continue; // метаданные применяем только к извлечённым записям

        string fullPath = fullPaths[i];
        if (fullPath.Length == 0)
          return SevenZipArchiveDecodeResult.InvalidData;

        // kCTime: сырой FILETIME (UTC). Best-effort: если ОС/ФС не дала — не валим извлечение.
        // Но битые значения в заголовке считаем InvalidData.
        if (cTimeDefined?[i] == true)
        {
          ulong raw = cTime![i];
          if (raw > long.MaxValue)
            return SevenZipArchiveDecodeResult.InvalidData;

          DateTime dt;
          try
          {
            dt = DateTime.FromFileTimeUtc((long)raw);
          }
          catch (ArgumentOutOfRangeException)
          {
            return SevenZipArchiveDecodeResult.InvalidData;
          }

          try
          {
            if (entries[i].IsDirectory)
              Directory.SetCreationTimeUtc(StagedExtractionJournal.ToFileSystemPath(fullPath), dt);
            else
              File.SetCreationTimeUtc(StagedExtractionJournal.ToFileSystemPath(fullPath), dt);
          }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
          catch (PlatformNotSupportedException) { }
        }

        // kATime: сырой FILETIME (UTC).
        if (aTimeDefined?[i] == true)
        {
          ulong raw = aTime![i];
          if (raw > long.MaxValue)
            return SevenZipArchiveDecodeResult.InvalidData;

          DateTime dt;
          try
          {
            dt = DateTime.FromFileTimeUtc((long)raw);
          }
          catch (ArgumentOutOfRangeException)
          {
            return SevenZipArchiveDecodeResult.InvalidData;
          }

          try
          {
            if (entries[i].IsDirectory)
              Directory.SetLastAccessTimeUtc(StagedExtractionJournal.ToFileSystemPath(fullPath), dt);
            else
              File.SetLastAccessTimeUtc(StagedExtractionJournal.ToFileSystemPath(fullPath), dt);
          }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
          catch (PlatformNotSupportedException) { }
        }

        // kMTime: значение хранится как Windows FILETIME (UTC).
        if (mTimeDefined?[i] == true)
        {
          ulong raw = mTime![i];

          // Битые значения — InvalidData.
          if (raw > long.MaxValue)
            return SevenZipArchiveDecodeResult.InvalidData;

          DateTime dt;
          try
          {
            dt = DateTime.FromFileTimeUtc((long)raw);
          }
          catch (ArgumentOutOfRangeException)
          {
            return SevenZipArchiveDecodeResult.InvalidData;
          }

          // Best-effort: если ОС/ФС не дала выставить — не валим извлечение.
          try
          {
            if (entries[i].IsDirectory)
              Directory.SetLastWriteTimeUtc(StagedExtractionJournal.ToFileSystemPath(fullPath), dt);
            else
              File.SetLastWriteTimeUtc(StagedExtractionJournal.ToFileSystemPath(fullPath), dt);
          }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
        }

        // kWinAttributes: применяем только на Windows.
        if (OperatingSystem.IsWindows() && winAttribDefined?[i] == true)
        {
          FileAttributes attrs = (FileAttributes)winAttrib![i];

          // Подстрахуемся по признаку IsDirectory.
          if (entries[i].IsDirectory)
            attrs |= FileAttributes.Directory;
          else
            attrs &= ~FileAttributes.Directory;

          try
          {
            File.SetAttributes(StagedExtractionJournal.ToFileSystemPath(fullPath), attrs);
          }
          catch (IOException) { }
          catch (UnauthorizedAccessException) { }
        }
      }

      return SevenZipArchiveDecodeResult.Ok;
    }
    catch (IOException)
    {
      return SevenZipArchiveDecodeResult.InternalError;
    }
    catch (UnauthorizedAccessException)
    {
      return SevenZipArchiveDecodeResult.InternalError;
    }
    catch (ArgumentException)
    {
      return SevenZipArchiveDecodeResult.InvalidData;
    }
    catch (NotSupportedException)
    {
      return SevenZipArchiveDecodeResult.InvalidData;
    }
  }

  /// <summary>
  /// Извлекает архив из seekable <see cref="Stream"/> (напр. <see cref="FileStream"/>) на диск,
  /// НЕ загружая архив в память — позволяет распаковывать архивы больше 2 ГиБ. Структура читается
  /// потоково (<see cref="SevenZipArchiveStreamReader"/>), а каждый folder декодируется прямо из
  /// потока по смещению. Общая логика (план, проверки путей/метаданных, откат через журнал стадии,
  /// времена/атрибуты) — в общем ядре <see cref="ExtractHeaderToDirectory"/>; здесь только чтение
  /// header и потоковый декод folder-а. Поддерживает архивы из одиночных LZMA2-folder-ов (наш writer
  /// такие и пишет); прочие формы дают <see cref="SevenZipArchiveDecodeResult.NotSupported"/>.
  /// </summary>
  public static SevenZipArchiveDecodeResult ExtractToDirectoryFromStream(
      Stream archive,
      SevenZipDecodeOptions options,
      string destinationDirectory,
      bool overwrite = false,
      IProgress<SevenZipProgress>? progress = null,
      System.Threading.CancellationToken token = default,
      IProgress<string>? currentFile = null,
      Func<string, bool>? shouldExtract = null)
  {
    ArgumentNullException.ThrowIfNull(archive);
    ArgumentNullException.ThrowIfNull(options);

    if (destinationDirectory is null)
      return SevenZipArchiveDecodeResult.InvalidData;

    // Читаем структуру архива из потока (сигнатура + next-header). Для EncodedHeader материализуется
    // также packed-регион самого заголовка и распакованный заголовок — в пределах действующей
    // политики и с учётом options; packed-данные ФАЙЛОВ не загружаются.
    SevenZipArchiveDecodeResult headerRes = SevenZipArchiveStreamReader.ReadHeader(
        archive, options, out SevenZipHeader header, out long packedBaseOffset);
    if (headerRes != SevenZipArchiveDecodeResult.Ok)
      return headerRes;

    SevenZipStreamsInfo? streamsInfo = header.StreamsInfo;

    // Один держатель на весь архив — словарь LZMA2 folder'ов одного архива переиспользуется
    // между folder'ами (задача ALLOC-P3B). Создаётся до лямбды, поэтому живёт дольше любого
    // folder'а и захватывается в замыкании. При разном размере словаря между folder'ами —
    // новый декодер, держатель запоминает его для следующих folder'ов того же размера.

    var lzma2Holder = new Lzma2DecoderHolder();

    return ExtractHeaderToDirectory(header, options, destinationDirectory, overwrite,
        (folder, routing, folderProgress, tok) =>
        {
          SevenZipFolderDecodeResult r = SevenZipFolderDecoder.DecodeFolderStreamToStream(
              streamsInfo!, archive, packedBaseOffset, folder, options, routing, out long w,
              lzma2Holder, folderProgress, tok);
          return (r, w);
        },
        progress, token, currentFile, shouldExtract);
  }

  private static SevenZipArchiveDecodeResult TryGetFolderFinalOutSize(
    SevenZipFolder folder,
    ulong[] folderUnpackSizes,
    out ulong finalSize)
  {
    finalSize = 0;

    if (folder.NumOutStreams > int.MaxValue)
      return SevenZipArchiveDecodeResult.NotSupported;

    int totalOut = (int)folder.NumOutStreams;

    if (folderUnpackSizes.Length != totalOut)
      return SevenZipArchiveDecodeResult.InvalidData;

    bool[] outUsed = new bool[totalOut];

    for (int i = 0; i < folder.BindPairs.Length; i++)
    {
      ulong outU64 = folder.BindPairs[i].OutIndex;
      if (outU64 > int.MaxValue)
        return SevenZipArchiveDecodeResult.NotSupported;

      int outIndex = (int)outU64;
      if ((uint)outIndex >= (uint)totalOut)
        return SevenZipArchiveDecodeResult.InvalidData;

      outUsed[outIndex] = true;
    }

    int finalOutIndex = -1;
    for (int i = 0; i < totalOut; i++)
    {
      if (!outUsed[i])
      {
        if (finalOutIndex != -1)
          return SevenZipArchiveDecodeResult.NotSupported; // несколько финальных выходов — не наш этап

        finalOutIndex = i;
      }
    }

    if (finalOutIndex < 0)
      return SevenZipArchiveDecodeResult.InvalidData;

    finalSize = folderUnpackSizes[finalOutIndex];
    return SevenZipArchiveDecodeResult.Ok;
  }

  /// <summary>
  /// Вычисляет требуемое свободное место на томе назначения: сумма <c>Size</c> выбранных
  /// не-каталогов из плана. Значения ≤ 0 (недоверенный заголовок) пропускаются;
  /// сумма насыщается до <see cref="long.MaxValue"/>, чтобы переполнение не сделало
  /// проверку молча неэффективной.
  /// </summary>
  /// <remarks>
  /// Выделен в internal static: используется pre-flight-проверкой и напрямую покрывается
  /// unit-тестами (насыщение, фильтр каталогов, пропуск ≤ 0, фильтр selected).
  /// End-to-end-триггер <c>InsufficientSpace</c> для 7z отсутствует: нет шва инъекции
  /// размеров в публичный API, а заполнение диска запрещено.
  /// </remarks>
  internal static long ComputeRequiredSpace(ExtractPlanEntry[] plan, bool[] selected)
  {
    long required = 0;
    for (int i = 0; i < plan.Length; i++)
    {
      if (!selected[i])
        continue;
      if (plan[i].Kind == ExtractEntryKind.Directory)
        continue;

      long size = plan[i].Size;
      if (size <= 0)
        continue;

      required = size > long.MaxValue - required ? long.MaxValue : required + size;
    }
    return required;
  }
}
