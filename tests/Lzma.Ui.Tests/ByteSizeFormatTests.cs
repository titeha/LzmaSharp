using Lzma.Ui.Models;

namespace Lzma.Ui.Tests;

/// <summary>
/// m7 (branch review): long.MaxValue is the saturation sentinel of the progress denominator (C2b),
/// not a real size. Formatting it as "8388608 ТБ" would invent a volume, so the helper must report
/// that the size is unknown. Ordinary values keep their previous formatting.
/// </summary>
public sealed class ByteSizeFormatTests
{
  [Fact]
  public void Format_LongMaxValue_ReportsUnknownInsteadOfInventingVolume()
  {
    Assert.Equal("неизвестно", ByteSizeFormat.Format(long.MaxValue));
  }

  // The sentinel is exact: a value one below it is still a (huge but) real number and must not be
  // swallowed by the unknown-size branch.
  [Fact]
  public void Format_LongMaxValueMinusOne_StillFormats()
  {
    string text = ByteSizeFormat.Format(long.MaxValue - 1);

    Assert.NotEqual("неизвестно", text);
    Assert.EndsWith("ТБ", text);
  }

  [Theory]
  [InlineData(0L, "0 Б")]
  [InlineData(512L, "512 Б")]
  [InlineData(1024L, "1 КБ")]
  [InlineData(1048576L, "1 МБ")]
  [InlineData(1073741824L, "1 ГБ")]
  public void Format_OrdinaryValues_Unchanged(long bytes, string expected)
  {
    Assert.Equal(expected, ByteSizeFormat.Format(bytes));
  }
}
