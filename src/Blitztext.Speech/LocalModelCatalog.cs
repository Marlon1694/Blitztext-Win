namespace Blitztext.Speech;

public enum SpeechEngineKind
{
    Parakeet,
    Whisper,
    /// <summary>Models for telling the people of a meeting apart; not a speech model.</summary>
    Speakers,
}

/// <summary>A file the model needs, with its size and SHA-256 when known.</summary>
public sealed record ModelFile(string Name, long Size, string? Sha256 = null);

/// <summary>
/// Relative speed and accuracy (0...1) to compare local models at a glance. Accuracy follows
/// the German FLEURS word error rates the macOS app uses (<c>1 - WER / 25</c>); speed is a
/// rough estimate for a current PC processor, not measured by Blitztext.
/// </summary>
public sealed record LocalModelRating(double Speed, double Accuracy, string SizeLabel, string Languages);

/// <summary>A speech model Blitztext can download and run on this PC.</summary>
public sealed record LocalModelInfo
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required SpeechEngineKind Engine { get; init; }
    public required LocalModelRating Rating { get; init; }
    public required string PageUrl { get; init; }
    /// <summary>Credit as plain text, e.g. the CC BY 4.0 attribution.</summary>
    public required string Attribution { get; init; }
    /// <summary>Where to download: a .tar.bz2 archive or a single file.</summary>
    public required string DownloadUrl { get; init; }
    public required long DownloadSize { get; init; }
    /// <summary>Checksum of the download: "sha256:…" or "sha1:…".</summary>
    public required string DownloadChecksum { get; init; }
    /// <summary>Files on disk after installation; for an archive, the entries to extract.</summary>
    public required IReadOnlyList<ModelFile> Files { get; init; }
    /// <summary>Folder inside the archive that holds <see cref="Files"/>; null for a single file.</summary>
    public string? ArchiveFolder { get; init; }
}

