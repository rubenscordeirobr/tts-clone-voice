namespace VoiceCloneBenchmark.Models;

/// <summary>
/// Status detalhado de uma execução. <see cref="VoiceCloneResult.IsSuccess"/> continua
/// existindo (contrato pedido), mas o status permite diferenciar falha real de "pulado".
/// </summary>
public enum VoiceCloneStatus
{
    /// <summary>Áudio gerado e persistido com sucesso.</summary>
    Success = 0,

    /// <summary>O provedor respondeu com erro, ou a resposta não continha áudio válido.</summary>
    Failed = 1,

    /// <summary>Provedor desabilitado no appsettings.json (<c>"Enabled": false</c>).</summary>
    Disabled = 2,

    /// <summary>Provedor habilitado porém sem credencial / BaseUrl configurada — foi pulado.</summary>
    Skipped = 3,

    /// <summary>Estourou o timeout configurado para o provedor.</summary>
    Timeout = 4,

    /// <summary>Cancelado pelo usuário (Ctrl+C) ou pelo timeout global do benchmark.</summary>
    Cancelled = 5
}
