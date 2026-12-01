using System.Windows;
using System.Windows.Input;

namespace NoPlug;

/// <summary>退出监控前的密码确认框。</summary>
public partial class PasswordDialog : Window
{
    public string PasswordValue { get; private set; } = "";

    public PasswordDialog(string title, string message)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        Loaded += (_, _) => PasswordBox.Focus();
    }

    private void Ok_OnClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(PasswordBox.Password))
        {
            ErrorText.Text = "请输入密码。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        PasswordValue = PasswordBox.Password;
        DialogResult = true;
    }

    private void Cancel_OnClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void PasswordBox_OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Ok_OnClick(sender, e);
            e.Handled = true;
        }
    }
}
