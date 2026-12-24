// SPDX-License-Identifier: MIT
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Plakette.Core.Data;
using Plakette.Core.Data.Databases;
using Plakette.Core.Forms;
using Plakette.Core.Model;
using LabelLayout = Plakette.Core.Rendering.LabelLayout;
using LabelRenderer = Plakette.Core.Rendering.LabelRenderer;
using RenderOptions = Plakette.Core.Rendering.RenderOptions;
using Plakette.Core.Resources;
using Plakette.UI.Rendering;

namespace Plakette.UI.Forms;

// Die Bedienelemente je Objektart (FO-155 … FO-195) und ihre gemeinsamen Einstellungen (FO-127 … FO-154)
internal sealed partial class FormView
{
    private static string Format(string pattern, params object?[] args) => string.Format(CultureInfo.CurrentCulture, pattern, args);

    /// <summary>Baut das Bedienelement eines Objekts (mit Kindern bei Gruppen) und meldet es an.</summary>
    private Control Build(FormObject obj)
    {
        Control control = obj.Type switch
        {
            FormObjectTypes.Frame => Frame(obj),
            FormObjectTypes.Text => TextObject(obj),
            FormObjectTypes.Picture => Picture(obj),
            FormObjectTypes.Button => ButtonObject(obj),
            FormObjectTypes.ButtonGroup => ButtonGroup(obj),
            FormObjectTypes.EditField or FormObjectTypes.MemoField => Edit(obj),
            FormObjectTypes.ComboBox => Combo(obj),
            FormObjectTypes.ListBox => List(obj),
            FormObjectTypes.RadioGroup => Radio(obj),
            FormObjectTypes.CheckBox => Check(obj),
            FormObjectTypes.DatabaseTable => Table(obj),
            FormObjectTypes.DatabaseNavigator => Navigator(obj),
            FormObjectTypes.DatabaseSearch => Search(obj),
            FormObjectTypes.LabelPreview => Preview(obj),
            FormObjectTypes.DataInitialization => DataInitialization(obj),
            FormObjectTypes.PrinterSettings => PrinterSettings(obj),
            FormObjectTypes.PrintQuantity => Quantity(obj),
            FormObjectTypes.Group => Group(obj),
            _ => Unknown(obj),
        };
        Common(obj, control);
        _controls[obj.Id] = control;
        return control;
    }

    /// <summary>Gemeinsame Einstellungen: Name, Tooltip, Schrift, Farben, Schreibschutz, Tab-Reihenfolge, Richtung, Mausereignisse.</summary>
    private void Common(FormObject obj, Control control)
    {
        control.Name = obj.Id;
        AutomationProperties.SetName(control, obj.Name.Length > 0 ? obj.Name : obj.Id);
        if (obj.Get("description") is { Length: > 0 } description) AutomationProperties.SetHelpText(control, description);
        ToolTip.SetTip(control, Tooltip(obj));
        if (FormAccess.IsTrue(obj.Get("rightToLeft"))) control.FlowDirection = FlowDirection.RightToLeft;
        int tab = FormAccess.ToInt(obj.Get("tabOrder"));
        if (tab > 0) KeyboardNavigation.SetTabIndex(control, tab);
        if (!FormAccess.IsTrue(obj.Get("tabStop"))) KeyboardNavigation.SetIsTabStop(control, false);
        if (control is TemplatedControl templated)
        {
            ApplyFont(obj, templated);
            if (FormUi.Brush(obj.Get("backgroundColor")) is { } back) templated.Background = back;
        }
        else if (control is TextBlock block) ApplyFont(obj, block);
        if (control is Panel panel && FormUi.Brush(obj.Get("backgroundColor")) is { } fill) panel.Background = fill;
        if (control is Border border && FormUi.Brush(obj.Get("backgroundColor")) is { } fillBorder) border.Background = fillBorder;
        if (FormAccess.IsTrue(obj.Get("readOnly")))
        {
            if (control is TextBox box) box.IsReadOnly = true;
            else if (obj.Type is FormObjectTypes.CheckBox or FormObjectTypes.ComboBox or FormObjectTypes.ListBox or FormObjectTypes.RadioGroup or FormObjectTypes.ButtonGroup)
                control.IsHitTestVisible = false;
        }
        var descriptor = FormCatalog.Object(obj.Type);
        if (descriptor?.Events.Contains(FormEvents.MouseEnter) == true)
        {
            control.PointerEntered += (_, _) => _ = RaiseAsync(obj, FormEvents.MouseEnter);
            control.PointerExited += (_, _) => _ = RaiseAsync(obj, FormEvents.MouseLeave);
        }
        if (descriptor?.Events.Contains(FormEvents.Focus) == true)
        {
            control.GotFocus += (_, _) => _ = RaiseAsync(obj, FormEvents.Focus);
            control.LostFocus += (_, _) => _ = RaiseAsync(obj, FormEvents.Leave);
        }
    }

    private void ApplyFont(FormObject obj, TemplatedControl control)
    {
        string font = obj.Get("fontName") is { Length: > 0 } f ? f : Session?.Current?.Get("fontName") ?? "";
        if (font.Length > 0) control.FontFamily = new FontFamily(font);
        control.FontSize = FormUi.Points(FormAccess.ToDouble(obj.Get("fontSize"), 10));
        control.FontWeight = Weight(obj);
        control.FontStyle = FormAccess.IsTrue(obj.Get("fontItalic")) ? FontStyle.Italic : FontStyle.Normal;
        if (FormUi.Brush(obj.Get("fontColor")) is { } color) control.Foreground = color;
    }

    private void ApplyFont(FormObject obj, TextBlock block)
    {
        string font = obj.Get("fontName") is { Length: > 0 } f ? f : Session?.Current?.Get("fontName") ?? "";
        if (font.Length > 0) block.FontFamily = new FontFamily(font);
        block.FontSize = FormUi.Points(FormAccess.ToDouble(obj.Get("fontSize"), 10));
        block.FontWeight = Weight(obj);
        block.FontStyle = FormAccess.IsTrue(obj.Get("fontItalic")) ? FontStyle.Italic : FontStyle.Normal;
        var decorations = new TextDecorationCollection();
        if (FormAccess.IsTrue(obj.Get("fontUnderline"))) decorations.AddRange(TextDecorations.Underline);
        if (FormAccess.IsTrue(obj.Get("fontStrikeout"))) decorations.AddRange(TextDecorations.Strikethrough);
        if (decorations.Count > 0) block.TextDecorations = decorations;
        if (FormUi.Brush(obj.Get("fontColor")) is { } color) block.Foreground = color;
    }

