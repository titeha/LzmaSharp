using Avalonia.Controls;
using Avalonia.Interactivity;

using Lzma.Ui.Models;

namespace Lzma.Ui;

/// <summary>
/// Диалог явного согласия на подъём предела памяти (решение владельца В2). Показывает действующий и
/// предлагаемый предел числами и честно предупреждает, что подъём снимает соответствующую защиту.
/// </summary>
public partial class LimitWindow : Window
{
    private readonly long _proposedLimitBytes;

    public LimitWindow()
    {
        InitializeComponent();
        _proposedLimitBytes = 0;
    }

    public LimitWindow(string archiveName, long proposedLimitBytes)
        : this()
    {
        _proposedLimitBytes = proposedLimitBytes;
        PromptText.Text = $"Архив «{archiveName}» превышает действующий предел памяти при открытии в память.";
        LimitsText.Text = $"Поднять предел до: {ByteSizeFormat.Format(proposedLimitBytes)}";
    }

    // Согласие → согласованный предел.
    private void OnRaise(object? sender, RoutedEventArgs e) => Close(_proposedLimitBytes);

    // Отмена → null (предел не поднимается).
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
