namespace VoiceCloneBenchmark.Models;

/// <summary>
/// Classifica a origem do provedor, usado para agrupar o relatório final
/// e para decidir a regra de "pular quando não configurado".
/// </summary>
public enum ProviderKind
{
    /// <summary>Container Docker / servidor local (não exige API key).</summary>
    SelfHosted = 0,

    /// <summary>API paga em nuvem (exige API key; sem chave o provedor é pulado).</summary>
    Cloud = 1
}
