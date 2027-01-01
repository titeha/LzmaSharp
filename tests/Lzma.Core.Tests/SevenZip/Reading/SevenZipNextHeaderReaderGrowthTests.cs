using System.Reflection;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

/// <summary>
/// Регресс-тесты для геометрического роста физического буфера в
/// <see cref="SevenZipNextHeaderReader.EnsureCapacity"/> (AUDIT15-R4 / M-A2-1).
///
/// Дефект: при <c>buffer.Length &gt;= 2^30</c> выражение <c>buffer.Length * 2</c> переполнялось
/// в <c>int</c> и уходило в отрицательное, поэтому рост становился линейным (копия всего буфера
/// на каждый чанк, O(n^2)). Здесь проверяем, что рост снова геометрический и уходит в «полку»
/// только из-за пола <c>_growFloor</c>, а не из-за переполнения.
/// </summary>
public sealed class SevenZipNextHeaderReaderGrowthTests
{
  // 2^30 = 1 GiB — ровно граница, на которой (long)удвоение ещё не переполняется, а int-удвоение
  // уже уходит в отрицательное. Массив выделяется один раз и переиспользуется между вызовами.
  private const int OverflowBoundary = 1 << 30;

  // 1,5 GiB — ниже жёсткого предела .NET на одиночный массив (~2 ГБ), но выше удвоения 1 ГиБ,
  // поэтому после правки буфер «упирается» в target (геометрия + clamp), а не в лимит процесса.
  private const int GrowthTarget = 3 * (1 << 29);

  private static readonly MethodInfo EnsureCapacity = typeof(SevenZipNextHeaderReader)
      .GetMethod("EnsureCapacity", BindingFlags.NonPublic | BindingFlags.Static)
  ?? throw new InvalidOperationException("Приватный EnsureCapacity недоступен для отражения.");

  /// <summary>Вызывает <c>EnsureCapacity(ref, required, target)</c> через отражение и возвращает
  /// физический размер буфера после вызова (ref-параметр отражение возвращает в первый аргумент).</summary>
  private static int EnsureCapacityResize(ref byte[] buffer, int required, int target)
  {
    var args = new object?[] { buffer, required, target };
    EnsureCapacity.Invoke(null, args);
    buffer = (byte[]?)args[0] ?? throw new InvalidOperationException("EnsureCapacity не вернул массив.");
    return buffer.Length;
  }

  /// <summary>
  /// Рост выше 1 GiB: после пересечения 2^30 следующий resize должен скачком увеличить буфер
  /// геометрически (в ~2 раза, с оговоркой на clamp до target), а не вырасти на размер чанка.
  /// До правки тест падает: буфер растёт на 64 KiB (линейно), а не в ~2 раза.
  /// </summary>
  [Fact]
  public void EnsureCapacity_ПереходЧерез2GiB_КроитГеометрически_АНеЛинейно()
  {
    // Один реальный буфер в 1 GiB, переиспользуем его между прогонами до/после правки.
    byte[] buffer = new byte[OverflowBoundary];
    int before = buffer.Length;
    Assert.Equal(OverflowBoundary, before);

    // Чанк чуть больше границы — то, что реально «проглатывает» декодер на этом отрезке.
    int required = OverflowBoundary + (64 * 1024);
    int target = GrowthTarget;

    int after = EnsureCapacityResize(ref buffer, required, target);

    // Геометрический рост: буфер вырос минимум на половину своего размера (при линейном — на 64 KiB).
    Assert.True(
      after - before >= (before >> 1),
      $"Ожидался геометрический рост (мин +{before >> 1} Б), фактически +{after - before} Б.");

    // При target == int.MaxValue удвоение в long даёт 2^31, которое ограничено (clamp) до
    // int.MaxValue, поэтому физический буфер становится ровно равным target.
    Assert.Equal(GrowthTarget, after);

    // Инварианты контракта.
    Assert.True(after >= required);
    Assert.True(after <= target);
  }

  /// <summary>Полный объем на вход: из пустого буфера в один вызов выделяется ровно нужный размер.</summary>
  [Fact]
  public void EnsureCapacity_FeedAll_РовноНужныйРазмер()
  {
    foreach (int size in new[] { 1, 64 * 1024 - 1, 64 * 1024, 64 * 1024 + 1, 1 << 20, 1 << 24 })
    {
      byte[] buffer = [];
      int after = EnsureCapacityResize(ref buffer, size, size);
      Assert.Equal(size, after);
    }
  }

  /// <summary>Малые объёмы: пол <c>_growFloor</c> соблюдается, число переразбиений логарифмическое.</summary>
  [Fact]
  public void EnsureCapacity_МалыеОбъёмы_ПереразбенийЛогарифмическое()
  {
    const int finalTarget = 1 << 20; // 1 MiB
    const int chunk = 64 * 1024;     // как у декодера: чанками по _growFloor

    byte[] buffer = [];
    int resizes = 0;
    int filled = 0;

    while (filled < finalTarget)
    {
      int beforeLength = buffer.Length;
      int required = filled + chunk;
      int afterLength = EnsureCapacityResize(ref buffer, required, finalTarget);
      if (afterLength != beforeLength)
        resizes++;
      filled = Math.Min(finalTarget, filled + chunk);
    }

    // Геометрический рост 0 -> 1 MiB с полом 64 KiB: ожидаем единичный порядок переразбиений,
    // а не линейное число (finalTarget / chunk == 16 «плохих» переразбиений).
    Assert.True(
      resizes <= 8,
      $"Ожидалось <= 8 переразбиений (геометрия), фактически {resizes}.");

    // Финальный буфер вмещает цель и не превышает её.
    Assert.Equal(finalTarget, buffer.Length);
  }

  /// <summary>Граница <c>target</c>: <c>newSize</c> никогда не превышает <c>target</c> и не меньше <c>required</c>.</summary>
  [Fact]
  public void EnsureCapacity_ГраницаTarget_НикогдаНеВыходитЗаПредел()
  {
    // (required, target) с required <= target — как у декодера.
    var cases = new List<(int required, int target)>
    {
      (0, 0),
      (1, 1),
      (5, 64 * 1024),
      (64 * 1024, 64 * 1024),
      (1000, 4096),
      (1 << 30, int.MaxValue),
    };

    foreach (var caseItem in cases)
    {
      byte[] buffer = [];
      int after = EnsureCapacityResize(ref buffer, caseItem.required, caseItem.target);
      Assert.True(after <= caseItem.target, $"newSize ({after}) не должен превышать target ({caseItem.target}).");
      if (caseItem.required <= caseItem.target)
        Assert.True(after >= caseItem.required, $"newSize ({after}) не должен быть меньше required ({caseItem.required}).");
    }
  }
}
