using Lzma.Core.SevenZip;
using Lzma.Ui.Services;
using Lzma.Ui.ViewModels;

namespace Lzma.Ui.Tests;

/// <summary>
/// UI3: the explicit-choice limit dialog is wired into the M8 branch (NotSupported with no visible
/// encryption). Owner decision В2: raising a limit requires the user's explicit consent, never a
/// silent retry. When encryption is visible the PASSWORD prompt is used, not the limit dialog.
/// </summary>
public sealed class MainViewModelLimitPromptTests
{
  // Refuses without raised limits; succeeds when both limits are raised. Records the limits it saw.
  private sealed class LimitRefusingService : IArchiveService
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

  private sealed class CountingPasswordPrompt : IPasswordPrompt
  {
    public int CallCount { get; private set; }

    public Task<string?> RequestAsync(string a, bool b)
    {
      CallCount++;
      return Task.FromResult<string?>(null);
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

  [Fact]
  public async Task LimitRefusal_ConsentGiven_RetriesWithRaisedLimits()
  {
    var service = new LimitRefusingService();
    var prompt = new StubLimitPrompt(int.MaxValue);
    var vm = new MainViewModel(new BytesPicker(), new CountingPasswordPrompt(), new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: prompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(1, prompt.CallCount);
    Assert.Equal(int.MaxValue, prompt.ProposedSeen);
    Assert.Single(service.SeenLimits);
    Assert.Equal((int.MaxValue, int.MaxValue), service.SeenLimits[0]);
    Assert.True(vm.HasArchive);
  }

  [Fact]
  public async Task LimitRefusal_ConsentDeclined_NoRetryAndHonestMessage()
  {
    var service = new LimitRefusingService();
    var prompt = new StubLimitPrompt(null);
    var vm = new MainViewModel(new BytesPicker(), new CountingPasswordPrompt(), new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: prompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(1, prompt.CallCount);
    Assert.Empty(service.SeenLimits); // no silent retry with raised limits
    Assert.False(vm.HasArchive);
    Assert.Contains("Подъём предела отменён.", vm.StatusMessage);
  }

  // No dialog available (tests / platform without UI): the refusal is reported, nothing is raised.
  [Fact]
  public async Task LimitRefusal_NoPromptAvailable_ReportsWithoutRaising()
  {
    var service = new LimitRefusingService();
    var vm = new MainViewModel(new BytesPicker(), new CountingPasswordPrompt(), new NullFolderPicker(), service);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Empty(service.SeenLimits);
    Assert.False(vm.HasArchive);
    Assert.Contains("предел памяти", vm.StatusMessage);
    Assert.DoesNotContain("Подъём предела отменён.", vm.StatusMessage);
  }

  // Encryption visible → the PASSWORD prompt is used; the limit dialog must not be offered.
  [Fact]
  public async Task EncryptionVisible_PasswordPromptUsedNotLimitDialog()
  {
    var service = new EncryptedReportingService();
    var passwordPrompt = new CountingPasswordPrompt();
    var limitPrompt = new StubLimitPrompt(int.MaxValue);
    var vm = new MainViewModel(new BytesPicker(), passwordPrompt, new NullFolderPicker(),
        service, sourceFilesPicker: null, saveFilePicker: null, sourceFolderPicker: null,
        createPasswordPrompt: null, fileSystemBrowser: null, limitPrompt: limitPrompt);

    await vm.OpenCommand.ExecuteAsync();

    Assert.Equal(1, passwordPrompt.CallCount);
    Assert.Equal(0, limitPrompt.CallCount);
  }

  private sealed class EncryptedReportingService : IArchiveService
  {
    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.NotSupported, []));

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult("AES-256 + LZMA2");

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(IReadOnlyList<SevenZipArchiveWriterEntry> e,
        SevenZipWriterCompressionMethod m, IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromResult(new ArchiveCreateOutcome(SevenZipArchiveWriteResult.Ok, []));

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);
  }
}
