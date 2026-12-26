using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace FloorPlanner;

internal static class Theme
{
    public static readonly Brush Window = new SolidColorBrush(Color.FromRgb(0x11, 0x14, 0x19));
    public static readonly Brush Panel = new SolidColorBrush(Color.FromRgb(0x1a, 0x1f, 0x27));
    public static readonly Brush PanelAlt = new SolidColorBrush(Color.FromRgb(0x22, 0x28, 0x32));
    public static readonly Brush Border = new SolidColorBrush(Color.FromRgb(0x2e, 0x36, 0x42));
    public static readonly Brush Text = new SolidColorBrush(Color.FromRgb(0xea, 0xef, 0xf6));
    public static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x8e, 0x9c, 0xb0));
    public static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x4d, 0xa3, 0xff));

    static Theme()
    {
        Window.Freeze(); Panel.Freeze(); PanelAlt.Freeze(); Border.Freeze();
        Text.Freeze(); Muted.Freeze(); Accent.Freeze();
    }
}

internal sealed class MainWindow : Window
{
    private readonly PlanCanvas _canvas = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _coords = new();

    // parent fields
    private readonly TextBox _pw = NewBox();
    private readonly TextBox _ph = NewBox();

    // selection fields
    private readonly TextBox _name = NewBox();
    private readonly TextBox _bw = NewBox();
    private readonly TextBox _bh = NewBox();
    private readonly TextBox _bx = NewBox();
    private readonly TextBox _by = NewBox();
    private readonly TextBox _br = NewBox();
    private readonly TextBlock _selHeader = new();
    private readonly StackPanel _selFields = new();
    private readonly TextBlock _multiInfo = new();

    private bool _sync;
    private string? _path;

    static readonly string NameVersion = "Floor Planner " + typeof(MainWindow).Assembly.GetName().Version!.ToString(3);

    public MainWindow()
    {
        Title = NameVersion;
        Width = 1360; Height = 880;
        MinWidth = 900; MinHeight = 620;
        Background = Theme.Window;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        var root = new DockPanel();
        var toolbar = BuildToolbar();
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var statusBar = BuildStatusBar();
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(statusBar);

        var side = BuildSidePanel();
        DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(side);

        var canvasHost = new Border { Background = Theme.Window, Child = _canvas };
        root.Children.Add(canvasHost);

        Content = root;

        _canvas.ParentDimensionsRequested += AskParentDimensions;
        _canvas.SelectionChanged += SyncPanel;
        _canvas.DocumentChanged += SyncPanel;
        _canvas.ViewChanged += () => _coords.Text = _canvas.CursorReadout;
        _canvas.MouseMove += (_, _) => _coords.Text = _canvas.CursorReadout;

        PreviewKeyDown += OnKey;
        Loaded += (_, _) => { _canvas.Focus(); SyncPanel(); };
    }

    // ------------------------------------------------------------------ chrome

    private Border? _toolbarCache;

