using Blitztext.Core.History;
using Blitztext.Core.Meeting;

namespace Blitztext.Core.Tests;

/// <summary>Ported from the macOS app's SpeakerAlignment, EchoFilter, InventedDeadlineFilter and MeetingMarkdown tests.</summary>
public class SpeakerAlignmentTests
{
    [Fact]
    public void JoinsTokensIntoWords()
    {
        var words = TimedWord.Words([("\u2581Guten", 0.0, 0.3), ("\u2581Mor", 0.3, 0.5), ("gen", 0.5, 0.7), (" zusammen", 0.8, 1.2)]);
        Assert.Equal([new("Guten", 0.0, 0.3), new("Morgen", 0.3, 0.7), new("zusammen", 0.8, 1.2)], words);
    }

    [Fact]
    public void AMarkerOfItsOwnBeginsAWord()
    {
        var words = TimedWord.Words([
            ("\u2581nach", 0.0, 0.3), ("\u2581", 0.3, 0.3), ("10", 0.4, 0.6), ("%", 0.6, 0.7),
            (" um", 1.0, 1.2), (" ", 1.2, 1.2), ("1", 1.3, 1.4), ("0", 1.4, 1.5), ("", 1.5, 1.5), ("\u2581Uhr", 1.6, 1.9),
        ]);
        Assert.Equal([new("nach", 0.0, 0.3), new("10%", 0.4, 0.7), new("um", 1.0, 1.2), new("10", 1.3, 1.5), new("Uhr", 1.6, 1.9)], words);
    }

    [Fact]
    public void AssignsWordsToTheTurnTheyFallIn()
    {
        TimedWord[] words = [new("Hallo", 0.0, 0.4), new("zusammen.", 0.5, 0.9), new("Hi!", 2.0, 2.3), new("Weiter.", 3.1, 3.5)];
        SpeakerTurn[] turns = [new(1, 0.0, 1.0), new(2, 1.8, 2.6), new(1, 3.0, 4.0)];
        Assert.Equal([new(1, 0.0, "Hallo zusammen."), new(2, 2.0, "Hi!"), new(1, 3.1, "Weiter.")],
            SpeakerAlignment.Paragraphs(words, turns));
    }

    [Fact]
    public void SplitsWhereSomeoneOnTheOtherTrackTalks()
    {
        TimedWord[] words = [new("Kannst", 0.0, 0.3), new("du?", 0.4, 0.7), new("Danke.", 3.0, 3.4)];
        SpeakerTurn[] turns = [new(1, 0.0, 4.0)];
        Assert.Equal([new(1, 0.0, "Kannst du?"), new(1, 3.0, "Danke.")], SpeakerAlignment.Paragraphs(words, turns, [1.2]));
        Assert.Single(SpeakerAlignment.Paragraphs(words, turns));
    }

    [Fact]
    public void WordBetweenTurnsGoesToTheClosestOne() =>
        Assert.Equal(1, SpeakerAlignment.Paragraphs([new("Ja", 1.2, 1.3)], [new(1, 0, 1.0), new(2, 1.5, 2.0)])[0].Speaker);

    [Fact]
    public void WithoutTurnsLongPausesStartNewParagraphs()
    {
        var paragraphs = SpeakerAlignment.Paragraphs([new("Erster", 0.0, 0.4), new("Satz.", 0.5, 0.9), new("Zweiter.", 3.0, 3.4)], []);
        Assert.Equal(["Erster Satz.", "Zweiter."], paragraphs.Select(p => p.Text));
        Assert.All(paragraphs, p => Assert.Equal(1, p.Speaker));
    }

    [Fact]
    public void TurnsAreNumberedByFirstAppearanceAndMerged()
    {
        var turns = SpeakerAlignment.Turns([(5, 0.0, 2.0), (5, 2.5, 4.0), (2, 4.2, 6.0), (2, 6.1, 6.3), (5, 7.0, 7.2)]);
        Assert.Equal([new(1, 0.0, 4.0), new(2, 4.2, 6.3)], turns);
    }
}

