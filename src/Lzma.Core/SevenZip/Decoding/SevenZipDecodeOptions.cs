namespace Lzma.Core.SevenZip;

/// <summary>
/// Настройки декодирования 7z.
/// </summary>
public sealed class SevenZipDecodeOptions
{
  /// <summary>
  /// Настройки декодирования по умолчанию.
  /// </summary>
  public static SevenZipDecodeOptions Default { get; } = new();

  /// <summary>
  /// Парольный материал для зашифрованных 7z-сценариев.
  /// </summary>
  /// <remarks>
  /// Объект настроек не владеет паролем и не вызывает <see cref="IDisposable.Dispose"/>.
  /// Ответственность за время жизни пароля остаётся у вызывающего кода.
  /// </remarks>
  public SevenZipPassword? Password { get; init; }

  /// <summary>
  /// Возвращает значение, показывающее, передан ли пароль.
  /// </summary>
  public bool HasPassword => Password is not null;

  /// <summary>
  /// Создаёт настройки декодирования с паролем.
  /// </summary>
  public static SevenZipDecodeOptions WithPassword(SevenZipPassword password)
  {
    ArgumentNullException.ThrowIfNull(password);

    return new SevenZipDecodeOptions
    {
      Password = password,
    };
  }

  /// <summary>
  /// Добавляет пароль к существующим настройкам, сохраняя ВСЕ остальные их свойства.
  /// </summary>
  /// <remarks>
  /// <para>
  /// В отличие от <see cref="WithPassword(SevenZipPassword)"/>, не отбрасывает заданные пределы:
  /// публичная перегрузка создаёт настройки только с паролем, а маршрутам, принимающим и пароль,
  /// и настройки, нужно сохранить поднятые вызывающим пределы.
  /// </para>
  /// <para>
  /// Копирование свойств живёт именно здесь, рядом с фабричным методом, а не в вызывающих маршрутах:
  /// при добавлении нового свойства в этот тип оно должно копироваться в одном месте. Тест
  /// <c>WithPasswordOverOptions_CopiesEveryPublicInitPropertyExceptPassword</c> обходит весь публичный
  /// init-набор отражением и падает, если новое свойство не скопировано или его тип не поддержан.
  /// </para>
  /// <para>
  /// Если пароль задан и параметром, и в <paramref name="source"/>, бросается
  /// <see cref="ArgumentException"/>: молчаливый приоритет одного из них дал бы тихо неверный пароль.
  /// </para>
  /// </remarks>
  internal static SevenZipDecodeOptions WithPassword(SevenZipDecodeOptions source, SevenZipPassword password)
  {
    ArgumentNullException.ThrowIfNull(source);
    ArgumentNullException.ThrowIfNull(password);

    if (source.HasPassword)
      throw new ArgumentException(
          "Пароль задан дважды: и параметром password, и в SevenZipDecodeOptions.Password.",
          nameof(password));

    return new SevenZipDecodeOptions
    {
      Password = password,
      MaxCodecBufferBytes = source.MaxCodecBufferBytes,
      MaxInMemoryFolderUnpackBytes = source.MaxInMemoryFolderUnpackBytes,
    };
  }

  private readonly long? _maxCodecBufferBytes;

  /// <summary>
  /// Предел одной аллокации буфера кодека (словарь LZMA/LZMA2, память модели PPMd), байт.
  /// <see langword="null"/> — действующая политика (1 ГиБ).
  /// </summary>
  /// <remarks>
  /// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Значение должно быть больше нуля и не больше <see cref="int.MaxValue"/> (массивы индексируются
  /// int). Восстанавливаются словари в диапазоне (1 ГиБ, 2 ГиБ): словарь 2 ГиБ и больше отклоняется
  /// независимо от этой опции guard'ом представимости, потому что массивы индексируются int.
  /// Подъём предела — явный выбор вызывающего: он снимает защиту от неограниченной аллокации по
  /// недоверенному заголовку для этого значения. Наибольшее задаваемое значение — int.MaxValue
  /// (2 ГиБ − 1), поэтому «поднять до 2 ГиБ» выразить нельзя: словарь 2 ГиБ и больше отклоняется
  /// guard'ом представимости независимо от опции.
  /// </remarks>
  public long? MaxCodecBufferBytes
  {
    get => _maxCodecBufferBytes;
    init
    {
      if (value is <= 0 or > int.MaxValue)
        throw new ArgumentOutOfRangeException(nameof(value), value,
          "Предел буфера кодека должен быть больше нуля и не больше int.MaxValue.");

      _maxCodecBufferBytes = value;
    }
  }

  private readonly long? _maxInMemoryFolderUnpackBytes;

  /// <summary>
  /// Предел суммарного ЗАЯВЛЕННОГО распакованного объёма одного folder'а в in-memory маршруте, байт.
  /// <see langword="null"/> — действующая политика min(1 ГиБ, max(256 МиБ, 1024 × длина packed-слайса)).
  /// </summary>
  /// <remarks>
  /// Если легитимный большой архив возвращает <c>NotSupported</c>, поднимите этот предел явным числом.
  /// Заданное значение ЗАМЕНЯЕТ вычисленный политикой предел (ветвь усиления не применяется).
  /// Значение должно быть больше нуля. Опция не снимает двух других границ: отдельный поток
  /// по-прежнему ограничен представимостью в int, а in-memory вывод накапливается по folder'ам.
  /// Подъём предела — явный выбор вызывающего и снимает соответствующую защиту для этого значения.
  /// Значение long.MaxValue фактически отключает суммарный предел — это явный выбор вызывающего,
  /// а не отдельный сентинел «без предела».
  /// На потоковом маршруте <c>SevenZipArchiveStreamReader</c> это значение также ограничивает размер
  /// packed-региона сжатого заголовка (<c>EncodedHeader</c>), который материализуется в памяти до его
  /// декодирования; отказ — <c>NotSupported</c> до аллокации. Значение long.MaxValue снимает и это
  /// ограничение (остаётся guard представимости int для размера массива).
  /// </remarks>
  public long? MaxInMemoryFolderUnpackBytes
  {
    get => _maxInMemoryFolderUnpackBytes;
    init
    {
      if (value is <= 0)
        throw new ArgumentOutOfRangeException(nameof(value), value,
          "Предел распакованного объёма folder'а должен быть больше нуля.");

      _maxInMemoryFolderUnpackBytes = value;
    }
  }
}
