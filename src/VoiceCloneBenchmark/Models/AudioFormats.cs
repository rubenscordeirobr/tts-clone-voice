namespace VoiceCloneBenchmark.Models;

/// <summary>
/// Constantes de formato e utilitários de conversão entre extensão e <c>Content-Type</c>.
/// </summary>
public static class AudioFormats
{
    public const string Wav = ".wav";
    public const string Mp3 = ".mp3";
    public const string Ogg = ".ogg";
    public const string Flac = ".flac";
    public const string Opus = ".opus";
    public const string Aac = ".aac";
    public const string Pcm = ".pcm";
    public const string Bin = ".bin";

    /// <summary>Normaliza "mp3", "MP3", ".mp3", "audio/mpeg" → ".mp3".</summary>
    public static string Normalize(string? value, string fallback = Wav)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        var v = value.Trim().ToLowerInvariant();

        if (v.Contains('/'))
            return FromContentType(v, fallback);

        // "mp3_44100_128" (ElevenLabs), "pcm_16000", "wav_22050" …
        var underscore = v.IndexOf('_');
        if (underscore > 0)
            v = v[..underscore];

        if (!v.StartsWith('.'))
            v = "." + v;

        return v switch
        {
            ".mpeg" or ".mpga" => Mp3,
            ".wave" => Wav,
            ".ulaw" or ".mulaw" or ".alaw" or ".raw" => Pcm,
            _ => v
        };
    }

    /// <summary>Mapeia um <c>Content-Type</c> HTTP para a extensão de arquivo correspondente.</summary>
    public static string FromContentType(string? contentType, string fallback = Wav)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return fallback;

        var ct = contentType.Split(';')[0].Trim().ToLowerInvariant();

        return ct switch
        {
            "audio/mpeg" or "audio/mp3" or "audio/mpeg3" or "audio/x-mpeg-3" => Mp3,
            "audio/wav" or "audio/wave" or "audio/x-wav" or "audio/vnd.wave" => Wav,
            "audio/ogg" or "application/ogg" => Ogg,
            "audio/opus" => Opus,
            "audio/flac" or "audio/x-flac" => Flac,
            "audio/aac" or "audio/aacp" => Aac,
            "audio/basic" or "audio/l16" or "audio/pcm" or "audio/x-raw" => Pcm,
            "application/octet-stream" => fallback,
            _ => ct.StartsWith("audio/") ? "." + ct[6..] : fallback
        };
    }

    /// <summary>Mapeia uma extensão de arquivo para o <c>Content-Type</c> a ser enviado no multipart.</summary>
    public static string ToContentType(string extension) => Normalize(extension) switch
    {
        Mp3 => "audio/mpeg",
        Wav => "audio/wav",
        Ogg => "audio/ogg",
        Opus => "audio/opus",
        Flac => "audio/flac",
        Aac => "audio/aac",
        ".m4a" => "audio/mp4",
        ".webm" => "audio/webm",
        _ => "application/octet-stream"
    };
}