    private static FontWeight Weight(FormObject obj) => obj.Get("fontWeight") switch
    {
        "bold" => FontWeight.Bold,
        "semiBold" => FontWeight.SemiBold,
        _ => FontWeight.Normal,
    };

    private static HorizontalAlignment Horizontal(string value) => value switch
    {
        "center" => HorizontalAlignment.Center,
        "right" => HorizontalAlignment.Right,
        _ => HorizontalAlignment.Left,
    };

    private static TextAlignment TextAlign(string value) => value switch
    {
        "center" => TextAlignment.Center,
        "right" => TextAlignment.Right,
        _ => TextAlignment.Left,
    };

    private string Render(string template) => Session?.RenderOrRaw(template) ?? template;

    // ================= Einfache Objekte =================

    private Control Unknown(FormObject obj)
    {
        var border = new Border { BorderThickness = new Thickness(1) };
        border.SetResource(Border.BorderBrushProperty, "SystemFillColorCriticalBrush");
        border.Child = FormUi.Text(Format(FormStrings.Form_Ui_UnknownObject, obj.Type), "caption");
        return border;
    }

    private Control Frame(FormObject obj)
    {
        bool border = FormAccess.IsTrue(obj.Get("showBorder")) && obj.Get("shape") != "none";
        var frame = new Border
        {
            BorderThickness = new Thickness(border ? Math.Max(0, FormAccess.ToInt(obj.Get("lineWidth"), 1)) : 0),
            CornerRadius = new CornerRadius(obj.Get("borderStyle") is "raised" or "raisedBorder" ? 6 : 3),
        };
        frame.SetResource(Border.BorderBrushProperty, obj.Get("borderStyle") is "sunken" or "sunkenBorder" ? "ControlStrokeColorDefaultBrush" : "CardStrokeColorDefaultBrush");
        if (obj.Get("borderStyle") is "raised" or "raisedBorder" or "sunkenBorder") frame.SetResource(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        if (obj.Get("caption") is { Length: > 0 } caption && obj.Get("shape") == "box")
        {
            var title = FormUi.Text(Render(caption), "bodyStrong");
            title.Margin = new Thickness(8, 4, 8, 0);
            title.VerticalAlignment = VerticalAlignment.Top;
            frame.Child = title;
            _refreshers.Add(() => title.Text = Render(caption));
        }
        frame.IsHitTestVisible = false;
        return frame;
    }

    private Control TextObject(FormObject obj)
    {
        var block = new TextBlock
        {
            TextWrapping = FormAccess.IsTrue(obj.Get("wordWrap")) ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextAlignment = TextAlign(obj.Get("alignment")),
            VerticalAlignment = VerticalAlignment.Center,
        };
        void Refresh() => block.Text = obj.Get("variable") is { Length: > 0 } v ? ValueOf(v) : Render(obj.Get("caption"));
        Refresh();
        _refreshers.Add(Refresh);
        block.PointerReleased += (_, _) => _ = RaiseAsync(obj, FormEvents.Click);
        return block;
    }

    private Control Picture(FormObject obj)
    {
        var bitmap = LoadImage(obj.Get("image"), obj.Get("imageAsset"));
        Control result;
        if (obj.Get("sizeMode") == "tile" && bitmap is not null)
            result = new Border { Background = new ImageBrush(bitmap) { TileMode = TileMode.Tile, DestinationRect = new RelativeRect(0, 0, bitmap.Size.Width, bitmap.Size.Height, RelativeUnit.Absolute) } };
        else
            result = new Image
            {
                Source = bitmap,
                Stretch = obj.Get("sizeMode") switch { "none" => Stretch.None, "fill" => Stretch.Fill, "uniformFill" => Stretch.UniformToFill, _ => Stretch.Uniform },
            };
        result.PointerReleased += (_, _) =>
        {
            _ = RaiseAsync(obj, FormEvents.Click);
            // Ein Link öffnet sich über die Aktion „Dokument öffnen“ (Richtlinie und Rückfrage wie dort)
            if (obj.Get("link") is { Length: > 0 } link && Session is { } session)
            {
                var open = FormAccess.NewAction(FormActionTypes.OpenDocument, []);
                open.Set("file", link);
                _ = session.RunAsync([open], obj.Name, CancellationToken.None);
            }
        };
        return result;
    }

    private Control ButtonObject(FormObject obj)
    {
        var button = new Button
        {
            IsDefault = FormAccess.IsTrue(obj.Get("isDefault")),
            IsCancel = FormAccess.IsTrue(obj.Get("isCancel")),
            HorizontalContentAlignment = Horizontal(obj.Get("alignment")),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (button.IsDefault) button.Classes.Add("accent");
        var caption = new TextBlock { TextWrapping = FormAccess.IsTrue(obj.Get("wordWrap")) ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        object content = caption;
        if (LoadImage(obj.Get("image"), obj.Get("imageAsset")) is { } bitmap && obj.Get("imagePosition") != "none")
        {
            var image = new Image { Source = bitmap, Stretch = FormAccess.IsTrue(obj.Get("originalSize")) ? Stretch.None : Stretch.Uniform, MaxHeight = 32 };
            var panel = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(image, obj.Get("imagePosition") switch { "right" => Dock.Right, "top" => Dock.Top, "bottom" => Dock.Bottom, _ => Dock.Left });
            image.Margin = new Thickness(0, 0, 6, 0);
            panel.Children.Add(image);
            panel.Children.Add(caption);
            content = panel;
        }
        button.Content = content;
        if (FormUi.Brush(obj.Get("topBorderColor")) is { } top)
        {
            button.BorderThickness = new Thickness(0, 3, 0, 0);
            button.BorderBrush = top;
        }
        void Refresh() => caption.Text = Render(obj.Get("caption"));
        Refresh();
        _refreshers.Add(Refresh);
        button.Click += (_, _) => _ = RaiseAsync(obj, FormEvents.Click);
        if (FormShortcuts.TryParse(obj.Get("shortcut"), out var key, out var modifiers)) _shortcuts.Add((obj, key, modifiers));
        return button;
    }

    // ================= Wertequellen =================

    /// <summary>Die Einträge einer Liste nach ihrer Wertequelle (FO-189 … FO-195): Anzeige und Wert.</summary>
    internal List<(string Display, string Value)> Values(FormObject obj)
    {
        var items = new List<(string Display, string Value)>();
        switch (obj.Get("valueSource"))
        {
            case "printers":
                foreach (var printer in _services.Printing?.Printers ?? []) items.Add((printer.Name, printer.Name));
                break;
            case "files":
            {
                string folder = Render(obj.Get("filePath"));
                if (folder.Length > 0 && !Path.IsPathRooted(folder) && Session?.DocumentPath is { } doc) folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(doc)) ?? "", folder);
                if (Directory.Exists(folder))
                {
                    string extension = obj.Get("fileExtension");
                    string pattern = extension.Length == 0 ? "*" : "*" + (extension.StartsWith('.') ? extension : "." + extension);
                    foreach (var file in Directory.EnumerateFiles(folder, pattern).Take(10_000))
                    {
                        string name = FormAccess.IsTrue(obj.Get("showExtension")) ? Path.GetFileName(file) : Path.GetFileNameWithoutExtension(file);
                        items.Add((FormAccess.IsTrue(obj.Get("showPath")) ? file : name, file));
                    }
                }
                break;
            }
            case "fonts":
                foreach (var family in FontManager.Current.SystemFonts) items.Add((family.Name, family.Name));
                break;
            case "database":
            {
                var state = Session?.Database(obj.Get("valueDatabase"));
                if (state is not null && !state.Loaded) Session!.LoadDatabase(state.Source.Name, CancellationToken.None);
                if (state is not null)
                {
                    int display = state.Records.IndexOf(obj.Get("displayField")), data = state.Records.IndexOf(obj.Get("dataField"));
                    if (display < 0) display = 0;
                    if (data < 0) data = display;
                    for (int r = 0; r < state.Records.Count && state.Records.Columns.Count > 0; r++)
                        items.Add((state.Records.Value(r, display) ?? "", state.Records.Value(r, data) ?? ""));
                }
                break;
            }
            case "solution":
                if (Session is { } session)
                {
                    switch (obj.Get("solutionElements"))
                    {
                        case "forms":
                            foreach (var form in session.Document.Forms) items.Add((form.Name.Length > 0 ? form.Name : form.Id, form.Id));
                            break;
                        case "graphics":
                            foreach (var asset in session.Document.Assets) items.Add((asset.FileName ?? asset.Id[..8], asset.Id));
                            break;
                        default:
                            foreach (var label in session.Document.Labels) items.Add((SolutionOps.LabelName(session.Document, label), label.Id));
                            break;
                    }
                }
                break;
            default:
                foreach (var line in FormRun.Lines(obj.Get("values"))) items.Add((Render(line), Render(line)));
                break;
        }
        if (!FormAccess.IsTrue(obj.Get("allowDuplicates"))) items = items.DistinctBy(i => i.Value).ToList();
        if (FormAccess.IsTrue(obj.Get("sorted")))
            items = items.OrderBy(i => i.Display, FormAccess.IsTrue(obj.Get("caseSensitiveSort")) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase).ToList();
        return items;
    }

    /// <summary>Der Standardeintrag einer Liste in die Variable, wenn sie leer ist.</summary>
    private void DefaultItem(FormObject obj)
    {
        if (Session is null || obj.Get("variable") is not { Length: > 0 } variable || ValueOf(variable).Length > 0) return;
        if (obj.Get("defaultItem") is { Length: > 0 } item) Session.Values.Set(variable, Render(item));
    }

    private Control ButtonGroup(FormObject obj)
    {
        DefaultItem(obj);
        bool vertical = obj.Get("orientation") == "vertical";
        var panel = new WrapPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal };
        int perSection = FormAccess.ToInt(obj.Get("itemsPerSection"));
        var buttons = new List<(ToggleButton Button, string Value)>();
        foreach (var (display, value) in Values(obj))
        {
            var button = new ToggleButton
            {
                Content = new TextBlock { Text = display, TextWrapping = FormAccess.IsTrue(obj.Get("wordWrap")) ? TextWrapping.Wrap : TextWrapping.NoWrap, TextAlignment = TextAlign(obj.Get("textAlignment")) },
                Margin = new Thickness(0, 0, FormAccess.ToDouble(obj.Get("spacingX"), 4), FormAccess.ToDouble(obj.Get("spacingY"), 4)),
                HorizontalContentAlignment = Horizontal(obj.Get("textAlignment")),
            };
            if (!FormAccess.IsTrue(obj.Get("autoButtonSize")))
            {
                button.Width = FormAccess.ToDouble(obj.Get("buttonWidth"), 100);
                button.Height = FormAccess.ToDouble(obj.Get("buttonHeight"), 32);
            }
            if (FormUi.Brush(obj.Get("borderColor")) is { } brush) button.BorderBrush = brush;
            AutomationProperties.SetName(button, display);
            button.Click += async (_, _) =>
            {
                await SetFromUiAsync(obj, value, raiseChange: false);
                foreach (var (b, v) in buttons) b.IsChecked = v == value;
                await RaiseAsync(obj, FormEvents.Click);
            };
            buttons.Add((button, value));
            panel.Children.Add(button);
            if (perSection > 0 && buttons.Count % perSection == 0) panel.Children.Add(new Border { Width = vertical ? 0 : 10000, Height = vertical ? 10000 : 0 });
        }
        _refreshers.Add(() =>
        {
            string current = ValueOf(obj.Get("variable"));
            foreach (var (b, v) in buttons) b.IsChecked = v == current;
        });
        return panel;
    }

