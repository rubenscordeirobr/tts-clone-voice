using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Configuration.Providers;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Providers.SelfHosted;

/// <summary>
/// F5-TTS — modelo de flow matching com clonagem zero-shot muito rápida.
///
/// A. Via LocalAI (modo padrão OpenAiCompatible):
///      docker run -p 8080:8080 --gpus all localai/localai:latest-gpu-nvidia-cuda-12
///      localai run f5-tts
///    A referência precisa estar registrada como "voz" no LocalAI: copie o WAV para
///    `models/` e informe o nome em Providers:F5TTS:VoiceId (ex.: "reference.wav").
///    Chamada: POST /v1/audio/speech  { "model": "f5-tts", "input": "...", "voice": "reference.wav" }
///
/// B. Via wrapper REST (modo Multipart):
///    Diversos forks expõem POST /api/v1/tts aceitando ref_audio + ref_text + gen_text
///    em multipart — este é o modo verdadeiramente zero-shot, sem pré-cadastro.
///
/// C. Via demo oficial Gradio (modo Gradio):
///      docker run -p 7860:7860 --gpus all ghcr.io/swivid/f5-tts:main \
///        f5-tts_infer-gradio --host 0.0.0.0
///    A assinatura de `basic_tts` é: (ref_audio, ref_text, gen_text, remove_silence,
///    cross_fade_duration, nfe_step, speed). Confirme em http://localhost:7860/?view=api.
///
/// IMPORTANTE: F5-TTS produz resultados muito melhores quando `ref_text` (a transcrição
/// literal do áudio de referência) é fornecido. Coloque-a em ./input/reference_text.txt.
/// </summary>
public sealed class F5TtsProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<F5TtsOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<F5TtsProvider> logger)
    : VoiceCloneProviderBase<F5TtsOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "F5TTS";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        return opt.Mode switch
        {
            LocalApiMode.Multipart => await SynthesizeMultipartAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            LocalApiMode.OpenAiCompatible => await SynthesizeOpenAiAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            LocalApiMode.Gradio => await SynthesizeGradioAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            _ => throw new ProviderException($"Modo '{opt.Mode}' não é suportado pelo F5-TTS.")
        };
    }

    private async Task<ProviderAudio> SynthesizeMultipartAsync(
        HttpClient client, F5TtsOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField(opt.TextFieldName, context.Text);
        form.AddReferenceAudio(context, opt.AudioFieldName);
        form.AddTextField(opt.ReferenceTextFieldName, context.ReferenceTranscript);
        form.AddTextField("remove_silence", opt.RemoveSilence ? "true" : "false");
        form.AddTextField("speed", opt.Speed.ToString("0.##", CultureInfo.InvariantCulture));
        form.AddTextField("nfe_step", opt.NfeStep.ToString(CultureInfo.InvariantCulture));
        form.AddTextField("cross_fade_duration", opt.CrossFadeDuration.ToString("0.###", CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(opt.Model))
            form.AddTextField("model", opt.Model!);

        form.AddExtraFields(opt.Extra);

        context.SetMetadata("mode", "multipart");
        context.SetMetadata("refTextProvided", string.IsNullOrWhiteSpace(context.ReferenceTranscript) ? "false" : "true");

        using var response = await client.PostAsync(BuildUrl(opt.MultipartPath), form, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese F5-TTS (multipart)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ProviderAudio> SynthesizeOpenAiAsync(
        HttpClient client, F5TtsOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        // No LocalAI, "voice" é o nome do arquivo de referência disponível no diretório de modelos.
        var voice = !string.IsNullOrWhiteSpace(opt.VoiceId) ? opt.VoiceId! : context.ReferenceFileName;

        var payload = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(opt.Model) ? "f5-tts" : opt.Model,
            ["input"] = context.Text,
            ["voice"] = voice,
            ["response_format"] = AudioFormats.Normalize(opt.OutputFormat).TrimStart('.')
        };

        payload.MergeExtra(opt.Extra);

        context.SetMetadata("mode", "openai-compatible");
        context.SetMetadata("voice", voice);

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.SpeechPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese F5-TTS (/v1/audio/speech)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ProviderAudio> SynthesizeGradioAsync(
        HttpClient client, F5TtsOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        var gradio = new GradioApiClient(client, opt.GetExtra("gradioPrefix", "/gradio_api"));

        // 1) Upload da referência — conta como preparação.
        var uploadedPath = await gradio
            .UploadFileAsync(context.ReferenceBytes, context.ReferenceFileName, context.ReferenceContentType, cancellationToken)
            .ConfigureAwait(false);

        context.MarkPreparationComplete();
        context.SetMetadata("mode", "gradio");
        context.SetMetadata("gradioUploadPath", uploadedPath);

        // 2) Ordem dos argumentos de `basic_tts` na demo oficial do F5-TTS.
        var arguments = new JsonArray
        {
            GradioApiClient.FileReference(uploadedPath), // ref_audio_input
            context.ReferenceTranscript,                 // ref_text_input
            context.Text,                                // gen_text_input
            opt.RemoveSilence,                           // remove_silence
            opt.CrossFadeDuration,                       // cross_fade_duration_slider
            opt.NfeStep,                                 // nfe_slider
            opt.Speed                                    // speed_slider
        };

        var result = await gradio.CallAsync(opt.GradioFunction, arguments, cancellationToken).ConfigureAwait(false);
        var bytes = await gradio.DownloadResultFileAsync(result, cancellationToken).ConfigureAwait(false);

        return new ProviderAudio(bytes, AudioInspector.DetectFormat(bytes) ?? AudioFormats.Wav);
    }
}