public class EchoFilterTests
{
    private static List<TimedWord> Words(string sentence, double start) =>
        sentence.Split(' ').Select((word, index) => new TimedWord(word, start + index * 0.4, start + index * 0.4 + 0.3)).ToList();

    private static string Text(IEnumerable<TimedWord> words) => string.Join(" ", words.Select(w => w.Text));

    [Fact]
    public void RemovesWhatCameOutOfTheSpeakers()
    {
        var system = Words("Das hier ist mein Live-Kanal und nicht mein Hauptkanal.", 10);
        var microphone = Words("Das ist jetzt ein Video.", 4)
            .Concat(Words("Das hier ist mein Live-Kanal und nicht mein Hauptkanal.", 10.3))
            .Concat(Words("Jetzt sage ich wieder was.", 16)).ToList();
        Assert.Equal("Das ist jetzt ein Video. Jetzt sage ich wieder was.", Text(EchoFilter.RemoveEcho(microphone, system)));
    }

    [Fact]
    public void FindsTheShiftBetweenTheTracks()
    {
        var system = Words("Wir sehen uns am Donnerstag im Büro und besprechen den Plan.", 5);
        var microphone = Words("Wir sehen uns am Donnerstag im Büro und besprechen den Plan.", 6.4);
        Assert.Empty(EchoFilter.RemoveEcho(microphone, system));
    }

    [Fact]
    public void KeepsSingleWordsThatHappenToMatch() =>
        Assert.Equal("Ja klar, ich kümmere mich drum heute.",
            Text(EchoFilter.RemoveEcho(Words("Ja klar, ich kümmere mich drum heute.", 20.2), Words("Ja genau so machen wir das.", 20))));

    [Fact]
    public void SingleLettersDoNotBreakTheEcho() =>
        Assert.Empty(EchoFilter.RemoveEcho(Words("I have a rather, I a a", 40.2), Words("I have a rather, I don't know, a bit embarrassing problem.", 40)));

    [Fact]
    public void DropsShortScrapsWhileOthersTalk()
    {
        var system = Words("And we have again planned a little squad work which comes to the topic of ownership.", 10);
        var microphone = Words("soul I", 10.4).Concat(Words("a little spot work with", 12.1)).Concat(Words("comes to the topic of ownership.", 14.1)).ToList();
        Assert.Empty(EchoFilter.RemoveEcho(microphone, system));
    }

    [Fact]
    public void KeepsShortRepliesWhileOthersTalkWithHeadphones()
    {
        var system = Words("Wer kann sich bis morgen um die Zahlen für den Bericht kümmern?", 10);
        var microphone = Words("Mach ich.", 12).Concat(Words("Ja, übernehme ich.", 14)).ToList();
        Assert.Equal("Mach ich. Ja, übernehme ich.", Text(EchoFilter.RemoveEcho(microphone, system)));
    }

    [Fact]
    public void KeepsShortRepliesWithAMatchingWord() =>
        Assert.Equal("Danke, ich", Text(EchoFilter.RemoveEcho(Words("Danke, ich", 10.8), Words("Das mache ich dann am besten selbst.", 10))));

    [Fact]
    public void KeepsOwnSentencesDuringCrosstalk()
    {
        var system = Words("Dann gehen wir jetzt in die Räume und treffen uns um halb wieder.", 10);
        var microphone = Words("Ich bereite für Donnerstag eine kleine Demo mit lokalen Modellen vor.", 11);
        Assert.Equal("Ich bereite für Donnerstag eine kleine Demo mit lokalen Modellen vor.", Text(EchoFilter.RemoveEcho(microphone, system)));
    }

