using System;
using System.Linq;
using System.Reflection;
using Lzma.Core.SevenZip;

namespace Lzma.Core.Tests.SevenZip;

public sealed class SevenZipDecodeOptionsTests
{
  [Fact]
  public void Default_НеСодержитПароль()
  {
    SevenZipDecodeOptions options = SevenZipDecodeOptions.Default;

    Assert.False(options.HasPassword);
    Assert.Null(options.Password);
  }

  [Fact]
  public void WithPassword_СохраняетПереданныйПароль()
  {
    using SevenZipPassword password = SevenZipPassword.FromString("secret");

    SevenZipDecodeOptions options = SevenZipDecodeOptions.WithPassword(password);

    Assert.True(options.HasPassword);
    Assert.Same(password, options.Password);
  }

  [Fact]
  public void WithPassword_ПриNull_БросаетArgumentNullException()
  {
    Assert.Throws<ArgumentNullException>(
        () => SevenZipDecodeOptions.WithPassword(null!));
  }

  [Fact]
  public void Options_НеВладеетПаролем()
  {
    SevenZipPassword password = SevenZipPassword.FromString("secret");

    SevenZipDecodeOptions options = SevenZipDecodeOptions.WithPassword(password);

    Assert.Equal("secret".Length * 2, options.Password!.Utf16LeByteCount);

    password.Dispose();

    Assert.True(options.HasPassword);
    Assert.Throws<ObjectDisposedException>(() => options.Password!.Utf16LeByteCount);
  }

  [Fact]
  public void Init_ПозволяетСоздатьНастройкиСПаролем()
  {
    using SevenZipPassword password = SevenZipPassword.FromString("secret");

    var options = new SevenZipDecodeOptions
    {
      Password = password,
    };

    Assert.True(options.HasPassword);
    Assert.Same(password, options.Password);
  }

  // C10: opt-in memory-limit surface (additive, validation only). New tests in English.

  private static SevenZipDecodeOptions CreateWithCodecBuffer(long value) =>
    new SevenZipDecodeOptions { MaxCodecBufferBytes = value };

  private static SevenZipDecodeOptions CreateWithFolderUnpack(long value) =>
    new SevenZipDecodeOptions { MaxInMemoryFolderUnpackBytes = value };

  [Fact]
  public void C10_Options_DefaultsAreNull()
  {
    var fresh = new SevenZipDecodeOptions();

    Assert.Null(fresh.MaxCodecBufferBytes);
    Assert.Null(fresh.MaxInMemoryFolderUnpackBytes);

    Assert.Null(SevenZipDecodeOptions.Default.MaxCodecBufferBytes);
    Assert.Null(SevenZipDecodeOptions.Default.MaxInMemoryFolderUnpackBytes);
  }

  [Theory]
  [InlineData(1L, 1L)]
  [InlineData(1048576L, 1048576L)]
  [InlineData(1L << 30, 1L << 30)]
  [InlineData((long)int.MaxValue, long.MaxValue)]
  public void C10_Options_ValidValuesAreAccepted(long codecValue, long folderValue)
  {
    var codec = new SevenZipDecodeOptions { MaxCodecBufferBytes = codecValue };
    Assert.Equal(codecValue, codec.MaxCodecBufferBytes);

    var folder = new SevenZipDecodeOptions { MaxInMemoryFolderUnpackBytes = folderValue };
    Assert.Equal(folderValue, folder.MaxInMemoryFolderUnpackBytes);
  }

  [Theory]
  [InlineData(0L)]
  [InlineData(-1L)]
  [InlineData(long.MinValue)]
  [InlineData((long)int.MaxValue + 1)]
  [InlineData(long.MaxValue)]
  public void C10_Options_InvalidCodecBufferThrowsAtConstruction(long value)
  {
    // The throw must surface inside the object initializer, not later.
    Assert.Throws<ArgumentOutOfRangeException>(() => CreateWithCodecBuffer(value));
  }

  [Theory]
  [InlineData(0L)]
  [InlineData(-1L)]
  [InlineData(long.MinValue)]
  public void C10_Options_InvalidFolderUnpackThrowsAtConstruction(long value)
  {
    // No int.MaxValue upper bound on this property; only > 0 is rejected.
    Assert.Throws<ArgumentOutOfRangeException>(() => CreateWithFolderUnpack(value));
  }

