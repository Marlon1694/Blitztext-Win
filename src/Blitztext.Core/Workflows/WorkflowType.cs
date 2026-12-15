using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blitztext.Core.Workflows;

/// <summary>The four built-in modes and own modes.</summary>
public enum WorkflowKind
{
    TapTalk,
    TextImprover,
    DampfAblassen,
    EmojiText,
    Custom,
}

/// <summary>
/// A mode: one of the four built-in ones or an own mode (<see cref="CustomMode"/>), named by its
/// key. JSON holds the key, the same as the macOS app's settings ("tapTalk", "custom-…"), so
/// settings written before own modes existed read unchanged.
/// </summary>
[JsonConverter(typeof(WorkflowTypeJsonConverter))]
public readonly record struct WorkflowType
{
    private readonly string? _key;

    private WorkflowType(string key) => _key = key;

    public static readonly WorkflowType TapTalk = new("tapTalk");
    public static readonly WorkflowType TextImprover = new("textImprover");
    public static readonly WorkflowType DampfAblassen = new("dampfAblassen");
    public static readonly WorkflowType EmojiText = new("emojiText");

    public const string CustomPrefix = "custom-";

    /// <summary>The own mode with this id ("custom-…").</summary>
    public static WorkflowType Custom(string id) => new(id);

    /// <summary>The key as stored; the default value is plain dictation.</summary>
    public string Key => _key ?? "tapTalk";

    public WorkflowKind Kind => Key switch
    {
        "tapTalk" => WorkflowKind.TapTalk,
        "textImprover" => WorkflowKind.TextImprover,
        "dampfAblassen" => WorkflowKind.DampfAblassen,
        "emojiText" => WorkflowKind.EmojiText,
        _ => WorkflowKind.Custom,
    };

    public bool IsCustom => Kind == WorkflowKind.Custom;

    /// <summary>The own mode's id, null for a built-in mode.</summary>
    public string? CustomId => IsCustom ? Key : null;

    public bool Equals(WorkflowType other) => Key == other.Key;

    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => Key;
}

public sealed class WorkflowTypeJsonConverter : JsonConverter<WorkflowType>
{
    public override WorkflowType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && WorkflowTypes.FromKey(reader.GetString() ?? "") is { } type)
        {
            return type;
        }
        // Older builds wrote the enum as a number.
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) && number >= 0 && number < WorkflowTypes.All.Length)
        {
            return WorkflowTypes.All[number];
        }
        reader.Skip();
        return WorkflowType.TapTalk;
    }

    public override void Write(Utf8JsonWriter writer, WorkflowType value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Key);

    public override WorkflowType ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        WorkflowTypes.FromKey(reader.GetString() ?? "") ?? WorkflowType.TapTalk;

    public override void WriteAsPropertyName(Utf8JsonWriter writer, WorkflowType value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.Key);
}

public static class WorkflowTypes
{
    /// <summary>The built-in modes; own modes come from the settings.</summary>
    public static readonly WorkflowType[] All =
        [WorkflowType.TapTalk, WorkflowType.TextImprover, WorkflowType.DampfAblassen, WorkflowType.EmojiText];

    public static readonly WorkflowType[] AiModes =
        [WorkflowType.TextImprover, WorkflowType.DampfAblassen, WorkflowType.EmojiText];

    public static string Key(this WorkflowType type) => type.Key;

    /// <summary>A built-in key, or an own mode's id; null for anything else.</summary>
    public static WorkflowType? FromKey(string key)
    {
        foreach (var type in All)
        {
            if (string.Equals(type.Key, key, StringComparison.OrdinalIgnoreCase)) return type;
        }
        return key.StartsWith(WorkflowType.CustomPrefix, StringComparison.Ordinal) ? WorkflowType.Custom(key) : null;
    }

    /// <summary>Name of a built-in mode; own modes are named by <see cref="CustomMode.Name"/>.</summary>
    public static string DisplayName(this WorkflowType type) => type.Kind switch
    {
        WorkflowKind.TapTalk => "Blitztext",
        WorkflowKind.TextImprover => "Blitztext+",
        WorkflowKind.DampfAblassen => "Blitztext $%&!",
        WorkflowKind.EmojiText => "Blitztext :)",
        _ => "Eigener Modus",
    };

    public static string Subtitle(this WorkflowType type) => type.Kind switch
    {
        WorkflowKind.TapTalk => "Sprache rein. Text raus.",
        WorkflowKind.TextImprover => "Gesprochen rein. Geschrieben raus.",
        WorkflowKind.DampfAblassen => "Frust rein. Entspannt raus.",
        WorkflowKind.EmojiText => "Text rein. Emojis dazu.",
        _ => "Eigene Anweisung.",
    };

    /// <summary>
    /// True when the mode runs through a language model. An own mode without instruction keeps
    /// the text word for word; callers that know the mode ask <see cref="CustomMode.HasInstruction"/>.
    /// </summary>
    public static bool IsAiMode(this WorkflowType type) => type.Kind != WorkflowKind.TapTalk;

    /// <summary>The built-in modes edit what was said; own modes may write new text from it.</summary>
    public static bool EditsTranscript(this WorkflowType type) =>
        type.Kind is WorkflowKind.TextImprover or WorkflowKind.DampfAblassen or WorkflowKind.EmojiText;

    /// <summary>Segoe Fluent Icons / Segoe MDL2 Assets glyph of a built-in mode.</summary>
    public static string Glyph(this WorkflowType type) => type.Kind switch
    {
        WorkflowKind.TapTalk => "",       // Microphone
        WorkflowKind.TextImprover => "",  // Edit
        WorkflowKind.DampfAblassen => "", // LightningBolt
        WorkflowKind.EmojiText => "",     // Emoji2
        _ => CustomModeSymbols.DefaultGlyph,
    };

    /// <summary>Accent of a built-in mode as RGB, the same in light and dark.</summary>
    public static uint AccentColor(this WorkflowType type) => type.Kind switch
    {
        WorkflowKind.TapTalk => 0x3E41F4,
        WorkflowKind.TextImprover => 0x7C4DDB,
        WorkflowKind.DampfAblassen => 0xE0662B,
        WorkflowKind.EmojiText => 0x0E9BB5,
        _ => CustomModeColors.Default.Rgb,
    };
}

/// <summary>Where a workflow is in its life: recording or processing, finished or failed.</summary>
public abstract record WorkflowPhase
{
    public sealed record Idle : WorkflowPhase;
    public sealed record Running(string Message) : WorkflowPhase;
    public sealed record Done(string Text) : WorkflowPhase;
    public sealed record Error(string Message) : WorkflowPhase;

    public static readonly WorkflowPhase IdlePhase = new Idle();

    public bool IsActive => this is not Idle;
}

public enum WorkflowLaunchSource
{
    Manual,
    HotkeyBackground,
}
