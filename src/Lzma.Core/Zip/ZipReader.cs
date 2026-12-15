using System.Buffers.Binary;
using System.Text;

using Lzma.Core.Checksums;
using Lzma.Core.Deflate;

namespace Lzma.Core.Zip;

/// <summary>
/// <para>Читатель ZIP-архивов (PKZIP APPNOTE), без unsafe.</para>
/// <para>
/// Разбирает End Of Central Directory, центральный каталог и локальные заголовки, затем
/// распаковывает данные методами Store (0) и Deflate (8) собственными реализациями и
/// проверяет CRC-32. ZIP64, шифрование и прочие методы пока возвращают <c>NotSupported</c>.
/// </para>
/// </summary>
public static class ZipReader
{
  private const uint EocdSignature = 0x06054b50;
  private const uint CentralFileSignature = 0x02014b50;
  private const uint LocalFileSignature = 0x04034b50;

  private const int MethodStore = 0;
  private const int MethodDeflate = 8;

  private const ushort FlagEncrypted = 1 << 0;
  private const ushort FlagUtf8 = 1 << 11;

  private const uint Zip64Sentinel32 = 0xFFFFFFFF;
  private const ushort Zip64Sentinel16 = 0xFFFF;

  // SEC-014b: максимальное усиление Deflate ограничено самим форматом и составляет примерно
  // 1032:1, поэтому для ZIP применяется эта граница, а не общая константа политики 1024:
  // значение 1024 отказывало легитимным архивам с максимально сжимаемым содержимым (нули,
  // разреженные данные). Прогон: 260 МиБ нулей → compSize 265 029 Б, ratio 1028,7:1.
  private const long DeflateMaxAmplification = 1032;

  /// <inheritdoc cref="Read(ReadOnlySpan{byte}, ZipReadOptions, out ZipEntry[])"/>
  /// <remarks>Действует политика памяти по умолчанию (<see cref="ZipReadOptions.Default"/>).</remarks>
  public static ZipReadResult Read(ReadOnlySpan<byte> archive, out ZipEntry[] entries)
    => Read(archive, ZipReadOptions.Default, out entries);

