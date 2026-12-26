using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using PatchConsole.Models;
using PatchConsole.Services;

namespace PatchConsole;

public partial class MainWindow : Window
{
    private readonly WuEngineClient _engine = new();
    private readonly ObservableCollection<ComputerItem> _computers = new();
    private readonly ObservableCollection<PatchRow> _patches = new();
    private readonly ICollectionView _patchView;
    private readonly ICollectionView _computerView;
    private readonly string _logPath;
    private readonly Dictionary<string, RemoteLogin> _logins = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;
    private bool _remoteEnabled;
    private string _lastErrorCode = "";

    private sealed record RemoteLogin(string UserName, string Password);

    public MainWindow()
    {
        InitializeComponent();
        DarkChrome.Apply(this);
        FitToScreen();
        var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PatchConsole", "Logs");
        Directory.CreateDirectory(logDir);
        _logPath = Path.Combine(logDir, $"Patch_{DateTime.Now:yyyyMMdd_HHmmss}.log");

        _computers.Add(new ComputerItem { Name = "All computers", Status = "Scan every computer in the list", IsAll = true });
        _computers.Add(new ComputerItem { Name = Environment.MachineName, Status = "This PC" });
        _computerView = CollectionViewSource.GetDefaultView(_computers);
        _computerView.Filter = FilterComputer;
        ComputerList.ItemsSource = _computerView;
        HostStatus.Text = Environment.MachineName;

        _patchView = CollectionViewSource.GetDefaultView(_patches);
        _patchView.Filter = FilterPatch;
        PatchGrid.ItemsSource = _patchView;
        ApplyRemoteMode(false);
        AppendLog("Ready. This PC is selected. Turn on remote computers to scan other servers.");
    }

    private void FitToScreen()
    {
        var work = SystemParameters.WorkArea;
        var width = Math.Min(work.Width - 16, Math.Max(640, work.Width * 0.90));
        var height = Math.Min(work.Height - 16, Math.Max(420, work.Height * 0.90));
        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);
        MinWidth = Math.Min(MinWidth, width);
        MinHeight = Math.Min(MinHeight, height);
        Width = width;
        Height = height;
        Left = work.Left + ((work.Width - Width) / 2);
        Top = work.Top + ((work.Height - Height) / 2);
        ApplyCompactLayout(width);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyCompactLayout(e.NewSize.Width);

