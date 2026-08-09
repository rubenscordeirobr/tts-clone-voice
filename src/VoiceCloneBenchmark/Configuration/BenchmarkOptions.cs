namespace VoiceCloneBenchmark.Configuration;

/// <summary>
/// Configuração global do benchmark — seção <c>"Benchmark"</c> do appsettings.json.
/// </summary>
public sealed class BenchmarkOptions
{
    public const string SectionName = "Benchmark";

    /// <summary>Pasta de entrada. Relativa ao diretório do executável quando não absoluta.</summary>
    public string InputDirectory { get; set; } = "./input";

    /// <summary>Pasta raiz de saída. Cada rodada cria uma subpasta <c>yyyy-MM-dd_HH-mm-ss</c>.</summary>
    public string OutputDirectory { get; set; } = "./output";

    /// <summary>Nome do arquivo de áudio de referência dentro de <see cref="InputDirectory"/>.</summary>
    public string ReferenceAudioFileName { get; set; } = "reference.wav";

    /// <summary>Nome do arquivo com o texto a ser sintetizado.</summary>
    public string PromptTextFileName { get; set; } = "prompt_text.txt";

    /// <summary>
    /// Arquivo opcional com a transcrição literal do áudio de referência.
    /// Necessário para F5-TTS, CosyVoice2 e GPT-SoVITS.
    /// </summary>
    public string ReferenceTranscriptFileName { get; set; } = "reference_text.txt";

    /// <summary>Idioma padrão (ISO 639-1) repassado aos provedores que não definem o seu próprio.</summary>
    public string Language { get; set; } = "pt";

    /// <summary>Timeout padrão por provedor, sobrescrito por <c>Providers:X:TimeoutSeconds</c>.</summary>
    public int DefaultTimeoutSeconds { get; set; } = 180;

    /// <summary>
    /// Teto absoluto da rodada inteira. Ao estourar, todos os provedores pendentes
    /// são cancelados e marcados como <c>Cancelled</c>. Use 0 para desativar.
    /// </summary>
    public int GlobalTimeoutSeconds { get; set; } = 600;

    /// <summary>Quantas vezes cada provedor é executado (sequencialmente dentro do provedor).</summary>
    public int RunsPerProvider { get; set; } = 1;

    /// <summary>Pausa entre repetições do mesmo provedor, para não disparar rate limit.</summary>
    public int DelayBetweenRunsMilliseconds { get; set; } = 0;

    /// <summary>
    /// Limita quantos provedores rodam simultaneamente. <c>0</c> = todos ao mesmo tempo
    /// (comportamento padrão do benchmark: um único <c>Task.WhenAll</c> sem estrangulamento).
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 0;

    /// <summary>
    /// Rodada de aquecimento descartada antes de medir. Elimina o custo de cold start
    /// (JIT, handshake TLS, carga de modelo na GPU) das métricas oficiais.
    /// </summary>
    public bool WarmupEnabled { get; set; } = false;

    /// <summary>Texto curto usado apenas na rodada de aquecimento.</summary>
    public string WarmupText { get; set; } = "Teste de aquecimento.";

    /// <summary>Duração máxima aceita para o áudio de referência (validação de entrada).</summary>
    public int MaxReferenceAudioSeconds { get; set; } = 30;

    /// <summary>Aborta a rodada quando a referência excede <see cref="MaxReferenceAudioSeconds"/>.</summary>
    public bool FailOnReferenceTooLong { get; set; } = false;

    /// <summary>
    /// Salva o corpo da resposta em <c>_errors/{Provider}_error.txt</c> quando a chamada falha.
    /// Indispensável para depurar endpoints locais que retornam HTML/JSON de erro.
    /// </summary>
    public bool SaveErrorResponses { get; set; } = true;

    /// <summary>
    /// Remove vozes temporárias criadas nas APIs pagas (ElevenLabs, Cartesia, PlayHT, Fish Audio).
    /// Mantenha <c>true</c> para não estourar a cota de vozes da conta.
    /// </summary>
    public bool CleanupTemporaryVoices { get; set; } = true;

    /// <summary>Também grava um <c>summary_report.md</c> com a tabela em Markdown.</summary>
    public bool WriteMarkdownReport { get; set; } = true;

    /// <summary>Cria/atualiza um link <c>output/latest</c> apontando para a última rodada.</summary>
    public bool WriteLatestPointer { get; set; } = true;

    /// <summary>Abre a pasta de saída no explorador de arquivos ao final (apenas Windows).</summary>
    public bool OpenOutputFolderWhenDone { get; set; } = false;

    /// <summary>
    /// Filtro opcional: quando preenchido, apenas estes provedores rodam.
    /// Também aceito via CLI: <c>--only ElevenLabs,Cartesia</c>.
    /// </summary>
    public List<string> OnlyProviders { get; set; } = [];

    /// <summary>Filtro opcional de exclusão. Via CLI: <c>--skip XTTS</c>.</summary>
    public List<string> SkipProviders { get; set; } = [];
}