  /// <summary>
  /// Читает ZIP-архив в набор распакованных элементов.
  /// </summary>
  public static ZipReadResult Read(ReadOnlySpan<byte> archive, ZipReadOptions options, out ZipEntry[] entries)
  {
    ArgumentNullException.ThrowIfNull(options);
    entries = [];

    if (!TryFindEocd(archive, out int eocd))
      return ZipReadResult.InvalidData;

    ushort totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(eocd + 10, 2));
    uint cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(eocd + 16, 4));

    // ZIP64 пока не поддержан.
    if (totalEntries == Zip64Sentinel16 || cdOffset == Zip64Sentinel32)
      return ZipReadResult.NotSupported;

    if (cdOffset > (uint)archive.Length)
      return ZipReadResult.InvalidData;

    var list = new List<ZipEntry>(totalEntries);
    int pos = (int)cdOffset;

    // SEC-017: суммарный заявленный объём всех элементов проверяем ДО распаковки. Поэлементной
    // проверки SEC-014 недостаточно: у предела есть нижняя планка 256 МиБ, поэтому архив с большим
    // числом маленьких элементов накапливал гигабайты содержимого в памяти, хотя каждый элемент
    // проходил свою проверку. Предел — тот же метод политики с той же границей формата Deflate,
    // поэтому корректный архив (u ≤ 1032 × c по каждому элементу, для Store u = c) отказ не
    // получает вплоть до верхней планки CapBytes (1 ГиБ) — см. утверждённое владельцем изменение
    // поведения. Отказ здесь бесплатный: ни аллокаций, ни работы декодера ещё не было.
    SumDeclaredSizes(archive, pos, totalEntries, out long packedTotal, out long declaredTotal);

    // SEC-017b: packed-данные физически лежат внутри архива, поэтому их сумма не может превышать
    // длину архива. Без этого ограничения поддельный compSize в центральном каталоге (реальных данных
    // нет) поднимает планку предела до Cap: планка выводится из packedTotal, и запись, которую основной
    // цикл позже отклонит через TryReadLocalData, успевает пропустить сумму через предварительный
    // проход — предшествующие элементы получают аллокации. Для легитимного архива сумма всегда
    // ≤ длины архива, поэтому ограничение здесь — no-op и поведение по умолчанию не меняется.
    // Клампим на месте вызова, а не внутри SumDeclaredSizes: метод возвращает накопленное и при
    // раннем выходе на неразобранной записи, и ограничение должно действовать на всех путях.
    if (packedTotal > archive.Length)
      packedTotal = archive.Length;

    // SEC-017 (см. выше): предел заменяется на явное значение опции, если оно задано.
    if (declaredTotal > (options.MaxUnpackBytes ?? Lzma.Core.SevenZip.SevenZipMemoryPolicy.GetMaxUnpackBytes(packedTotal, DeflateMaxAmplification)))
      return ZipReadResult.NotSupported;

    for (int i = 0; i < totalEntries; i++)
    {
      if (pos + 46 > archive.Length || BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos, 4)) != CentralFileSignature)
        return ZipReadResult.InvalidData;

      ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 8, 2));
      ushort method = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 10, 2));
      uint crc = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos + 16, 4));
      uint compSize = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos + 20, 4));
      uint uncompSize = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos + 24, 4));
      int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 28, 2));
      int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 30, 2));
      int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 32, 2));
      uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos + 42, 4));

      if ((flags & FlagEncrypted) != 0)
        return ZipReadResult.NotSupported;

      if (compSize == Zip64Sentinel32 || uncompSize == Zip64Sentinel32 || localOffset == Zip64Sentinel32)
        return ZipReadResult.NotSupported;

      if (pos + 46 + nameLen > archive.Length)
        return ZipReadResult.InvalidData;

      string name = DecodeName(archive.Slice(pos + 46, nameLen), flags);
      pos += 46 + nameLen + extraLen + commentLen;

      bool isDirectory = name.EndsWith('/');

      if (isDirectory)
      {
        list.Add(new ZipEntry(name, [], IsDirectory: true));
        continue;
      }

      if (!TryReadLocalData(archive, localOffset, compSize, out ReadOnlySpan<byte> compressed))
        return ZipReadResult.InvalidData;

      byte[] content;
      if (method == MethodStore)
      {
        if (compSize != uncompSize)
          return ZipReadResult.InvalidData;

        content = compressed.ToArray();
      }
      else if (method == MethodDeflate)
      {
        // SEC-014: uncompSize приходит из центрального каталога и никак не связан с длиной входа,
        // поэтому new byte[uncompSize] выделял до 4 ГиБ на файле в сотню байт, а при значении
        // больше int.MaxValue давал OverflowException наружу из публичного API. Отказываем до
        // аллокации. Предел — та же утверждённая владельцем политика усиления, что и для in-memory
        // распаковки folder'а 7z (256 МиБ / 1024× / 1 ГиБ): для Deflate усиление взято по
        // границе формата (1032:1) вместо общей константы 1024, иначе легитимный максимально
        // сжимаемый архив получал отказ. Новых чисел не вводим. compSize уже ограничена длиной
        // архива проверкой в TryReadLocalData.
        if (uncompSize > int.MaxValue)
          return ZipReadResult.NotSupported;

        if (uncompSize > (options.MaxUnpackBytes ?? Lzma.Core.SevenZip.SevenZipMemoryPolicy.GetMaxUnpackBytes(compSize, DeflateMaxAmplification)))
          return ZipReadResult.NotSupported;

        content = new byte[uncompSize];
        DeflateDecodeResult dr = DeflateDecoder.Decode(compressed, content, out _, out int written);
        if (dr != DeflateDecodeResult.Ok || written != uncompSize)
          return ZipReadResult.InvalidData;
      }
      else
      {
        return ZipReadResult.NotSupported;
      }

      if (Crc32.Compute(content) != crc)
        return ZipReadResult.InvalidData;

      list.Add(new ZipEntry(name, content, IsDirectory: false));
    }

    entries = [.. list];
    return ZipReadResult.Ok;
  }

  /// <summary>
  /// SEC-017: предварительный проход по записям центрального каталога без распаковки — считаем
  /// суммарную длину packed-данных и суммарный заявленный распакованный объём, чтобы отказ по
  /// суммарному объёму наступал до любых аллокаций и до любой работы декодера.
  /// Проход останавливается на первой записи, которую не удалось разобрать, и оставляет то, что
  /// уже накоплено: накопленная сумма является нижней оценкой реального объёма, поэтому архив с
  /// завышенными размерами всё равно будет отклонён, а структурные ошибки основной цикл
  /// классифицирует сам своими кодами. Записи каталогов не учитываются: содержимого у них нет, и
  /// основной цикл их пропускает. При изменении разбора записи центрального каталога править ОБА
  /// места — этот метод и основной цикл <see cref="Read(ReadOnlySpan{byte}, out ZipEntry[])"/>.
  /// </summary>
  private static void SumDeclaredSizes(
      ReadOnlySpan<byte> archive, int pos, int totalEntries, out long packedTotal, out long declaredTotal)
  {
    packedTotal = 0;
    declaredTotal = 0;

    for (int i = 0; i < totalEntries; i++)
    {
      if (pos + 46 > archive.Length
          || BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos, 4)) != CentralFileSignature)
        return;

      uint compSize = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos + 20, 4));
      uint uncompSize = BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(pos + 24, 4));
      int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 28, 2));
      int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 30, 2));
      int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(pos + 32, 2));

      if (pos + 46 + nameLen > archive.Length)
        return;

      // Запись каталога: имя заканчивается на '/'. Байт имени смотрим напрямую, без декодирования:
      // и в UTF-8, и в OEM кодировке символ '/' — это один и тот же байт 0x2F.
      bool isDirectory = nameLen > 0 && archive[pos + 46 + nameLen - 1] == (byte)'/';

      if (!isDirectory)
      {
        // Насыщение вместо переполнения: заявленные размеры недоверенные (приём из шагов C2 и C2b).
        packedTotal = compSize > long.MaxValue - packedTotal ? long.MaxValue : packedTotal + compSize;
        declaredTotal = uncompSize > long.MaxValue - declaredTotal ? long.MaxValue : declaredTotal + uncompSize;
      }

      pos += 46 + nameLen + extraLen + commentLen;
    }
  }

  /// <summary>
  /// По смещению локального заголовка находит начало данных и вырезает compressed-поток.
  /// </summary>
  private static bool TryReadLocalData(ReadOnlySpan<byte> archive, uint localOffset, uint compSize, out ReadOnlySpan<byte> compressed)
  {
    compressed = default;

    int lh = (int)localOffset;
    if (lh < 0 || lh + 30 > archive.Length || BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(lh, 4)) != LocalFileSignature)
      return false;

    int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(lh + 26, 2));
    int extraLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(lh + 28, 2));
    long dataStart = (long)lh + 30 + nameLen + extraLen;

    if (dataStart + compSize > archive.Length)
      return false;

    compressed = archive.Slice((int)dataStart, (int)compSize);
    return true;
  }

  /// <summary>
  /// Ищет End Of Central Directory, сканируя с конца (с учётом комментария до 64 КБ).
  /// </summary>
  private static bool TryFindEocd(ReadOnlySpan<byte> archive, out int position)
  {
    position = -1;

    if (archive.Length < 22)
      return false;

    int minPos = Math.Max(0, archive.Length - 22 - 0xFFFF);

    for (int p = archive.Length - 22; p >= minPos; p--)
    {
      if (BinaryPrimitives.ReadUInt32LittleEndian(archive.Slice(p, 4)) != EocdSignature)
        continue;

      // Длина комментария должна совпадать с остатком до конца файла.
      int commentLen = BinaryPrimitives.ReadUInt16LittleEndian(archive.Slice(p + 20, 2));
      if (p + 22 + commentLen == archive.Length)
      {
        position = p;
        return true;
      }
    }

    return false;
  }

  private static string DecodeName(ReadOnlySpan<byte> raw, ushort flags)
  {
    // Bit 11 => UTF-8; иначе исторически CP437. Для имён файлов Latin1 даёт корректный,
    // обратимый результат для ASCII (а большинство имён ASCII).
    Encoding encoding = (flags & FlagUtf8) != 0 ? Encoding.UTF8 : Encoding.Latin1;
    return encoding.GetString(raw).Replace('\\', '/');
  }
}
