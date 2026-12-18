using Lzma.Core.SevenZip;
using Lzma.Ui.Services;
using Lzma.Ui.ViewModels;

namespace Lzma.Ui.Tests;

/// <summary>
/// SEC-015: an unexpected exception inside a command body must not escape the command boundary.
/// MEASURED on Ti-Soft.MvvmUtilites 1.0.0: when the command is invoked through ICommand.Execute (how
/// a UI framework invokes it on a button click), an exception from the async body is NOT thrown to the
/// caller — it is rethrown on the thread pool via Task.ThrowAsync, raising AppDomain.UnhandledException
/// with IsTerminating=True, i.e. the PROCESS DIES. Awaiting ExecuteAsync() propagates catchably, but
/// the UI goes through Execute. Both wrappers (RunOpenAsync, RunOperationAsync) must therefore stop
/// unexpected failures and report them, while cancellation keeps its own message.
/// </summary>
public sealed class MainViewModelUnexpectedFailureTests
{
  private sealed class ThrowingService(Exception openError, Exception createError) : IArchiveService
  {
    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p) => Task.FromException<ArchiveOpenOutcome>(openError);

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(
        IReadOnlyList<SevenZipArchiveWriterEntry> e, SevenZipWriterCompressionMethod m,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromException<ArchiveCreateOutcome>(createError);

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult(string.Empty);
  }

  // Cancellation must keep its dedicated message, not be reported as an unexpected failure.
  private sealed class CancellingService : IArchiveService
  {
    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.Ok, []));

    public async Task<ArchiveCreateOutcome> CreateArchiveAsync(
        IReadOnlyList<SevenZipArchiveWriterEntry> e, SevenZipWriterCompressionMethod m,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
    {
      var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      using (t.Register(() => gate.TrySetResult()))
        await gate.Task;
      t.ThrowIfCancellationRequested();
      return new ArchiveCreateOutcome(SevenZipArchiveWriteResult.Ok, []);
    }

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult(string.Empty);
  }

  private sealed class BytesPicker : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync()
        => Task.FromResult<PickedArchive?>(new PickedArchive("bad.7z", [1, 2, 3]));
  }

  private sealed class NullPrompt : IPasswordPrompt
  {
    public Task<string?> RequestAsync(string a, bool b) => Task.FromResult<string?>(null);
  }

  private sealed class NullFolderPicker : IFolderPicker
  {
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
  }

  private sealed class OneFilePicker : ISourceFilesPicker
  {
    public Task<IReadOnlyList<PickedFile>?> PickFilesAsync(IProgress<ScanProgress>? progress = null, CancellationToken token = default)
        => Task.FromResult<IReadOnlyList<PickedFile>?>([new PickedFile("a.txt", [1, 2, 3])]);
  }

  private sealed class SavePicker : ISaveFilePicker
  {
    public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult<string?>("out.7z");
  }

  [Theory]
  [InlineData(typeof(OutOfMemoryException))]
  [InlineData(typeof(OverflowException))]
  [InlineData(typeof(InvalidOperationException))]
  public async Task OpenRoute_UnexpectedException_StopsAtBoundaryAndReports(Type errorType)
  {
    var error = (Exception)Activator.CreateInstance(errorType, "probe")!;
    var vm = new MainViewModel(new BytesPicker(), new NullPrompt(), new NullFolderPicker(),
        new ThrowingService(error, error));

    // Must not throw: an escaping exception would terminate the process via ICommand.Execute.
    await vm.OpenCommand.ExecuteAsync();

    Assert.False(vm.IsOpening);
    Assert.False(vm.HasArchive);
    Assert.NotNull(vm.StatusMessage);
    Assert.Contains(errorType.Name, vm.StatusMessage);
    Assert.Contains("непредвиденная ошибка", vm.StatusMessage);
  }

  [Fact]
  public async Task OperationRoute_UnexpectedException_StopsAtBoundaryAndResetsState()
  {
    var error = new InvalidOperationException("create-boom");
    var vm = new MainViewModel(new BytesPicker(), new NullPrompt(), new NullFolderPicker(),
        new ThrowingService(error, error), new OneFilePicker(), new SavePicker());

    await vm.CreateCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.False(vm.IsBusy);
    Assert.False(vm.CancelCommand.CanExecute(null));
    Assert.NotNull(vm.StatusMessage);
    Assert.Contains(nameof(InvalidOperationException), vm.StatusMessage);
  }

  [Fact]
  public async Task OperationRoute_Cancellation_KeepsDedicatedMessage()
  {
    var vm = new MainViewModel(new BytesPicker(), new NullPrompt(), new NullFolderPicker(),
        new CancellingService(), new OneFilePicker(), new SavePicker());

    Task op = vm.CreateCommand.ExecuteAsync();
    Assert.True(vm.IsOperating);
    vm.CancelCommand.Execute(null);
    await op;

    Assert.Equal("Операция отменена.", vm.StatusMessage);
    Assert.False(vm.IsOperating);
  }
}
