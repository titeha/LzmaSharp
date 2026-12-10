using System;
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
}
