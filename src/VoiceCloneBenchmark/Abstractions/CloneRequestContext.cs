using System.Diagnostics;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Abstractions;

/// <summary>
/// Contexto de uma execução, passado da classe base para a implementação concreta.
/// Carrega os bytes da referência já em memória (leitura única compartilhada) e
/// oferece o cronômetro que separa "preparação" de "síntese".
/// </summary>
public sealed class CloneRequestContext
{
    private readonly Stopwatch _stopwatch;
    private long _preparationMark;

    internal CloneRequestContext(
        string text,
        string referenceAudioPath,
        BenchmarkInput input,
        Stopwatch stopwatch)
    {
        Text = text;
        ReferenceAudioPath = referenceAudioPath;
        Input = input;
        _stopwatch = stopwatch;
    }

    /// <summary>Texto a ser sintetizado.</summary>
    public string Text { get; }

    /// <summary>Caminho do arquivo de referência em disco.</summary>
    public string ReferenceAudioPath { get; }

    /// <summary>Nome do arquivo de referência (usado no <c>filename</c> do multipart).</summary>
    public string ReferenceFileName => Input.ReferenceAudioFileName;

    /// <summary><c>Content-Type</c> correto do áudio de referência.</summary>
    public string ReferenceContentType => Input.ReferenceAudioContentType;

    /// <summary>Bytes do áudio de referência, lidos uma única vez para toda a rodada.</summary>
    public ReadOnlyMemory<byte> ReferenceBytes => Input.ReferenceAudioBytes;

    /// <summary>
    /// Transcrição do áudio de referência. Provedores que exigem <c>ref_text</c>
    /// (F5-TTS, CosyVoice2, GPT-SoVITS) usam este valor; string vazia quando ausente
    /// — nesses casos a maioria dos servidores cai para ASR automático (Whisper).
    /// </summary>
    public string ReferenceTranscript => Input.ReferenceTranscript ?? string.Empty;

    /// <summary>Metadados completos da entrada.</summary>
    public BenchmarkInput Input { get; }

    /// <summary>Metadados que a implementação quer expor no relatório (voice_id temporário, model, etc.).</summary>
    public Dictionary<string, string> Metadata { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Milissegundos gastos na etapa de preparação (criação de voz / upload da referência).</summary>
    public long PreparationMilliseconds { get; private set; }

    /// <summary>Código HTTP da última resposta relevante.</summary>
    public int? LastHttpStatusCode { get; internal set; }

    /// <summary>
    /// Marca o fim da etapa de preparação. Tudo o que vier depois é contabilizado como síntese.
    /// Chamar mais de uma vez sobrescreve a marca anterior (a última vence).
    /// </summary>
    public void MarkPreparationComplete()
    {
        _preparationMark = _stopwatch.ElapsedMilliseconds;
        PreparationMilliseconds = _preparationMark;
    }

    /// <summary>Milissegundos decorridos desde o início da execução.</summary>
    public long ElapsedMilliseconds => _stopwatch.ElapsedMilliseconds;

    /// <summary>Registra um metadado (ignora valores nulos/vazios).</summary>
    public void SetMetadata(string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            Metadata[key] = value;
    }
}
