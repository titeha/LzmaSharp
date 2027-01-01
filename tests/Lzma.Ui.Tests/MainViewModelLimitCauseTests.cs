using Lzma.Core.SevenZip;
using Lzma.Ui.Services;
using Lzma.Ui.ViewModels;

namespace Lzma.Ui.Tests;

/// <summary>
/// A5 MAJOR-2: the limit-raise dialog must not assert a cause that is not established. When the
/// refusal reason is an unsupported format capability (e.g. Deflate64), raising the memory limit
/// cannot help, so the prompt must not be shown and no limit may be raised. When the reason really
/// is the in-memory limit (a supported codec that only fails on the budget), the dialog is shown,
/// consent raises the limit and the retry runs. Owner decision В2: raising stays an explicit choice.
/// </summary>
public sealed class MainViewModelLimitCauseTests
{
  // Deflate64 archive: header parses, method is listed, but it is not decodable at all — neither a
  // raised codec-buffer limit nor a password can open it. Both opens keep returning NotSupported.
  private sealed class UnsupportedMethodService : IArchiveService
  {
    public List<(long? Codec, long? Folder)> SeenLimits { get; } = [];

    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));

    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p, long? maxCodecBufferBytes, long? maxInMemoryFolderUnpackBytes)
    {
      SeenLimits.Add((maxCodecBufferBytes, maxInMemoryFolderUnpackBytes));
      return Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));
    }

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult("Deflate64");

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(IReadOnlyList<SevenZipArchiveWriterEntry> e,
        SevenZipWriterCompressionMethod m, IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromResult(new ArchiveCreateOutcome(SevenZipArchiveWriteResult.Ok, []));

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);
  }

  // Legitimate archive that only fails the in-memory opening budget: the supported codec (LZMA2)
  // decodes fine once both limits are raised above the budget.
  private sealed class MemoryLimitService : IArchiveService
  {
    public List<(long? Codec, long? Folder)> SeenLimits { get; } = [];

    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));

    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p, long? maxCodecBufferBytes, long? maxInMemoryFolderUnpackBytes)
    {
      SeenLimits.Add((maxCodecBufferBytes, maxInMemoryFolderUnpackBytes));
      bool raised = maxCodecBufferBytes is > 0 && maxInMemoryFolderUnpackBytes is > 0;
      return Task.FromResult(raised
          ? new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.Ok, [])
          : new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));
    }

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult("LZMA2");

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(IReadOnlyList<SevenZipArchiveWriterEntry> e,
        SevenZipWriterCompressionMethod m, IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromResult(new ArchiveCreateOutcome(SevenZipArchiveWriteResult.Ok, []));

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);
  }

  // Encryption is visible: the PASSWORD prompt must handle it, never the limit dialog. Opening
  // succeeds as soon as a password is supplied.
  private sealed class EncryptedOkService : IArchiveService
  {
    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(p is null
            ? new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, [])
            : new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.Ok, []));

    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p, long? maxCodecBufferBytes, long? maxInMemoryFolderUnpackBytes)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.Ok, []));

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult("AES-256 + LZMA2");

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(IReadOnlyList<SevenZipArchiveWriterEntry> e,
        SevenZipWriterCompressionMethod m, IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromResult(new ArchiveCreateOutcome(SevenZipArchiveWriteResult.Ok, []));

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);
  }

  private sealed class StubLimitPrompt(long? answer) : ILimitPrompt
  {
    public int CallCount { get; private set; }
    public long ProposedSeen { get; private set; }

    public Task<long?> RequestAsync(string archiveName, long proposedLimitBytes)
    {
      CallCount++;
      ProposedSeen = proposedLimitBytes;
      return Task.FromResult(answer);
    }
  }

  private sealed class ConstantPasswordPrompt(string? password) : IPasswordPrompt
  {
    public int CallCount { get; private set; }

    public Task<string?> RequestAsync(string a, bool b)
    {
      CallCount++;
      return Task.FromResult<string?>(password);
    }
  }

  private sealed class BytesPicker : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync()
        => Task.FromResult<PickedArchive?>(new PickedArchive("archive.7z", [1, 2, 3]));
  }

  private sealed class NullFolderPicker : IFolderPicker
  {
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
  }

  // A5 MAJOR-2 test 1: an unsupported format capability (Deflate64) must not trigger the raise-limit
  // dialog at all — zero prompt calls, zero raised limits, and an honest "unsupported capability"
  // message instead of a false "exceeds memory limit" claim.
  [Fact]
  public async Task UnsupportedMethod_NotSupported_LimitDialogNotShown_AndNoRaise()
  {
    var service = new UnsupportedMethodService();
    var prompt = new StubLimitPrompt(int.MaxValue);
    var vm = new MainViewModel(new BytesPicker(), new ConstantPasswordPrompt(null), new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: prompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(0, prompt.CallCount);          // dialog not offered for an unsupported capability
    Assert.Empty(service.SeenLimits);            // no raised limit was ever attempted
    Assert.False(vm.HasArchive);
    Assert.Contains("неподдерживаемая возможность формата", vm.StatusMessage ?? string.Empty);
    Assert.DoesNotContain("предел памяти", vm.StatusMessage ?? string.Empty);
  }

  // A5 MAJOR-2 test 2: a genuine in-memory limit rejection (supported codec) still shows the dialog,
  // consent raises the limit and the retry opens the archive.
  [Fact]
  public async Task MemoryLimit_NotSupported_DialogShown_RaisesOnConsent_AndOpens()
  {
    var service = new MemoryLimitService();
    var prompt = new StubLimitPrompt(int.MaxValue);
    var vm = new MainViewModel(new BytesPicker(), new ConstantPasswordPrompt(null), new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: prompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(1, prompt.CallCount);
    Assert.Equal(int.MaxValue, prompt.ProposedSeen);
    Assert.Single(service.SeenLimits);
    Assert.Equal((int.MaxValue, int.MaxValue), service.SeenLimits[0]);
    Assert.True(vm.HasArchive);
  }

  // A5 MAJOR-2 test 3: refusing the dialog on a genuine limit rejection does not raise and does not
  // retry.
  [Fact]
  public async Task MemoryLimit_ConsentDeclined_NoRetry_AndHonestMessage()
  {
    var service = new MemoryLimitService();
    var prompt = new StubLimitPrompt(null);
    var vm = new MainViewModel(new BytesPicker(), new ConstantPasswordPrompt(null), new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: prompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(1, prompt.CallCount);
    Assert.Empty(service.SeenLimits);
    Assert.False(vm.HasArchive);
    Assert.Contains("Подъём предела отменён.", vm.StatusMessage ?? string.Empty);
  }

  // Regression: encryption visible still routes to the PASSWORD prompt, never the limit dialog, and
  // opens once a password is supplied.
  [Fact]
  public async Task EncryptionVisible_PasswordPromptUsedNotLimitDialog_Preserved()
  {
    var service = new EncryptedOkService();
    var passwordPrompt = new ConstantPasswordPrompt("secret");
    var limitPrompt = new StubLimitPrompt(int.MaxValue);
    var vm = new MainViewModel(new BytesPicker(), passwordPrompt, new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: limitPrompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(1, passwordPrompt.CallCount);
    Assert.Equal(0, limitPrompt.CallCount);
    Assert.True(vm.HasArchive);
  }
}
