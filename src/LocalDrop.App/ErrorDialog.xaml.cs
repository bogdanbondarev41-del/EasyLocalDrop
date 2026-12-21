using System;
using System.Windows;

namespace LocalDrop.App;

public partial class ErrorDialog : Window
{
    public ErrorDialog(string title, string message, string diagnostics)
    {
        InitializeComponent();
        ErrorTitle.Text = title;
        ErrorMessage.Text = message;
        DiagnosticText.Text = diagnostics;
    }

    private void CopyDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(DiagnosticText.Text ?? "");
            CopyDiagnosticButton.Content = "Диагностика скопирована";
        }
        catch
        {
            CopyDiagnosticButton.Content = "Буфер занят — попробуй ещё раз";
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
