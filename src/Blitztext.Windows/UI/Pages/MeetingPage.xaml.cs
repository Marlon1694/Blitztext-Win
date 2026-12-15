using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Blitztext.Core.Meeting;
using Blitztext.Windows.App;
using Blitztext.Windows.Services;
using Microsoft.Win32;

namespace Blitztext.Windows.UI.Pages;

/// <summary>
/// Meetings: start and stop a recording, evaluate an audio file, and read the result with
/// summary, people and transcript. Built in code: the result is a list of varying length.
/// </summary>
public partial class MeetingPage : UserControl
{
    private readonly AppState _app;
    private MeetingController Meetings => _app.Meetings;
    private TextBlock? _clock;
    private string _shownState = "";

    public MeetingPage(AppState app)
    {
        InitializeComponent();
        _app = app;
        Meetings.PropertyChanged += OnChanged;
        Unloaded += (_, _) => Meetings.PropertyChanged -= OnChanged;
        Render();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The clock ticks every second; the rest only renders when something else changed.
        if (e.PropertyName == nameof(MeetingController.Revision) && Meetings.IsRecording && _clock is not null)
        {
            _clock.Text = ClockText(Meetings.Elapsed);
            return;
        }
        Render();
    }

    private static string ClockText(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"m\:ss");

    private void Render()
    {
        var state = Meetings.Phase + "|" + Meetings.Revision + "|" + Meetings.Notice;
        if (state == _shownState && Meetings.Phase is not MeetingController.MeetingPhase.Recording) return;
        _shownState = state;
        Body.Children.Clear();
        _clock = null;
        if (Meetings.Notice is { } notice) Body.Children.Add(Notice(notice));
        switch (Meetings.Phase)
        {
            case MeetingController.MeetingPhase.Recording:
                RenderRecording();
                break;
            case MeetingController.MeetingPhase.Processing processing:
                RenderProcessing(processing.Message);
                break;
            case MeetingController.MeetingPhase.Showing showing when Meetings.Store.Meeting(showing.Id) is { } record:
                RenderResult(record);
                break;
            case MeetingController.MeetingPhase.Failed failed:
                RenderFailed(failed);
                break;
            default:
                RenderStart();
                break;
        }
    }

    // MARK: Views

    private void RenderStart()
    {
        var card = Card();
        var panel = new StackPanel();
        panel.Children.Add(Text("Meeting aufnehmen", "Text.Label"));
        panel.Children.Add(Wrapped("Blitztext schreibt mit, wer was gesagt hat, und fasst danach Entscheidungen und To-dos zusammen.", "Text.Caption", new Thickness(0, 4, 0, 10)));
        var system = new CheckBox
        {
            Style = Resource<Style>("ToggleSwitch"),
            Content = "Online-Meeting: Ton des PCs mitschneiden",
            IsChecked = Meetings.IncludeSystemAudio,
            Margin = new Thickness(0, 0, 0, 4),
        };
        system.Click += (_, _) => Meetings.IncludeSystemAudio = system.IsChecked == true;
        panel.Children.Add(system);
        panel.Children.Add(Wrapped("Für Teams, Zoom oder Meet: die anderen kommen über den Lautsprecher, du über das Mikrofon. Ohne Kopfhörer filtert Blitztext das Echo heraus.", "Text.Small", new Thickness(0, 0, 0, 12)));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Button("Aufnahme starten", "Button.Filled", (_, _) => Meetings.Start(), ""));
        buttons.Children.Add(Button("Audiodatei auswerten …", "Button.Tonal", (_, _) => ChooseFile(), null, new Thickness(8, 0, 0, 0)));
        panel.Children.Add(buttons);
        card.Child = panel;
        Body.Children.Add(card);
        Body.Children.Add(Wrapped(MeetingController.PrivacyNote, "Text.Small", new Thickness(2, 10, 2, 14)));

