using System.Windows;

namespace PatchConsole;

public partial class CredentialWindow : Window
{
    public CredentialWindow(string computer)
    {
        InitializeComponent();
        DarkChrome.Apply(this);
        PromptText.Text = computer + " did not accept the current Windows account. Enter an administrator account for that server.";
        UserBox.Text = computer + @"\Administrator";
        Loaded += (_, _) => UserBox.Focus();
    }

    public string UserName => UserBox.Text.Trim();

    public string Password => PasswordInput.Password;

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (UserName.Length == 0)
        {
            MessageBox.Show(this, "Enter a user name.", "Remote sign-in", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
