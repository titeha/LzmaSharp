using Lzma.Core.SevenZip;
using Lzma.Ui.Services;
using Lzma.Ui.ViewModels;

namespace Lzma.Ui.Tests;

/// <summary>
/// M8 / MAJOR-6 (branch review): NotSupported on the in-memory open route does NOT by itself mean
/// encryption — legitimate archives refused by the memory policy (RES-002/RES-003) return the same
/// code. The password prompt must be skipped when the archive's methods show no encryption, and kept
/// when encryption is visible or the cause cannot be determined (encrypted header, empty description).
/// </summary>
public sealed class MainViewModelPasswordPromptCauseTests
{
  // OpenAsync always refuses with NotSupported without a password; the reported methods vary.
  private sealed class RefusingService(string methods) : IArchiveService
  {
    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult(methods);

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d, IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.NotSupported);

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(IReadOnlyList<SevenZipArchiveWriterEntry> e, SevenZipWriterCompressionMethod m, IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromResult(new ArchiveCreateOutcome(SevenZipArchiveWriteResult.NotSupported, []));

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(false);
  }

  private sealed class CountingPrompt : IPasswordPrompt
  {
    public int CallCount { get; private set; }

    public Task<string?> RequestAsync(string archiveName, bool previousAttemptFailed)
    {
      CallCount++;
      return Task.FromResult<string?>(null); // cancel: the test only cares whether it was asked
    }
  }

  private sealed class BytesPicker : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync()
        => Task.FromResult<PickedArchive?>(new PickedArchive("big.7z", [1, 2, 3]));
  }

  private sealed class NullFolderPicker : IFolderPicker
  {
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
  }

  private static async Task<(CountingPrompt Prompt, MainViewModel Vm)> OpenWithMethods(string methods)
  {
    var prompt = new CountingPrompt();
    var vm = new MainViewModel(new BytesPicker(), prompt, new NullFolderPicker(), new RefusingService(methods));
    await vm.OpenCommand.ExecuteAsync();
    return (prompt, vm);
  }

  // The defect being closed: a plain LZMA2 archive refused by the memory limit must NOT ask for a
  // password, and the message must name the limit instead of an unsupported format feature.
  [Fact]
  public async Task NotSupported_NoEncryptionVisible_DoesNotPromptForPassword()
  {
    (CountingPrompt prompt, MainViewModel vm) = await OpenWithMethods("LZMA2");

    Assert.Equal(0, prompt.CallCount);
    Assert.False(vm.HasArchive);
    Assert.Contains("предел памяти", vm.StatusMessage);
    Assert.Contains("LZMA2", vm.StatusMessage); // diagnostics still appended
  }

  [Theory]
  [InlineData("AES-256 + LZMA2")]
  [InlineData("ГОСТ-Кузнечик + LZMA2")]
  [InlineData("ГОСТ-Магма")]
  // Encrypted header: without a password the header cannot be parsed, so the cause is unknown and
  // the prompt must be kept — otherwise opening such archives would break.
  [InlineData("заголовок не разобран (NotSupported) — возможно, многотомный/обрезанный архив, неверный пароль или превышен предел буфера кодека")]
  // Empty/unavailable description: conservative, keep the prompt.
  [InlineData("")]
  public async Task NotSupported_EncryptionVisibleOrCauseUnknown_StillPrompts(string methods)
  {
    (CountingPrompt prompt, _) = await OpenWithMethods(methods);

    Assert.Equal(1, prompt.CallCount);
  }

  // An unsupported but unencrypted codec must not ask for a password either.
  [Fact]
  public async Task NotSupported_UnsupportedCodecWithoutEncryption_DoesNotPrompt()
  {
    (CountingPrompt prompt, MainViewModel vm) = await OpenWithMethods("Deflate64");

    Assert.Equal(0, prompt.CallCount);
    Assert.Contains("неподдерживаемая возможность формата", vm.StatusMessage);
  }
}