    [Fact]
    public void RemovesGarbledWordsInsideTheEcho()
    {
        var system = Words("Ihr habt vielleicht meinen Hauptkanal schon abonniert vielen Dank.", 30);
        var microphone = Words("Ihr habt vielleicht meinen Hauptkanal schon abonniert vielen Dank.", 30.2);
        microphone[4] = microphone[4] with { Text = "Hauptkranich" };
        Assert.Empty(EchoFilter.RemoveEcho(microphone, system));
    }

    [Fact]
    public void KeepsEverythingWithoutEcho()
    {
        var microphone = Words("Ja, das schaffe ich bis Donnerstag.", 7);
        Assert.Equal(microphone, EchoFilter.RemoveEcho(microphone, Words("Können wir die Zahlen bis Freitag haben?", 3)));
        Assert.Equal(microphone, EchoFilter.RemoveEcho(microphone, []));
    }
}

public class InventedDeadlineFilterTests
{
    private const string Summary = "Zusammenfassung\nDas Team plant den Workshop.\n\nEntscheidungen\n- Der Workshop findet online statt (statt im Büro)\n\nTo-dos\n- Person 1: Agenda schreiben (bis Freitag)\n- Person 2: Raum buchen (bis Montag)\n- Offen: Teilnehmerliste klären";
    private const string Transcript = "Person 1: Ich schreibe die Agenda bis Freitag.\n\nPerson 2: Ich buche den Raum.";

    private static string Filtered(string summary, string transcript, bool german = true) =>
        InventedDeadlineFilter.Filtered(summary, transcript, german);

    [Fact]
    public void KeepsNamedAndRemovesInventedDeadlines()
    {
        var result = Filtered(Summary, Transcript);
        Assert.Contains("- Person 1: Agenda schreiben (bis Freitag)", result);
        Assert.Contains("- Person 2: Raum buchen\n", result);
        Assert.DoesNotContain("Montag", result);
    }

    [Fact]
    public void LeavesOtherSectionsAndLanguagesAlone()
    {
        var result = Filtered(Summary, "Wir machen den Workshop online.");
        Assert.Contains("- Der Workshop findet online statt (statt im Büro)", result);
        Assert.Contains("- Offen: Teilnehmerliste klären", result);
        Assert.Equal(Summary, Filtered(Summary, "Person 1: I'll send the agenda by Friday.", german: false));
    }

    [Fact]
    public void ComparesWholeWordsAndKeepsNumbers()
    {
        Assert.Equal("To-dos\n- Anna: Angebot senden", Filtered("To-dos\n- Anna: Angebot senden (bis Ende Oktober)", "Bitte den Kalender senden."));
        Assert.Equal("To-dos\n- Anna: Bericht (bis Freitag)", Filtered("To-dos\n- Anna: Bericht (bis Freitag)", "Das mache ich Freitagabend."));
        Assert.Equal("**To-dos:**\n- Person 1: Bericht (bis 23.)", Filtered("**To-dos:**\n- Person 1: Bericht (bis 23.)", "Den Bericht schreibe ich bis zum dreiundzwanzigsten."));
        Assert.Equal("To-dos\n- Person 1: Bericht", Filtered("To-dos\n- Person 1: Bericht (bis 15. November)", "Den Bericht schreibe ich."));
    }

    [Fact]
    public void HandlesOtherBulletsAndTrailingPunctuation() =>
        Assert.Equal("To-dos\n• Person 1: Raum buchen\n* Person 2: Agenda\n1. Anna: Einladung",
            Filtered("To-dos\n• Person 1: Raum buchen (bis Montag).\n* Person 2: Agenda (bis Montag)\n1. Anna: Einladung (bis Montag);",
                "Wir buchen den Raum und schicken die Einladung."));
}

