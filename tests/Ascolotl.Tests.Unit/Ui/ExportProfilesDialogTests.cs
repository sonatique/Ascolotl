using System.Collections.ObjectModel;
using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class ExportProfilesDialogTests
{
    [AvaloniaFact]
    public void OffersEveryFormat_IncludingWord()
    {
        var profiles = new ObservableCollection<ExportProfile>
        {
            new() { Name = "Review", Format = ExportFormat.Docx, OutputFolder = "out" },
        };

        var dialog = new ExportProfilesDialog(profiles);
        var box = dialog.FindControl<ComboBox>("FormatBox")!;
        var names = box.ItemsSource!.Cast<string>().ToList();

        Assert.Equal(Enum.GetValues<ExportFormat>().Length, names.Count); // a new format cannot be forgotten here
        Assert.Contains(ExportFormat.Docx.DisplayName(), names);
        Assert.Equal(names.IndexOf(ExportFormat.Docx.DisplayName()), box.SelectedIndex);
    }
}
