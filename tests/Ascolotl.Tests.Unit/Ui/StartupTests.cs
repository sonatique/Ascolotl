using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class StartupTests
{
    /// <summary>The digits' font feature is written out, not parsed, as that takes time at startup: it is the same one.</summary>
    [AvaloniaFact]
    public void TabularFigures_AreTnum() =>
        Assert.Equal([FontFeature.Parse("tnum=1")], Assert.IsType<FontFeatureCollection>(Application.Current!.FindResource("TabularFigures")));
}
