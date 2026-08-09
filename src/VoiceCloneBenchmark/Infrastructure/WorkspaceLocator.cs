namespace VoiceCloneBenchmark.Infrastructure;

/// <summary>
/// Descobre a raiz do "workspace" do benchmark.
///
/// O problema: <c>dotnet run</c> executa com o diretório atual no projeto, enquanto o
/// executável publicado roda a partir de <c>bin/…/net10.0</c>. Um caminho relativo como
/// <c>./input</c> apontaria para lugares diferentes nos dois casos.
///
/// A solução: procurar a pasta <c>input</c> em uma lista de candidatos — diretório atual,
/// diretório do executável e seus ancestrais — e fixar a raiz encontrada para toda a sessão.
/// </summary>
public static class WorkspaceLocator
{
    private const int MaxParentLevels = 6;

    private static readonly Lazy<string> LazyRoot = new(DetermineRoot);

    /// <summary>Raiz resolvida do workspace (contém, ou conterá, <c>input/</c> e <c>output/</c>).</summary>
    public static string Root => LazyRoot.Value;

    /// <summary>Nome da pasta usada como âncora na busca.</summary>
    public static string AnchorFolderName { get; set; } = "input";

    /// <summary>Resolve um caminho configurado: absolutos passam direto, relativos ancoram em <see cref="Root"/>.</summary>
    public static string Resolve(string path)
        => Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(Root, path));

    private static string DetermineRoot()
    {
        foreach (var candidate in EnumerateCandidates())
        {
            if (Directory.Exists(Path.Combine(candidate, AnchorFolderName)))
                return candidate;
        }

        // Nenhuma âncora encontrada: usa o diretório atual e deixa o loader reportar o erro
        // com o caminho exato onde o arquivo era esperado.
        return Directory.GetCurrentDirectory();
    }

    private static IEnumerable<string> EnumerateCandidates()
    {
        yield return Directory.GetCurrentDirectory();

        var baseDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        yield return baseDirectory;

        // Sobe a árvore para cobrir bin/Debug/net10.0 → raiz do projeto.
        var current = Directory.GetParent(baseDirectory);
        for (var level = 0; level < MaxParentLevels && current is not null; level++)
        {
            yield return current.FullName;
            current = current.Parent;
        }
    }
}
