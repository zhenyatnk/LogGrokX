using System.Windows;

namespace LogGrokX;

public partial class ConfirmationWindow
{
    public ConfirmationWindow(string title, string message, string confirmText)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        Loaded += (_, _) => CancelButton.Focus();
    }

    public static bool Confirm(Window owner, string title, string message, string confirmText) =>
        new ConfirmationWindow(title, message, confirmText) { Owner = owner }.ShowDialog() == true;

    private void OnConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
