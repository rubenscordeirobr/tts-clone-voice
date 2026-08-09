namespace VoiceCloneBenchmark.Configuration.Providers;

// =====================================================================================
//  Opções dos provedores AUTO-HOSPEDADOS (Docker / servidores locais)
// =====================================================================================

/// <summary>
/// Modo de integração dos servidores locais. Cada projeto open-source expõe uma
/// interface diferente; o modo torna o provedor compatível com múltiplos forks
/// sem precisar de outra classe.
/// </summary>
public enum LocalApiMode
{
    /// <summary>multipart/form-data com o áudio de referência anexado na própria requisição.</summary>
    Multipart = 0,

    /// <summary>JSON compatível com OpenAI em <c>/v1/audio/speech</c> (LocalAI, Chatterbox, MeloTTS).</summary>
    OpenAiCompatible = 1,

    /// <summary>JSON customizado do projeto (o áudio de referência já reside no volume do container).</summary>
    CustomJson = 2,

    /// <summary>API Gradio (<c>/gradio_api/call/&lt;fn&gt;</c>) exposta pelas demos oficiais.</summary>
    Gradio = 3
}

/// <summary>
/// Chatterbox TTS (Resemble AI, open-source) rodando em Docker.
/// Imagens usuais:
///   • travisvn/chatterbox-tts-api  → porta 4123, expõe <c>/v1/audio/speech</c> e <c>/v1/audio/speech/upload</c>
///   • devnen/Chatterbox-TTS-Server → porta 8004, expõe <c>/tts</c> (JSON) e <c>/v1/audio/speech</c>
/// </summary>
public sealed class ChatterboxOptions : ProviderOptions
{
    public LocalApiMode Mode { get; set; } = LocalApiMode.Multipart;

    /// <summary>Endpoint multipart que aceita o WAV de referência no corpo da requisição.</summary>
    public string UploadPath { get; set; } = "/v1/audio/speech/upload";

    /// <summary>Endpoint OpenAI-compatible (usado quando <c>Mode = OpenAiCompatible</c>).</summary>
    public string SpeechPath { get; set; } = "/v1/audio/speech";

    /// <summary>Endpoint JSON nativo do fork devnen (usado quando <c>Mode = CustomJson</c>).</summary>
    public string CustomPath { get; set; } = "/tts";

    /// <summary>Nome do campo do arquivo no multipart (varia entre forks: voice_file / audio_prompt / reference_audio).</summary>
    public string AudioFieldName { get; set; } = "voice_file";

    /// <summary>Nome do campo do texto no multipart.</summary>
    public string TextFieldName { get; set; } = "input";

    /// <summary>
    /// Nome do arquivo de referência já presente na pasta de vozes do container,
    /// usado apenas no modo <c>CustomJson</c>/<c>OpenAiCompatible</c>.
    /// </summary>
    public string ReferenceAudioFilenameOnServer { get; set; } = "reference.wav";

    /// <summary>Intensidade da emoção (0.25–2.0). 0.5 é neutro.</summary>
    public double Exaggeration { get; set; } = 0.5;

    /// <summary>Peso do classifier-free guidance (0.0–1.0). Valores baixos aceleram a fala.</summary>
    public double CfgWeight { get; set; } = 0.5;

    public double Temperature { get; set; } = 0.8;
}

/// <summary>
/// F5-TTS. Três caminhos suportados:
///   • LocalAI com backend f5-tts  → <c>POST /v1/audio/speech</c> (JSON OpenAI)
///   • Wrapper REST da comunidade  → <c>POST /api/v1/tts</c> (multipart com ref_audio + ref_text)
///   • Demo oficial Gradio         → <c>/gradio_api/call/basic_tts</c>
/// </summary>
public sealed class F5TtsOptions : ProviderOptions
{
    public LocalApiMode Mode { get; set; } = LocalApiMode.OpenAiCompatible;

    public string SpeechPath { get; set; } = "/v1/audio/speech";

    public string MultipartPath { get; set; } = "/api/v1/tts";

    /// <summary>Nome da função Gradio a invocar (modo Gradio).</summary>
    public string GradioFunction { get; set; } = "basic_tts";

    public string AudioFieldName { get; set; } = "ref_audio";

    public string TextFieldName { get; set; } = "gen_text";

    public string ReferenceTextFieldName { get; set; } = "ref_text";

    /// <summary>Remove silêncios longos do áudio gerado (parâmetro nativo do F5-TTS).</summary>
    public bool RemoveSilence { get; set; } = true;

    /// <summary>Velocidade da fala (1.0 = original).</summary>
    public double Speed { get; set; } = 1.0;

    public int NfeStep { get; set; } = 32;

    public double CrossFadeDuration { get; set; } = 0.15;
}

