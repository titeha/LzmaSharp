namespace Lzma.Core.Zip;

/// <summary>
/// Настройки in-memory чтения ZIP (<see cref="ZipReader.Read(ReadOnlySpan{byte}, ZipReadOptions, out ZipEntry[])"/>).
/// </summary>
public sealed class ZipReadOptions
{
  /// <summary>Настройки по умолчанию: действует текущая политика памяти.</summary>
  public static ZipReadOptions Default { get; } = new();

  private readonly long? _maxUnpackBytes;

  /// <summary>
  /// Абсолютный предел ЗАЯВЛЕННОГО распакованного объёма, байт. Применяется и к сумме по архиву,
  /// и к каждому отдельному элементу. <see langword="null"/> — действующая политика
  /// min(1 ГиБ, max(256 МиБ, 1032 × длина packed-данных)).
  /// </summary>
  /// <remarks>
  /// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Заданное значение ЗАМЕНЯЕТ вычисленный политикой предел на обеих проверках (ветвь усиления
  /// формата Deflate 1032:1 не применяется). Значение должно быть больше нуля.
  /// Опция НЕ снимает guard представимости: элемент, заявивший больше <see cref="int.MaxValue"/>,
  /// отклоняется независимо от неё, потому что массивы индексируются int.
  /// Подъём предела — явный выбор вызывающего: он снимает защиту от неограниченной аллокации по
  /// недоверенному центральному каталогу для этого значения. Значение long.MaxValue фактически
  /// отключает суммарный предел — это явный выбор вызывающего, а не отдельный сентинел «без предела». Потоковое извлечение ZIP
  /// (<c>ZipStreamExtractor</c>) этой политикой не ограничено и в настройке не нуждается.
  /// </remarks>
  public long? MaxUnpackBytes
  {
    get => _maxUnpackBytes;
    init
    {
      if (value is <= 0)
        throw new ArgumentOutOfRangeException(nameof(value), value,
          "Предел распакованного объёма должен быть больше нуля.");

      _maxUnpackBytes = value;
    }
  }
}
