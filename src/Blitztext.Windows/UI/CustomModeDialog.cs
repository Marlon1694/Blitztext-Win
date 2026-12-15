using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Blitztext.Core.Workflows;

namespace Blitztext.Windows.UI;

/// <summary>
/// Creates or edits an own mode: name, symbol, colour and the instruction for the language
/// model. The shortcut is set under Tastenkürzel, like for every mode.
/// </summary>
public static class CustomModeDialog
{
    public static CustomMode? Edit(Window? owner, CustomMode mode, bool isNew)
    {
        var name = new TextBox { Text = mode.Name, Tag = "z. B. „Als E-Mail“", Margin = new Thickness(0, 4, 0, 12) };

        var symbols = new ComboBox { Margin = new Thickness(0, 4, 0, 12) };
        foreach (var symbol in CustomModeSymbols.All)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Tag = symbol.Name };
            row.Children.Add(new TextBlock { Text = symbol.Glyph, Style = Resource<Style>("Icon"), Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(new TextBlock { Text = symbol.Label });
            symbols.Items.Add(row);
            if (symbol.Name == mode.Icon) symbols.SelectedItem = row;
        }
        symbols.SelectedIndex = symbols.SelectedIndex < 0 ? 0 : symbols.SelectedIndex;

        var colors = new ComboBox { Margin = new Thickness(0, 4, 0, 12) };
        foreach (var color in CustomModeColors.All)
        {
            var swatch = new SolidColorBrush(Color.FromRgb((byte)(color.Rgb >> 16), (byte)(color.Rgb >> 8), (byte)color.Rgb));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Tag = color.Name };
            row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = swatch, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = color.DisplayName });
            colors.Items.Add(row);
            if (color.Name == mode.ColorChoice.Name) colors.SelectedItem = row;
        }

        var prompt = new TextBox
        {
            Text = mode.Prompt,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 170,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Tag = "z. B. „Schreibe aus dem Diktat eine kurze, freundliche Antwort.“",
            Margin = new Thickness(0, 4, 0, 6),
        };

        var templates = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        foreach (var template in CustomModeTemplate.All)
        {
            var button = new Button { Content = template.Name, Style = Resource<Style>("Button.Tonal"), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) =>
            {
                prompt.Text = template.Prompt;
                if (string.IsNullOrWhiteSpace(name.Text)) name.Text = template.Name;
                foreach (StackPanel row in symbols.Items)
                {
                    if ((string)row.Tag == template.Icon) symbols.SelectedItem = row;
                }
            };
            templates.Children.Add(button);
        }

        var ok = new Button { Content = isNew ? "Hinzufügen" : "Sichern", IsDefault = false, Margin = new Thickness(8, 0, 0, 0), Style = Resource<Style>("Button.Filled") };
        var cancel = new Button { Content = "Abbrechen", IsCancel = true, Style = Resource<Style>("Button.Subtle") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = isNew ? "Eigener Modus" : mode.DisplayName, Style = Resource<Style>("Text.Headline"), FontSize = 15 });
        panel.Children.Add(new TextBlock
        {
            Text = "Blitztext transkribiert lokal und gibt den Text dann mit deiner Anweisung an den Modell-Anbieter. Ohne Anweisung bleibt der Text wortgenau.",
            Style = Resource<Style>("Text.Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12),
        });
        panel.Children.Add(Label("Name"));
        panel.Children.Add(name);
        var pickers = new Grid();
        pickers.ColumnDefinitions.Add(new ColumnDefinition());
        pickers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        pickers.ColumnDefinitions.Add(new ColumnDefinition());
        var symbolColumn = new StackPanel();
        symbolColumn.Children.Add(Label("Symbol"));
        symbolColumn.Children.Add(symbols);
        var colorColumn = new StackPanel();
        colorColumn.Children.Add(Label("Farbe"));
        colorColumn.Children.Add(colors);
        Grid.SetColumn(colorColumn, 2);
        pickers.Children.Add(symbolColumn);
        pickers.Children.Add(colorColumn);
        panel.Children.Add(pickers);
        panel.Children.Add(Label("Anweisung"));
        panel.Children.Add(prompt);
        panel.Children.Add(new TextBlock { Text = "Vorlagen", Style = Resource<Style>("Text.Caption"), Margin = new Thickness(0, 4, 0, 6) });
        panel.Children.Add(templates);
        panel.Children.Add(buttons);

        var window = new Window
        {
            Title = isNew ? "Eigener Modus" : mode.DisplayName,
            Content = panel,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Resource<Brush>("Brush.Page"),
            FontFamily = Resource<FontFamily>("Font.Text"),
        };
        ok.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                Keyboard.Focus(name);
                return;
            }
            window.DialogResult = true;
        };
        window.Loaded += (_, _) => Keyboard.Focus(name);
        if (window.ShowDialog() != true) return null;

        return mode with
        {
            Name = name.Text.Trim(),
            Icon = (symbols.SelectedItem as StackPanel)?.Tag as string ?? CustomModeSymbols.DefaultName,
            Color = (colors.SelectedItem as StackPanel)?.Tag as string,
            Prompt = prompt.Text.Trim(),
        };
    }

    private static TextBlock Label(string text) => new() { Text = text, Style = Resource<Style>("Text.Caption"), FontWeight = FontWeights.SemiBold };

    private static T Resource<T>(string key) where T : class => (T)Application.Current.FindResource(key);
}