public class MeetingMarkdownTests
{
    [Fact]
    public void ClockAndOverview()
    {
        Assert.Equal("0:00", MeetingMarkdown.Clock(0));
        Assert.Equal("4:05", MeetingMarkdown.Clock(245));
        Assert.Equal("1:02:05", MeetingMarkdown.Clock(3725));
        Assert.Equal("0:00", MeetingMarkdown.Clock(-3));
        Assert.Equal("42 Min., 2 Personen", MeetingMarkdown.Overview(2520, 2));
        Assert.Equal("unter 1 Min., 1 Person", MeetingMarkdown.Overview(20, 1));
    }

    [Fact]
    public void SectionNamesBecomeHeadings()
    {
        Assert.Equal("### Zusammenfassung\nEs ging um den Plan.\n\n### Entscheidungen\n- Start am Montag\n\n### To-dos\n- Person 1: Angebot",
            MeetingMarkdown.SectionHeadings("Zusammenfassung\nEs ging um den Plan.\n\nEntscheidungen\n- Start am Montag\n\nTo-dos\n- Person 1: Angebot"));
        Assert.Equal("### Entscheidungen", MeetingMarkdown.SectionHeadings("**Entscheidungen**"));
        Assert.Equal("### To-dos", MeetingMarkdown.SectionHeadings("to-dos:"));
        Assert.Equal("### Open questions", MeetingMarkdown.SectionHeadings("## Open questions"));
        Assert.Equal("Die Entscheidungen fielen schnell.\n- To-dos verteilt", MeetingMarkdown.SectionHeadings("Die Entscheidungen fielen schnell.\n- To-dos verteilt"));
    }

    [Fact]
    public void NotesWithOnlyPlaceholdersAreLeftOut()
    {
        Assert.False(MeetingMarkdown.HasNotes("Themen\n- Noch keine\n\nTo-dos\n- Noch keine"));
        Assert.True(MeetingMarkdown.HasNotes("Themen\n- Budget\n\nTo-dos\n- Noch keine"));
        Assert.False(MeetingMarkdown.HasNotes("Themen\n\u2013 Noch keine.\n\nTo-dos\n* none yet"));
    }

    [Fact]
    public void UnencryptedNoticeNamesOnlyWhatTheFileHolds()
    {
        var turn = new MeetingMarkdown.Turn(0, "Ich", "Hallo.");
        string Notice(string? summary, string? notes, MeetingMarkdown.Turn[] turns) =>
            new MeetingMarkdown.Document("t", "o", summary, notes, turns).UnencryptedNotice;
        Assert.Equal("Die Datei ist nicht verschlüsselt und enthält Auswertung, Live-Notizen und Transkript.", Notice("Zusammenfassung\nOk", "Themen\n- Plan", [turn]));
        Assert.Equal("Die Datei ist nicht verschlüsselt und enthält Transkript.", Notice(null, "Themen\n- Noch keine", [turn]));
        Assert.Equal("Die Datei ist nicht verschlüsselt und enthält Auswertung und Transkript.", Notice("Zusammenfassung\nOk", null, [turn]));
        Assert.Equal("Die Datei ist nicht verschlüsselt.", Notice(" ", null, []));
    }

    [Fact]
    public void Document()
    {
        var document = new MeetingMarkdown.Document("Meeting am 27. Okt. 2026, 14:07", "42 Min., 2 Personen",
            "Zusammenfassung\nEs ging um den Plan.\n\nTo-dos\n- Person 1: Angebot", "Themen\n- Plan\n\nOffene Fragen\n- Budget",
            [new(0, "Ich", "Hallo zusammen."), new(12, "Person 1", "Gern.")]);
        Assert.Equal("# Meeting am 27. Okt. 2026, 14:07\n\n42 Min., 2 Personen\n\n## Auswertung\n\n### Zusammenfassung\nEs ging um den Plan.\n\n### To-dos\n- Person 1: Angebot\n\n## Live-Notizen\n\n### Themen\n- Plan\n\n### Offene Fragen\n- Budget\n\n## Transkript\n\n### [0:00] Ich\nHallo zusammen.\n\n### [0:12] Person 1\nGern.\n", document.Markdown);
        var plain = new MeetingMarkdown.Document("Meeting", "unter 1 Min., 1 Person", null, "Themen\n- Noch keine", [new(3, "Ich", "Test.")]);
        Assert.Equal("# Meeting\n\nunter 1 Min., 1 Person\n\n## Transkript\n\n### [0:03] Ich\nTest.\n", plain.Markdown);
    }

