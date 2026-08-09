using System.Net;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Erro previsível de provedor (HTTP 4xx/5xx, payload inesperado, pré-requisito ausente).
/// A classe base converte esta exceção em <c>VoiceCloneResult</c> com mensagem limpa,
/// sem stack trace poluindo o dashboard.
/// </summary>
public sealed class ProviderException : Exception
{
    public ProviderException(string message, HttpStatusCode? statusCode = null, string? responseBody = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    public HttpStatusCode? StatusCode { get; }

    /// <summary>Corpo bruto da resposta (truncado), gravado em <c>_errors/</c> quando habilitado.</summary>
    public string? ResponseBody { get; }
}
