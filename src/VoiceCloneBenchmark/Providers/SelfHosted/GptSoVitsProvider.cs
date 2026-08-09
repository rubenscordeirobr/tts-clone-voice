using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.SelfHosted;

/// <summary>
/// GPT-SoVITS (RVC-Boss) — sugestão extra. É a referência de qualidade em clonagem
/// com poucos segundos de amostra, especialmente para PT-BR e línguas asiáticas.
///
/// Como subir:
///   docker run -d --gpus all -p 9880:9880 \
///     -v "%cd%/input:/workspace/input" \
///     xxxxx/gpt-sovits:latest python api_v2.py -a 0.0.0.0 -p 9880
///
/// ATENÇÃO — diferença importante em relação aos demais provedores:
/// o api_v2 NÃO aceita upload do áudio de referência. Ele espera um CAMINHO DE ARQUIVO
/// visível de dentro do container. Por isso:
///   1. monte a pasta ./input como volume (exemplo acima);
///   2. aponte Providers:GptSoVits:ReferenceAudioServerPath para o caminho interno
///      (ex.: "/workspace/input/reference.wav").
///
/// Como a referência já está "quente" no servidor, a latência medida aqui representa
/// o cenário "voz pré-carregada" — compare com o PreparationMs do XTTS para entender
/// quanto custa a etapa de clonagem nos demais.
/// </summary>
public sealed class GptSoVitsProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<GptSoVitsOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<GptSoVitsProvider> logger)
    : VoiceCloneProviderBase<GptSoVitsOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "GptSoVits";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override string DefaultAudioFormat => AudioFormats.Wav;

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        if (string.IsNullOrWhiteSpace(Options.ReferenceAudioServerPath))
            return ProviderReadiness.NotReady(
                "Defina Providers:GptSoVits:ReferenceAudioServerPath com o caminho do WAV DENTRO do container " +
                "(o api_v2 do GPT-SoVITS não aceita upload).");

        return ProviderReadiness.Ready;
    }

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        var payload = new Dictionary<string, object?>
        {
            ["text"] = context.Text,
            ["text_lang"] = ResolveLanguageCode(opt.TextLanguage),
            ["ref_audio_path"] = opt.ReferenceAudioServerPath,
            ["prompt_text"] = context.ReferenceTranscript,
            ["prompt_lang"] = ResolveLanguageCode(opt.PromptLanguage),
            ["top_k"] = opt.TopK,
            ["top_p"] = opt.TopP,
            ["temperature"] = opt.Temperature,
            ["speed_factor"] = opt.SpeedFactor,
            ["text_split_method"] = "cut5",
            ["batch_size"] = 1,
            ["media_type"] = AudioFormats.Normalize(opt.OutputFormat).TrimStart('.'),
            ["streaming_mode"] = false,
            ["parallel_infer"] = true
        };

        payload.MergeExtra(opt.Extra);

        context.SetMetadata("refAudioServerPath", opt.ReferenceAudioServerPath);
        context.SetMetadata("textLang", ResolveLanguageCode(opt.TextLanguage));

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.TtsPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese GPT-SoVITS (/tts)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// O GPT-SoVITS usa códigos próprios (zh, en, ja, ko, yue, auto).
    /// Idiomas não suportados nativamente caem em "auto", que ativa a detecção interna.
    /// </summary>
    private string ResolveLanguageCode(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && !configured.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return configured;

        return Language.ToLowerInvariant() switch
        {
            "en" or "en-us" or "en-gb" => "en",
            "zh" or "zh-cn" or "cmn" => "zh",
            "ja" or "jp" => "ja",
            "ko" or "kr" => "ko",
            "yue" => "yue",
            _ => "auto"
        };
    }
}
