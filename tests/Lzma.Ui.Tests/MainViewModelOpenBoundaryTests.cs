using Lzma.Core.SevenZip;
using Lzma.Ui.Services;
using Lzma.Ui.ViewModels;

namespace Lzma.Ui.Tests;

/// <summary>
/// SEC-015: an unexpected exception from picker/dialog work that happens BEFORE entering the
/// RunOpenAsync wrapper must still not escape the command boundary. The open command handlers used to
/// call the picker directly and only wrapped the subsequent open in RunOpenAsync, so an exception from
/// the picker itself escaped ICommand.Execute (and would terminate the process via
/// AppDomain.UnhandledException with IsTerminating=True). These tests pin the fix: a throwing pre-wrapper
/// picker is reported as an unexpected failure and does NOT throw out of the command. Cancellation
/// (null from the picker) must stay a plain cancel, not be reported as an unexpected failure.
/// </summary>
public sealed class MainViewModelOpenBoundaryTests
{
  // Open + extract-all succeed — regression guard for the refactored command handlers.
  private sealed class OkService : IArchiveService
  {
    public Task<ArchiveOpenOutcome> OpenAsync(byte[] b, string? p)
        => Task.FromResult(new ArchiveOpenOutcome(SevenZipArchiveDecodeResult.Ok, []));

    public Task<ArchiveCreateOutcome> CreateArchiveAsync(
        IReadOnlyList<SevenZipArchiveWriterEntry> e, SevenZipWriterCompressionMethod m,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default)
        => Task.FromResult(new ArchiveCreateOutcome(SevenZipArchiveWriteResult.Ok, []));

    public Task<SevenZipArchiveDecodeResult> ExtractAllAsync(byte[] b, string? p, string d,
        IProgress<SevenZipProgress>? pr = null, CancellationToken t = default, IProgress<string>? cf = null)
        => Task.FromResult(SevenZipArchiveDecodeResult.Ok);

    public Task<bool> WriteArchiveAsync(byte[] a, string p) => Task.FromResult(true);

    public Task<string> DescribeMethodsAsync(byte[] b, string? p) => Task.FromResult(string.Empty);
  }

  private sealed class PathFolderPicker : IFolderPicker
  {
    private readonly string _path;
    public PathFolderPicker(string path) => _path = path;

    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(_path);
  }

  // Valid archive from the open picker — drives the regression (open + extract-all) test.
  private sealed class ValidPicker : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync()
        => Task.FromResult<PickedArchive?>(new PickedArchive("ok.7z", [1, 2, 3]));
  }

  // PickAsync throws — the open picker dialog fails BEFORE entering RunOpenAsync.
  private sealed class ThrowingOpenPicker : IArchivePicker
  {
    private readonly Exception _error;

    public ThrowingOpenPicker(Exception error) => _error = error;

    public Task<PickedArchive?> PickAsync() => Task.FromException<PickedArchive?>(_error);
  }

  // PickArchivePathAsync throws — the archive-file path dialog fails BEFORE entering RunOpenAsync.
  private sealed class ThrowingPathPicker : IArchivePicker
  {
    private readonly Exception _error;

    public ThrowingPathPicker(Exception error) => _error = error;

    public Task<PickedArchive?> PickAsync() => Task.FromResult<PickedArchive?>(null);

    public Task<string?> PickArchivePathAsync() => Task.FromException<string?>(_error);
  }

  // PickAsync returns null — the user cancels the open picker. Must NOT become an unexpected failure.
  private sealed class CancelOpenPicker : IArchivePicker
  {
    public Task<PickedArchive?> PickAsync() => Task.FromResult<PickedArchive?>(null);
  }

  private sealed class NullPrompt : IPasswordPrompt
  {
    public Task<string?> RequestAsync(string a, bool b) => Task.FromResult<string?>(null);
  }

  private sealed class NullFolderPicker : IFolderPicker
  {
    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);
  }

  [Theory]
  [InlineData(typeof(OutOfMemoryException))]
  [InlineData(typeof(UnauthorizedAccessException))]
  public async Task OpenCommand_PickAsync_Exception_StopsAtBoundary(Type errorType)
  {
    var error = (Exception)Activator.CreateInstance(errorType, "picker-boom")!;
    var vm = new MainViewModel(new ThrowingOpenPicker(error), new NullPrompt(), new NullFolderPicker(),
        new OkService());

    // Must not throw: an escaping exception would terminate the process via ICommand.Execute.
    await vm.OpenCommand.ExecuteAsync();

    Assert.False(vm.IsOpening);
    Assert.False(vm.HasArchive);
    Assert.NotNull(vm.StatusMessage);
    Assert.Contains(errorType.Name, vm.StatusMessage);
    Assert.Contains("непредвиденная ошибка", vm.StatusMessage);
  }

  [Fact]
  public async Task OpenArchiveFileCommand_PickArchivePathException_StopsAtBoundary()
  {
    var error = new InvalidDataException("path-dialog-boom");
    var vm = new MainViewModel(new ThrowingPathPicker(error), new NullPrompt(), new NullFolderPicker(),
        new OkService());

    await vm.OpenArchiveFileCommand.ExecuteAsync();

    Assert.False(vm.IsOpening);
    Assert.False(vm.HasArchive);
    Assert.NotNull(vm.StatusMessage);
    Assert.Contains(nameof(InvalidDataException), vm.StatusMessage);
    Assert.Contains("непредвиденная ошибка", vm.StatusMessage);
  }

  [Fact]
  public async Task OpenCommand_Cancellation_IsNotAnUnexpectedFailure()
  {
    var vm = new MainViewModel(new CancelOpenPicker(), new NullPrompt(), new NullFolderPicker(), new OkService());

    await vm.OpenCommand.ExecuteAsync();

    Assert.False(vm.IsOpening);
    Assert.False(vm.HasArchive);
    // Отмена — не неожиданная ошибка; статус не помечается как ошибка.
    Assert.DoesNotContain("непредвиденная ошибка", vm.StatusMessage);
  }

  [Fact]
  public async Task Regression_NormalOpenAndExtractAll_Work()
  {
    var vm = new MainViewModel(new ValidPicker(), new NullPrompt(), new PathFolderPicker("C:\\out"), new OkService());

    await vm.OpenCommand.ExecuteAsync();

    Assert.True(vm.HasArchive);
    Assert.False(vm.IsOpening);

    await vm.ExtractAllCommand.ExecuteAsync();

    Assert.False(vm.IsOperating);
    Assert.NotNull(vm.StatusMessage);
    Assert.Contains("Извлечено", vm.StatusMessage);
  }
}