    private Control Combo(FormObject obj)
    {
        DefaultItem(obj);
        var items = Values(obj);
        bool free = FormAccess.IsTrue(obj.Get("allowFreeInput")) && !FormAccess.IsTrue(obj.Get("readOnly"));
        var combo = new ComboBox { ItemsSource = items.Select(i => i.Display).ToList(), IsEditable = free, HorizontalAlignment = HorizontalAlignment.Stretch };
        combo.SelectionChanged += async (_, _) =>
        {
            if (_refreshing || combo.SelectedIndex < 0 || combo.SelectedIndex >= items.Count) return;
            await SetFromUiAsync(obj, items[combo.SelectedIndex].Value);
        };
        if (free)
            combo.PropertyChanged += async (_, e) =>
            {
                if (e.Property != ComboBox.TextProperty || _refreshing || combo.SelectedIndex >= 0) return;
                await SetFromUiAsync(obj, combo.Text ?? "");
            };
        _refreshers.Add(() =>
        {
            string current = ValueOf(obj.Get("variable"));
            int index = items.FindIndex(i => i.Value == current);
            combo.SelectedIndex = index;
            if (index < 0 && free) combo.Text = current;
        });
        return combo;
    }

    private Control List(FormObject obj)
    {
        DefaultItem(obj);
        var items = Values(obj);
        var list = new ListBox { ItemsSource = items.Select(i => i.Display).ToList(), SelectionMode = SelectionMode.Single };
        list.SelectionChanged += async (_, _) =>
        {
            if (_refreshing || list.SelectedIndex < 0 || list.SelectedIndex >= items.Count) return;
            await SetFromUiAsync(obj, items[list.SelectedIndex].Value, raiseChange: false);
            await RaiseAsync(obj, FormEvents.Click);
        };
        _refreshers.Add(() => list.SelectedIndex = items.FindIndex(i => i.Value == ValueOf(obj.Get("variable"))));
        return list;
    }

