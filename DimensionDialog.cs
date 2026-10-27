using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FloorPlanner;

/// <summary>Asks for the parent floor's real width and length in feet + inches.</summary>
internal sealed class DimensionDialog : Window
{
    private readonly TextBox _wFeet = Num();
    private readonly TextBox _wInch = Num();
    private readonly TextBox _hFeet = Num();
    private readonly TextBox _hInch = Num();
    private readonly TextBlock _error = new()
    {
        Foreground = new SolidColorBrush(Color.FromRgb(0xff, 0x7b, 0x7b)),
        FontSize = 11.5,
        Margin = new Thickness(0, 2, 0, 0)
    };

    public double WidthInches { get; private set; }
    public double HeightInches { get; private set; }

    public DimensionDialog(double suggestWidthInches, double suggestHeightInches)
    {
        Title = "Parent floor dimensions";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.Panel;
        ShowInTaskbar = false;

        Split(suggestWidthInches, out int wf, out double wi);
        Split(suggestHeightInches, out int hf, out double hi);
        _wFeet.Text = wf.ToString();
        _wInch.Text = Trim(wi);
        _hFeet.Text = hf.ToString();
        _hInch.Text = Trim(hi);

        var panel = new StackPanel { Margin = new Thickness(18), Width = 340 };

        panel.Children.Add(new TextBlock
        {
            Text = "How big is this floor in real life?",
            Foreground = Theme.Text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Everything you draw inside is measured against these numbers.",
            Foreground = Theme.Muted,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        });

        panel.Children.Add(Row("Width (left → right)", _wFeet, _wInch));
        panel.Children.Add(Row("Length (top → bottom)", _hFeet, _hInch));
        panel.Children.Add(_error);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        var cancel = DlgBtn("Cancel");
        cancel.Click += (_, _) => { DialogResult = false; Close(); };
        var ok = DlgBtn("Create floor");
        ok.IsDefault = true;
        ok.Background = Theme.Accent;
        ok.Foreground = Brushes.Black;
        ok.Click += (_, _) => Commit();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        Content = panel;
        Loaded += (_, _) => { _wFeet.Focus(); _wFeet.SelectAll(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { DialogResult = false; Close(); }
        };
    }

    private void Commit()
    {
        if (!TryRead(_wFeet, _wInch, out double w) || !TryRead(_hFeet, _hInch, out double h))
        {
            _error.Text = "Enter numbers — feet and inches, e.g. 24 ft 6 in.";
            return;
        }
        if (w < 12 || h < 12)
        {
            _error.Text = "Each side needs to be at least 1 foot.";
            return;
        }
        WidthInches = w;
        HeightInches = h;
        DialogResult = true;
        Close();
    }

    private static bool TryRead(TextBox feet, TextBox inch, out double inches)
    {
        inches = 0;
        string f = feet.Text.Trim();
        string i = inch.Text.Trim();
        double fv = 0, iv = 0;
        if (f.Length > 0 && !Dim.TryParse(f + "'", out fv)) return false;
        if (i.Length > 0 && !Dim.TryParse(i + "\"", out iv)) return false;
        inches = fv + iv;
        return inches > 0;
    }

    private static void Split(double inches, out int feet, out double rest)
    {
        inches = Math.Max(0, Dim.Snap16(inches));
        feet = (int)(inches / 12);
        rest = Math.Round(inches - feet * 12, 3);
    }

    private static string Trim(double v) => v == 0 ? "0" : v.ToString("0.###");

    private static TextBox Num() => new()
    {
        Background = Theme.PanelAlt,
        Foreground = Theme.Text,
        BorderBrush = Theme.Border,
        BorderThickness = new Thickness(1),
        CaretBrush = Theme.Text,
        Padding = new Thickness(6, 4, 6, 4),
        FontSize = 13,
        Width = 62,
        TextAlignment = TextAlignment.Right
    };

    private static Button DlgBtn(string text) => new()
    {
        Content = text,
        Margin = new Thickness(8, 0, 0, 0),
        Padding = new Thickness(16, 5, 16, 6),
        Background = Theme.PanelAlt,
        Foreground = Theme.Text,
        BorderBrush = Theme.Border,
        BorderThickness = new Thickness(1),
        FontSize = 12.5,
        MinWidth = 92
    };

    private static UIElement Row(string label, TextBox feet, TextBox inch)
    {
        var outer = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        outer.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = Theme.Muted,
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(feet);
        row.Children.Add(Unit("ft"));
        row.Children.Add(inch);
        row.Children.Add(Unit("in"));
        outer.Children.Add(row);
        return outer;
    }

    private static TextBlock Unit(string s) => new()
    {
        Text = s,
        Foreground = Theme.Muted,
        FontSize = 12,
        Margin = new Thickness(6, 0, 16, 0),
        VerticalAlignment = VerticalAlignment.Center
    };
}
