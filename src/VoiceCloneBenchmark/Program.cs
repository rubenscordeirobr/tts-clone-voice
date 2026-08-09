using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spectre.Console;
using VoiceCloneBenchmark;
using VoiceCloneBenchmark.Abstractions;
using VoiceCloneBenchmark.Benchmarking;
using VoiceCloneBenchmark.Configuration;
using VoiceCloneBenchmark.Infrastructure;
using VoiceCloneBenchmark.Models;

// =====================================================================================
//  VoiceCloneBenchmark — .NET 10
//
//  Dispara, EM PARALELO, a mesma tarefa de clonagem de voz zero-shot contra N provedores
//  (containers Docker locais + APIs pagas), salva os áudios resultantes e mede latência,
//  taxa de sucesso e Real-Time Factor.
//
//  Pipeline:
//    Host + DI  →  carrega input/  →  BenchmarkRunner (Task.WhenAll)  →  salva áudios
//               →  summary_report.json/.md  →  dashboard no console
// =====================================================================================

Console.OutputEncoding = System.Text.Encoding.UTF8;

var cli = CommandLineOptions.Parse(args);

if (cli.Errors.Count > 0)
{
    foreach (var error in cli.Errors)
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(error)}[/]");

    AnsiConsole.WriteLine();
    AnsiConsole.WriteLine(CommandLineOptions.HelpText);
    return ExitCodes.FatalError;
}

if (cli.ShowHelp)
{
    AnsiConsole.WriteLine(CommandLineOptions.HelpText);
    return ExitCodes.Success;
}

// -------------------------------------------------------------------------------------
// Host, configuração e injeção de dependência
// -------------------------------------------------------------------------------------

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    // Ancora a busca por appsettings.json no diretório do executável — assim o app
    // funciona igual via `dotnet run` e via binário publicado.
    ContentRootPath = AppContext.BaseDirectory
});

builder.Configuration
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
    // Arquivo de segredos local: fora do controle de versão (veja .gitignore).
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false)
    .AddUserSecrets<Program>(optional: true)
    // Variáveis de ambiente: VCB_Providers__ElevenLabs__ApiKey=sk-...
    .AddEnvironmentVariables("VCB_")
    // Argumentos de CLI têm a última palavra.
    .AddInMemoryCollection(cli.ConfigurationOverrides);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Logging.AddFilter("VoiceCloneBenchmark", LogLevel.Information);

builder.Services.AddVoiceCloneBenchmark(builder.Configuration);

using var host = builder.Build();

var services = host.Services;
var runner = services.GetRequiredService<BenchmarkRunner>();
var dashboard = services.GetRequiredService<ConsoleDashboard>();
var benchmarkOptions = services.GetRequiredService<IOptions<BenchmarkOptions>>().Value;

// -------------------------------------------------------------------------------------
// --list: mostra o estado de configuração de cada provedor e sai
// -------------------------------------------------------------------------------------

if (cli.ListProviders)
{
    ConsoleDashboard.ShowProviderList(runner.AllProviders);
    return ExitCodes.Success;
}

// -------------------------------------------------------------------------------------
// Ctrl+C encerra a rodada de forma limpa, preservando o que já foi medido
// -------------------------------------------------------------------------------------

using var cancellation = new CancellationTokenSource();

Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true; // não mata o processo: deixa o relatório ser gerado
    AnsiConsole.MarkupLine("[yellow]Cancelamento solicitado — finalizando as execuções em andamento…[/]");
    cancellation.Cancel();
};

try
{
    // ---------------------------------------------------------------------------------
    // 1. Entrada
    // ---------------------------------------------------------------------------------
    var loader = services.GetRequiredService<BenchmarkInputLoader>();
    var input = await loader.LoadAsync(cli.ReferenceAudioPath, cli.Text, cancellation.Token);

    // ---------------------------------------------------------------------------------
    // 2. Pasta de saída: ./output/YYYY-MM-DD_HH-mm-ss/
    // ---------------------------------------------------------------------------------
    var outputRoot = WorkspaceLocator.Resolve(benchmarkOptions.OutputDirectory);
    var outputDirectory = Path.Combine(outputRoot, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
    Directory.CreateDirectory(outputDirectory);

    var selected = runner.GetSelectedProviders();
    dashboard.ShowHeader(input, selected, runner.AllProviders, outputDirectory);

    if (selected.Count == 0)
    {
        AnsiConsole.MarkupLine("[yellow]Nenhum provedor habilitado. Ajuste \"Enabled\" em appsettings.json ou revise --only/--skip.[/]");
        ConsoleDashboard.ShowProviderList(runner.AllProviders);
        return ExitCodes.FatalError;
    }

    // ---------------------------------------------------------------------------------
    // 3. Execução simultânea
    // ---------------------------------------------------------------------------------
    var report = await dashboard.RunWithProgressAsync(
        selected,
        progress => runner.RunAsync(input, outputDirectory, progress, cancellation.Token));

    // ---------------------------------------------------------------------------------
    // 4. Relatórios
    // ---------------------------------------------------------------------------------
    var writer = services.GetRequiredService<BenchmarkReportWriter>();
    await writer.WriteAsync(report, outputDirectory, CancellationToken.None);

    dashboard.RenderReport(report, outputDirectory);

    if (benchmarkOptions.OpenOutputFolderWhenDone)
        TryOpenFolder(outputDirectory);

    // Código de saída útil em CI: falha se algum provedor executado não entregou áudio.
    return report.Totals.RunsFailed > 0 ? ExitCodes.HadFailures : ExitCodes.Success;
}
catch (OperationCanceledException)
{
    AnsiConsole.MarkupLine("[yellow]Benchmark cancelado pelo usuário.[/]");
    return ExitCodes.HadFailures;
}
catch (FileNotFoundException ex)
{
    ConsoleDashboard.ShowError("Arquivo de entrada não encontrado", ex);
    AnsiConsole.MarkupLine(
        "[grey]Dica: crie a pasta [/][bold]input/[/][grey] com [/][bold]reference.wav[/][grey] e [/][bold]prompt_text.txt[/][grey], " +
        "ou use --reference e --text.[/]");
    return ExitCodes.FatalError;
}
catch (Exception ex)
{
    ConsoleDashboard.ShowError("Erro fatal", ex);

    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("VoiceCloneBenchmark");
    logger.LogDebug(ex, "Detalhe da exceção.");

    return ExitCodes.FatalError;
}

// -------------------------------------------------------------------------------------

static void TryOpenFolder(string path)
{
    try
    {
        if (OperatingSystem.IsWindows())
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS())
            System.Diagnostics.Process.Start("open", path);
        else if (OperatingSystem.IsLinux())
            System.Diagnostics.Process.Start("xdg-open", path);
    }
    catch
    {
        // Abrir o explorador é conveniência, nunca motivo para falhar a rodada.
    }
}

/// <summary>Códigos de saída pensados para uso em pipeline de CI.</summary>
internal static class ExitCodes
{
    public const int Success = 0;
    public const int HadFailures = 1;
    public const int FatalError = 2;
}

/// <summary>Âncora de tipo para <c>AddUserSecrets&lt;Program&gt;</c> no top-level program.</summary>
public partial class Program;
