using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.SelfHosted;

/// <summary>
/// CosyVoice 2 (FunAudioLLM / Alibaba) — sugestão extra de container.
/// Referência de ~3 a 10 segundos já produz clonagem de altíssima qualidade e
/// é um dos modelos abertos mais rápidos hoje (latência de primeiro pacote na casa dos 150 ms).
///
/// Como subir:
///   git clone --recursive https://github.com/FunAudioLLM/CosyVoice
///   docker build -t cosyvoice:2 .
///   docker run -d --gpus all -p 50000:50000 cosyvoice:2 \
///     python3 runtime/python/fastapi/server.py --port 50000 \
///       --model_dir pretrained_models/CosyVoice2-0.5B
///
/// Endpoint: POST /inference_zero_shot  (multipart)
///   tts_text     → texto a sintetizar
///   prompt_text  → TRANSCRIÇÃO do áudio de referência (obrigatória neste modelo)
///   prompt_wav   → o arquivo de referência
///
/// A resposta é PCM 16-bit mono CRU (sem cabeçalho). O provedor encapsula em WAV
/// usando OutputSampleRate (24000 no CosyVoice2, 22050 no CosyVoice 1.x).
/// </summary>
public sealed class CosyVoiceProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<CosyVoiceOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<CosyVoiceProvider> logger)
    : VoiceCloneProviderBase<CosyVoiceOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "CosyVoice2";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override string DefaultAudioFormat => AudioFormats.Wav;

    protected override ProviderReadiness ValidateSpecificConfiguration()
    {
        // Sem prompt_text o CosyVoice degrada muito; avisamos mas não bloqueamos,
        // pois algumas builds fazem ASR automático da referência.
        // Só avisa quando a entrada já foi carregada — em `--list` ela ainda não existe.
        if (Input is not null && string.IsNullOrWhiteSpace(Input.ReferenceTranscript))
            Logger.LogWarning(
                "{Provider}: 'reference_text.txt' ausente — o CosyVoice2 exige prompt_text para bons resultados.",
                ProviderName);

        return ProviderReadiness.Ready;
    }

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        using var form = new MultipartFormDataContent();
        form.AddTextField(opt.TextFieldName, context.Text);
        form.AddTextField(opt.PromptTextFieldName, context.ReferenceTranscript);
        form.AddReferenceAudio(context, opt.AudioFieldName);
        form.AddExtraFields(opt.Extra);

        context.SetMetadata("mode", "zero-shot");
        context.SetMetadata("sampleRate", opt.OutputSampleRate.ToString());
        context.SetMetadata("promptTextProvided", string.IsNullOrWhiteSpace(context.ReferenceTranscript) ? "false" : "true");

        using var response = await client
            .PostAsync(BuildUrl(opt.ZeroShotPath), form, cancellationToken)
            .ConfigureAwait(false);

        context.LastHttpStatusCode = (int)response.StatusCode;

        await response
            .EnsureSuccessAsync(ProviderName, "Síntese CosyVoice2 (/inference_zero_shot)", cancellationToken)
            .ConfigureAwait(false);

        var raw = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        if (raw.Length == 0)
            throw new ProviderException("/inference_zero_shot retornou corpo vazio.");

        // EnsureWav é idempotente: devolve o buffer intacto se a build já enviar WAV.
        var wav = WavWriter.EnsureWav(raw, opt.OutputSampleRate, opt.OutputChannels, opt.OutputBitsPerSample);

        return ProviderAudio.Wav(wav);
    }
}