public static class LocalModelCatalog
{
    /// <summary>
    /// NVIDIA Parakeet TDT 0.6B v3 (CC BY 4.0) as int8 ONNX for sherpa-onnx. Same key as the
    /// macOS app, so a settings file moved between them keeps the choice.
    /// </summary>
    public static readonly LocalModelInfo Parakeet = new()
    {
        Id = "parakeet-tdt-0.6b-v3",
        DisplayName = "Parakeet v3",
        Engine = SpeechEngineKind.Parakeet,
        Rating = new LocalModelRating(
            Speed: 0.9,
            Accuracy: 0.77,
            SizeLabel: "~640 MB",
            Languages: "Erkennt die Sprache selbst: Deutsch, Englisch und 23 weitere europäische Sprachen."),
        PageUrl = "https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3",
        Attribution = "Parakeet TDT 0.6B v3 von NVIDIA, CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/), als ONNX-Export von sherpa-onnx.",
        DownloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2",
        DownloadSize = 487_211_443,
        DownloadChecksum = "sha256:1495e91b59d7fc53ddca91f3431758ec99f8fa253fdb0e1e851be0f72b14b0f9",
        ArchiveFolder = "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8",
        Files =
        [
            new ModelFile("encoder.int8.onnx", 652_282_294, "1afbe69c1ffdabee94755f42e4daf1d93549131a3da11356bda84fcef0f2c479"),
            new ModelFile("decoder.int8.onnx", 11_845_274, "0222a86147299d4dee90edf95b6d13827edb42ad8b7c9cf0b2582f030937c0b5"),
            new ModelFile("joiner.int8.onnx", 6_355_277, "cbd02f3696e9944970111fb439d9c3fd365a80374565f13f2b9c7007d253fc98"),
            new ModelFile("tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ],
    };

    /// <summary>
    /// Parakeet Ultra by Moondream (CC BY 4.0), a post-training of Parakeet TDT 0.6B v3 with the
    /// same architecture and tokenizer, as int8 ONNX from the sherpa-onnx releases. German FLEURS
    /// 4.9 % against 5.8 % for v3 (macOS app's run), same speed on the processor.
    /// </summary>
    public static readonly LocalModelInfo ParakeetUltra = new()
    {
        Id = "parakeet-ultra",
        DisplayName = "Parakeet Ultra",
        Engine = SpeechEngineKind.Parakeet,
        Rating = new LocalModelRating(
            Speed: 0.9,
            Accuracy: 0.8,
            SizeLabel: "~640 MB",
            Languages: "Erkennt die Sprache selbst: Deutsch, Englisch und 23 weitere europäische Sprachen."),
        PageUrl = "https://huggingface.co/moondream/parakeet-ultra",
        Attribution = "Parakeet Ultra von Moondream, nachtrainiert aus NVIDIA Parakeet TDT 0.6B v3, CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/), als ONNX-Export von sherpa-onnx.",
        DownloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-ultra-int8.tar.bz2",
        DownloadSize = 487_134_290,
        DownloadChecksum = "sha256:d216b71d7f628b3f2f2a20ee7ead39ff0b075984959eb4bf6ddf8dc8da737c09",
        ArchiveFolder = "sherpa-onnx-nemo-parakeet-tdt-0.6b-ultra-int8",
        Files =
        [
            new ModelFile("encoder.int8.onnx", 652_282_345, "b43072e1b721f18a3df03fcfeb763ff7c4debdf29843598a3aba2f703e2780a3"),
            new ModelFile("decoder.int8.onnx", 11_845_274, "1fab98fe6c12aded87d2da66272cc9e148d0a0044ce3850a12fe56302ec4a922"),
            new ModelFile("joiner.int8.onnx", 6_355_277, "8a71aaccfdba3d451775507a889afd2257d2e754463fd81095a8c8f290f924c2"),
            new ModelFile("tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ],
    };

    /// <summary>OpenAI Whisper small (MIT) in the ggml format of whisper.cpp.</summary>
    public static readonly LocalModelInfo WhisperSmall = new()
    {
        Id = "whisper-small",
        DisplayName = "Whisper Small",
        Engine = SpeechEngineKind.Whisper,
        Rating = new LocalModelRating(0.55, 0.59, "466 MB", "Erkennt die Sprache selbst, rund 100 Sprachen."),
        PageUrl = "https://huggingface.co/ggerganov/whisper.cpp",
        Attribution = "OpenAI Whisper (MIT), im ggml-Format von whisper.cpp.",
        DownloadUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin",
        DownloadSize = 0,
        DownloadChecksum = "sha1:55356645c2b361a969dfd0ef2c5a50d530afd8d5",
        Files = [new ModelFile("ggml-small.bin", 0)],
    };

    /// <summary>OpenAI Whisper large-v3-turbo (MIT), 5-bit quantized for whisper.cpp.</summary>
    public static readonly LocalModelInfo WhisperTurbo = new()
    {
        Id = "whisper-large-v3-turbo",
        DisplayName = "Whisper Large v3 Turbo",
        Engine = SpeechEngineKind.Whisper,
        Rating = new LocalModelRating(0.4, 0.73, "547 MB", "Erkennt die Sprache selbst, rund 100 Sprachen."),
        PageUrl = "https://huggingface.co/ggerganov/whisper.cpp",
        Attribution = "OpenAI Whisper large-v3-turbo (MIT), im ggml-Format von whisper.cpp.",
        DownloadUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin",
        DownloadSize = 0,
        DownloadChecksum = "sha1:e050f7970618a659205450ad97eb95a18d69c9ee",
        Files = [new ModelFile("ggml-large-v3-turbo-q5_0.bin", 0)],
    };

    public static readonly IReadOnlyList<LocalModelInfo> All = [ParakeetUltra, Parakeet, WhisperSmall, WhisperTurbo];

    /// <summary>Both Parakeet builds, best first: meetings take the first one on disk.</summary>
    public static readonly IReadOnlyList<LocalModelInfo> ParakeetModels = [ParakeetUltra, Parakeet];

    /// <summary>pyannote segmentation 3.0 (MIT) as ONNX for sherpa-onnx: where someone speaks.</summary>
    public static readonly LocalModelInfo SpeakerSegmentation = new()
    {
        Id = "speaker-segmentation-pyannote-3.0",
        DisplayName = "Sprecher-Segmentierung (pyannote 3.0)",
        Engine = SpeechEngineKind.Speakers,
        Rating = new LocalModelRating(1, 1, "7 MB", ""),
        PageUrl = "https://huggingface.co/pyannote/segmentation-3.0",
        Attribution = "pyannote segmentation 3.0, Copyright (c) 2022 CNRS, MIT-Lizenz, als ONNX-Export von sherpa-onnx.",
        DownloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-segmentation-models/sherpa-onnx-pyannote-segmentation-3-0.tar.bz2",
        DownloadSize = 6_958_444,
        DownloadChecksum = "sha256:24615ee884c897d9d2ba09bb4d30da6bb1b15e685065962db5b02e76e4996488",
        ArchiveFolder = "sherpa-onnx-pyannote-segmentation-3-0",
        Files =
        [
            new ModelFile("model.onnx", 5_992_913, "220ad67ca923bef2fa91f2390c786097bf305bceb5e261d4af67b38e938e1079"),
            new ModelFile("LICENSE", 1_061, "14d7016ad68e7394d6e6b78d96cc2ae431c905287b89674cfdf021e79e62b8ba"),
        ],
    };

    /// <summary>WeSpeaker ResNet34-LM trained on VoxCeleb (CC BY 4.0): what each voice sounds like.</summary>
    public static readonly LocalModelInfo SpeakerEmbedding = new()
    {
        Id = "speaker-embedding-wespeaker-resnet34",
        DisplayName = "Stimmerkennung (WeSpeaker ResNet34)",
        Engine = SpeechEngineKind.Speakers,
        Rating = new LocalModelRating(1, 1, "27 MB", ""),
        PageUrl = "https://huggingface.co/Wespeaker/wespeaker-voxceleb-resnet34-LM",
        Attribution = "WeSpeaker ResNet34-LM (VoxCeleb), CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/), als ONNX-Export von sherpa-onnx.",
        DownloadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/wespeaker_en_voxceleb_resnet34_LM.onnx",
        DownloadSize = 26_530_589,
        DownloadChecksum = "sha256:ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b",
        Files = [new ModelFile("wespeaker_en_voxceleb_resnet34_LM.onnx", 26_530_589)],
    };

    /// <summary>Both speaker models; meetings download them on first use.</summary>
    public static readonly IReadOnlyList<LocalModelInfo> SpeakerModels = [SpeakerSegmentation, SpeakerEmbedding];

    public static string RecommendedModelId => ParakeetUltra.Id;

    public static LocalModelInfo? Find(string? id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The catalog entry for a stored name; unknown or empty names get the recommended model.</summary>
    public static LocalModelInfo Resolve(string? id) => Find(id) ?? Parakeet;
}
