using System.Globalization;

namespace VoiceCloneBenchmark;

/// <summary>
/// Parser de argumentos de linha de comando. Os valores são convertidos em pares
/// de configuração e injetados como uma fonte in-memory de MAIOR precedência,
/// de modo que a CLI sobrescreve o appsettings.json sem código condicional espalhado.
/// </summary>
public sealed class CommandLineOptions
{
    public bool ShowHelp { get; private set; }
    public bool ListProviders { get; private set; }
    public string? Text { get; private set; }
    public string? ReferenceAudioPath { get; private set; }

    /// <summary>Pares chave/valor injetados como fonte de configuração de maior precedência.</summary>
    public Dictionary<string, string?> ConfigurationOverrides { get; } = [];

    public List<string> Errors { get; } = [];

    public static CommandLineOptions Parse(string[] args)
    {
        var options = new CommandLineOptions();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            switch (arg.ToLowerInvariant())
            {
                case "-h" or "--help" or "-?" or "/?":
                    options.ShowHelp = true;
                    break;

                case "-l" or "--list":
                    options.ListProviders = true;
                    break;

                case "-t" or "--text":
                    options.Text = Next(args, ref i, arg, options.Errors);
                    break;

                case "-r" or "--reference":
                    options.ReferenceAudioPath = Next(args, ref i, arg, options.Errors);
                    break;

                case "-n" or "--runs":
                    SetInt(options, "Benchmark:RunsPerProvider", Next(args, ref i, arg, options.Errors), arg);
                    break;

                case "--timeout":
                    SetInt(options, "Benchmark:DefaultTimeoutSeconds", Next(args, ref i, arg, options.Errors), arg);
                    break;

                case "--global-timeout":
                    SetInt(options, "Benchmark:GlobalTimeoutSeconds", Next(args, ref i, arg, options.Errors), arg);
                    break;

                case "--language" or "--lang":
                    options.ConfigurationOverrides["Benchmark:Language"] = Next(args, ref i, arg, options.Errors);
                    break;

                case "--only":
                    SetList(options, "Benchmark:OnlyProviders", Next(args, ref i, arg, options.Errors));
                    break;

                case "--skip":
                    SetList(options, "Benchmark:SkipProviders", Next(args, ref i, arg, options.Errors));
                    break;

                case "--parallelism":
                    SetInt(options, "Benchmark:MaxDegreeOfParallelism", Next(args, ref i, arg, options.Errors), arg);
                    break;

                case "--warmup":
                    options.ConfigurationOverrides["Benchmark:WarmupEnabled"] = "true";
                    break;

                case "--no-cleanup":
                    options.ConfigurationOverrides["Benchmark:CleanupTemporaryVoices"] = "false";
                    break;

                case "--output":
                    options.ConfigurationOverrides["Benchmark:OutputDirectory"] = Next(args, ref i, arg, options.Errors);
                    break;

                case "--input":
                    options.ConfigurationOverrides["Benchmark:InputDirectory"] = Next(args, ref i, arg, options.Errors);
                    break;

                case "--open":
                    options.ConfigurationOverrides["Benchmark:OpenOutputFolderWhenDone"] = "true";
                    break;

                default:
                    // Ignora o formato "chave=valor" nativo de AddCommandLine e sinaliza o resto.
                    if (!arg.Contains('=') && arg.StartsWith('-'))
                        options.Errors.Add($"Argumento desconhecido: '{arg}'.");
                    break;
            }
        }

        return options;
    }

    private static string? Next(string[] args, ref int index, string flag, List<string> errors)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith('-'))
        {
            errors.Add($"A opção '{flag}' exige um valor.");
            return null;
        }

        return args[++index];
    }

    private static void SetInt(CommandLineOptions options, string key, string? value, string flag)
    {
        if (value is null)
            return;

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            options.Errors.Add($"A opção '{flag}' esperava um número inteiro, recebeu '{value}'.");
            return;
        }

        options.ConfigurationOverrides[key] = parsed.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Listas em IConfiguration são indexadas: <c>Chave:0</c>, <c>Chave:1</c>, …</summary>
    private static void SetList(CommandLineOptions options, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var items = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        for (var i = 0; i < items.Length; i++)
            options.ConfigurationOverrides[$"{key}:{i}"] = items[i];
    }

    public static string HelpText => """
        VoiceCloneBenchmark — comparativo de latência de clonagem de voz zero-shot (.NET 10)

        USO
          VoiceCloneBenchmark [opções]

        OPÇÕES
          -t, --text <texto>        Texto a sintetizar (sobrescreve input/prompt_text.txt)
          -r, --reference <arquivo> Áudio de referência (sobrescreve input/reference.wav)
          -n, --runs <n>            Execuções por provedor (padrão: 1)
              --only <a,b,c>        Roda apenas estes provedores
              --skip <a,b,c>        Exclui estes provedores
              --language <iso>      Idioma (pt, en, es…)
              --timeout <seg>       Timeout por provedor
              --global-timeout <s>  Teto da rodada inteira
              --parallelism <n>     Limita provedores simultâneos (0 = todos)
              --warmup              Faz uma rodada de aquecimento descartada
              --no-cleanup          Não remove as vozes temporárias das APIs pagas
              --input <pasta>       Pasta de entrada
              --output <pasta>      Pasta de saída
              --open                Abre a pasta de saída ao terminar
          -l, --list                Lista os provedores e o estado da configuração
          -h, --help                Mostra esta ajuda

        EXEMPLOS
          VoiceCloneBenchmark
          VoiceCloneBenchmark --only ElevenLabs,Cartesia --runs 5
          VoiceCloneBenchmark --skip GptSoVits --text "Olá, isto é um teste." --warmup

        CREDENCIAIS
          Preencha appsettings.Local.json (não versionado), use user-secrets ou variáveis
          de ambiente no formato VCB_Providers__ElevenLabs__ApiKey=...
          APIs pagas sem chave são automaticamente PULADAS, nunca contam como falha.

        CÓDIGOS DE SAÍDA
          0 = todas as execuções bem-sucedidas   1 = houve falhas   2 = erro fatal
        """;
}