    [Fact]
    public void SpokenMarkdownStaysText()
    {
        Assert.Equal("\\# eins\n\\> zwei\ndrei", MeetingMarkdown.Escaped("# eins\n> zwei\ndrei"));
        Assert.Equal("\\# eingerückt", MeetingMarkdown.Escaped("   # eingerückt"));
        Assert.Equal("1\\. Quartal lief gut", MeetingMarkdown.Escaped("1. Quartal lief gut"));
        Assert.Equal("3\\) Punkt", MeetingMarkdown.Escaped("3) Punkt"));
        Assert.Equal("\\- minus fünf", MeetingMarkdown.Escaped("- minus fünf"));
        Assert.Equal("\\+ plus", MeetingMarkdown.Escaped("+ plus"));
        Assert.Equal("Titel\n\\===", MeetingMarkdown.Escaped("Titel\n==="));
        Assert.Equal("Titel\n\\--", MeetingMarkdown.Escaped("Titel\n--"));
        Assert.Equal("\\* * *", MeetingMarkdown.Escaped("* * *"));
        Assert.Equal("\\~~~", MeetingMarkdown.Escaped("~~~"));
        const string ordinary = "Um 10 Uhr, minus 5 % und 2024 war gut. -5 Grad, *wirklich*?";
        Assert.Equal(ordinary, MeetingMarkdown.Escaped(ordinary));
        Assert.Equal("a \\<b>c\\</b> \\`d\\` e\\\\f", MeetingMarkdown.Escaped("a <b>c</b> `d` e\\f"));
    }

    [Fact]
    public void TitlesAndNamesAreEscaped()
    {
        Assert.Equal("Thema \\#", MeetingMarkdown.EscapedTitle("Thema #"));
        Assert.Equal("Sprint \\##", MeetingMarkdown.EscapedTitle("Sprint ##"));
        Assert.Equal("C# Workshop", MeetingMarkdown.EscapedTitle("C# Workshop"));
        Assert.Equal("Zeile eins Zeile zwei", MeetingMarkdown.EscapedTitle("Zeile eins\n  Zeile zwei "));
        var document = new MeetingMarkdown.Document("M", "o", null, null, [new(5, "Team #", "Ja.")]);
        Assert.Contains("### [0:05] Team \\#\nJa.", document.Markdown);
    }

    [Fact]
    public void FileNameHasNoPathSeparators()
    {
        Assert.Equal("Meeting am 27. Okt. 2026, 14-07.md", MeetingMarkdown.FileName("Meeting am 27. Okt. 2026, 14:07"));
        Assert.Equal("Plan-Budget.md", MeetingMarkdown.FileName("Plan/Budget"));
        Assert.Equal("Meeting.md", MeetingMarkdown.FileName("  "));
        Assert.Equal("hidden.md", MeetingMarkdown.FileName(".hidden"));
        Assert.Equal("ABC.md", MeetingMarkdown.FileName("A\u0007B\nC"));
        var longName = MeetingMarkdown.FileName(new string('ä', 300));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(longName) <= 255);
        Assert.EndsWith(".md", longName);
    }

    [Fact]
    public void RenamedMeetingKeepsItsDateInTheFile()
    {
        var start = new DateTimeOffset(2026, 10, 27, 14, 7, 0, TimeSpan.FromHours(1));
        var record = new MeetingRecord { CreatedAt = start, Title = MeetingRecord.TitleFor(start), Duration = 2520, Status = MeetingStatus.Done };
        Assert.Equal("Meeting am 27. Okt. 2026, 14:07", record.Title);
        Assert.StartsWith("# " + record.Title + "\n\n42 Min.", record.MarkdownDocument.Markdown);
        var renamed = record with { Title = "Kick-off" };
        var overview = renamed.MarkdownDocument.Markdown.Split('\n')[2];
        Assert.StartsWith("27\\. Okt. 2026, 14:07 · 42 Min.", overview);
    }
}

