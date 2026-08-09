using System.Text.Json.Serialization;

namespace VoiceCloneBenchmark.Models;

/// <summary>
/// Resultado de uma única execução de clonagem para um provedor.
/// Contrato central do benchmark — é o que o <c>BenchmarkRunner</c> agrega
/// e o que é serializado no <c>summary_report.json</c>.
/// </summary>
public sealed class VoiceCloneResult
{
    /// <summary>Nome do provedor (chave usada no appsettings.json e no nome do arquivo de saída).</summary>
    public required string ProviderName { get; init; }

    /// <summary>Nome amigável exibido no dashboard do console.</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Self-hosted (Docker) ou Cloud (API paga).</summary>
    public ProviderKind Kind { get; init; }

    /// <summary>Indica se o áudio foi gerado com sucesso.</summary>
    public bool IsSuccess { get; init; }

    /// <summary>Status detalhado (permite distinguir falha de "pulado por falta de API key").</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public VoiceCloneStatus Status { get; init; }

    /// <summary>
    /// Bytes do áudio gerado. Não é serializado no relatório JSON (apenas o caminho do arquivo é).
    /// </summary>
    [JsonIgnore]
    public byte[]? AudioBytes { get; init; }

    /// <summary>Caminho absoluto do arquivo salvo em <c>./output/&lt;timestamp&gt;/</c>.</summary>
    public string? OutputFilePath { get; set; }

    /// <summary>Extensão/formato do áudio retornado (ex.: ".mp3", ".wav").</summary>
    public string AudioFormat { get; init; } = AudioFormats.Wav;

    /// <summary>Latência total ponta a ponta (preparação + síntese + download), em milissegundos.</summary>
    public long ElapsedMilliseconds { get; init; }

    /// <summary>
    /// Tempo gasto na etapa de preparação (upload da referência / criação da voz temporária).
    /// Zero para provedores que aceitam o áudio de referência na mesma requisição da síntese.
    /// </summary>
    public long PreparationMilliseconds { get; init; }

    /// <summary>Tempo gasto exclusivamente na chamada de síntese (TTS), em milissegundos.</summary>
    public long SynthesisMilliseconds { get; init; }

    /// <summary>Mensagem de erro quando <see cref="IsSuccess"/> é <c>false</c>.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Código HTTP da última resposta relevante, quando aplicável.</summary>
    public int? HttpStatusCode { get; init; }

    /// <summary>Número de tentativas executadas (respeita <c>MaxAttempts</c> do provedor).</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Índice da repetição quando <c>RunsPerProvider &gt; 1</c> (1-based).</summary>
    public int RunNumber { get; init; } = 1;

    /// <summary>Tamanho em bytes do áudio gerado.</summary>
    public long AudioSizeBytes { get; init; }

    /// <summary>Duração do áudio gerado em segundos, quando foi possível inferir do cabeçalho.</summary>
    public double? AudioDurationSeconds { get; init; }

    /// <summary>
    /// Real-Time Factor: <c>ElapsedMilliseconds / (AudioDurationSeconds * 1000)</c>.
    /// Valores &lt; 1 significam geração mais rápida que o tempo real.
    /// </summary>
    public double? RealTimeFactor { get; init; }

    /// <summary>Momento (UTC) em que a requisição foi disparada.</summary>
    public DateTimeOffset StartedAtUtc { get; init; }

    /// <summary>Informações extras específicas do provedor (voice_id temporário, model_id, etc.).</summary>
    public Dictionary<string, string> Metadata { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------------
    // Fábricas
    // ---------------------------------------------------------------------

    public static VoiceCloneResult Skipped(string providerName, string displayName, ProviderKind kind, string reason)
        => new()
        {
            ProviderName = providerName,
            DisplayName = displayName,
            Kind = kind,
            IsSuccess = false,
            Status = VoiceCloneStatus.Skipped,
            ErrorMessage = reason,
            ElapsedMilliseconds = 0,
            Attempts = 0,
            StartedAtUtc = DateTimeOffset.UtcNow
        };

    public static VoiceCloneResult Disabled(string providerName, string displayName, ProviderKind kind)
        => new()
        {
            ProviderName = providerName,
            DisplayName = displayName,
            Kind = kind,
            IsSuccess = false,
            Status = VoiceCloneStatus.Disabled,
            ErrorMessage = "Desabilitado em appsettings.json (\"Enabled\": false).",
            ElapsedMilliseconds = 0,
            Attempts = 0,
            StartedAtUtc = DateTimeOffset.UtcNow
        };
}
