using Avalonia.Controls;

namespace Lzma.Ui.Services;

/// <summary>
/// Реализация <see cref="ILimitPrompt"/> через модальный диалог Avalonia
/// (паттерн <see cref="AvaloniaPasswordPrompt"/>).
/// </summary>
public sealed class AvaloniaLimitPrompt(Window owner) : ILimitPrompt
{
  private readonly Window _owner = owner;

  public async Task<long?> RequestAsync(string archiveName, long proposedLimitBytes)
  {
    var dialog = new LimitWindow(archiveName, proposedLimitBytes);
    return await dialog.ShowDialog<long?>(_owner);
  }
}
