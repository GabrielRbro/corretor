using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corretor.App;

/// <summary>
/// Baixa versões novas das Releases do GitHub. É a única parte do programa que usa a internet:
/// ela só pergunta qual é a última versão, e nada do que você digita passa por aqui.
/// </summary>
internal sealed class Updater
{
    private const string AssetName = "Corretor-win-x64.zip", ApplyArgument = "--aplicar";

    private static readonly string Staging = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Corretor", "atualizacao");

    /// <summary>O arquivo versao.json que a publicação põe ao lado do zip.</summary>
    private sealed record Release([property: JsonPropertyName("versao")] string Version,
        [property: JsonPropertyName("sha256")] string Hash, [property: JsonPropertyName("novidades")] string? Notes);

    public static Version Current { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version!);

    // Gravado na compilação pelo GitHub Actions ("dono/projeto"). Vazio em quem compila em casa, e aí não há atualização.
    private static readonly string Repository = Metadata("Repositorio");
    private static readonly string GitHub = Metadata("Servidor"); // outro endereço só no teste automático

    private static string Metadata(string key) => Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value ?? "";

    public static bool Available => Repository != "";

    public static string Page => $"{GitHub}{Repository}/releases";

    /// <summary>Versão baixada e pronta para instalar.</summary>
    public Version? Ready { get; private set; }
    public string Notes { get; private set; } = "";
    public string Status { get; private set; } = "Ainda não procurei atualizações desde que abri.";
    public bool Busy { get; private set; }

    /// <summary>Chamado na thread da interface sempre que algo acima muda.</summary>
    public event Action? Changed;

    public async Task CheckAsync()
    {
        if (Busy || Ready is not null) return;
        (Busy, Status) = (true, "Procurando...");
        Changed?.Invoke();
        Status = await DownloadLatestAsync();
        Busy = false;
        Changed?.Invoke();
    }

    /// <returns>O que aconteceu, para mostrar na tela.</returns>
    private async Task<string> DownloadLatestAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Corretor/{Current}");

            // Baixado como um arquivo comum. A API do GitHub daria o mesmo, mas aceita só 60 consultas
            // por hora por endereço de internet, somando todo mundo que usa a mesma conexão.
            var release = await http.GetFromJsonAsync<Release>($"{Page}/latest/download/versao.json");
            if (release is null || !Version.TryParse(release.Version, out var version)) return "Não entendi a resposta do GitHub.";
            version = Normalize(version);
            if (version <= Current) return $"Você já tem a versão mais nova. Última consulta às {DateTime.Now:HH:mm}.";

            Status = $"Baixando a versão {version}...";
            Changed?.Invoke();
            byte[] zip = await http.GetByteArrayAsync($"{Page}/download/v{version}/{AssetName}");
            if (!Convert.ToHexString(SHA256.HashData(zip)).Equals(release.Hash, StringComparison.OrdinalIgnoreCase))
                return "O arquivo baixado veio corrompido. Vou tentar de novo mais tarde.";

            Clean();
            using var archive = new ZipArchive(new MemoryStream(zip));
            archive.ExtractToDirectory(Staging);
            Ready = version;
            Notes = release.Notes?.Trim() ?? "";
            return $"A versão {version} já foi baixada.";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException
                                      or InvalidDataException or UnauthorizedAccessException)
        {
            return e switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "Nenhuma versão publicada ainda.",
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests } => "O GitHub pediu para esperar um pouco. Tente de novo mais tarde.",
                HttpRequestException { StatusCode: null } => "Sem conexão com o GitHub. Confira a internet e tente de novo.",
                _ => $"Não consegui verificar agora: {e.Message}",
            };
        }
    }

    /// <summary>
    /// Um programa não consegue trocar o próprio .exe enquanto roda. Então abrimos a versão nova
    /// da pasta temporária, saímos, e ela se copia para cá e reabre.
    /// </summary>
    public void Apply()
    {
        var start = new ProcessStartInfo(Path.Combine(Staging, "Corretor.exe"));
        start.ArgumentList.Add(ApplyArgument);
        start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(start);
        Application.Exit();
    }

    /// <summary>O outro lado de <see cref="Apply"/>. Retorna true se este processo só existia para instalar.</summary>
    public static bool HandleArguments(string[] args)
    {
        if (args is not [ApplyArgument, var target, var pid]) return false;

        try
        {
            using var old = Process.GetProcessById(int.Parse(pid));
            old.WaitForExit(30_000);
        }
        catch (ArgumentException) { } // já tinha fechado

        try
        {
            CopyWithRetry(AppContext.BaseDirectory, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Não consegui instalar a atualização em:\n{target}\n\n{e.Message}", "Corretor");
        }
        Process.Start(Path.Combine(target, "Corretor.exe"), Settings.MinimizedArgument);
        return true;
    }

    private static void CopyWithRetry(string source, string target)
    {
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            for (int attempt = 1; ; attempt++)
            {
                try { File.Copy(file, destination, overwrite: true); break; }
                // O antivírus pode estar olhando o arquivo antigo por um instante
                catch (IOException) when (attempt < 20) { Thread.Sleep(250); }
            }
        }
    }

    /// <summary>Apaga o que sobrou de uma atualização anterior.</summary>
    public static void Clean()
    {
        try { if (Directory.Exists(Staging)) Directory.Delete(Staging, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
}
