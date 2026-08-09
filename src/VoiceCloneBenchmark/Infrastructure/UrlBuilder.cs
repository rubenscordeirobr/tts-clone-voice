using System.Text;

namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Montagem de query strings sem depender do pacote ASP.NET Core — o projeto é
/// um console app puro (<c>Microsoft.NET.Sdk</c>).
/// </summary>
public static class UrlBuilder
{
    /// <summary>
    /// Acrescenta os pares à URL, ignorando valores nulos/vazios e aplicando
    /// escape percent-encoding em chaves e valores.
    /// </summary>
    public static string WithQuery(string url, IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        var builder = new StringBuilder(url);
        var hasQuery = url.Contains('?');

        foreach (var (key, value) in parameters)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            builder.Append(hasQuery ? '&' : '?');
            hasQuery = true;

            builder.Append(Uri.EscapeDataString(key));
            builder.Append('=');
            builder.Append(Uri.EscapeDataString(value));
        }

        return builder.ToString();
    }
}
