using System.ComponentModel;
using System.Runtime.CompilerServices;
using FlashPack.Core.Models;

namespace FlashPack.App.ViewModels;

public sealed class FileRowViewModel : INotifyPropertyChanged
{
    private bool _isMustInclude;

    public FileRowViewModel(ScannedFile file)
    {
        File = file;
    }

    public ScannedFile File { get; }
    public string FileName => File.FileName;
    public string RelativeFolder => File.RelativeFolder;
    public string RelativePath => File.RelativePath;
    public string Extension => File.Extension;
    public long SizeBytes => File.SizeBytes;
    public string FormattedSize => ByteSizeFormatter.Format(File.SizeBytes);
    public int DuplicateCount => File.DuplicateCount;
    public string DuplicateLabel => File.DuplicateCount > 0 ? $"+{File.DuplicateCount}" : string.Empty;

    public bool IsMustInclude
    {
        get => _isMustInclude;
        set
        {
            if (_isMustInclude == value)
                return;
            _isMustInclude = value;
            OnPropertyChanged();
            MustIncludeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? MustIncludeChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
