namespace VoiceCloneBenchmark.Configuration;

/// <summary>
/// Configuração comum a todo provedor. Cada provedor concreto herda desta classe
/// e acrescenta apenas o que é específico do seu endpoint.
/// Bind: <c>Providers:{ProviderName}</c>.
/// </summary>
public abstract class ProviderOptions
{
    /// <summary>Liga/desliga o provedor sem removê-lo do appsettings.json.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Nome amigável no dashboard. Quando vazio, cai para o <c>ProviderName</c>.</summary>
    public string? DisplayName { get; set; }

    /// <summary>
    /// Endereço base do serviço. Para containers Docker: <c>http://localhost:PORTA</c>.
    /// Para APIs pagas já vem preenchido com o host oficial.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>
    /// Chave de API. Deixe vazio no appsettings.json versionado e preencha em
    /// <c>appsettings.Local.json</c>, user-secrets ou variável de ambiente
    /// (<c>VCB_Providers__ElevenLabs__ApiKey</c>).
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>Modelo/engine a ser usado (semântica depende do provedor).</summary>
    public string? Model { get; set; }

    /// <summary>
    /// Voz pré-existente. Quando informado, o provedor pula a etapa de clonagem e mede
    /// apenas a latência de síntese — útil para comparar TTS puro entre serviços.
    /// </summary>
    public string? VoiceId { get; set; }

    /// <summary>Idioma específico do provedor. Vazio herda <c>Benchmark:Language</c>.</summary>
    public string? Language { get; set; }

    /// <summary>Formato desejado de saída ("wav", "mp3", …). Nem todo provedor honra todos.</summary>
    public string OutputFormat { get; set; } = "wav";

    /// <summary>Timeout específico. Vazio herda <c>Benchmark:DefaultTimeoutSeconds</c>.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>
    /// Tentativas por execução. Mantenha <c>1</c> para um benchmark honesto —
    /// retentativas inflam a latência medida.
    /// </summary>
    public int MaxAttempts { get; set; } = 1;

    /// <summary>Backoff inicial entre tentativas (dobra a cada retentativa).</summary>
    public int RetryDelayMilliseconds { get; set; } = 750;

    /// <summary>Cabeçalhos HTTP extras aplicados a todas as requisições do provedor.</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Campos livres mesclados ao corpo/formulário da requisição. Escape para ajustar
    /// parâmetros de um fork/versão diferente do container sem recompilar.
    /// </summary>
    public Dictionary<string, string> Extra { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Timeout efetivo considerando o padrão global.</summary>
    public TimeSpan ResolveTimeout(BenchmarkOptions benchmark)
        => TimeSpan.FromSeconds(TimeoutSeconds is > 0 ? TimeoutSeconds.Value : Math.Max(1, benchmark.DefaultTimeoutSeconds));

    /// <summary>Idioma efetivo considerando o padrão global.</summary>
    public string ResolveLanguage(BenchmarkOptions benchmark)
        => string.IsNullOrWhiteSpace(Language) ? benchmark.Language : Language.Trim();

    /// <summary><c>true</c> quando a API key está preenchida com algo diferente de placeholder.</summary>
    public bool HasApiKey => IsMeaningful(ApiKey);

    /// <summary><c>true</c> quando a BaseUrl está preenchida.</summary>
    public bool HasBaseUrl => IsMeaningful(BaseUrl);

    /// <summary>
    /// Considera vazio qualquer valor em branco ou que ainda seja um placeholder do template
    /// (ex.: "COLE_SUA_API_KEY_AQUI", "&lt;your-key&gt;", "changeme").
    /// </summary>
    public static bool IsMeaningful(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var v = value.Trim();

        if (v.StartsWith('<') && v.EndsWith('>'))
            return false;

        return !Placeholders.Any(p => v.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] Placeholders =
    [
        "COLE_SUA", "COLE_SEU", "YOUR_API_KEY", "YOUR-API-KEY", "CHANGEME", "CHANGE_ME",
        "PREENCHA", "INSIRA_SUA", "TODO_SET", "XXXXXXXX"
    ];

    /// <summary>Lê um valor de <see cref="Extra"/> com fallback.</summary>
    public string GetExtra(string key, string fallback = "")
        => Extra.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;
}
