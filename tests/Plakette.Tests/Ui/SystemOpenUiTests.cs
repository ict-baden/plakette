// SPDX-License-Identifier: MIT
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Avalonia.Threading;
using Plakette.Core.Format;
using Plakette.Core.Model;
using Plakette.Tests.TestSupport;
using Plakette.UI;
using SkiaSharp;

namespace Plakette.Tests.Ui;

/// <summary>
/// Dateien, die das System übergibt, während Plakette läuft (Spezifikation §9.1 „plakette datei.plakette öffnet die
/// Datei“; unter macOS kommt sie vom Finder als Ereignis, nicht in argv), und die mitgelieferte Symbolschrift.
/// </summary>
public sealed class SystemOpenUiTests
{
    private static void SaveLabel(string path, string content)
    {
        var doc = new LabelDocument { Setup = { WidthMm = 40, HeightMm = 20 } };
        doc.Items.Add(new TextItem { Name = "Zeile", Content = content, X = 1, Y = 1 });
        LabelFile.Save(doc, path);
    }

    [Fact]
    public void Nur_Dateiaktivierungen_liefern_einen_Pfad()
    {
        Assert.Null(App.ActivatedFile(new ActivatedEventArgs(ActivationKind.Reopen)));
        Assert.Null(App.ActivatedFile(new ActivatedEventArgs(ActivationKind.Background)));
        Assert.Null(App.ActivatedFile(new FileActivatedEventArgs([])));
    }

    [Fact]
    public void Vom_System_uebergebene_Datei_wird_nach_Rueckfrage_geoeffnet()
    {
        using var temp = new TempFolder();
        var path = temp.File("finder.plakette");
        SaveLabel(path, "Vom Finder");
        UiSession.Run(() =>
        {
            using var state = AppState.OpenDemo(strict: false);
            var window = new MainWindow(state);
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("start", window.CurrentSlug);

                // Ungespeicherte Änderungen: erst fragen; Abbrechen lässt das offene Etikett stehen
                state.MarkEdited();
                int asked = 0;
                var answer = UnsavedChoice.Cancel;
                state.AskUnsaved = () =>
                {
                    asked++;
                    return Task.FromResult(answer);
                };
                window.OpenFromSystem(path);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, asked);
                Assert.Null(state.DocumentPath);

                answer = UnsavedChoice.Discard;
                window.OpenFromSystem(path);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, asked);
                Assert.Equal(Path.GetFullPath(path), state.DocumentPath);
                Assert.Equal("Vom Finder", Assert.IsType<TextItem>(Assert.Single(state.Document.Items)).Content);
                Assert.False(state.IsDirty);
                Assert.Equal("designer", window.CurrentSlug);
            }
            finally
            {
                window.CloseDiscarding();
            }
        });
    }

    [Fact]
    public void Symbolschrift_heisst_Plakette_Icons_und_hat_die_Navigationszeichen()
    {
        UiSession.Run(() =>
        {
            using var stream = AssetLoader.Open(new Uri("avares://Plakette/Assets/PlaketteIcons.ttf"));
            using var typeface = SKTypeface.FromStream(stream);
            Assert.NotNull(typeface);
            Assert.Equal("Plakette Icons", typeface.FamilyName);
            // Start, Designer, Drucken, Drucker (Abweichung §9.2 Symbole)
            foreach (int codepoint in new[] { 0xE8A5, 0xED14, 0xE768, 0xE7F4 })
                Assert.True(typeface.ContainsGlyph(codepoint), $"Zeichen U+{codepoint:X4} fehlt");

            // So lädt ThemeManager sie unter Linux und macOS: Avalonia findet die Familie unter diesem Namen
            var family = new Avalonia.Media.FontFamily("avares://Plakette/Assets/PlaketteIcons.ttf#Plakette Icons");
            Assert.True(Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(new Avalonia.Media.Typeface(family), out var glyphs));
            Assert.Equal("Plakette Icons", glyphs!.FamilyName);
        });
    }

    /// <summary>Eine Karte oder ein Knopf ohne Zeichen fällt beim Hinsehen kaum auf: ein leeres "" an der Stelle des Symbols.</summary>
    [Fact]
    public void Kein_Symbol_ist_leer()
    {
        var root = Path.Combine(Ai.McpTestHost.RepositoryRoot(), "src", "Plakette", "UI");
        var empty = new System.Text.RegularExpressions.Regex(@"\b(Card|Action|Act|BannerButton|ServerButton)\("""", |(?<!string )Glyph = """"");
        var found = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => File.ReadLines(file).Select((line, i) => (Where: $"{Path.GetRelativePath(root, file)}:{i + 1}", Line: line)))
            .Where(l => empty.IsMatch(l.Line)).Select(l => l.Where);
        Assert.Empty(found);
    }
}