    private Control Radio(FormObject obj)
    {
        DefaultItem(obj);
        var items = Values(obj);
        var panel = new StackPanel { Orientation = obj.Get("orientation") == "horizontal" ? Orientation.Horizontal : Orientation.Vertical, Spacing = 4 };
        if (obj.Get("caption") is { Length: > 0 } caption) panel.Children.Add(FormUi.Text(Render(caption), "bodyStrong"));
        var buttons = new List<(RadioButton Button, string Value)>();
        string group = "radio-" + obj.Id;
        foreach (var (display, value) in items)
        {
            var radio = new RadioButton { Content = display, GroupName = group };
            radio.IsCheckedChanged += async (_, _) =>
            {
                if (_refreshing || radio.IsChecked != true) return;
                await SetFromUiAsync(obj, value, raiseChange: false);
                await RaiseAsync(obj, FormEvents.Click);
            };
            buttons.Add((radio, value));
            panel.Children.Add(radio);
        }
        _refreshers.Add(() =>
        {
            string current = ValueOf(obj.Get("variable"));
            foreach (var (b, v) in buttons) b.IsChecked = v == current;
        });
        return panel;
    }

    private Control Check(FormObject obj)
    {
        var check = new CheckBox { Content = new TextBlock { Text = Render(obj.Get("caption")), TextWrapping = FormAccess.IsTrue(obj.Get("wordWrap")) ? TextWrapping.Wrap : TextWrapping.NoWrap } };
        check.IsCheckedChanged += async (_, _) =>
        {
            if (_refreshing) return;
            await SetFromUiAsync(obj, obj.Get(check.IsChecked == true ? "checkedValue" : "uncheckedValue"), raiseChange: false);
            await RaiseAsync(obj, FormEvents.Click);
        };
        _refreshers.Add(() =>
        {
            ((TextBlock)check.Content!).Text = Render(obj.Get("caption"));
            check.IsChecked = string.Equals(ValueOf(obj.Get("variable")), obj.Get("checkedValue"), StringComparison.OrdinalIgnoreCase);
        });
        return check;
    }

    // ================= Eingabefelder =================

