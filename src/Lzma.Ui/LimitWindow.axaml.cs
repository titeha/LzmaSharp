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
        // A5 MAJOR-2: причина отказа NotSupported не всегда установлена. Утверждать «превышает
        // предел» безусловно было бы ложью, когда причина — неподдерживаемая возможность формата.
        PromptText.Text = $"Архив «{archiveName}» не открыт: возможно, превышен действующий предел памяти. "
            + "Если причина в неподдерживаемой возможности формата, подъём предела не поможет.";
        LimitsText.Text = $"Поднять предел до: {ByteSizeFormat.Format(proposedLimitBytes)}";
    }

    // Согласие → согласованный предел.
    private void OnRaise(object? sender, RoutedEventArgs e) => Close(_proposedLimitBytes);

    // Отмена → null (предел не поднимается).
    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
