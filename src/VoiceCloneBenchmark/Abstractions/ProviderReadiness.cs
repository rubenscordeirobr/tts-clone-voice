namespace VoiceCloneBenchmark.Abstractions;

/// <summary>
/// Resultado da validação de configuração de um provedor, avaliada antes de gastar
/// tempo (e crédito) com uma requisição fadada a falhar.
/// </summary>
/// <param name="IsReady">Verdadeiro quando o provedor tem tudo o que precisa para rodar.</param>
/// <param name="Reason">Motivo legível quando não está pronto — vai direto para o relatório.</param>
public readonly record struct ProviderReadiness(bool IsReady, string? Reason)
{
    public static ProviderReadiness Ready { get; } = new(true, null);

    public static ProviderReadiness NotReady(string reason) => new(false, reason);

    /// <summary>Atalho padrão para APIs pagas sem chave configurada.</summary>
    public static ProviderReadiness MissingApiKey(string configPath)
        => NotReady($"API key não configurada (defina \"{configPath}\" no appsettings.Local.json, user-secrets ou variável de ambiente).");

    /// <summary>Atalho padrão para containers locais sem URL configurada.</summary>
    public static ProviderReadiness MissingBaseUrl(string configPath)
        => NotReady($"BaseUrl não configurada (defina \"{configPath}\" no appsettings.json).");
}
