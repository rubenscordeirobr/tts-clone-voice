using System.Text.Json.Serialization;

namespace VoiceCloneBenchmark.Models;

/// <summary>
/// Entrada carregada de <c>./input/</c>: áudio de referência + texto a ser sintetizado.
/// Os bytes da referência são lidos uma única vez e compartilhados por todos os provedores
/// (evita 12 leituras concorrentes do mesmo arquivo em disco).
/// </summary>
public sealed class BenchmarkInput
{
    public required string ReferenceAudioPath { get; init; }

    public required string ReferenceAudioFileName { get; init; }

    /// <summary>Extensão normalizada do áudio de referência (".wav" / ".mp3").</summary>
    public required string ReferenceAudioFormat { get; init; }

    /// <summary><c>Content-Type</c> a ser usado ao anexar a referência em multipart/form-data.</summary>
    public required string ReferenceAudioContentType { get; init; }

    [JsonIgnore]
    public required ReadOnlyMemory<byte> ReferenceAudioBytes { get; init; }

    public long ReferenceAudioSizeBytes => ReferenceAudioBytes.Length;

    /// <summary>Duração do áudio de referência quando foi possível inferir do cabeçalho.</summary>
    public double? ReferenceDurationSeconds { get; init; }

    /// <summary>
    /// Transcrição do áudio de referência (opcional).
    /// Obrigatória para F5-TTS, CosyVoice2 e GPT-SoVITS, que exigem <c>ref_text</c>/<c>prompt_text</c>.
    /// Lida de <c>./input/reference_text.txt</c> quando presente.
    /// </summary>
    public string? ReferenceTranscript { get; init; }

    /// <summary>Texto a ser sintetizado por todos os provedores.</summary>
    public required string Text { get; init; }

    public required string PromptTextPath { get; init; }

    public int TextCharacterCount => Text.Length;

    public int TextWordCount =>
        Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

    /// <summary>Cria um <see cref="MemoryStream"/> independente sobre os bytes da referência (thread-safe).</summary>
    public MemoryStream OpenReferenceStream()
    {
        // MemoryStream sobre um array compartilhado em modo somente-leitura:
        // cada provedor recebe sua própria posição de leitura.
        var segment = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(ReferenceAudioBytes, out var arr)
            ? arr
            : new ArraySegment<byte>(ReferenceAudioBytes.ToArray());

        return new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false, publiclyVisible: true);
    }
}