public class MeetingRecordTests : IDisposable
{
    private sealed class PlainProtector : IDataProtector
    {
        public byte[] Protect(byte[] data) => data.Reverse().ToArray();
        public byte[]? Unprotect(byte[] data) => data.Reverse().ToArray();
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "blitztext-meetings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void NamesTranscriptAndReassign()
    {
        var record = new MeetingRecord
        {
            Turns = [MeetingTurn.New(0, 0, "Ich mache das."), MeetingTurn.New(1, 4, "Danke."), MeetingTurn.New(2, 8, "Gut.")],
            SpeakerNames = new() { [2] = "Anna" },
        };
        Assert.Equal("Ich: Ich mache das.\n\nPerson 1: Danke.\n\nAnna: Gut.", record.TranscriptText());
        Assert.Equal("Paul: Ich mache das.\n\nPerson 1: Danke.\n\nAnna: Gut.", record.TranscriptText("Paul"));
        Assert.Equal(3, record.NextSpeaker);
        var moved = record.Reassigning(record.Turns[2].Id, 1)!;
        Assert.Equal([0, 1], moved.Speakers);
        Assert.Empty(moved.SpeakerNames);
        Assert.Null(record.Reassigning(record.Turns[1].Id, 1));
    }

    [Fact]
    public void StoreKeepsMeetingsAndAudio()
    {
        var store = new MeetingStore(_directory, new PlainProtector());
        var record = new MeetingRecord { Title = "Test", Duration = 60, Turns = [MeetingTurn.New(1, 0, "Hallo.")], SpeakerNames = new() { [1] = "Bea" } };
        store.SaveAudio(record.Id, "mic", [0.1f, 0.2f]);
        Assert.True(store.Upsert(record));

        var reopened = new MeetingStore(_directory, new PlainProtector());
        var back = Assert.Single(reopened.Meetings);
        Assert.Equal("Bea", back.NameFor(1));
        Assert.Equal(record.Turns, back.Turns);
        Assert.Equal([0.1f, 0.2f], reopened.LoadAudio(record.Id, "mic")!, (a, b) => Math.Abs(a - b) < 0.0001f);
        Assert.True(reopened.HasAudio(record.Id));

        reopened.Delete(record.Id);
        Assert.Empty(reopened.Meetings);
        Assert.False(reopened.HasAudio(record.Id));
    }

    [Fact]
    public async Task SummarizerSplitsLongMeetingsAndCleansTheAnswer()
    {
        var calls = new List<(string Instruction, string Text)>();
        Task<string> Complete(string instruction, string text, CancellationToken _)
        {
            calls.Add((instruction, text));
            return Task.FromResult(instruction == MeetingSummarizer.FinalInstruction
                ? "Zusammenfassung\nPlan besprochen.\n\nTo-dos\n- Anna: Bericht (bis Montag)\n- Offen\nErfinde nichts dazu."
                : "- Notiz");
        }
        var transcript = string.Join("\n\n", Enumerable.Range(0, 40).Select(i => $"Anna: Wir besprechen den Bericht und den Plan für das Projekt Nummer {i}."));
        var summary = await MeetingSummarizer.SummarizeAsync(transcript, Complete, swissSpelling: false, characterLimit: 1_000);
        Assert.True(calls.Count > 2);
        Assert.Equal(MeetingSummarizer.FinalInstruction, calls[^1].Instruction);
        Assert.Equal("Zusammenfassung\nPlan besprochen.\n\nTo-dos\n- Anna: Bericht", summary);
    }
}
