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
/// OpenVoice v2 (MyShell) + MeloTTS.
///
/// Arquitetura do OpenVoice: o MeloTTS gera a fala com um locutor base e o "tone color
/// converter" transfere o timbre da referência. Por isso muitos wrappers expõem dois
/// endpoints (/base_tts e /change_voice) e outros um só (/synthesize).
///
/// Como subir (wrapper REST comunitário mais comum):
///   docker run -d --gpus all -p 8080:8080 -v ./checkpoints:/app/checkpoints \
///     &lt;imagem-openvoice-api&gt;
///
/// Como os forks divergem bastante nos nomes dos campos, TODOS são configuráveis em
/// appsettings.json (AudioFieldName, TextFieldName, SynthesizePath e o bloco Extra).
/// Se o seu container usa "speaker_wav" em vez de "reference_speaker", basta trocar
/// AudioFieldName — não é preciso recompilar.
///
/// Modo OpenAiCompatible: use quando o container for MeloTTS puro (/v1/audio/speech).
/// Atenção: nesse caso NÃO há clonagem — o áudio sai com a voz base do modelo.
/// O resultado entra no relatório como baseline de latência de TTS local.
/// </summary>
public sealed class OpenVoiceProvider(
    IHttpClientFactory httpClientFactory,
    IOptionsMonitor<OpenVoiceOptions> options,
    IOptions<BenchmarkOptions> benchmarkOptions,
    ILogger<OpenVoiceProvider> logger)
    : VoiceCloneProviderBase<OpenVoiceOptions>(httpClientFactory, options, benchmarkOptions, logger)
{
    public const string Key = "OpenVoice";

    public override string ProviderName => Key;

    public override ProviderKind Kind => ProviderKind.SelfHosted;

    protected override async Task<ProviderAudio> ExecuteAsync(CloneRequestContext context, CancellationToken cancellationToken)
    {
        var opt = Options;
        var client = CreateClient();

        return opt.Mode switch
        {
            LocalApiMode.Multipart => await SynthesizeMultipartAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            LocalApiMode.OpenAiCompatible => await SynthesizeMeloOpenAiAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            LocalApiMode.Gradio => await SynthesizeGradioAsync(client, opt, context, cancellationToken).ConfigureAwait(false),
            _ => throw new ProviderException($"Modo '{opt.Mode}' não é suportado pelo OpenVoice.")
        };
    }

    private async Task<ProviderAudio> SynthesizeMultipartAsync(
        HttpClient client, OpenVoiceOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.AddTextField(opt.TextFieldName, context.Text);
        form.AddReferenceAudio(context, opt.AudioFieldName);
        form.AddTextField("language", Language);
        form.AddTextField("speed", opt.Speed.ToString("0.##", CultureInfo.InvariantCulture));
        form.AddTextField("style", opt.Style);
        form.AddTextField("speaker", opt.BaseSpeaker);
        form.AddTextField("accent", opt.BaseSpeaker);
        form.AddTextField("watermark", "@BenchMark");
        form.AddExtraFields(opt.Extra);

        context.SetMetadata("mode", "multipart");
        context.SetMetadata("baseSpeaker", opt.BaseSpeaker);
        context.SetMetadata("style", opt.Style);

        using var response = await client.PostAsync(BuildUrl(opt.SynthesizePath), form, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese OpenVoice (multipart)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>MeloTTS puro via interface OpenAI — sem transferência de timbre.</summary>
    private async Task<ProviderAudio> SynthesizeMeloOpenAiAsync(
        HttpClient client, OpenVoiceOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(opt.Model) ? "melotts" : opt.Model,
            ["input"] = context.Text,
            ["voice"] = string.IsNullOrWhiteSpace(opt.VoiceId) ? opt.BaseSpeaker : opt.VoiceId,
            ["speed"] = opt.Speed,
            ["response_format"] = AudioFormats.Normalize(opt.OutputFormat).TrimStart('.')
        };

        payload.MergeExtra(opt.Extra);

        context.SetMetadata("mode", "melotts-openai");
        context.SetMetadata("warning", "MeloTTS puro não clona o timbre — resultado é baseline de TTS local.");

        using var body = HttpExtensions.JsonBody(payload);
        using var response = await client.PostAsync(BuildUrl(opt.SpeechPath), body, cancellationToken).ConfigureAwait(false);
        context.LastHttpStatusCode = (int)response.StatusCode;

        return await response
            .ReadAudioAsync(ProviderName, "Síntese MeloTTS (/v1/audio/speech)", DefaultAudioFormat, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ProviderAudio> SynthesizeGradioAsync(
        HttpClient client, OpenVoiceOptions opt, CloneRequestContext context, CancellationToken cancellationToken)
    {
        var gradio = new GradioApiClient(client, opt.GetExtra("gradioPrefix", "/gradio_api"));

        var uploadedPath = await gradio
            .UploadFileAsync(context.ReferenceBytes, context.ReferenceFileName, context.ReferenceContentType, cancellationToken)
            .ConfigureAwait(false);

        context.MarkPreparationComplete();
        context.SetMetadata("mode", "gradio");

        // Assinatura da demo oficial do OpenVoice v2:
        // (text, style, audio_file_pth, agree)  → confirme em http://localhost:7860/?view=api
        var arguments = new JsonArray
        {
            context.Text,
            opt.Style,
            GradioApiClient.FileReference(uploadedPath),
            true
        };

        var result = await gradio.CallAsync(opt.GradioFunction, arguments, cancellationToken).ConfigureAwait(false);
        var bytes = await gradio.DownloadResultFileAsync(result, cancellationToken).ConfigureAwait(false);

        return new ProviderAudio(bytes, AudioInspector.DetectFormat(bytes) ?? AudioFormats.Wav);
    }
}