    private Control Edit(FormObject obj)
    {
        bool memo = obj.Type == FormObjectTypes.MemoField;
        int max = Math.Max(0, FormAccess.ToInt(obj.Get("maxLength")));
        var box = new TextBox
        {
            AcceptsReturn = memo,
            TextWrapping = memo && FormAccess.IsTrue(obj.Get("wordWrap")) ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextAlignment = TextAlign(obj.Get("alignment")),
            MaxLength = max,
            VerticalContentAlignment = memo ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        if (!memo && obj.Get("passwordChar") is { Length: > 0 } password) box.PasswordChar = password[0];
        string mask = obj.Get("inputMask");
        char maskChar = obj.Get("maskCharacter") is { Length: > 0 } m ? m[0] : '#';
        bool scan = FormAccess.IsTrue(obj.Get("scanField"));
        box.TextChanged += async (_, _) =>
        {
            if (_refreshing) return;
            string text = box.Text ?? "";
            if (mask.Length > 0)
            {
                // Eingabemaske (FO-131): Maskenzeichen nehmen die Eingabe auf, die übrigen Zeichen stehen fest
                string masked = ApplyMask(text, mask, maskChar);
                if (masked != text)
                {
                    _refreshing = true;
                    box.Text = masked;
                    box.CaretIndex = masked.Length;
                    _refreshing = false;
                    text = masked;
                }
            }
            await SetFromUiAsync(obj, text);
            // Bei voller Länge zum nächsten Feld (FO-159)
            if (FormAccess.IsTrue(obj.Get("autoAdvance")) && max > 0 && text.Length >= max) MoveNext(box);
        };
        if (scan)
        {
            box.GotFocus += (_, _) => box.SelectAll();
            box.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                // Scan-Feld: Enter (Scanner-Suffix) löst die Standardschaltfläche aus
                if (Session?.Current?.AllObjects().FirstOrDefault(o => o.Type == FormObjectTypes.Button && FormAccess.IsTrue(o.Get("isDefault"))) is { } button)
                    _ = RaiseAsync(button, FormEvents.Click);
                else MoveNext(box);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        _refreshers.Add(() =>
        {
            string value = ValueOf(obj.Get("variable"));
            if ((box.Text ?? "") != value) box.Text = value;
        });
        return box;
    }

    /// <summary>Setzt Eingaben in eine Maske ein: Maskenzeichen nehmen der Reihe nach ein eingegebenes Zeichen auf.</summary>
    internal static string ApplyMask(string input, string mask, char maskCharacter)
    {
        var literals = new HashSet<char>(mask.Where(c => c != maskCharacter));
        var raw = new Queue<char>(input.Where(c => !literals.Contains(c)));
        var sb = new System.Text.StringBuilder();
        foreach (char c in mask)
        {
            if (raw.Count == 0) break;
            sb.Append(c == maskCharacter ? raw.Dequeue() : c);
        }
        return sb.ToString();
    }

    // ================= Datenbanken =================

    private FormDatabaseState? DatabaseOf(FormObject obj)
    {
        if (Session?.Database(obj.Get("database")) is not { } state) return null;
        if (!state.Loaded) Session.LoadDatabase(state.Source.Name, CancellationToken.None);
        return state;
    }

    private Control Table(FormObject obj)
    {
        var root = new DockPanel();
        var state = DatabaseOf(obj);
        if (state is null)
        {
            root.Children.Add(FormUi.Text(Format(FormStrings.Form_Run_DatabaseUnknown, obj.Get("database")), "caption"));
            return root;
        }
        var columns = (obj.Columns.Count > 0 ? obj.Columns.Where(c => c.Visible).ToList()
            : state.Records.Columns.Select(c => new FormTableColumn { Field = c }).ToList());
        var indexes = columns.Select(c => state.Records.IndexOf(c.Field)).ToList();
        string widths = string.Join(",", columns.Select(c => c.Width is { } w ? w.ToString(CultureInfo.InvariantCulture) : "*"));
        Grid Row(IEnumerable<string> cells, bool header)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths.Length == 0 ? "*" : widths) };
            int i = 0;
            foreach (var cell in cells)
            {
                var block = FormUi.Text(cell, header ? "bodyStrong" : "cell", wrap: false);
                block.Margin = new Thickness(4, 2);
                if (i < columns.Count) block.TextAlignment = TextAlign(columns[i].Style ?? "left");
                Grid.SetColumn(block, i++);
                grid.Children.Add(block);
            }
            return grid;
        }
        var header = Row(columns.Select(c => c.Title.Length > 0 ? c.Title : c.Field), header: true);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var status = FormUi.Text("", "caption");
        if (FormAccess.IsTrue(obj.Get("showStatus")))
        {
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);
        }
        var list = new ListBox
        {
            SelectionMode = FormAccess.IsTrue(obj.Get("multiSelect")) || FormAccess.IsTrue(obj.Get("checkboxSelection")) ? SelectionMode.Multiple | SelectionMode.Toggle : SelectionMode.Single,
        };
        list.Classes.Add("table");
        var filter = new TextBox { PlaceholderText = FormStrings.Form_Ui_SearchWatermark };
        if (FormAccess.IsTrue(obj.Get("showSearch")))
        {
            DockPanel.SetDock(filter, Dock.Top);
            root.Children.Add(filter);
        }
        if (FormAccess.IsTrue(obj.Get("showNavigator")))
        {
            var nav = NavigatorButtons(obj, state);
            DockPanel.SetDock(nav, Dock.Bottom);
            root.Children.Add(nav);
        }
        root.Children.Add(list);
        var shown = new List<int>();
        void Fill()
        {
            _refreshing = true;
            try
            {
                string search = filter.Text?.Trim() ?? "";
                shown.Clear();
                var rows = new List<Control>();
                for (int r = 0; r < state.Records.Count; r++)
                {
                    var cells = indexes.Select(i => i >= 0 ? state.Records.Value(r, i) ?? "" : "").ToList();
                    if (search.Length > 0 && !cells.Any(c => FormAccess.IsTrue(obj.Get("exactSearch")) ? string.Equals(c, search, StringComparison.OrdinalIgnoreCase)
                            : c.Contains(search, StringComparison.OrdinalIgnoreCase))) continue;
                    shown.Add(r);
                    rows.Add(Row(cells, header: false));
                }
                list.ItemsSource = rows;
                foreach (var selected in state.Selected.Where(shown.Contains)) list.SelectedItems?.Add(rows[shown.IndexOf(selected)]);
                if (state.Selected.Count == 0 && state.Current >= 0 && shown.Contains(state.Current)) list.SelectedIndex = shown.IndexOf(state.Current);
                status.Text = state.Error ?? Format(FormStrings.Form_Ui_TableStatus, shown.Count, state.Records.Count);
            }
            finally
            {
                _refreshing = false;
            }
        }
        filter.TextChanged += (_, _) =>
        {
            if (FormAccess.IsTrue(obj.Get("incrementalSearch")) || string.IsNullOrEmpty(filter.Text)) Fill();
        };
        filter.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Fill(); e.Handled = true; } };
        list.SelectionChanged += async (_, _) =>
        {
            if (_refreshing) return;
            state.Selected.Clear();
            foreach (var item in list.SelectedItems?.Cast<object>() ?? [])
                if (list.ItemsSource is List<Control> rows && rows.IndexOf((Control)item) is var index and >= 0) state.Selected.Add(shown[index]);
            if (state.Selected.Count > 0) state.Current = state.Selected[^1];
            if (Session is { } session)
            {
                if (obj.Get("rowNumberVariable") is { Length: > 0 } rowVariable) await session.SetValueAsync(rowVariable, (state.Current + 1).ToString(CultureInfo.InvariantCulture), CancellationToken.None);
                foreach (var column in obj.Columns)
                    if (column.Variable is { Length: > 0 } variable && state.Value(column.Field) is { } value) await session.SetValueAsync(variable, value, CancellationToken.None);
            }
            await RaiseAsync(obj, FormEvents.SelectionChanged);
            RefreshValues();
        };
        Fill();
        _refreshers.Add(() => { if (!list.IsKeyboardFocusWithin) Fill(); });
        return root;
    }

    private StackPanel NavigatorButtons(FormObject obj, FormDatabaseState state)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var snapshot = new List<string?[]>();
        void Add(string key, string glyph, string name, Action action)
        {
            if (!FormAccess.IsTrue(obj.Get(key)) && obj.Type == FormObjectTypes.DatabaseNavigator) return;
            var button = FormUi.Tool(glyph, name);
            button.Name = obj.Id + "-" + key;
            button.Click += async (_, _) =>
            {
                action();
                await RaiseAsync(obj, FormEvents.Click);
                RefreshValues();
            };
            panel.Children.Add(button);
        }
        void Move(int index) => state.Current = state.Records.Count == 0 ? -1 : Math.Clamp(index, 0, state.Records.Count - 1);
        Add("showFirst", "", FormStrings.Form_Ui_NavFirst, () => Move(0));
        Add("showPrevious", "", FormStrings.Form_Ui_NavPrevious, () => Move(state.Current - 1));
        Add("showNext", "", FormStrings.Form_Ui_NavNext, () => Move(state.Current + 1));
        Add("showLast", "", FormStrings.Form_Ui_NavLast, () => Move(state.Records.Count - 1));
        Add("showRefresh", "", FormStrings.Form_Ui_NavRefresh, () => Session?.LoadDatabase(state.Source.Name, CancellationToken.None));
        // Einfügen, Löschen, Übernehmen, Abbrechen ändern die Datensätze im Formular (die Datenbank selbst bleibt lesend)
        Add("showInsert", "", FormStrings.Form_Ui_NavInsert, () =>
        {
            snapshot = state.Records.Rows.ToList();
            var rows = state.Records.Rows.ToList();
            rows.Add(new string?[state.Records.Columns.Count]);
            state.Records = new RecordSet(state.Records.Columns, rows);
            state.Current = rows.Count - 1;
        });
        Add("showDelete", "", FormStrings.Form_Ui_NavDelete, () =>
        {
            if (state.Current < 0) return;
            snapshot = state.Records.Rows.ToList();
            var rows = state.Records.Rows.ToList();
            rows.RemoveAt(state.Current);
            state.Records = new RecordSet(state.Records.Columns, rows);
            Move(state.Current);
        });
        Add("showApply", "", FormStrings.Form_Ui_NavApply, () => snapshot = state.Records.Rows.ToList());
        Add("showCancel", "", FormStrings.Form_Ui_NavCancel, () =>
        {
            if (snapshot.Count > 0) state.Records = new RecordSet(state.Records.Columns, snapshot);
            Move(state.Current);
        });
        return panel;
    }

    private Control Navigator(FormObject obj)
    {
        if (DatabaseOf(obj) is not { } state) return FormUi.Text(Format(FormStrings.Form_Run_DatabaseUnknown, obj.Get("database")), "caption");
        return NavigatorButtons(obj, state);
    }

    private Control Search(FormObject obj)
    {
        var box = new TextBox { PlaceholderText = FormStrings.Form_Ui_SearchWatermark };
        async Task FindAsync()
        {
            if (DatabaseOf(obj) is not { } state || Session is null) return;
            string key = box.Text ?? "";
            int column = state.Records.IndexOf(obj.Get("searchField"));
            if (column < 0) column = 0;
            bool exact = FormAccess.IsTrue(obj.Get("exactSearch"));
            for (int r = 0; r < state.Records.Count && key.Length > 0; r++)
            {
                string value = state.Records.Value(r, column) ?? "";
                if (exact ? string.Equals(value, key, StringComparison.OrdinalIgnoreCase) : value.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                {
                    state.Current = r;
                    break;
                }
            }
            if (obj.Get("variable") is { Length: > 0 } variable) await Session.SetValueAsync(variable, key, CancellationToken.None);
            await RaiseAsync(obj, FormEvents.Change);
            RefreshValues();
        }
        box.TextChanged += (_, _) => { if (!_refreshing && FormAccess.IsTrue(obj.Get("incrementalSearch"))) _ = FindAsync(); };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = FindAsync(); } };
        return box;
    }

    // ================= Etikett: Vorschau, Daten, Drucker, Menge =================

    /// <summary>Das Etikett eines Objekts (Kennung, Name oder Pfad mit Platzhaltern); null ohne Etikett.</summary>
    private OpenedLabel? LabelOf(FormObject obj)
    {
        if (Session is null) return null;
        string reference = Render(obj.Get("label"));
        if (reference.Trim().Length == 0) reference = Session.Document.Labels[0].Id;
        try
        {
            return new FormRun(Session, new ActionContext()).OpenLabel(reference);
        }
        catch (FormActionException)
        {
            return null;
        }
    }

    private Control Preview(FormObject obj)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var message = FormUi.Text("", "caption");
        var border = new Border { Child = new Grid { Children = { image, message } }, Padding = new Thickness(4) };
        if (FormAccess.IsTrue(obj.Get("showBorder")))
        {
            border.BorderThickness = new Thickness(Math.Max(1, FormAccess.ToInt(obj.Get("borderWidth"), 1)));
            border.SetResource(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        }
        string signature = "";
        void Refresh()
        {
            var opened = LabelOf(obj);
            if (opened is null || Session is null)
            {
                image.Source = null;
                message.Text = FormStrings.Form_Run_LabelMissing;
                return;
            }
            var values = Session.Snapshot();
            string next = opened.Id + "\u001F" + string.Join("\u001F", values.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));
            if (next == signature) return;
            signature = next;
            try
            {
                var document = opened.Document;
                if (obj.Get("side") == "back" && document.PrimaryLabel.FindPage(PageRole.Body, PageSide.Back) is { } back)
                {
                    document.PrimaryLabel.Pages = [back, .. document.PrimaryLabel.Pages.Where(p => !ReferenceEquals(p, back))];
                    back.Side = PageSide.Front;
                }
                // Gemerkte Zähler wie im Druck: ohne Eingabe nach der Datei der gemerkten Werte
                var prompts = values.Where(p => (opened.Path is null || Session.Values.IsEntered(p.Key)) && document.Variables.Any(v => string.Equals(v.Name, p.Key, StringComparison.OrdinalIgnoreCase)))
                    .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                var context = DataJob.PreviewContext(document, new DataJobOptions { LabelFilePath = opened.Path }) with
                {
                    Options = DataEngineOptions.Default with { SkipRequiredCheck = true, IgnoreMissingVariables = true },
                };
                var engine = new LabelDataEngine(document, prompts, new Dictionary<string, long>(), _services.Clock, context);
                int dpi = document.Setup.Dpi;
                double scale = PreviewBitmap.ScaleFor(LabelLayout.Dots(document.Setup.WidthMm, dpi), LabelLayout.Dots(document.Setup.HeightMm, dpi), 900);
                using var rendered = LabelRenderer.Render(document, engine.Resolve(0), new RenderOptions { Scale = scale, ShowErrors = true });
                image.Source = PreviewBitmap.ToAvalonia(rendered);
                message.Text = "";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InsufficientMemoryException)
            {
                image.Source = null;
                message.Text = ex.Message;
            }
        }
        Refresh();
        _refreshers.Add(Refresh);
        border.PointerReleased += (_, _) => _ = RaiseAsync(obj, FormEvents.Click);
        return border;
    }

    private Control DataInitialization(FormObject obj)
    {
        var root = new DockPanel();
        var rows = new StackPanel { Spacing = 4 };
        var scroll = new ScrollViewer { Content = rows };
        if (FormAccess.IsTrue(obj.Get("showLabelSelection")) && Session is { } s)
        {
            // Etikettauswahl (FO-177): setzt die Variable im Etikettverweis, z. B. {PrintLabel}
            var labels = s.Document.Labels.ToList();
            var choose = new ComboBox { ItemsSource = labels.Select(l => l.Name.Length > 0 ? l.Name : l.Id).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
            var template = Core.Data.Template.Parse(obj.Get("label"));
            choose.SelectionChanged += async (_, _) =>
            {
                if (_refreshing || choose.SelectedIndex < 0 || template.ReferencedNames.Count != 1) return;
                await s.SetValueAsync(template.ReferencedNames[0], labels[choose.SelectedIndex].Id, CancellationToken.None);
                RefreshValues();
            };
            _refreshers.Add(() => choose.SelectedIndex = labels.FindIndex(l => LabelOf(obj)?.Id == l.Id));
            DockPanel.SetDock(choose, Dock.Top);
            root.Children.Add(choose);
        }
        if (FormAccess.IsTrue(obj.Get("showDatabaseTables")))
        {
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = FormStrings.Form_Ui_Variables, Content = scroll });
            foreach (var database in LabelOf(obj)?.Document.PrimaryLabel.Databases ?? []) tabs.Items.Add(new TabItem { Header = database.Name, Content = DatabaseTab(database) });
            root.Children.Add(tabs);
        }
        else root.Children.Add(scroll);
        string signature = "";
        void Fill()
        {
            var opened = LabelOf(obj);
            var only = new HashSet<string>(FormRun.Names(obj.Get("selectedVariables")), StringComparer.OrdinalIgnoreCase);
            string filter = obj.Get("filter");
            var prompted = opened is null ? [] : LabelDataEngine.PromptedVariables(opened.Document)
                .Where(v => only.Count == 0 || only.Contains(v.Name))
                .Where(v => filter.Length == 0 || v.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            // Vorläufige Werte laden (FO-178): leere Eingaben bekommen den Beispielwert der Variablen
            if (FormAccess.IsTrue(obj.Get("loadProvisionalValues")) && Session is { } provisional)
                foreach (var variable in prompted)
                    if (variable.SampleValue is { Length: > 0 } sample && ValueOf(variable.Name).Length == 0) provisional.Values.Set(variable.Name, sample);
            string next = (opened?.Id ?? "") + "\u001F" + string.Join(",", prompted.Select(v => v.Name));
            if (next != signature)
            {
                signature = next;
                rows.Children.Clear();
                string widths = Width(obj.Get("promptColumnWidth")) + "," + Width(obj.Get("valueColumnWidth"))
                    + (FormAccess.IsTrue(obj.Get("showFormattedColumn")) ? "," + Width(obj.Get("formattedColumnWidth")) : "");
                foreach (var variable in prompted) rows.Children.Add(VariableRow(obj, variable, widths));
            }
            foreach (var row in rows.Children.OfType<Grid>()) (row.Tag as Action)?.Invoke();
        }
        static string Width(string value) => FormAccess.ToInt(value) > 0 ? value : "*";
        Fill();
        _refreshers.Add(Fill);
        if (obj.Get("focusVariable") is { Length: > 0 } focus)
            AttachedToVisualTree += (_, _) => rows.Children.OfType<Grid>().FirstOrDefault(g => (string?)g.Name == "var-" + focus)?.Children.OfType<Control>().Skip(1).FirstOrDefault()?.Focus();
        return root;
    }

    private Grid VariableRow(FormObject obj, Variable variable, string widths)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths), Name = "var-" + variable.Name };
        var prompt = variable is PromptVariable p && p.Prompt.Length > 0 ? p.Prompt : variable.Name;
        var label = FormUi.Text(prompt, "body", wrap: false);
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        Control editor;
        Action refreshEditor;
        if (variable is PromptVariable { Choices.Count: > 0 } choices)
        {
            var combo = new ComboBox { ItemsSource = choices.Choices, IsEditable = !choices.ChoicesOnly, HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.SelectionChanged += async (_, _) =>
            {
                if (_refreshing || combo.SelectedItem is not string value || Session is null) return;
                await SetVariableAsync(obj, variable.Name, value);
            };
            refreshEditor = () => combo.SelectedItem = ValueOf(variable.Name);
            editor = combo;
        }
        else
        {
            var box = new TextBox { Margin = new Thickness(4, 1) };
            box.TextChanged += async (_, _) =>
            {
                if (_refreshing || Session is null) return;
                await SetVariableAsync(obj, variable.Name, box.Text ?? "");
            };
            refreshEditor = () => { if ((box.Text ?? "") != ValueOf(variable.Name)) box.Text = ValueOf(variable.Name); };
            editor = box;
        }
        AutomationProperties.SetName(editor, prompt);
        Grid.SetColumn(editor, 1);
        grid.Children.Add(editor);
        TextBlock? formatted = null;
        if (grid.ColumnDefinitions.Count > 2)
        {
            formatted = FormUi.Text("", "caption", wrap: false);
            formatted.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(formatted, 2);
            grid.Children.Add(formatted);
        }
        grid.Tag = (Action)(() =>
        {
            refreshEditor();
            if (formatted is not null)
            {
                string value = ValueOf(variable.Name);
                formatted.Text = value.Length == 0 ? "" : VariableRules.Output(variable, value);
                ToolTip.SetTip(editor, _errors.GetValueOrDefault(obj.Id + "/" + variable.Name));
            }
        });
        return grid;
    }

    private async Task SetVariableAsync(FormObject obj, string name, string value)
    {
        if (Session is null) return;
        string? error = await Session.SetValueAsync(name, value, CancellationToken.None);
        _errors[obj.Id + "/" + name] = error;
        await RaiseAsync(obj, FormEvents.Change);
    }

    /// <summary>Register einer Datenbank in der Daten-Initialisierung (FO-024): Datensätze ansehen und für den Druck wählen.</summary>
    private Control DatabaseTab(DatabaseSource database)
    {
        var list = new ListBox { SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle };
        list.Classes.Add("table");
        var root = new DockPanel();
        var hint = FormUi.Text(FormStrings.Form_Ui_DatabaseSelectionHint, "caption");
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);
        root.Children.Add(list);
        try
        {
            var (effective, effectiveContext, _) = _services.Databases.Effective(database);
            var records = DatabaseReader.Read(effective, effectiveContext, Session?.Values.Snapshot() ?? new Dictionary<string, string>(), 5000, CancellationToken.None);
            list.ItemsSource = Enumerable.Range(0, records.Count).Select(r => string.Join(" | ", Enumerable.Range(0, records.Columns.Count).Select(c => records.Value(r, c) ?? ""))).ToList();
        }
        catch (DatabaseException ex)
        {
            hint.Text = ex.Message;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (Session is null) return;
            var rows = list.Selection.SelectedIndexes.OrderBy(i => i).ToList();
            if (rows.Count == 0) Session.DatabaseSelections.Remove(database.Name);
            else Session.DatabaseSelections[database.Name] = new DatabaseSelection { Rows = rows };
        };
        return root;
    }

    private Control PrinterSettings(FormObject obj)
    {
        var panel = new StackPanel { Spacing = 6 };
        var printers = (_services.Printing?.Printers ?? []).Select(p => p.Name).ToList();
        var combo = new ComboBox { ItemsSource = printers, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(combo, FormStrings.Form_BuiltIn_Printer);
        combo.SelectionChanged += async (_, _) =>
        {
            if (_refreshing || combo.SelectedItem is not string name || Session is null || obj.Get("printerVariable") is not { Length: > 0 } variable) return;
            await Session.SetValueAsync(variable, name, CancellationToken.None);
            await RaiseAsync(obj, FormEvents.Change);
        };
        panel.Children.Add(combo);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        ComboBox? Number(string show, string variableKey, string caption, int from, int to)
        {
            if (!FormAccess.IsTrue(obj.Get(show))) return null;
            var box = new ComboBox { ItemsSource = Enumerable.Range(from, to - from + 1).Select(i => i.ToString(CultureInfo.InvariantCulture)).Prepend("").ToList(), MinWidth = 80 };
            AutomationProperties.SetName(box, caption);
            box.SelectionChanged += async (_, _) =>
            {
                if (_refreshing || Session is null || obj.Get(variableKey) is not { Length: > 0 } variable) return;
                await Session.SetValueAsync(variable, box.SelectedItem as string ?? "", CancellationToken.None);
            };
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            group.Children.Add(FormUi.Text(caption, "caption", wrap: false));
            group.Children.Add(box);
            row.Children.Add(group);
            return box;
        }
        var speed = Number("showSpeed", "speedVariable", FormCatalog.PropertyName("speed"), 1, 14);
        var darkness = Number("showDarkness", "darknessVariable", FormCatalog.PropertyName("darkness"), 0, 30);
        if (row.Children.Count > 0) panel.Children.Add(row);
        _refreshers.Add(() =>
        {
            string current = ValueOf(obj.Get("printerVariable"));
            combo.SelectedItem = printers.FirstOrDefault(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase)) ?? (current.Length == 0 ? _services.Printing?.DefaultPrinter?.Name : null);
            if (speed is not null) speed.SelectedItem = ValueOf(obj.Get("speedVariable"));
            if (darkness is not null) darkness.SelectedItem = ValueOf(obj.Get("darknessVariable"));
        });
        return panel;
    }

    private Control Quantity(FormObject obj)
    {
        var panel = new StackPanel { Spacing = 6 };
        var quantity = new TextBox { Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(quantity, FormStrings.Form_BuiltIn_Quantity);
        var unlimited = new CheckBox { Content = FormStrings.Form_Ui_Unlimited, IsVisible = FormAccess.IsTrue(obj.Get("allowUnlimited")) };
        quantity.TextChanged += async (_, _) =>
        {
            if (_refreshing || Session is null || obj.Get("quantityVariable") is not { Length: > 0 } variable) return;
            await Session.SetValueAsync(variable, quantity.Text ?? "", CancellationToken.None);
            await RaiseAsync(obj, FormEvents.Change);
        };
        unlimited.IsCheckedChanged += async (_, _) =>
        {
            if (_refreshing || Session is null || obj.Get("quantityVariable") is not { Length: > 0 } variable) return;
            quantity.IsEnabled = unlimited.IsChecked != true;
            await Session.SetValueAsync(variable, unlimited.IsChecked == true ? "UNLIMITED" : "1", CancellationToken.None);
            RefreshValues();
        };
        var first = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        first.Children.Add(quantity);
        first.Children.Add(unlimited);
        panel.Children.Add(first);
        var extras = new List<(TextBox Box, string Key)>();
        if (FormAccess.IsTrue(obj.Get("showAdditional")))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var (key, caption) in new[] { ("copiesVariable", FormCatalog.PropertyName("copies")), ("setsVariable", FormCatalog.PropertyName("sets")), ("skipVariable", FormCatalog.PropertyName("skip")) })
            {
                if (obj.Get(key) is not { Length: > 0 } variable) continue;
                var box = new TextBox { Width = 64 };
                AutomationProperties.SetName(box, caption);
                box.TextChanged += async (_, _) =>
                {
                    if (_refreshing || Session is null) return;
                    await Session.SetValueAsync(variable, box.Text ?? "", CancellationToken.None);
                };
                row.Children.Add(FormUi.Text(caption, "caption", wrap: false));
                row.Children.Add(box);
                extras.Add((box, key));
            }
            panel.Children.Add(row);
        }
        _refreshers.Add(() =>
        {
            string value = ValueOf(obj.Get("quantityVariable"));
            bool isUnlimited = string.Equals(value, "UNLIMITED", StringComparison.OrdinalIgnoreCase);
            unlimited.IsChecked = isUnlimited;
            quantity.IsEnabled = !isUnlimited;
            if (!isUnlimited && (quantity.Text ?? "") != value) quantity.Text = value;
            foreach (var (box, key) in extras) if ((box.Text ?? "") != ValueOf(obj.Get(key))) box.Text = ValueOf(obj.Get(key));
        });
        return panel;
    }

    private Control Group(FormObject obj)
    {
        var canvas = new Canvas();
        foreach (var child in obj.Items) canvas.Children.Add(Build(child));
        return canvas;
    }
}