        var meetings = Meetings.Store.Meetings;
        if (meetings.Count == 0) return;
        Body.Children.Add(Text("Frühere Meetings", "Text.Section"));
        var list = Card();
        var rows = new StackPanel();
        foreach (var meeting in meetings)
        {
            var row = new Button { Style = Resource<Style>("Button.Row"), HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 2) };
            var content = new StackPanel();
            content.Children.Add(Text(meeting.Title, "Text.Label"));
            var detail = meeting.Status == MeetingStatus.Pending
                ? "Noch nicht ausgewertet"
                : meeting.Title == MeetingRecord.TitleFor(meeting.CreatedAt) ? meeting.Overview : MeetingRecord.DateText(meeting.CreatedAt) + " · " + meeting.Overview;
            content.Children.Add(Text(detail, "Text.Small"));
            row.Content = content;
            var id = meeting.Id;
            row.Click += (_, _) =>
            {
                if (meeting.Status == MeetingStatus.Pending && Meetings.Store.HasAudio(id)) Meetings.Process(id);
                else Meetings.Show(id);
            };
            rows.Children.Add(row);
        }
        list.Child = rows;
        Body.Children.Add(list);
    }

    private void RenderRecording()
    {
        var card = Card();
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var dot = new TextBlock { Style = Resource<Style>("Icon"), Text = "", FontSize = 22, Foreground = Resource<Brush>("Brush.Danger"), HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(dot);
        _clock = new TextBlock { Text = ClockText(Meetings.Elapsed), FontSize = 26, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 2), Foreground = Resource<Brush>("Brush.Text") };
        panel.Children.Add(_clock);
        panel.Children.Add(Wrapped(Meetings.RecordsSystemAudio ? "Mikrofon und Ton des PCs werden aufgenommen." : "Das Mikrofon wird aufgenommen.", "Text.Caption", new Thickness(0, 0, 0, 14)));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(Button("Beenden und auswerten", "Button.Filled", (_, _) => Meetings.Stop(), ""));
        buttons.Children.Add(Button("Verwerfen", "Button.Subtle", (_, _) => ConfirmDiscard(), null, new Thickness(8, 0, 0, 0)));
        panel.Children.Add(buttons);
        card.Child = panel;
        Body.Children.Add(card);
        Body.Children.Add(Wrapped("Du kannst das Fenster schließen; die Aufnahme läuft weiter, bis du sie hier beendest.", "Text.Small", new Thickness(2, 10, 2, 0)));
    }

    private void RenderProcessing(string message)
    {
        var card = Card();
        var row = new DockPanel();
        var dots = new TypingDots { Width = 30, Height = 16, DotBrush = Resource<Brush>("Brush.Accent"), Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(dots, Dock.Left);
        row.Children.Add(dots);
        row.Children.Add(Wrapped(message.Replace("...", "…"), "Text.Caption", new Thickness(0)));
        card.Child = row;
        Body.Children.Add(card);
        Body.Children.Add(Button("Abbrechen", "Button.Subtle", (_, _) => Meetings.CancelProcessing(), null, new Thickness(0, 10, 0, 0)));
        Body.Children.Add(Wrapped("Lange Meetings brauchen einige Minuten. Die Aufnahme bleibt verschlüsselt erhalten, bis das Transkript gesichert ist.", "Text.Small", new Thickness(2, 10, 2, 0)));
    }

    private void RenderFailed(MeetingController.MeetingPhase.Failed failed)
    {
        var card = Card();
        card.Child = Wrapped(failed.Message, "Text.Danger", new Thickness(0));
        Body.Children.Add(card);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        if (failed.MeetingId is { } id && Meetings.Store.HasAudio(id))
        {
            buttons.Children.Add(Button("Erneut auswerten", "Button.Filled", (_, _) => Meetings.Process(id)));
            buttons.Children.Add(Button("Löschen", "Button.Subtle", (_, _) => Meetings.Delete(id), null, new Thickness(8, 0, 0, 0)));
        }
        buttons.Children.Add(Button("Zurück", "Button.Subtle", (_, _) => Meetings.Close(), null, new Thickness(8, 0, 0, 0)));
        Body.Children.Add(buttons);
    }

    private void RenderResult(MeetingRecord record)
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var rename = Button("Umbenennen", "Button.Link", (_, _) => RenameMeeting(record));
        DockPanel.SetDock(rename, Dock.Right);
        header.Children.Add(rename);
        header.Children.Add(Wrapped(record.Title, "Text.Headline", new Thickness(0)));
        Body.Children.Add(header);
        Body.Children.Add(Text(record.MarkdownDocument.Overview, "Text.Small"));

        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 12) };
        actions.Children.Add(Button("Alles kopieren", "Button.Tonal", (_, _) => _app.CopyToClipboard(record.ShareText), "", new Thickness(0, 0, 6, 6)));
        actions.Children.Add(Button("Als Markdown sichern …", "Button.Tonal", (_, _) => ExportMarkdown(record), "", new Thickness(0, 0, 6, 6)));
        actions.Children.Add(Button("Löschen", "Button.Subtle", (_, _) => ConfirmDelete(record), null, new Thickness(0, 0, 6, 6)));
        Body.Children.Add(actions);

        // Evaluation
        Body.Children.Add(Text("Auswertung", "Text.Section"));
        var summaryCard = Card();
        var summary = new StackPanel();
        if (record.Summary is { } text)
        {
            var box = new TextBox
            {
                Text = ListDisplay(text),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
                Foreground = Resource<Brush>("Brush.Text"),
            };
            summary.Children.Add(box);
        }
        if (record.SummaryNote is { } note) summary.Children.Add(Wrapped(note, "Text.Small", new Thickness(0, record.Summary is null ? 0 : 8, 0, 0)));
        var summaryButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        if (record.Summary is { } copied) summaryButtons.Children.Add(Button("Kopieren", "Button.Link", (_, _) => _app.CopyToClipboard(copied), null, new Thickness(0, 0, 12, 0)));
        if (_app.Rewriter.ProviderOnThisPc is not null) summaryButtons.Children.Add(Button(record.Summary is null ? "Zusammenfassen" : "Neu zusammenfassen", "Button.Link", (_, _) => Meetings.Resummarize(record.Id)));
        if (summaryButtons.Children.Count > 0) summary.Children.Add(summaryButtons);
        summaryCard.Child = summary;
        Body.Children.Add(summaryCard);

        // People
        Body.Children.Add(Text("Personen", "Text.Section"));
        var peopleCard = Card();
        var people = new StackPanel();
        foreach (var speaker in record.Speakers)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var button = Button("Name ändern", "Button.Link", (_, _) => RenameSpeaker(record, speaker));
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            var count = record.Turns.Count(t => t.Speaker == speaker);
            row.Children.Add(Text($"{record.NameFor(speaker)} · {count} {(count == 1 ? "Beitrag" : "Beiträge")}", "Text.Label"));
            people.Children.Add(row);
        }
        people.Children.Add(Wrapped("Hat die Stimmerkennung zwei Personen vertauscht? Rechtsklick auf einen Beitrag gibt ihn einer anderen Person.", "Text.Small", new Thickness(0, 2, 0, 0)));
        peopleCard.Child = people;
        Body.Children.Add(peopleCard);

        // Transcript
        var transcriptHeader = new DockPanel();
        var copyTranscript = Button("Kopieren", "Button.Link", (_, _) => _app.CopyToClipboard(record.Title + "\n\n" + record.TranscriptText()));
        DockPanel.SetDock(copyTranscript, Dock.Right);
        transcriptHeader.Children.Add(copyTranscript);
        transcriptHeader.Children.Add(Text("Transkript", "Text.Section"));
        Body.Children.Add(transcriptHeader);
        var transcriptCard = Card();
        var transcript = new StackPanel();
        foreach (var turn in record.Turns)
        {
            var item = new StackPanel { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
            item.Children.Add(Text($"{record.NameFor(turn.Speaker)} · {MeetingMarkdown.Clock(turn.Start)}", "Text.Small"));
            item.Children.Add(Wrapped(turn.Text, "Text.Body", new Thickness(0, 2, 0, 0)));
            item.ContextMenu = ReassignMenu(record, turn);
            transcript.Children.Add(item);
        }
        transcriptCard.Child = transcript;
        Body.Children.Add(transcriptCard);
    }

    private ContextMenu ReassignMenu(MeetingRecord record, MeetingTurn turn)
    {
        var menu = new ContextMenu();
        foreach (var speaker in record.Speakers.Where(s => s != turn.Speaker))
        {
            var item = new MenuItem { Header = $"Gehört zu {record.NameFor(speaker)}" };
            item.Click += (_, _) => Meetings.Reassign(record.Id, turn.Id, speaker);
            menu.Items.Add(item);
        }
        var fresh = new MenuItem { Header = "Neue Person" };
        fresh.Click += (_, _) => Meetings.Reassign(record.Id, turn.Id, record.NextSpeaker);
        menu.Items.Add(fresh);
        menu.Items.Add(new Separator());
        var copy = new MenuItem { Header = "Beitrag kopieren" };
        copy.Click += (_, _) => _app.CopyToClipboard(turn.Text);
        menu.Items.Add(copy);
        return menu;
    }

    /// <summary>Bullets read "•" on screen; copied text keeps "- ", which mail and notes read as a list.</summary>
    private static string ListDisplay(string text) =>
        string.Join("\n", text.Split('\n').Select(line => line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line));

    // MARK: Actions

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Meetings.Phase is MeetingController.MeetingPhase.Showing or MeetingController.MeetingPhase.Failed)
        {
            Meetings.Close();
            return;
        }
        _app.Page = PopoverPage.Main;
    }

    private void ChooseFile()
    {
        AppHost.SuppressAutoHide(true);
        try
        {
            var dialog = new OpenFileDialog { Title = "Meeting-Aufnahme wählen", Filter = AudioFileDecoder.DialogFilter };
            if (dialog.ShowDialog() == true) Meetings.EvaluateFile(dialog.FileName);
        }
        finally
        {
            AppHost.SuppressAutoHide(false);
        }
    }

    private void ExportMarkdown(MeetingRecord record)
    {
        var document = record.MarkdownDocument;
        AppHost.SuppressAutoHide(true);
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Als Markdown sichern. " + document.UnencryptedNotice,
                FileName = MeetingMarkdown.FileName(record.Title),
                Filter = "Markdown (*.md)|*.md",
                DefaultExt = ".md",
            };
            if (dialog.ShowDialog() != true) return;
            File.WriteAllText(dialog.FileName, document.Markdown, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Window.GetWindow(this), "Die Datei ließ sich nicht sichern: " + ex.Message, "Blitztext", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            AppHost.SuppressAutoHide(false);
        }
    }

    private void RenameMeeting(MeetingRecord record)
    {
        AppHost.SuppressAutoHide(true);
        try
        {
            var name = InputDialog.Ask(Window.GetWindow(this), "Meeting umbenennen", "Neuer Titel für dieses Meeting.", record.Title);
            if (name is not null) Meetings.RenameMeeting(record.Id, name);
        }
        finally
        {
            AppHost.SuppressAutoHide(false);
        }
    }

    private void RenameSpeaker(MeetingRecord record, int speaker)
    {
        AppHost.SuppressAutoHide(true);
        try
        {
            var name = InputDialog.Ask(Window.GetWindow(this), "Name ändern",
                $"Wie heißt {record.NameFor(speaker)}? Leer lassen für den Standardnamen.", record.NameFor(speaker));
            if (name is not null) Meetings.RenameSpeaker(record.Id, speaker, name);
        }
        finally
        {
            AppHost.SuppressAutoHide(false);
        }
    }

    private void ConfirmDelete(MeetingRecord record)
    {
        AppHost.SuppressAutoHide(true);
        try
        {
            if (MessageBox.Show(Window.GetWindow(this), $"„{record.Title}“ mit Transkript und Auswertung löschen?", "Meeting löschen",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            {
                Meetings.Delete(record.Id);
            }
        }
        finally
        {
            AppHost.SuppressAutoHide(false);
        }
    }

    private void ConfirmDiscard()
    {
        AppHost.SuppressAutoHide(true);
        try
        {
            if (MessageBox.Show(Window.GetWindow(this), "Aufnahme verwerfen? Sie wird nicht ausgewertet und nicht gespeichert.", "Meeting verwerfen",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            {
                Meetings.Discard();
            }
        }
        finally
        {
            AppHost.SuppressAutoHide(false);
        }
    }

    // MARK: Building blocks

    private static T Resource<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    private static Border Card() => new() { Style = Resource<Style>("Card"), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 14) };

    private static TextBlock Text(string text, string style) =>
        new() { Text = text, Style = Resource<Style>(style), TextTrimming = TextTrimming.CharacterEllipsis };

    private static TextBlock Wrapped(string text, string style, Thickness margin) =>
        new() { Text = text, Style = Resource<Style>(style), TextWrapping = TextWrapping.Wrap, Margin = margin };

    private static Border Notice(string text) => new()
    {
        Style = Resource<Style>("Notice"),
        Margin = new Thickness(0, 0, 0, 14),
        Child = new TextBlock { Text = text, Style = Resource<Style>("Text.Caption"), TextWrapping = TextWrapping.Wrap, Foreground = Resource<Brush>("Brush.Text") },
    };

    private static Button Button(string label, string style, RoutedEventHandler click, string? glyph = null, Thickness? margin = null)
    {
        var button = new Button { Style = Resource<Style>(style), Margin = margin ?? new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
        if (glyph is null)
        {
            button.Content = label;
        }
        else
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock { Style = Resource<Style>("Icon"), Text = glyph, FontSize = 12, Margin = new Thickness(0, 0, 6, 0) });
            content.Children.Add(new TextBlock { Text = label });
            button.Content = content;
        }
        button.Click += click;
        return button;
    }
}
