using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Lzma.Core.SevenZip;
using Lzma.Ui.Services;
using Lzma.Ui.ViewModels;

namespace Lzma.Ui.Tests;

/// <summary>
/// SEC-015 (R6b): an unexpected exception from a picker/dialog that happens BEFORE entering the
/// RunOperationAsync wrapper must not escape the command boundary for the extract/create commands
/// either — R6 covered only the open commands. A throwing pre-wrapper picker is reported as an
/// unexpected failure (UnexpectedFailureStatus, same message as inside the wrappers) and does NOT throw
/// out of ICommand.Execute (which would terminate the process via AppDomain.UnhandledException).
/// Cancellation (null from the picker / OperationCanceledException) must stay a plain cancel. Busy
/// flags must be reset so the VM is not left «hung».
/// </summary>
public sealed class MainViewModelCommandBoundaryTests
{
  // ---- Fakes: valid inputs for the regression and setup paths. ----

  private sealed class StubArchivePicker(PickedArchive? result) : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync() => Task.FromResult(result);

    public Task<string?> PickArchivePathAsync() => Task.FromResult<string?>(null);
  }

  private sealed class NullPasswordPrompt : IPasswordPrompt
  {
    public Task<string?> RequestAsync(string archiveName, bool previousAttemptFailed)
        => Task.FromResult<string?>(null);
  }

  // A destination folder picker that returns a valid path (regression / setup).
  private sealed class OkFolderPicker(string? path) : IFolderPicker
  {
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(path);
  }

  // Source-files picker that returns valid files (regression create).
  private sealed class StubSourceFilesPicker(IReadOnlyList<PickedFile>? files) : ISourceFilesPicker
  {
    public Task<IReadOnlyList<PickedFile>?> PickFilesAsync(
        IProgress<ScanProgress>? progress = null, CancellationToken token = default)
        => Task.FromResult(files);
  }

  private sealed class StubSaveFilePicker(string? path) : ISaveFilePicker
  {
    public Task<string?> PickSavePathAsync(string suggestedFileName) => Task.FromResult(path);
  }

  // ---- Fakes: throwing pre-wrapper pickers/dialogs. ----

  // Destination folder picker throws — the dialog fails BEFORE entering RunOperationAsync.
  private sealed class ThrowingFolderPicker : IFolderPicker
  {
    private readonly Exception _error;

    public ThrowingFolderPicker(Exception error) => _error = error;

    public Task<string?> PickFolderAsync() => Task.FromException<string?>(_error);
  }

  // Archive path picker whose PickArchivePathAsync throws — the dialog fails BEFORE RunOperationAsync.
  private sealed class ThrowingPathPicker : IArchivePicker
  {
    private readonly Exception _error;

    public ThrowingPathPicker(Exception error) => _error = error;

    public Task<PickedArchive?> PickAsync() => Task.FromResult<PickedArchive?>(null);

    public Task<string?> PickArchivePathAsync() => Task.FromException<string?>(_error);
  }

  // Source-files picker throws before entering RunOperationAsync (create from files).
  private sealed class ThrowingSourceFilesPicker : ISourceFilesPicker
  {
    private readonly Exception _error;

    public ThrowingSourceFilesPicker(Exception error) => _error = error;

    public Task<IReadOnlyList<PickedFile>?> PickFilesAsync(
        IProgress<ScanProgress>? progress = null, CancellationToken token = default)
        => Task.FromException<IReadOnlyList<PickedFile>?>(_error);
  }

  // ---- Fakes: cancellation (null from the picker). ----

  private sealed class CancelFolderPicker : IFolderPicker
  {
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
  }

  private sealed class CancelArchivePathPicker : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync() => Task.FromResult<PickedArchive?>(null);

    public Task<string?> PickArchivePathAsync() => Task.FromResult<string?>(null);
  }

  private sealed class CancelSourceFilesPicker : ISourceFilesPicker
  {
    public Task<IReadOnlyList<PickedFile>?> PickFilesAsync(
        IProgress<ScanProgress>? progress = null, CancellationToken token = default)
        => Task.FromResult<IReadOnlyList<PickedFile>?>(null);
  }

  // ---- Shared helpers. ----

  private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

  private static byte[] Build7z(params (string Name, byte[] Data)[] files)
  {
    var entries = files.Select(f => new SevenZipArchiveWriterEntry(f.Name, f.Data)).ToArray();
    Assert.Equal(SevenZipArchiveWriteResult.Ok,
        SevenZipArchiveWriter.BuildArchive(entries, SevenZipWriterCompressionMethod.Lzma2, out byte[] bytes));
    return bytes;
  }

  private static string CreateTempDir()
  {
    string dir = Path.Combine(Path.GetTempPath(), "LzmaUiCmdBoundary", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    return dir;
  }

  private static void TryDelete(string dir)
  {
    try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
  }

  private static void AssertUnexpectedError(string? status, Type errorType)
  {
    Assert.NotNull(status);
    Assert.Contains(errorType.Name, status);
    Assert.Contains("непредвиденная ошибка", status);
  }

  // ---- §4.1: exception from the destination picker in ExtractAllAsync. ----

  [Theory]
  [InlineData(typeof(OutOfMemoryException))]
  [InlineData(typeof(InvalidDataException))]
  public async Task ExtractAll_PickerException_StopsAtBoundary(Type errorType)
  {
    Exception error = (Exception)Activator.CreateInstance(errorType, "extract-boom")!;

    // The folder picker is fixed at construction; opening does not touch it, so build with the
    // throwing one from the start.
    var vm = new MainViewModel(
        new StubArchivePicker(new PickedArchive("t.7z", Build7z(("a.txt", Text("x"))))),
        new NullPasswordPrompt(), new ThrowingFolderPicker(error), new LzmaArchiveService());
    await vm.OpenCommand.ExecuteAsync();

    // Must NOT throw: an escaping exception would terminate the process via ICommand.Execute.
    await vm.ExtractAllCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.False(vm.IsBusy);
    Assert.True(vm.HasArchive); // the archive is still loaded — only the extract step failed
    AssertUnexpectedError(vm.StatusMessage, errorType);
  }

  // ---- §4.2: exception from the picker in ExtractSelectedAsync. ----

  [Theory]
  [InlineData(typeof(OutOfMemoryException))]
  public async Task ExtractSelected_PickerException_StopsAtBoundary(Type errorType)
  {
    Exception error = (Exception)Activator.CreateInstance(errorType, "extract-selected-boom")!;

    byte[] archive = Build7z(("a.txt", Text("x")), ("b.txt", Text("y")));
    var vm = new MainViewModel(
        new StubArchivePicker(new PickedArchive("t.7z", archive)),
        new NullPasswordPrompt(), new ThrowingFolderPicker(error), new LzmaArchiveService());
    await vm.OpenCommand.ExecuteAsync();
    vm.Items.First(i => i.Name == "a.txt").IsSelected = true;

    await vm.ExtractSelectedCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.False(vm.IsBusy);
    AssertUnexpectedError(vm.StatusMessage, errorType);
  }

  // ---- §4.3: exception from the archive/destination picker in ExtractArchiveFileAsync. ----

  [Theory]
  [InlineData(typeof(OutOfMemoryException))]
  public async Task ExtractArchiveFile_PickPathException_StopsAtBoundary(Type errorType)
  {
    Exception error = (Exception)Activator.CreateInstance(errorType, "extract-archive-boom")!;

    var vm = new MainViewModel(
        new ThrowingPathPicker(error), new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService());

    await vm.ExtractArchiveFileCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.False(vm.IsBusy);
    AssertUnexpectedError(vm.StatusMessage, errorType);
  }

  // ---- §4.4: exception from the picker in a create command. ----

  [Theory]
  [InlineData(typeof(OutOfMemoryException))]
  public async Task Create_PickerException_StopsAtBoundary(Type errorType)
  {
    Exception error = (Exception)Activator.CreateInstance(errorType, "create-boom")!;

    var vm = new MainViewModel(
        new StubArchivePicker(null), new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService(),
        sourceFilesPicker: new ThrowingSourceFilesPicker(error), saveFilePicker: new StubSaveFilePicker(null));

    await vm.CreateCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.False(vm.IsBusy);
    Assert.False(vm.IsScanning);
    AssertUnexpectedError(vm.StatusMessage, errorType);
  }

  // ---- §4.5: cancellation (null from picker) is NOT an unexpected failure, in each group. ----

  [Fact]
  public async Task ExtractAll_Cancellation_IsNotAnUnexpectedFailure()
  {
    // The folder picker is fixed at construction, so build with a cancelling one from the start.
    var vm = new MainViewModel(
        new StubArchivePicker(new PickedArchive("t.7z", Build7z(("a.txt", Text("x"))))),
        new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService());
    await vm.OpenCommand.ExecuteAsync();

    await vm.ExtractAllCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.DoesNotContain("непредвиденная ошибка", vm.StatusMessage ?? string.Empty);
  }

  [Fact]
  public async Task ExtractSelected_Cancellation_IsNotAnUnexpectedFailure()
  {
    byte[] archive = Build7z(("a.txt", Text("x")));
    var vm = new MainViewModel(
        new StubArchivePicker(new PickedArchive("t.7z", archive)),
        new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService());
    await vm.OpenCommand.ExecuteAsync();
    vm.Items.First(i => i.Name == "a.txt").IsSelected = true;

    await vm.ExtractSelectedCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.DoesNotContain("непредвиденная ошибка", vm.StatusMessage ?? string.Empty);
  }

  [Fact]
  public async Task ExtractArchiveFile_Cancellation_IsNotAnUnexpectedFailure()
  {
    var vm = new MainViewModel(
        new CancelArchivePathPicker(), new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService());

    await vm.ExtractArchiveFileCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.DoesNotContain("непредвиденная ошибка", vm.StatusMessage ?? string.Empty);
  }

  [Fact]
  public async Task Create_Cancellation_IsNotAnUnexpectedFailure()
  {
    var vm = new MainViewModel(
        new StubArchivePicker(null), new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService(),
        sourceFilesPicker: new CancelSourceFilesPicker(), saveFilePicker: new StubSaveFilePicker(null));

    await vm.CreateCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.False(vm.IsBusy);
    Assert.False(vm.IsScanning);
    Assert.DoesNotContain("непредвиденная ошибка", vm.StatusMessage ?? string.Empty);
  }

  // ---- §4.6: regression — normal extract and create work as before. ----

  [Fact]
  public async Task Regression_NormalExtractAll_Works()
  {
    byte[] data = Text("regression content");
    string dest = CreateTempDir();
    try
    {
      var vm = new MainViewModel(
          new StubArchivePicker(new PickedArchive("t.7z", Build7z(("a.txt", data)))),
          new NullPasswordPrompt(), new OkFolderPicker(dest), new LzmaArchiveService());
      await vm.OpenCommand.ExecuteAsync();

      await vm.ExtractAllCommand.ExecuteAsync();

      Assert.False(vm.IsOperating);
      Assert.Equal(data, File.ReadAllBytes(Path.Combine(dest, "a.txt")));
      Assert.Contains("Извлечено", vm.StatusMessage);
    }
    finally { TryDelete(dest); }
  }

  [Fact]
  public async Task Regression_NormalCreate_Works()
  {
    byte[] a = Text("первый"), b = Text("второй файл побольше для сжатия LZMA2");
    string dir = CreateTempDir();
    string outPath = Path.Combine(dir, "out.7z");
    try
    {
      var vm = new MainViewModel(
          new StubArchivePicker(null), new NullPasswordPrompt(), new CancelFolderPicker(), new LzmaArchiveService(),
          sourceFilesPicker: new StubSourceFilesPicker([new PickedFile("a.txt", a), new PickedFile("b.txt", b)]),
          saveFilePicker: new StubSaveFilePicker(outPath));

      await vm.CreateCommand.ExecuteAsync();

      Assert.False(vm.IsOperating);
      Assert.True(File.Exists(outPath));
      Assert.Contains(outPath, vm.StatusMessage);
    }
    finally { TryDelete(dir); }
  }
}
