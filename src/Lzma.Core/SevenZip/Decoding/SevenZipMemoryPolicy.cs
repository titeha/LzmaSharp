namespace Lzma.Core.SevenZip;

/// <summary>
/// Политика памяти для in-memory маршрута декодирования folder'а 7z (RES-002).
/// Предел выводится из длины переданного packed-слайса: сумма заявленных распакованных размеров
/// потоков одного folder'а не может превышать max(Floor, packedLength * Amplification), но и не
/// больше Cap. Floor нужен потому, что легитимные архивы бывают исключительно сжимаемыми
/// (в fixture проекта: 70 МиБ из ~450 байт, то есть усиление ~240 000×).
/// Cap ограничивает заявленный распакованный объём ОДНОГО folder'а, а не пик памяти операции:
/// размер словаря LZMA и memSize PPMd этой политикой не ограничиваются (отдельный шаг C5),
/// а результат in-memory декодирования архива накапливается по folder'ам.
/// В основном маршруте packedLength — длина packed-региона архива, поэтому ветвь усиления
/// действует только при packedLength &lt; Cap / Amplification (1 048 576 байт), а при большей
/// длине предел равен Cap. Значения по умолчанию; поднимаются публичными опциями (шаг C10).
/// </summary>
internal static class SevenZipMemoryPolicy
{
  /// <summary>Нижняя планка предела: 256 МиБ (прецедент SolidWaveMemoryBudget в writer'е).</summary>
  internal const long FloorBytes = 256L << 20;

  /// <summary>Верхняя планка предела: 1 ГиБ на распакованный объём folder'а.</summary>
  internal const long CapBytes = 1L << 30;

  /// <summary>
  /// Предел размера одного буфера кодека: словарь LZMA/LZMA2 и память модели PPMd.
  /// В отличие от <see cref="CapBytes"/> не зависит от длины packed-данных и не имеет нижней
  /// планки: размер словаря и memSize задаются свойствами кодека в заголовке и не связаны
  /// с объёмом архива. Значение утверждено владельцем 2026-10-27.
  /// </summary>
  internal const long MaxCodecBufferBytes = 1L << 30;

  /// <summary>Допустимое усиление относительно длины packed-данных.</summary>
  internal const long Amplification = 1024L;

  /// <summary>
  /// Предел in-memory распаковки для packed-данных указанной длины (в байтах).
  /// </summary>
  /// <param name="packedLength">Длина packed-данных, от которой считается усиление.</param>
  /// <param name="amplification">
  /// Допустимое усиление. По умолчанию — <see cref="Amplification"/> (1024), то есть поведение
  /// существующих вызовов не меняется. Вызывающий может передать границу, производную от формата:
  /// например, для Deflate это 1032 (SEC-014b), потому что общее значение 1024 оказалось ниже
  /// инварианта формата и отказывало легитимным архивам с максимально сжимаемым содержимым.
  /// </param>
  internal static long GetMaxUnpackBytes(long packedLength, long amplification = Amplification)
  {
    if (packedLength < 0)
      packedLength = 0;

    if (amplification <= 0)
      amplification = Amplification;

    // Насыщение вместо переполнения: при packedLength >= Cap/amplification предел равен Cap.
    long byAmplification = packedLength >= CapBytes / amplification
      ? CapBytes
      : packedLength * amplification;

    long limit = byAmplification > FloorBytes ? byAmplification : FloorBytes;
    return limit > CapBytes ? CapBytes : limit;
  }

  /// <summary>
  /// C10: предел заявленного распакованного объёма folder'а с учётом явной опции вызывающего.
  /// null в опции — действующая политика; заданное значение ЗАМЕНЯЕТ вычисленный предел
  /// (ветвь усиления не применяется).
  /// </summary>
  internal static long ResolveMaxUnpackBytes(long packedLength, SevenZipDecodeOptions options)
    => options.MaxInMemoryFolderUnpackBytes ?? GetMaxUnpackBytes(packedLength);

  /// <summary>
  /// C10: предел одной аллокации буфера кодека с учётом явной опции вызывающего.
  /// null в опции — действующая политика (1 ГиБ). Подключается к точкам проверки в C10a3.
  /// </summary>
  internal static long ResolveMaxCodecBufferBytes(SevenZipDecodeOptions options)
    => options.MaxCodecBufferBytes ?? MaxCodecBufferBytes;
}
