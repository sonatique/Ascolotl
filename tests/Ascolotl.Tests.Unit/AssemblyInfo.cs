using Avalonia.Headless;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Ascolotl.Tests.Unit.Ui.HeadlessApp))]
// One collection for the whole assembly: with one per test class, a class started its app while the windows of the previous class were still alive,
// and a layout met a font cache that had just been thrown away. Turning parallelization off alone did not hold.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]
