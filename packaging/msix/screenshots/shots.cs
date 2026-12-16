#:project ../../../tests/Ascolotl.Tests.Unit/Ascolotl.Tests.Unit.csproj
#:property PublishAot=false
// Renders the Store screenshots: the real app, real renderer and fonts, an interface language and a sample document.
// Args: <out-dir> <sample.adoc> [<ui-language> <display-name>]; anchors come from the sample's own lines.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;

var outDir = Directory.CreateDirectory(args[0]).FullName;
var sample = File.ReadAllText(args[1]);
UiLanguage.Apply(args.Length > 2 ? args[2] : "en");
var lines = sample.ReplaceLineEndings("\n").Split("\n");
var headings = lines.Where(l => l.StartsWith("== ")).ToArray();
var regen = headings[1];
var fromText = lines.SkipWhile(l => l != headings[0]).Skip(1).First(l => l.Length > 0);
var toText = lines.Where(l => l.StartsWith("* ")).ElementAt(1)[2..];
AppBuilder.Configure<Ascolotl.App.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
var app = Application.Current!;
app.RequestedThemeVariant = ThemeVariant.Light;

var vm = new MainWindowViewModel(new MockFileService(), new MockDialogService(), new AdocRenderService(),
    new MockExportService(), new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), 0);
var window = new MainWindow { DataContext = vm, Width = 1920, Height = 1080 };
window.Show();
vm.NewDocumentCommand.Execute(null);
var doc = vm.SelectedDocument!;
doc.DisplayName = args.Length > 3 ? args[3] : "axolotl.adoc";
doc.SourceText = sample;
doc.ZoomLevel = 125;
vm.ShowOutlinePane = true;

void Settle(int ms = 1500)
{
    var until = DateTime.UtcNow.AddMilliseconds(ms);
    while (DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Thread.Sleep(30);
    }
}
void Key(Key key, RawInputModifiers mods = RawInputModifiers.None) { window.KeyPress(key, mods, PhysicalKey.None, null); Settle(200); }
var shownText = typeof(PreviewView).Assembly.GetType("Ascolotl.App.Views.Assist.PageSpelling")!.GetMethod("ShownText", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
TextBlock Shown(string text) => window.GetVisualDescendants().OfType<TextBlock>().First(t => ((string?)shownText.Invoke(null, [t, null]))?.Contains(text) == true);
Point At(TextBlock t, int index)
{
    var r = t.TextLayout.HitTestTextPosition(index);
    return t.TranslatePoint(new Point(r.X + t.Padding.Left + 1, r.Y + t.Padding.Top + r.Height / 2), window)!.Value;
}
void Shot(string name)
{
    Settle();
    window.CaptureRenderedFrame()?.Dispose(); // the first frame can still lack the last change
    Settle(200);
    using var f = window.CaptureRenderedFrame()!;
    f.Save(Path.Combine(outDir, name));
    Console.WriteLine(name);
}

// 1. Split, light, with the outline.
vm.EditorMode = EditorMode.Split;
vm.RequestRender(immediate: true);
Settle(3000);
doc.MarkClean();
var source = window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First();
source.CaretOffset = sample.IndexOf(regen) + regen.Length;
source.TextArea.Focus();
Shot("1-split-light.png");

// 2. WYSIWYG, light, typing in the page: the second bold word selected, the format bar over it.
var bold = lines.First(l => l.Count(c => c == '*') == 4).Split('*')[3];
vm.EditorMode = EditorMode.Wysiwyg;
Settle(2000);
var typed = Shown(bold);
var word = At(typed, ((string)shownText.Invoke(null, [typed, null])!).IndexOf(bold));
window.MouseDown(word, MouseButton.Left);
window.MouseUp(word, MouseButton.Left);
Settle(500);
foreach (var _ in bold) Key(Avalonia.Input.Key.Right, RawInputModifiers.Shift);
Shot("2-wysiwyg-edit-light.png");
Key(Avalonia.Input.Key.Escape);

// 3. Read, dark, a selection dragged across a paragraph and a list.
app.RequestedThemeVariant = ThemeVariant.Dark;
vm.EditorMode = EditorMode.Read;
Settle(2000);
var from = Shown(fromText);
var to = Shown(toText);
window.MouseDown(At(from, 0), MouseButton.Left);
Settle(100);
var toEnd = ((string)shownText.Invoke(null, [to, null])!).IndexOf(toText) + toText.Length - 1;
window.MouseMove(At(to, toEnd));
Settle(100);
window.MouseUp(At(to, toEnd), MouseButton.Left);
Shot("3-read-dark.png");

// 4. Page Preview, light: the exported PDF's pages.
app.RequestedThemeVariant = ThemeVariant.Light;
vm.EditorMode = EditorMode.Wysiwyg;
vm.PagePreview = true;
Settle(4000);
Shot("4-page-preview-light.png");
