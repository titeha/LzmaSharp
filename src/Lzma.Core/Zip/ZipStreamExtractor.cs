using System.Buffers.Binary;

using Lzma.Core.Checksums;
using Lzma.Core.Deflate;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Zip;

/// <summary>
/// <para>Потоковое извлечение ZIP из seekable-<see cref="Stream"/> на диск, БЕЗ загрузки архива в
/// память.</para>
/// <para>
/// По метаданным из <see cref="ZipStreamReader"/> прыгает к данным каждого члена и пишет его на диск
/// потоком: Store копируется чанками (размер любой), Deflate распаковывается через потоковый
/// <see cref="DeflateDecoder"/> (кольцевое окно). CRC проверяется на лету. Безопасная запись и откат —
/// через общее ядро <see cref="ZipExtractor.ExtractCore"/>.
/// </para>
/// </summary>
public static class ZipStreamExtractor
{
  private const uint LocalFileSignature = 0x04034b50;
  private const int LocalHeaderSize = 30;

  private const ushort MethodStore = 0;
  private const ushort MethodDeflate = 8;

  private const int CopyBufferSize = 1 << 16;

  /// <summary>
  /// Извлекает элементы <paramref name="entries"/> (метаданные из <see cref="ZipStreamReader"/>) из
  /// <paramref name="archive"/> в <paramref name="destinationDirectory"/>, читая данные потоком.
  /// </summary>
  public static ZipExtractResult ExtractToDirectory(
      Stream archive,
      IReadOnlyList<ZipStreamEntry> entries,
      string destinationDirectory,
      bool overwrite = false,
      IProgress<string>? currentFile = null,
      CancellationToken token = default,
      IProgress<SevenZipProgress>? progress = null,
      byte[]? password = null)
  {
    if (archive is null || !archive.CanSeek || !archive.CanRead || entries is null)
      return ZipExtractResult.InvalidData;

    // Итог для процентов — суммарный распакованный размер (папки нулевые).
    // SEC-010: записи могут прийти вручную собранными через публичный API, поэтому накопление
    // контролируется: отрицательный размер и переполнение long дают InvalidData до начала
    // извлечения. Без этой проверки сумма из двух long.MaxValue даёт -2 и уходит знаменателем
    // в SevenZipProgress, а корректный отказ получается лишь случайно — за счёт best-effort
    // проверки свободного места, которая пропускается на UNC и неготовых томах.
    long total = 0;
    for (int i = 0; i < entries.Count; i++)
    {
      if (entries[i].IsDirectory)
        continue;

      long size = entries[i].UncompressedSize;
      if (size < 0 || total > long.MaxValue - size)
        return ZipExtractResult.InvalidData;

      total += size;
    }

    // Накопленный распакованный объём (в «коробке», чтобы делегат мог его наращивать).
    long[] processed = [0];

    return ZipExtractor.ExtractCore(
        entries.Count,
        i => entries[i].Name,
        i => entries[i].IsDirectory,
        (i, stagedPath) => WriteEntry(archive, entries[i], stagedPath, token, progress, total, processed, password),
        destinationDirectory,
        overwrite,
        currentFile,
        token,
        i => entries[i].UncompressedSize);
  }

