using System.Globalization;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Utilitários de montagem de corpo de requisição compartilhados por todos os provedores.
/// </summary>
public static class PayloadExtensions
{
    /// <summary>
    /// Mescla o bloco <c>Providers:X:Extra</c> do appsettings dentro do payload JSON.
    ///
    /// É a válvula de escape do projeto: quando um fork do container (ou uma nova versão
    /// da API) adiciona um parâmetro que ainda não está tipado nas Options, basta declará-lo
    /// em <c>Extra</c> — sem recompilar. Valores existentes são sobrescritos.
    ///
    /// A conversão de tipo é inferida do texto: "true"/"false" viram booleano, números
    /// viram número (sempre com <see cref="CultureInfo.InvariantCulture"/>, para que a
    /// cultura pt-BR não transforme 0.5 em "0,5" e quebre o JSON), o resto continua string.
    /// </summary>
    public static Dictionary<string, object?> MergeExtra(
        this Dictionary<string, object?> payload,
        IReadOnlyDictionary<string, string> extra)
    {
        foreach (var (key, value) in extra)
            payload[key] = Coerce(value);

        return payload;
    }

    private static object? Coerce(string value)
    {
        if (bool.TryParse(value, out var flag))
            return flag;

        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            return integer;

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return number;

        return value;
    }
}