  [Fact]
  public void C10_Options_NullIsAccepted()
  {
    var codec = new SevenZipDecodeOptions { MaxCodecBufferBytes = null };
    Assert.Null(codec.MaxCodecBufferBytes);

    var folder = new SevenZipDecodeOptions { MaxInMemoryFolderUnpackBytes = null };
    Assert.Null(folder.MaxInMemoryFolderUnpackBytes);
  }

  [Fact]
  public void C10_Options_PasswordAndLimitAreIndependent()
  {
    using SevenZipPassword password = SevenZipPassword.FromString("secret");

    SevenZipDecodeOptions withPassword = SevenZipDecodeOptions.WithPassword(password);
    Assert.Null(withPassword.MaxCodecBufferBytes);
    Assert.Null(withPassword.MaxInMemoryFolderUnpackBytes);

    var both = new SevenZipDecodeOptions
    {
      Password = password,
      MaxCodecBufferBytes = 1L << 30,
      MaxInMemoryFolderUnpackBytes = 2L << 30,
    };
    Assert.True(both.HasPassword);
    Assert.Equal(1L << 30, both.MaxCodecBufferBytes);
    Assert.Equal(2L << 30, both.MaxInMemoryFolderUnpackBytes);

    var limitsOnly = new SevenZipDecodeOptions { MaxCodecBufferBytes = 1L << 30 };
    Assert.False(limitsOnly.HasPassword);
  }

  [Fact]
  public void C10_Options_DefaultSingletonNotMutable()
  {
    _ = new SevenZipDecodeOptions
    {
      MaxCodecBufferBytes = 1L << 30,
      MaxInMemoryFolderUnpackBytes = 2L << 30,
    };

    Assert.Null(SevenZipDecodeOptions.Default.MaxCodecBufferBytes);
    Assert.Null(SevenZipDecodeOptions.Default.MaxInMemoryFolderUnpackBytes);
  }

  // m6 design review M4: the internal combining helper must copy EVERY public init property except
  // Password. This test walks the whole property set by reflection instead of listing names, so it
  // fails loudly both when a new property of a known type is not copied (value mismatch) and when a
  // property of an unknown type appears (SampleValue throws). A future limit property (e.g. the C14
  // operation budget) cannot be silently dropped on the password + options route.
  //
  // Opus 5.5 audit: each property gets a DISTINCT sample value. With one shared value for both long?
  // limits, swapping the two assignments in WithPassword still passed — measured. The sample must
  // also differ from the property default, otherwise an uncopied property passes vacuously.
  [Fact]
  public void WithPasswordOverOptions_CopiesEveryPublicInitPropertyExceptPassword()
  {
    PropertyInfo[] copied = typeof(SevenZipDecodeOptions)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.Name != nameof(SevenZipDecodeOptions.Password) && p.SetMethod is not null)
        .ToArray();

    Assert.NotEmpty(copied); // guards against an empty property set making the test vacuous

    // A public field would be invisible to the property scan and silently not copied. Options has
    // none today; if one appears, fail loudly so the copying helper is revisited.
    Assert.Empty(typeof(SevenZipDecodeOptions).GetFields(BindingFlags.Public | BindingFlags.Instance));

    var source = new SevenZipDecodeOptions();
    var pristine = new SevenZipDecodeOptions();
    for (int i = 0; i < copied.Length; i++)
    {
      PropertyInfo p = copied[i];
      object sample = SampleValue(p.PropertyType, i);
      Assert.NotEqual(p.GetValue(pristine), sample); // a sample equal to the default proves nothing
      p.SetValue(source, sample);
    }

    using SevenZipPassword password = SevenZipPassword.FromString("m6-probe");
    SevenZipDecodeOptions merged = SevenZipDecodeOptions.WithPassword(source, password);

    foreach (PropertyInfo p in copied)
      Assert.Equal(p.GetValue(source), p.GetValue(merged));