    private Border BuildToolbar()
    {
        if (_toolbarCache != null) return _toolbarCache;

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 8, 6) };

        bar.Children.Add(Btn("New", "Start a new plan (Ctrl+N)", () => NewPlan()));
        bar.Children.Add(Btn("Open…", "Open a saved plan (Ctrl+O)", Open));
        bar.Children.Add(Btn("Save", "Save the plan (Ctrl+S)", () => Save(false)));
        bar.Children.Add(Sep());
        bar.Children.Add(Btn("Fit", "Zoom to fit the parent (F)", () => _canvas.FitView()));
        bar.Children.Add(Chk("Grid", true, v => { _canvas.ShowGrid = v; _canvas.InvalidateVisual(); }));
        bar.Children.Add(Chk("Labels", true, v => { _canvas.ShowLabels = v; _canvas.InvalidateVisual(); }));
        bar.Children.Add(Chk("Snap", true, v => { _canvas.SnapEnabled = v; _canvas.InvalidateVisual(); }));
        bar.Children.Add(Sep());
        bar.Children.Add(Btn("Undo", "Undo (Ctrl+Z)", () => _canvas.Undo()));
        bar.Children.Add(Btn("Redo", "Redo (Ctrl+Y)", () => _canvas.Redo()));
        bar.Children.Add(Btn("Delete", "Delete selected boxes (Del / Backspace)", () => _canvas.DeleteSelection()));
        bar.Children.Add(Sep());
        bar.Children.Add(Btn("Controls…", "Show every mouse and keyboard control", ShowHelp));

        _toolbarCache = new Border
        {
            Background = Theme.Panel,
            BorderBrush = Theme.Border,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = bar
        };
        return _toolbarCache;
    }

    private Border BuildStatusBar()
    {
        _status.Foreground = Theme.Muted;
        _status.FontSize = 11.5;
        _status.Text = "Drag to draw the parent floor  ·  drag inside it to add boxes  ·  Alt+drag a box = resize  ·  Alt+wheel = rotate  ·  Ctrl+click = multi-select";
        _status.VerticalAlignment = VerticalAlignment.Center;

        _coords.Foreground = Theme.Muted;
        _coords.FontSize = 11.5;
        _coords.FontFamily = new FontFamily("Consolas");
        _coords.VerticalAlignment = VerticalAlignment.Center;
        _coords.HorizontalAlignment = HorizontalAlignment.Right;

        var grid = new Grid { Margin = new Thickness(10, 4, 10, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_status, 0);
        Grid.SetColumn(_coords, 1);
        grid.Children.Add(_status);
        grid.Children.Add(_coords);

        return new Border
        {
            Background = Theme.Panel,
            BorderBrush = Theme.Border,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = grid
        };
    }

    private Border BuildSidePanel()
    {
        var panel = new StackPanel { Margin = new Thickness(12) };

        panel.Children.Add(SectionHeader("PARENT FLOOR"));
        panel.Children.Add(Field("Width (X)", _pw));
        panel.Children.Add(Field("Length (Y)", _ph));
        var applyParent = Btn("Apply parent size", "Resize the parent shell", ApplyParent);
        applyParent.Margin = new Thickness(0, 4, 0, 12);
        applyParent.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(applyParent);

        panel.Children.Add(new Border { Height = 1, Background = Theme.Border, Margin = new Thickness(0, 4, 0, 10) });

        _selHeader.Foreground = Theme.Accent;
        _selHeader.FontSize = 11;
        _selHeader.FontWeight = FontWeights.SemiBold;
        _selHeader.Margin = new Thickness(0, 0, 0, 8);
        panel.Children.Add(_selHeader);

        _selFields.Children.Add(Field("Name", _name));
        _selFields.Children.Add(Field("Width", _bw));
        _selFields.Children.Add(Field("Height", _bh));
        _selFields.Children.Add(Field("Left (X)", _bx));
        _selFields.Children.Add(Field("Top (Y)", _by));
        _selFields.Children.Add(Field("Rotation °", _br));
        panel.Children.Add(_selFields);

        _multiInfo.Foreground = Theme.Muted;
        _multiInfo.FontSize = 11.5;
        _multiInfo.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(_multiInfo);

        foreach (var tb in new[] { _bw, _bh, _bx, _by, _br, _name })
        {
            tb.LostFocus += (_, _) => ApplySelection();
            tb.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { ApplySelection(); _canvas.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { SyncPanel(); _canvas.Focus(); e.Handled = true; }
            };
        }
        foreach (var tb in new[] { _pw, _ph })
        {
            tb.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { ApplyParent(); _canvas.Focus(); e.Handled = true; }
            };
        }

        panel.Children.Add(new Border { Height = 1, Background = Theme.Border, Margin = new Thickness(0, 14, 0, 10) });
        panel.Children.Add(SectionHeader("QUICK REFERENCE"));
        panel.Children.Add(new TextBlock
        {
            Foreground = Theme.Muted,
            FontSize = 11,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Text =
                "Drag empty space — new box\n" +
                "Drag a box — move it\n" +
                "Arrows — nudge 1\" (Shift 1 ft, Ctrl 1/4\")\n" +
                "Alt + drag in a box — resize\n" +
                "Alt + Shift + drag — one size for all\n" +
                "Alt + wheel — rotate 5° (Shift 45°)\n" +
                "Alt + drag empty — box-select\n" +
                "Ctrl + click — add/remove from selection\n" +
                "Del / Backspace — delete selected\n" +
                "Wheel — zoom   ·   Middle-drag — pan\n" +
                "Type sizes as 12' 6\", 12'-6 1/2\", 30\" or 8"
        });

        return new Border
        {
            Width = 268,
            Background = Theme.Panel,
            BorderBrush = Theme.Border,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel
            }
        };
    }

    private static TextBlock SectionHeader(string text) => new()
    {
        Text = text,
        Foreground = Theme.Accent,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 0, 8)
    };

    private static TextBox NewBox() => new()
    {
        Background = Theme.PanelAlt,
        Foreground = Theme.Text,
        BorderBrush = Theme.Border,
        BorderThickness = new Thickness(1),
        CaretBrush = Theme.Text,
        Padding = new Thickness(5, 3, 5, 3),
        FontSize = 12.5,
        Height = 25
    };

    private static Grid Field(string label, TextBox box)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var t = new TextBlock
        {
            Text = label,
            Foreground = Theme.Muted,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(t, 0);
        Grid.SetColumn(box, 1);
        g.Children.Add(t);
        g.Children.Add(box);
        return g;
    }

    private static Button Btn(string text, string tip, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            ToolTip = tip,
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(11, 4, 11, 5),
            Background = Theme.PanelAlt,
            Foreground = Theme.Text,
            BorderBrush = Theme.Border,
            BorderThickness = new Thickness(1),
            FontSize = 12.5,
            Focusable = false
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static CheckBox Chk(string text, bool initial, Action<bool> onChange)
    {
        var c = new CheckBox
        {
            Content = text,
            IsChecked = initial,
            Foreground = Theme.Text,
            Margin = new Thickness(4, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5,
            Focusable = false
        };
        c.Checked += (_, _) => onChange(true);
        c.Unchecked += (_, _) => onChange(false);
        return c;
    }

    private static Border Sep() => new()
    {
        Width = 1,
        Background = Theme.Border,
        Margin = new Thickness(4, 3, 10, 3)
    };

    // ------------------------------------------------------------------ panel sync

    private void SyncPanel()
    {
        if (_sync) return;
        _sync = true;
        try
        {
            var doc = _canvas.Doc;
            if (doc.HasParent)
            {
                if (!_pw.IsKeyboardFocusWithin) _pw.Text = Dim.Format(doc.ParentWidth);
                if (!_ph.IsKeyboardFocusWithin) _ph.Text = Dim.Format(doc.ParentHeight);
            }
            else
            {
                _pw.Text = _ph.Text = "";
            }

            int n = _canvas.SelectionCount;
            var single = _canvas.SingleSelection;

            if (single != null)
            {
                _selHeader.Text = $"SELECTED BOX #{single.Id}";
                _selFields.Visibility = Visibility.Visible;
                _multiInfo.Text = "";
                if (!_name.IsKeyboardFocusWithin) _name.Text = single.Name;
                if (!_bw.IsKeyboardFocusWithin) _bw.Text = Dim.Format(single.Width);
                if (!_bh.IsKeyboardFocusWithin) _bh.Text = Dim.Format(single.Height);
                if (!_bx.IsKeyboardFocusWithin) _bx.Text = Dim.Format(single.CenterX - single.Width / 2);
                if (!_by.IsKeyboardFocusWithin) _by.Text = Dim.Format(single.CenterY - single.Height / 2);
                if (!_br.IsKeyboardFocusWithin) _br.Text = single.Rotation.ToString("0.###");
            }
            else if (n > 1)
            {
                _selHeader.Text = $"{n} BOXES SELECTED";
                _selFields.Visibility = Visibility.Collapsed;
                double area = _canvas.SelectedIds.Select(id => doc.FindById(id))
                                                 .Where(b => b != null)
                                                 .Sum(b => b!.AreaSquareInches);
                _multiInfo.Text = $"Combined area {Dim.FormatArea(area)}.\n\n" +
                                  "Move them together with the arrow keys or by dragging. " +
                                  "Alt+drag scales the group and every box keeps its own size; " +
                                  "Alt+Shift+drag makes them all one size.";
            }
            else
            {
                _selHeader.Text = "NO SELECTION";
                _selFields.Visibility = Visibility.Collapsed;
                _multiInfo.Text = doc.HasParent
                    ? "Drag inside the parent to draw a box. Its real size comes from the parent's dimensions."
                    : "Drag a rectangle on the canvas to create the parent floor.";
            }
        }
        finally { _sync = false; }
    }

    private void ApplyParent()
    {
        if (!_canvas.Doc.HasParent) return;
        if (!Dim.TryParse(_pw.Text, out double w) || !Dim.TryParse(_ph.Text, out double h))
        {
            _canvas.SetHud("Could not read those dimensions — try 24' 6\" or 30\"");
            SyncPanel();
            return;
        }
        _canvas.TrySetParentSize(w, h);
        SyncPanel();
    }

    private void ApplySelection()
    {
        if (_sync) return;
        var b = _canvas.SingleSelection;
        if (b == null) return;

        if (!Dim.TryParse(_bw.Text, out double w) ||
            !Dim.TryParse(_bh.Text, out double h) ||
            !Dim.TryParse(_bx.Text, out double x) ||
            !Dim.TryParse(_by.Text, out double y) ||
            !double.TryParse(_br.Text, out double rot))
        {
            _canvas.SetHud("Could not read those values — try 12' 6\", 12'-6 1/2\" or 30\"");
            SyncPanel();
            return;
        }
        _canvas.TryEditSelected(w, h, x + w / 2, y + h / 2, rot, _name.Text);
        SyncPanel();
    }

    // ------------------------------------------------------------------ keyboard

    private void OnKey(object sender, KeyEventArgs e)
    {
        // Don't fight the text boxes.
        if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key == Key.Escape) { _canvas.Focus(); e.Handled = true; }
            return;
        }

        // Swallow bare Alt so Windows doesn't enter menu mode mid-gesture.
        if (e.Key == Key.System && (e.SystemKey == Key.LeftAlt || e.SystemKey == Key.RightAlt))
        {
            e.Handled = true;
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        switch (e.Key)
        {
            case Key.Delete:
            case Key.Back:
                _canvas.DeleteSelection();
                e.Handled = true;
                return;

            case Key.Left:
            case Key.Right:
            case Key.Up:
            case Key.Down:
            {
                double step = shift ? 12 : ctrl ? 0.25 : 1;
                double dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                double dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                _canvas.NudgeSelection(dx, dy);
                e.Handled = true;
                return;
            }

            case Key.Escape:
                _canvas.ClearSelection();
                e.Handled = true;
                return;

            case Key.F:
                if (!ctrl) { _canvas.FitView(); e.Handled = true; }
                return;

            case Key.A when ctrl:
                _canvas.SelectAll();
                e.Handled = true;
                return;

            case Key.Z when ctrl:
                _canvas.Undo();
                e.Handled = true;
                return;

            case Key.Y when ctrl:
                _canvas.Redo();
                e.Handled = true;
                return;

            case Key.S when ctrl:
                Save(shift);
                e.Handled = true;
                return;

            case Key.O when ctrl:
                Open();
                e.Handled = true;
                return;

            case Key.N when ctrl:
                NewPlan();
                e.Handled = true;
                return;

            case Key.F1:
                ShowHelp();
                e.Handled = true;
                return;
        }
    }

    // ------------------------------------------------------------------ commands

    private (double w, double h)? AskParentDimensions(double suggestW, double suggestH)
    {
        var dlg = new DimensionDialog(suggestW, suggestH) { Owner = this };
        return dlg.ShowDialog() == true ? (dlg.WidthInches, dlg.HeightInches) : null;
    }

    private void NewPlan()
    {
        _canvas.NewPlan();
        _path = null;
        Title = NameVersion;
        _canvas.SetHud("Drag a rectangle to create the parent floor.");
        SyncPanel();
    }

    private void Open()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Open floor plan",
            Filter = "Floor plan (*.json)|*.json|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var doc = PlanDocument.FromJson(File.ReadAllText(dlg.FileName));
            if (doc == null || !doc.HasParent)
            {
                MessageBox.Show(this, "That file isn't a floor plan I can read.", "Open",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _canvas.LoadDocument(doc);
            _path = dlg.FileName;
            Title = $"{NameVersion} — {Path.GetFileName(_path)}";
            _canvas.SetHud($"Opened {Path.GetFileName(_path)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Open failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Save(bool forceAs)
    {
        if (!_canvas.Doc.HasParent)
        {
            _canvas.SetHud("Nothing to save yet.");
            return;
        }
        string? target = _path;
        if (forceAs || string.IsNullOrEmpty(target))
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save floor plan",
                Filter = "Floor plan (*.json)|*.json",
                FileName = "floorplan.json",
                DefaultExt = ".json"
            };
            if (dlg.ShowDialog(this) != true) return;
            target = dlg.FileName;
        }
        try
        {
            File.WriteAllText(target!, _canvas.Doc.ToJson());
            _path = target;
            Title = $"{NameVersion} — {Path.GetFileName(_path)}";
            _canvas.SetHud($"Saved to {Path.GetFileName(_path)}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowHelp()
    {
        MessageBox.Show(this,
            "GETTING STARTED\n" +
            "  1. Drag a rectangle on the empty canvas.\n" +
            "  2. Type the floor's real width and length in feet/inches.\n" +
            "  3. Drag inside the parent to add boxes — a box's real size is\n" +
            "     whatever fraction of the parent you drew, so a tiny box is\n" +
            "     genuinely tiny in feet and inches.\n\n" +
            "MOVING\n" +
            "  Left-drag a box, or use the arrow keys.\n" +
            "  Arrow = 1 inch, Shift+Arrow = 1 foot, Ctrl+Arrow = 1/4 inch.\n" +
            "  Boxes never overlap and never leave the parent; they slide\n" +
            "  along whatever is blocking them.\n\n" +
            "RESIZING\n" +
            "  Alt + left-drag anywhere inside a box. The corner nearest where\n" +
            "  you clicked follows the mouse; the opposite corner stays put.\n" +
            "  With several boxes selected, Alt+drag scales the whole group and\n" +
            "  every box keeps its own individual size.\n" +
            "  Alt + Shift + drag instead makes every selected box exactly the\n" +
            "  same size.\n\n" +
            "ROTATING\n" +
            "  Select boxes, then Alt + wheel up/down — 5° per notch,\n" +
            "  or 45° with Alt+Shift+wheel. Rotation is blocked if it would\n" +
            "  cause an overlap.\n\n" +
            "SELECTING\n" +
            "  Click a box to select it.\n" +
            "  Ctrl + click adds or removes one box.\n" +
            "  Alt + drag on empty space draws a selection box.\n" +
            "  Ctrl+A selects all, Esc clears.\n\n" +
            "DELETING\n" +
            "  Delete or Backspace removes every selected box.\n\n" +
            "VIEW\n" +
            "  Wheel = zoom, middle-drag = pan, F = fit.\n\n" +
            "FILE\n" +
            "  Ctrl+N new, Ctrl+O open, Ctrl+S save, Ctrl+Shift+S save as.\n" +
            "  Ctrl+Z / Ctrl+Y undo and redo.\n\n" +
            "TYPING DIMENSIONS\n" +
            "  12' 6\"   ·   12'-6 1/2\"   ·   30\"   ·   8 (a bare number means feet)",
            "Floor Planner — controls",
            MessageBoxButton.OK, MessageBoxImage.None);
    }
}