/// <summary>
/// XTTS v2 (Coqui). Dois caminhos:
///   • coqui-ai/xtts-streaming-server → <c>POST /clone_speaker</c> + <c>POST /tts</c>
///   • servidor clássico `tts-server` → <c>GET /api/tts?text=…&amp;speaker_wav=…</c>
/// </summary>
public sealed class XttsOptions : ProviderOptions
{
    /// <summary><c>Multipart</c> = fluxo clone_speaker+tts; <c>CustomJson</c> = servidor clássico Coqui.</summary>
    public LocalApiMode Mode { get; set; } = LocalApiMode.Multipart;

    /// <summary>Endpoint que recebe o WAV e devolve os latentes/embedding do falante.</summary>
    public string CloneSpeakerPath { get; set; } = "/clone_speaker";

    /// <summary>Endpoint de síntese que consome os latentes retornados acima.</summary>
    public string TtsPath { get; set; } = "/tts";

    /// <summary>Endpoint do servidor clássico Coqui TTS.</summary>
    public string LegacyTtsPath { get; set; } = "/api/tts";

    /// <summary>Nome do campo do arquivo em <c>/clone_speaker</c>.</summary>
    public string AudioFieldName { get; set; } = "wav_file";

    /// <summary>Caminho do WAV de referência DENTRO do container (modo CustomJson / servidor clássico).</summary>
    public string SpeakerWavServerPath { get; set; } = "/app/reference.wav";
}

/// <summary>
/// OpenVoice v2 / MeloTTS. Os wrappers REST da comunidade variam bastante nos nomes
/// dos campos — por isso todos são configuráveis.
/// </summary>
public sealed class OpenVoiceOptions : ProviderOptions
{
    public LocalApiMode Mode { get; set; } = LocalApiMode.Multipart;

    public string SynthesizePath { get; set; } = "/synthesize";

    /// <summary>Endpoint OpenAI-compatible quando o container é o MeloTTS puro (sem clonagem).</summary>
    public string SpeechPath { get; set; } = "/v1/audio/speech";

    public string GradioFunction { get; set; } = "predict";

    public string AudioFieldName { get; set; } = "reference_speaker";

    public string TextFieldName { get; set; } = "text";

    /// <summary>Estilo emocional do MeloTTS: default, friendly, cheerful, excited, sad, angry, terrified, shouting, whispering.</summary>
    public string Style { get; set; } = "default";

    public double Speed { get; set; } = 1.0;

    /// <summary>Locutor base do MeloTTS antes da conversão de timbre (EN-Default, ES, FR, ZH, JP, KR).</summary>
    public string BaseSpeaker { get; set; } = "EN-Default";
}

/// <summary>
/// CosyVoice 2 (FunAudioLLM/Alibaba) — <c>runtime/python/fastapi/server.py</c>.
/// <c>POST /inference_zero_shot</c> devolve PCM 16-bit mono cru, que o provedor
/// encapsula em WAV usando <see cref="OutputSampleRate"/>.
/// </summary>
public sealed class CosyVoiceOptions : ProviderOptions
{
    public string ZeroShotPath { get; set; } = "/inference_zero_shot";

    public string TextFieldName { get; set; } = "tts_text";

    public string PromptTextFieldName { get; set; } = "prompt_text";

    public string AudioFieldName { get; set; } = "prompt_wav";

    /// <summary>CosyVoice2 = 24000 Hz; CosyVoice 1.x = 22050 Hz.</summary>
    public int OutputSampleRate { get; set; } = 24000;

    public int OutputChannels { get; set; } = 1;

    public int OutputBitsPerSample { get; set; } = 16;
}

/// <summary>
/// GPT-SoVITS — <c>api_v2.py</c>. Diferente dos demais, o servidor exige que o áudio
/// de referência esteja no SISTEMA DE ARQUIVOS DO CONTAINER: monte a pasta
/// <c>./input</c> como volume e aponte <see cref="ReferenceAudioServerPath"/> para lá.
/// </summary>
public sealed class GptSoVitsOptions : ProviderOptions
{
    public string TtsPath { get; set; } = "/tts";

    /// <summary>Caminho do WAV de referência visto de dentro do container.</summary>
    public string ReferenceAudioServerPath { get; set; } = "/workspace/input/reference.wav";

    /// <summary>Idioma do texto a gerar: zh, en, ja, ko, yue, auto.</summary>
    public string TextLanguage { get; set; } = "auto";

    /// <summary>Idioma da referência.</summary>
    public string PromptLanguage { get; set; } = "auto";

    public int TopK { get; set; } = 5;

    public double TopP { get; set; } = 1.0;

    public double Temperature { get; set; } = 1.0;

    public double SpeedFactor { get; set; } = 1.0;
}
