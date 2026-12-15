namespace Lzma.Ui.Models;

/// <summary>
/// Человекочитаемое форматирование размера в байтах (Б/КБ/МБ/ГБ/ТБ). Общий хелпер,
/// чтобы не дублировать логику между списком содержимого и счётчиком сканирования.
/// </summary>
public static class ByteSizeFormat
{
  private static readonly string[] Units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];

  /// <summary>Форматирует размер: целые байты для &lt; 1 КБ, иначе одна десятичная и единица.</summary>
  /// <remarks>
  /// <see cref="long.MaxValue"/> — не реальный размер, а насыщение знаменателя прогресса (шаг C2b:
  /// сумма заявленных объёмов не может стать отрицательной). Показывать «8388608 ТБ» было бы
  /// выдуманным объёмом, поэтому выводится «неизвестно» (находка m7 ревью ветки).
  /// </remarks>
  public static string Format(long bytes)
  {
    if (bytes == long.MaxValue)
      return "неизвестно";

    double value = bytes;
    int unit = 0;

    while (value >= 1024 && unit < Units.Length - 1)
    {
      value /= 1024;
      unit++;
    }

    return unit == 0
        ? $"{bytes} {Units[unit]}"
        : $"{value:0.#} {Units[unit]}";
  }
}