  // Пишет данные одного члена на диск: seek к данным по локальному заголовку → Store-копия/Deflate-декод
  // (или расшифровка WinZip-AES → декомпрессия для зашифрованных членов).
  private static ZipExtractResult WriteEntry(
      Stream archive, ZipStreamEntry entry, string stagedPath, CancellationToken token,
      IProgress<SevenZipProgress>? progress, long total, long[] processed, byte[]? password)
  {
    // Поля записи могут прийти из вручную собранного списка (публичный API принимает
    // IReadOnlyList<ZipStreamEntry>), поэтому недоверенные значения отклоняются ДО seek и ДО
    // аллокаций: Stream.Position с отрицательным значением бросает ArgumentOutOfRangeException,
    // а сложение двух недоверенных величин переполняет long и пропускает проверку границы.
    long archiveLength = archive.Length;

    if (entry.LocalHeaderOffset < 0 || entry.CompressedSize < 0 || entry.UncompressedSize < 0)
      return ZipExtractResult.InvalidData;

    if (entry.LocalHeaderOffset > archiveLength - LocalHeaderSize)
      return ZipExtractResult.InvalidData;

    // Длины имени/extra берём из ЛОКАЛЬНОГО заголовка (могут отличаться от центрального).
    archive.Position = entry.LocalHeaderOffset;

    Span<byte> local = stackalloc byte[LocalHeaderSize];
    try
    {
      archive.ReadExactly(local);
    }
    catch (EndOfStreamException)
    {
      return ZipExtractResult.InvalidData;
    }

    if (BinaryPrimitives.ReadUInt32LittleEndian(local[..4]) != LocalFileSignature)
      return ZipExtractResult.InvalidData;

    int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(local.Slice(26, 2));
    int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(local.Slice(28, 2));

    // Смещение данных: headerExtra ограничен сверху (30 + 2×65535), поэтому вычитание из длины
    // потока не переполняется; при нехватке запаса возвращаем отказ вместо seek за конец потока.
    long headerExtra = LocalHeaderSize + (long)nameLen + extraLen;
    if (entry.LocalHeaderOffset > archiveLength - headerExtra)
      return ZipExtractResult.InvalidData;

    long dataStart = entry.LocalHeaderOffset + headerExtra;

    if (entry.CompressedSize > archiveLength - dataStart)
      return ZipExtractResult.InvalidData;

    archive.Position = dataStart;

    using var file = new FileStream(StagedExtractionJournal.ToFileSystemPath(stagedPath), FileMode.Create, FileAccess.Write);

    if (entry.IsEncrypted)
      return WriteEncryptedEntry(archive, entry, file, password, progress, total, processed);

    if (entry.Method == MethodStore)
    {
      if (entry.CompressedSize != entry.UncompressedSize)
        return ZipExtractResult.InvalidData;

      return CopyStore(archive, entry, file, token, progress, total, processed);
    }

    if (entry.Method == MethodDeflate)
      return InflateToFile(archive, entry, file, progress, total, processed);

    return ZipExtractResult.InvalidData; // прочие методы отсеяны на чтении каталога
  }

  // Зашифрованный член (WinZip-AES): читаем весь член в память (≤2 ГиБ), расшифровываем (проверка
  // пароля + HMAC), затем декомпрессируем по реальному методу (Store/Deflate) и сверяем CRC (AE-1).
  private static ZipExtractResult WriteEncryptedEntry(
      Stream archive, ZipStreamEntry entry, Stream file, byte[]? password,
      IProgress<SevenZipProgress>? progress, long total, long[] processed)
  {
    if (password is null)
      return ZipExtractResult.WrongPassword; // зашифровано, а пароль не задан

    if (entry.CompressedSize > int.MaxValue)
      return ZipExtractResult.InvalidData; // зашифрованный член > 2 ГиБ пока не поддержан

    byte[] member = new byte[entry.CompressedSize];
    try
    {
      archive.ReadExactly(member, 0, (int)entry.CompressedSize);
    }
    catch (EndOfStreamException)
    {
      return ZipExtractResult.InvalidData;
    }

    WinZipAesDecryptResult dr = WinZipAesMember.TryDecrypt(member, password, entry.AesStrength, out byte[] compressed);
    if (dr == WinZipAesDecryptResult.WrongPassword)
      return ZipExtractResult.WrongPassword;
    if (dr != WinZipAesDecryptResult.Ok)
      return ZipExtractResult.InvalidData; // повреждён (HMAC) / некорректная структура

    // CRC несжатых данных для шифрованных членов НЕ сверяем: целостность гарантирует HMAC (проверен в
    // TryDecrypt), а AE-2 (пишет 7-Zip) вообще хранит CRC=0 в заголовке.
    if (entry.Method == MethodStore)
    {
      if (compressed.Length != entry.UncompressedSize)
        return ZipExtractResult.InvalidData;

      file.Write(compressed, 0, compressed.Length);
      processed[0] += compressed.Length;
      progress?.Report(new SevenZipProgress(processed[0], total));
      return ZipExtractResult.Ok;
    }

    if (entry.Method == MethodDeflate)
    {
      // C7: второй путь вывода (шифрованный член) тоже ограничен поэлементным пределом. Раньше он
      // писал прямо в file, минуя Crc32WriteStream, и сверял длину уже после полного декодирования.
      // CRC здесь не сверяется (целостность даёт HMAC, а AE-2 хранит CRC=0), но обёртка его считает
      // и не использует — это безвредно. Учёт прогресса теперь делает обёртка, поэтому ручной
      // processed[0] += written и progress?.Report(...) убраны, иначе байты считались бы дважды.
      var budget = new ExtractionBudget(entry.UncompressedSize, 1);
      var counted = new Crc32WriteStream(file, progress, total, processed, budget);
      DeflateDecodeResult result;
      long written;
      try
      {
        result = DeflateDecoder.Decode(compressed, counted, deflate64: false, out written);
      }
      catch (OutputLimitExceededException)
      {
        return ZipExtractResult.InvalidData;
      }

      if (result != DeflateDecodeResult.Ok || written != entry.UncompressedSize)
        return ZipExtractResult.InvalidData;

      return ZipExtractResult.Ok;
    }

    return ZipExtractResult.InvalidData;
  }

