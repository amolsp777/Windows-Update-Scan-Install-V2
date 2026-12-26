using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PatchConsole.Models;

public sealed class PatchRow : INotifyPropertyChanged
{
    private bool _selected;

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            OnPropertyChanged();
        }
    }

    public string Computer { get; set; } = "";
    public string KB { get; set; } = "";
    public string Title { get; set; } = "";
    public string Severity { get; set; } = "";
    public string Released { get; set; } = "";
    public string SizeText { get; set; } = "";
    public string Reboot { get; set; } = "";
    public string UpdateId { get; set; } = "";
    public int Revision { get; set; }
    public long SizeBytes { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ComputerItem : INotifyPropertyChanged
{
    private string _status = "Not scanned";

    public string Name { get; set; } = "";

    public bool IsAll { get; set; }

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