    Assert.Same(password, merged.Password);
    Assert.Null(SevenZipDecodeOptions.Default.MaxCodecBufferBytes); // Default was not mutated
    Assert.Null(SevenZipDecodeOptions.Default.MaxInMemoryFolderUnpackBytes);
  }

  // m6 design review M2: a password supplied both as the parameter and inside options is a conflict,
  // not a silent priority — silently preferring one would decode with the wrong password.
  [Fact]
  public void WithPasswordOverOptions_WhenOptionsAlreadyHasPassword_Throws()
  {
    using SevenZipPassword first = SevenZipPassword.FromString("a");
    using SevenZipPassword second = SevenZipPassword.FromString("b");
    var source = new SevenZipDecodeOptions { Password = first };

    Assert.Throws<ArgumentException>(() => SevenZipDecodeOptions.WithPassword(source, second));
  }

  [Fact]
  public void WithPasswordOverOptions_NullArguments_Throw()
  {
    using SevenZipPassword password = SevenZipPassword.FromString("a");

    Assert.Throws<ArgumentNullException>(() => SevenZipDecodeOptions.WithPassword(null!, password));
    Assert.Throws<ArgumentNullException>(
        () => SevenZipDecodeOptions.WithPassword(SevenZipDecodeOptions.Default, null!));
  }

  // Distinct per-property values: two properties of the same type must not share a sample, or a
  // cross-assignment in the copying helper would go undetected.
  private static object SampleValue(Type type, int index)
  {
    if (type == typeof(long?))
      return (1L << 30) + index + 1;
    if (type == typeof(int?))
      return (1 << 20) + index + 1;
    if (type == typeof(bool?) || type == typeof(bool))
      return true;
    if (type == typeof(string))
      return "sample" + index;

    throw new InvalidOperationException(
        $"Тип {type} не поддержан helper'ом: расширьте SampleValue, иначе новое свойство options " +
        "может потеряться при комбинировании.");
  }

  // C14a: the operation ceiling is opt-in. null means "no ceiling" (current behaviour: each folder
  // is bounded by its own policy, the operation total is not). Default must stay null.
  [Fact]
  public void MaxOperationUnpackBytes_DefaultIsNull()
  {
    Assert.Null(SevenZipDecodeOptions.Default.MaxOperationUnpackBytes);
    Assert.Null(new SevenZipDecodeOptions().MaxOperationUnpackBytes);
  }

  // Unlike the codec-buffer knobs there is NO int.MaxValue upper bound: the value is compared
  // against a long sum of declared sizes and does not size a single array.
  [Theory]
  [InlineData(1L)]
  [InlineData(1L << 20)]
  [InlineData((long)int.MaxValue + 1)]
  [InlineData(long.MaxValue)]
  public void MaxOperationUnpackBytes_PositiveValues_ArePreserved(long value)
  {
    var options = new SevenZipDecodeOptions { MaxOperationUnpackBytes = value };

    Assert.Equal(value, options.MaxOperationUnpackBytes);
  }

  [Theory]
  [InlineData(0L)]
  [InlineData(-1L)]
  [InlineData(long.MinValue)]
  public void MaxOperationUnpackBytes_NonPositive_Throws(long value)
  {
    Assert.Throws<ArgumentOutOfRangeException>(() =>
        new SevenZipDecodeOptions { MaxOperationUnpackBytes = value });
  }

  [Fact]
  public void MaxOperationUnpackBytes_Null_IsAccepted()
  {
    var options = new SevenZipDecodeOptions { MaxOperationUnpackBytes = null };

    Assert.Null(options.MaxOperationUnpackBytes);
  }

  // The combining helper must carry the new property too. The sample differs from the other two
  // limits so a cross-assignment cannot pass (the reflection guard covers the general case).
  [Fact]
  public void WithPasswordOverOptions_CopiesMaxOperationUnpackBytes()
  {
    var source = new SevenZipDecodeOptions
    {
      MaxCodecBufferBytes = 1L << 30,
      MaxInMemoryFolderUnpackBytes = (1L << 30) + 1,
      MaxOperationUnpackBytes = (1L << 30) + 2,
    };

    using SevenZipPassword password = SevenZipPassword.FromString("c14a");
    SevenZipDecodeOptions merged = SevenZipDecodeOptions.WithPassword(source, password);

    Assert.Equal(source.MaxOperationUnpackBytes, merged.MaxOperationUnpackBytes);
    Assert.Equal(source.MaxCodecBufferBytes, merged.MaxCodecBufferBytes);
    Assert.Equal(source.MaxInMemoryFolderUnpackBytes, merged.MaxInMemoryFolderUnpackBytes);
    Assert.Same(password, merged.Password);
  }
}
