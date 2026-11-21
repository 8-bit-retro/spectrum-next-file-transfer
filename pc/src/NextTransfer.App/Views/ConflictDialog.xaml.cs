using System.Globalization;
using System.Windows;
using NextTransfer.App.Services;
using NextTransfer.Core;
using NextTransfer.Protocol;

namespace NextTransfer.App.Views;

public partial class ConflictDialog : Window
{
    public ConflictDialog(ConflictInfo info)
    {
        InitializeComponent();
        Heading.Text = $"'{PathUtil.GetName(info.DestinationPath, info.Job.Destination.Separator)}' already exists in {info.Job.Destination.DisplayName}";
        SourceInfo.Text = Describe(info.Source, info.SourcePath);
        ExistingInfo.Text = Describe(info.Existing, info.DestinationPath);
    }

    /// <summary>Closing the window without choosing cancels the job, which leaves no partial file behind.</summary>
    public ConflictResolution Result { get; private set; } = new(ConflictChoice.Cancel);

    private static string Describe(DirEntry entry, string path)
    {
        var modified = entry.Modified?.ToString("g", CultureInfo.CurrentCulture) ?? "unknown date";
        return entry.IsDirectory ? $"Folder, modified {modified}\n{path}" : $"{Format.Size(entry.Size)}, modified {modified}\n{path}";
    }

    private void Choose(ConflictChoice choice)
    {
        Result = new ConflictResolution(choice, ApplyToAll.IsChecked == true && choice != ConflictChoice.Cancel);
        DialogResult = true;
    }

    private void OnOverwrite(object sender, RoutedEventArgs e) => Choose(ConflictChoice.Overwrite);
    private void OnSkip(object sender, RoutedEventArgs e) => Choose(ConflictChoice.Skip);
    private void OnKeepBoth(object sender, RoutedEventArgs e) => Choose(ConflictChoice.KeepBoth);
    private void OnCancel(object sender, RoutedEventArgs e) => Choose(ConflictChoice.Cancel);
}
