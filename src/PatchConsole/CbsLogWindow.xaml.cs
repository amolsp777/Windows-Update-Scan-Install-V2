using System.Windows;
using System.Windows.Threading;
using PatchConsole.Services;

namespace PatchConsole;

public partial class CbsLogWindow : Window
{
    private readonly WuEngineClient _engine;
    private readonly string _computer;
    private readonly DispatcherTimer _timer;
    private string? _userName;
    private string? _password;
    private bool _askedForLogin;

    private void FitToOwnerOrScreen()
    {
        var work = SystemParameters.WorkArea;
        Width = Math.Min(920, Math.Max(320, work.Width - 16));
        Height = Math.Min(520, Math.Max(240, work.Height - 16));
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        var originLeft = Owner?.Left ?? work.Left;
        var originTop = Owner?.Top ?? work.Top;
        var originWidth = Owner?.Width ?? work.Width;
        var originHeight = Owner?.Height ?? work.Height;
        Left = originLeft + ((originWidth - Width) / 2);
        Top = originTop + ((originHeight - Height) / 2);
        if (Left < work.Left) Left = work.Left;
        if (Top < work.Top) Top = work.Top;
        if (Left + Width > work.Right) Left = work.Right - Width;
        if (Top + Height > work.Bottom) Top = work.Bottom - Height;
    }

    public CbsLogWindow(WuEngineClient engine, string computer)
    {
        InitializeComponent();
        DarkChrome.Apply(this);
        FitToOwnerOrScreen();
        _engine = engine;
        _computer = computer;
        TargetText.Text = "CBS log · " + computer;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) => await LoadTailAsync();
        Loaded += async (_, _) =>
        {
            await LoadTailAsync();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadTailAsync();

    private async Task LoadTailAsync()
    {
        var lines = new List<string>();
        try
        {
            var authFailed = false;
            await _engine.RunAsync("CbsTail", _computer, null, ev =>
            {
                if (ev.Type == "cbs") lines.Add(ev.Line);
                if (ev.Type == "error")
                {
                    lines.Add(ev.Message);
                    if (ev.Code == "auth") authFailed = true;
                }
            }, CancellationToken.None, _userName, _password);
            if (authFailed && !_askedForLogin && Owner is Window owner)
            {
                _askedForLogin = true;
                var dialog = new CredentialWindow(_computer) { Owner = owner };
                if (dialog.ShowDialog() == true)
                {
                    _userName = dialog.UserName;
                    _password = dialog.Password;
                    await LoadTailAsync();
                    return;
                }
            }
            CbsBox.Text = string.Join(Environment.NewLine, lines);
            CbsBox.ScrollToEnd();
        }
        catch (Exception ex)
        {
            CbsBox.Text = ex.Message;
        }
    }
}