    private void ApplyCompactLayout(double width)
    {
        if (ComputerColumn is null) return;
        ComputerColumn.Width = new GridLength(width < 1100 ? 200 : 248);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => RefreshHealth();

    private void Recheck_Click(object sender, RoutedEventArgs e) => RefreshHealth();

    private void StartServices_Click(object sender, RoutedEventArgs e)
    {
        AppendLog(SystemHealth.StartUpdateServices());
        RefreshHealth();
    }

    private void RefreshHealth()
    {
        var health = SystemHealth.Read();
        DiskText.Text = health.DiskText;
        ServiceText.Text = health.ServiceText;
        RebootText.Text = health.RebootText;
        DiskText.Foreground = health.DiskOk ? BrushFrom("#34D399") : BrushFrom("#FBBF24");
        ServiceText.Foreground = health.ServicesOk ? BrushFrom("#34D399") : BrushFrom("#F87171");
        RebootText.Foreground = health.RebootPending ? BrushFrom("#FBBF24") : BrushFrom("#34D399");
        StartServicesButton.Visibility = health.ServicesOk ? Visibility.Collapsed : Visibility.Visible;
        AppendLog(health.DiskText + " | " + health.ServiceText + " | " + health.RebootText);
    }

    private static System.Windows.Media.Brush BrushFrom(string hex)
        => (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!;

    private bool FilterComputer(object item)
    {
        if (item is not ComputerItem computer) return false;
        if (_remoteEnabled) return true;
        return !computer.IsAll && IsLocalComputer(computer.Name);
    }

    private static bool IsLocalComputer(string name)
        => name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    private void ScanScope_Changed(object sender, RoutedEventArgs e)
    {
        if (RemoteRadio is null || _computerView is null) return;
        ApplyRemoteMode(RemoteRadio.IsChecked == true);
    }

    private void ApplyRemoteMode(bool remoteEnabled)
    {
        _remoteEnabled = remoteEnabled;
        _computerView.Refresh();
        RemoteAddPanel.Visibility = remoteEnabled ? Visibility.Visible : Visibility.Collapsed;
        RemoveComputerButton.Visibility = remoteEnabled ? Visibility.Visible : Visibility.Collapsed;
        ComputerHint.Text = remoteEnabled
            ? "Add remote names for WinRM. Separate several names with commas or spaces."
            : "Scan and install on this PC.";

        var target = remoteEnabled
            ? _computers.First(c => c.IsAll)
            : _computers.First(c => IsLocalComputer(c.Name));
        ComputerList.SelectedItem = target;
        _patchView?.Refresh();
        ShowSelectedComputer();
        if (IsLoaded)
        {
            AppendLog(remoteEnabled
                ? "Remote computers enabled. Scan and install can use WinRM."
                : "Remote computers disabled. Scan and install use this PC only.");
        }
    }

    private bool FilterPatch(object item)
    {
        if (item is not PatchRow row) return false;
        if (!_remoteEnabled && !IsLocalComputer(row.Computer)) return false;
        if (ComputerList.SelectedItem is ComputerItem selected && !selected.IsAll &&
            !row.Computer.Equals(selected.Name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var query = FilterBox.Text?.Trim() ?? "";
        if (query.Length == 0) return true;
        return Contains(row.Computer, query) || Contains(row.KB, query) || Contains(row.Title, query) || Contains(row.Severity, query);
    }

    private void ComputerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _patchView?.Refresh();
        ShowSelectedComputer();
    }

    private void ShowSelectedComputer()
    {
        if (PatchScopeText is null) return;
        if (ComputerList.SelectedItem is not ComputerItem item || item.IsAll)
        {
            PatchScopeText.Text = "All computers";
            return;
        }

        var count = _patches.Count(p => p.Computer.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        PatchScopeText.Text = count == 0
            ? item.Name + " · " + item.Status
            : item.Name + " · " + count + " missing patch(es)";
        SourceStatus.Text = item.Name + " · " + item.Status;
    }

    private static bool Contains(string value, string query)
        => value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => _patchView.Refresh();

    private void AddComputer_Click(object sender, RoutedEventArgs e)
    {
        if (!_remoteEnabled)
        {
            AppendLog("Turn on remote computers before adding a server.");
            return;
        }
        var names = ComputerBox.Text
            .Split(new[] { ',', ';', '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => name.TrimStart('\\'))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0) return;

        var added = 0;
        foreach (var name in names)
        {
            if (_computers.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                AppendLog(name + " is already in the list.");
                continue;
            }

            var local = name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
            _computers.Add(new ComputerItem { Name = name, Status = local ? "This PC" : "Remote · WinRM" });
            AppendLog("Added " + name + ".");
            added++;
        }

        ComputerBox.Clear();
        if (added > 1) AppendLog("Added " + added + " computers. Scan checks them one at a time.");
    }

    private void RemoveComputer_Click(object sender, RoutedEventArgs e)
    {
        if (ComputerList.SelectedItem is not ComputerItem item) return;
        if (item.IsAll || item.Name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            AppendLog(item.IsAll ? "All computers stays in the list." : "This PC stays in the list.");
            return;
        }
        _computers.Remove(item);
        AppendLog("Removed " + item.Name + ".");
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = ComputerList.SelectedItem as ComputerItem;
        List<ComputerItem> targets;
        if (!_remoteEnabled)
        {
            targets = _computers.Where(c => IsLocalComputer(c.Name)).ToList();
            selected = targets[0];
            ComputerList.SelectedItem = selected;
        }
        else
        {
            targets = selected is null || selected.IsAll
                ? _computers.Where(c => !c.IsAll).ToList()
                : new List<ComputerItem> { selected };
        }
        SetBusy(true, targets.Count == 1 ? "Scanning " + targets[0].Name + "..." : "Scanning...");
        if (targets.Count == 1)
        {
            var oldRows = _patches.Where(p => p.Computer.Equals(targets[0].Name, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var row in oldRows) _patches.Remove(row);
        }
        else
        {
            _patches.Clear();
        }
        var index = 0;
        foreach (var computer in targets)
        {
            index++;
            computer.Status = "Scanning";
            ShowSelectedComputer();
            SetProgress((int)((index - 1) * 100.0 / targets.Count), "Scanning " + computer.Name);
            var failed = await ScanComputerAsync(computer);
            if (failed && _lastErrorCode == "auth" && AskForLogin(computer.Name))
            {
                computer.Status = "Scanning";
                failed = await ScanComputerAsync(computer);
            }
            if (computer.Status == "Scanning")
            {
                computer.Status = failed ? "Scan failed" : "Scanned";
            }
            ShowSelectedComputer();
        }
        var missing = selected is null || selected.IsAll
            ? _patches.Count
            : _patches.Count(p => p.Computer.Equals(selected.Name, StringComparison.OrdinalIgnoreCase));
        var finished = targets.Count == 1
            ? $"{targets[0].Name} scan finished. {missing} missing patch(es)."
            : $"Scan finished. {missing} missing patch(es).";
        SetProgress(100, finished);
        RefreshHealth();
        ShowSelectedComputer();
        SetBusy(false, StatusText.Text);
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = _patches.Where(p => p.Selected).ToList();
        if (!_remoteEnabled)
        {
            selected = selected.Where(p => IsLocalComputer(p.Computer)).ToList();
        }
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Select at least one missing patch.", "Nothing selected", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var names = string.Join(Environment.NewLine, selected.Select(p => $"{p.Computer}  {p.KB}  {p.Title}"));
        var answer = MessageBox.Show(this, "Install these patches?" + Environment.NewLine + Environment.NewLine + names,
            "Confirm install", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        SetBusy(true, "Installing...");
        var rebootNeeded = false;
        foreach (var group in selected.GroupBy(p => p.Computer, StringComparer.OrdinalIgnoreCase))
        {
            var requestPath = Path.Combine(Path.GetTempPath(), "PatchConsole-Install-" + Guid.NewGuid().ToString("N") + ".json");
            var payload = group.Select(p => new { UpdateID = p.UpdateId, Revision = p.Revision }).ToList();
            await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(payload));
            AppendLog("Installing " + payload.Count + " patch(es) on " + group.Key + ".");
            try
            {
                var failed = await InstallComputerAsync(group.Key, requestPath, value => rebootNeeded = rebootNeeded || value);
                if (failed && _lastErrorCode == "auth" && AskForLogin(group.Key))
                {
                    await InstallComputerAsync(group.Key, requestPath, value => rebootNeeded = rebootNeeded || value);
                }
            }
            catch (Exception ex)
            {
                AppendLog(group.Key + ": " + ex.Message);
            }
            finally
            {
                try { File.Delete(requestPath); } catch { /* temp file */ }
            }
        }

        var done = rebootNeeded
            ? "Install finished. A reboot is required to complete one or more patches."
            : "Install finished.";
        SetProgress(100, done);
        AppendLog(done);
        RefreshHealth();
        SetBusy(false, done);
        MessageBox.Show(this, done, "Install", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async Task<bool> ScanComputerAsync(ComputerItem computer)
    {
        var failed = false;
        _lastErrorCode = "";
        var login = LoginFor(computer.Name);
        try
        {
            await _engine.RunAsync("Scan", computer.Name, null, ev => Dispatcher.Invoke(() => HandleEvent(computer, ev, ref failed)), CancellationToken.None, login?.UserName, login?.Password);
        }
        catch (Exception ex)
        {
            failed = true;
            AppendLog(computer.Name + ": " + ex.Message);
        }
        return failed;
    }

    private async Task<bool> InstallComputerAsync(string computer, string requestPath, Action<bool> setReboot)
    {
        var failed = false;
        _lastErrorCode = "";
        var login = LoginFor(computer);
        var rebootNeeded = false;
        await _engine.RunAsync("Install", computer, requestPath, ev => Dispatcher.Invoke(() =>
        {
            HandleEvent(null, ev, ref failed);
            if (ev.Type == "installResult" && ev.Success)
            {
                var match = _patches.FirstOrDefault(p =>
                    p.Computer.Equals(ev.Computer, StringComparison.OrdinalIgnoreCase) &&
                    p.UpdateId.Equals(ev.UpdateId, StringComparison.OrdinalIgnoreCase) &&
                    p.Revision == ev.Revision);
                if (match is not null) _patches.Remove(match);
            }
            if (ev.Type == "installResult" && ev.Reboot == "Yes") rebootNeeded = true;
        }), CancellationToken.None, login?.UserName, login?.Password);
        if (rebootNeeded) setReboot(true);
        return failed;
    }

    private RemoteLogin? LoginFor(string computer)
        => _logins.TryGetValue(computer, out var login) ? login : null;

    private bool AskForLogin(string computer)
    {
        var dialog = new CredentialWindow(computer) { Owner = this };
        if (dialog.ShowDialog() != true) return false;
        _logins[computer] = new RemoteLogin(dialog.UserName, dialog.Password);
        AppendLog("Retrying " + computer + " with the supplied account.");
        return true;
    }

    private void HandleEvent(ComputerItem? computer, EngineEvent ev, ref bool flag)
    {
        switch (ev.Type)
        {
            case "log":
                AppendLog(ev.Message);
                break;
            case "update":
                _patches.Add(new PatchRow
                {
                    Computer = ev.Computer,
                    KB = ev.Kb,
                    Title = ev.Title,
                    Severity = ev.Severity,
                    Released = ev.Released,
                    SizeBytes = ev.SizeBytes,
                    SizeText = FormatSize(ev.SizeBytes),
                    Reboot = ev.Reboot,
                    UpdateId = ev.UpdateId,
                    Revision = ev.Revision
                });
                break;
            case "scanDone":
                if (computer is not null)
                {
                    computer.Status = ev.Count == 0 ? "No missing patches" : ev.Count + " missing";
                }
                SourceStatus.Text = ev.Computer + " · " + ev.Source + (ev.PendingReboot ? " · reboot pending" : "");
                AppendLog($"{ev.Computer}: {ev.Count} missing patch(es) from {ev.Source}.");
                ShowSelectedComputer();
                break;
            case "progress":
                SetProgress(ev.Percent, ev.Status);
                break;
            case "installResult":
                AppendLog((ev.Success ? "Installed " : "Install failed ") + ev.Title, ev.Success ? "ok" : "error");
                break;
            case "error":
                flag = true;
                _lastErrorCode = ev.Code;
                if (computer is not null) computer.Status = "Failed";
                AppendLog((string.IsNullOrWhiteSpace(ev.Computer) ? "" : ev.Computer + ": ") + ev.Message, "error");
                break;
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (PatchRow row in _patchView) row.Selected = true;
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _patches) row.Selected = false;
    }

    private void CbsLog_Click(object sender, RoutedEventArgs e)
    {
        var selectedComputer = ComputerList.SelectedItem as ComputerItem;
        var computer = !_remoteEnabled || selectedComputer is null || selectedComputer.IsAll
            ? Environment.MachineName
            : selectedComputer.Name;
        var window = new CbsLogWindow(_engine, computer) { Owner = this };
        window.Show();
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        ScanButton.IsEnabled = !busy;
        InstallButton.IsEnabled = !busy;
        StatusText.Text = status;
    }

    private void SetProgress(int percent, string status)
    {
        var value = Math.Max(0, Math.Min(100, percent));
        WorkProgress.Value = value;
        PercentText.Text = value + "%";
        if (!string.IsNullOrWhiteSpace(status)) StatusText.Text = status;
    }

    private void AppendLog(string message, string? kind = null)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        var line = stamp + "  " + message;
        var tone = kind ?? ClassifyLog(message);
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        paragraph.Inlines.Add(new Run(stamp + "  ") { Foreground = BrushFrom("#8FB0BC") });
        paragraph.Inlines.Add(new Run(message) { Foreground = BrushFrom(LogColor(tone)) });
        LogBox.Document.Blocks.Add(paragraph);
        LogBox.ScrollToEnd();
        try { File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8); } catch { /* log file is best effort */ }
    }

    private static string ClassifyLog(string message)
    {
        var text = message.ToLowerInvariant();
        if (ContainsAny(text, "failed", "error", "denied", "rejected", "dns has no", "cannot ", "could not", "unable "))
            return "error";
        if (ContainsAny(text, "reboot", "already", "stays", "stopped", "pending", "retrying"))
            return "warn";
        if (text.StartsWith("installed ", StringComparison.Ordinal) || ContainsAny(text, "scan finished", "install finished", "added ", "missing patch", "no missing", "services running"))
            return "ok";
        if (ContainsAny(text, "scanning", "connecting", "installing"))
            return "action";
        return "info";
    }

    private static bool ContainsAny(string text, params string[] parts)
        => parts.Any(text.Contains);

    private static string LogColor(string kind) => kind switch
    {
        "error" => "#F87171",
        "warn" => "#FBBF24",
        "ok" => "#34D399",
        "action" => "#7DD3FC",
        _ => "#E7F0F4"
    };

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "n/a";
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):0.0} GB";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):0} MB";
        return $"{bytes / 1024.0:0} KB";
    }
}