  // Store: копирует CompressedSize байт архив→файл чанками, считая CRC и репортя прогресс.
  private static ZipExtractResult CopyStore(
      Stream archive, ZipStreamEntry entry, Stream file, CancellationToken token,
      IProgress<SevenZipProgress>? progress, long total, long[] processed)
  {
    byte[] buffer = new byte[CopyBufferSize];
    long remaining = entry.CompressedSize;
    uint crc = Crc32.InitialState;

    while (remaining > 0)
    {
      token.ThrowIfCancellationRequested();

      int want = (int)Math.Min(remaining, buffer.Length);
      int read = archive.Read(buffer, 0, want);
      if (read <= 0)
        return ZipExtractResult.InvalidData;

      crc = Crc32.Update(crc, buffer.AsSpan(0, read));
      file.Write(buffer, 0, read);
      remaining -= read;

      processed[0] += read;
      progress?.Report(new SevenZipProgress(processed[0], total));
    }

    return Crc32.Finalize(crc) == entry.Crc ? ZipExtractResult.Ok : ZipExtractResult.InvalidData;
  }

  // Deflate: читает сжатый член в память (≤2 ГиБ) и распаковывает потоково в файл через кольцевое окно.
  private static ZipExtractResult InflateToFile(
      Stream archive, ZipStreamEntry entry, Stream file,
      IProgress<SevenZipProgress>? progress, long total, long[] processed)
  {
    // Потоковый ВХОД: читаем ровно CompressedSize байт прямо из архива (позиция уже на начале данных),
    // выход пишем через окно. Ни сжатые, ни распакованные данные целиком в памяти не держим → член
    // произвольного размера (кроме зашифрованного WinZip-AES — там предел 2 ГиБ, см. :146).
    // C7: поэлементный предел — фактический вывод не может превысить заявленный размер элемента.
    var budget = new ExtractionBudget(entry.UncompressedSize, 1);
    var crcStream = new Crc32WriteStream(file, progress, total, processed, budget);
    DeflateDecodeResult result;
    long written;
    try
    {
      result = DeflateDecoder.Decode(archive, entry.CompressedSize, crcStream, deflate64: false, out written);
    }
    catch (EndOfStreamException)
    {
      return ZipExtractResult.InvalidData;
    }
    catch (OutputLimitExceededException)
    {
      // C7: вывод превысил заявленный размер — отказ, декодер прерван, лишнее на диск не попало.
      return ZipExtractResult.InvalidData;
    }

    if (result != DeflateDecodeResult.Ok || written != entry.UncompressedSize)
      return ZipExtractResult.InvalidData;

    return crcStream.CurrentCrc == entry.Crc ? ZipExtractResult.Ok : ZipExtractResult.InvalidData;
  }

  // C7: фактический вывод элемента превысил заявленный размер. Исключение прерывает
  // DeflateDecoder.Decode изнутри write-колбэка (иначе декодер продолжал бы жечь CPU после отказа)
  // и перехватывается в InflateToFile/WriteEncryptedEntry с переводом в InvalidData.
  // Тип приватный, наружу из публичного API не уходит.
  private sealed class OutputLimitExceededException : Exception;

  // Write-through поток: считает CRC-32 записываемых байт, репортит прогресс и передаёт их дальше.
  private sealed class Crc32WriteStream(
      Stream inner, IProgress<SevenZipProgress>? progress, long total, long[] processed,
      ExtractionBudget budget) : Stream
  {
    private uint _state = Crc32.InitialState;

    public uint CurrentCrc => Crc32.Finalize(_state);

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count)
    {
      // C7: учёт «всё или ничего» ДО записи: чанк, превышающий остаток заявленного размера,
      // отклоняется целиком, поэтому на диск не попадает больше заявленного.
      if (!budget.TryWrite(count))
        throw new OutputLimitExceededException();

      _state = Crc32.Update(_state, buffer.AsSpan(offset, count));
      inner.Write(buffer, offset, count);
      Report(count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
      // C7: тот же учёт «всё или ничего» для overload по Span.
      if (!budget.TryWrite(buffer.Length))
        throw new OutputLimitExceededException();

      _state = Crc32.Update(_state, buffer);
      inner.Write(buffer);
      Report(buffer.Length);
    }

    private void Report(int count)
    {
      processed[0] += count;
      progress?.Report(new SevenZipProgress(processed[0], total));
    }

    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
  }
}
