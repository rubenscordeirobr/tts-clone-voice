using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

namespace VoiceCloneBenchmark.Benchmarking;

/// <summary>
/// Carrega e valida o conteúdo de <c>./input/</c>.
/// O áudio é lido UMA vez e compartilhado por todos os provedores — com 12 provedores
/// em paralelo, reabrir o arquivo em cada um seria I/O desnecessário e uma fonte de
/// contenção que contaminaria a medição de latência.
/// </summary>
public sealed class BenchmarkInputLoader(IOptions<BenchmarkOptions> options, ILogger<BenchmarkInputLoader> logger)
{
    private readonly BenchmarkOptions _options = options.Value;

    public async Task<BenchmarkInput> LoadAsync(
        string? referenceOverride,
        string? textOverride,
        CancellationToken cancellationToken)
    {
        var inputDirectory = ResolvePath(_options.InputDirectory);

        // ---------- Áudio de referência ----------
        var referencePath = !string.IsNullOrWhiteSpace(referenceOverride)
            ? ResolvePath(referenceOverride)
            : Path.Combine(inputDirectory, _options.ReferenceAudioFileName);

        if (!File.Exists(referencePath))
        {
            // Conveniência: aceita qualquer .wav/.mp3 na pasta quando o nome padrão não existe.
            var fallback = FindFirstAudioFile(inputDirectory);

            if (fallback is null)
            {
                throw new FileNotFoundException(
                    $"Áudio de referência não encontrado.{Environment.NewLine}" +
                    $"Esperado em: {referencePath}{Environment.NewLine}" +
                    $"Coloque um arquivo .wav ou .mp3 de até {_options.MaxReferenceAudioSeconds}s em '{inputDirectory}'.",
                    referencePath);
            }

            logger.LogWarning(
                "'{Expected}' não existe; usando '{Fallback}' como referência.",
                Path.GetFileName(referencePath), Path.GetFileName(fallback));

            referencePath = fallback;
        }

        var audioBytes = await File.ReadAllBytesAsync(referencePath, cancellationToken).ConfigureAwait(false);

        if (audioBytes.Length == 0)
            throw new InvalidDataException($"O arquivo de referência '{referencePath}' está vazio.");

        var detectedFormat = AudioInspector.DetectFormat(audioBytes);
        var extension = detectedFormat ?? AudioFormats.Normalize(Path.GetExtension(referencePath));
        var duration = AudioInspector.TryGetDurationSeconds(audioBytes);

        ValidateDuration(duration, referencePath);

        // ---------- Texto a sintetizar ----------
        var promptPath = Path.Combine(inputDirectory, _options.PromptTextFileName);
        string text;

        if (!string.IsNullOrWhiteSpace(textOverride))
        {
            text = textOverride.Trim();
            promptPath = "(argumento --text)";
        }
        else
        {
            if (!File.Exists(promptPath))
                throw new FileNotFoundException(
                    $"Texto de teste não encontrado em '{promptPath}'. " +
                    "Crie o arquivo ou informe o texto com --text \"...\".", promptPath);

            text = (await File.ReadAllTextAsync(promptPath, cancellationToken).ConfigureAwait(false)).Trim();
        }

        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException($"O texto de teste está vazio ('{promptPath}').");

        // ---------- Transcrição da referência (opcional) ----------
        var transcriptPath = Path.Combine(inputDirectory, _options.ReferenceTranscriptFileName);
        string? transcript = null;

        if (File.Exists(transcriptPath))
        {
            transcript = (await File.ReadAllTextAsync(transcriptPath, cancellationToken).ConfigureAwait(false)).Trim();

            if (transcript.Length == 0)
                transcript = null;
        }

        if (transcript is null)
        {
            logger.LogWarning(
                "'{File}' ausente — F5-TTS, CosyVoice2 e GPT-SoVITS produzem resultados melhores com a transcrição da referência.",
                _options.ReferenceTranscriptFileName);
        }

        logger.LogInformation(
            "Entrada carregada: {Audio} ({Size} KB{Duration}), {Chars} caracteres de texto.",
            Path.GetFileName(referencePath),
            audioBytes.Length / 1024,
            duration is null ? string.Empty : $", {duration:0.0}s",
            text.Length);

        return new BenchmarkInput
        {
            ReferenceAudioPath = referencePath,
            ReferenceAudioFileName = Path.GetFileName(referencePath),
            ReferenceAudioFormat = extension,
            ReferenceAudioContentType = AudioFormats.ToContentType(extension),
            ReferenceAudioBytes = audioBytes,
            ReferenceDurationSeconds = duration,
            ReferenceTranscript = transcript,
            Text = text,
            PromptTextPath = promptPath
        };
    }

    private void ValidateDuration(double? duration, string referencePath)
    {
        if (duration is null)
        {
            logger.LogDebug("Não foi possível inferir a duração de '{Path}' — validação de tamanho ignorada.", referencePath);
            return;
        }

        if (duration <= _options.MaxReferenceAudioSeconds)
            return;

        var message =
            $"O áudio de referência tem {duration:0.0}s, acima do limite de {_options.MaxReferenceAudioSeconds}s. " +
            "Amostras longas encarecem a clonagem e alguns provedores truncam ou rejeitam.";

        if (_options.FailOnReferenceTooLong)
            throw new InvalidDataException(message);

        logger.LogWarning("{Message}", message);
    }

    private static string? FindFirstAudioFile(string directory)
    {
        if (!Directory.Exists(directory))
            return null;

        return Directory
            .EnumerateFiles(directory)
            .Where(f => AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static readonly string[] AudioExtensions = [".wav", ".mp3", ".flac", ".ogg", ".m4a"];

    /// <summary>Resolve caminhos relativos contra a raiz detectada do workspace.</summary>
    public static string ResolvePath(string path) => WorkspaceLocator.Resolve(path);
}
