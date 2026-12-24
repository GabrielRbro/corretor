using System.Diagnostics;
using System.IO.Compression;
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
    private const string Api = "https://api.github.com/repos/", Downloads = "https://github.com/";
    private const string AssetName = "Corretor-win-x64.zip", ApplyArgument = "--aplicar";

    private static readonly string Staging = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Corretor", "atualizacao");

    private sealed record Release([property: JsonPropertyName("tag_name")] string Tag, [property: JsonPropertyName("assets")] Asset[] Assets,
        [property: JsonPropertyName("body")] string? Notes);
    private sealed record Asset([property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("browser_download_url")] string Url, [property: JsonPropertyName("digest")] string? Digest);

    public static Version Current { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version!);

    // Gravado na compilação pelo GitHub Actions ("dono/projeto"). Vazio em quem compila em casa, e aí não há atualização.
    private static readonly string Repository = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Repositorio")?.Value ?? "";

    public static bool Available => Repository != "";

    public static string Page => $"{Downloads}{Repository}/releases";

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

            var release = await http.GetFromJsonAsync<Release>($"{Api}{Repository}/releases/latest");
            if (release is null || !Version.TryParse(release.Tag.TrimStart('v'), out var version)) return "Não entendi a resposta do GitHub.";
            version = Normalize(version);
            if (version <= Current) return $"Você já tem a versão mais nova. Última consulta às {DateTime.Now:HH:mm}.";

            var asset = release.Assets.FirstOrDefault(a => a.Name == AssetName);
            // Só aceita arquivo do próprio projeto, e com a impressão digital que o GitHub calculou
            if (asset?.Digest is not ['s', 'h', 'a', '2', '5', '6', ':', .. var expected]
                || !asset.Url.StartsWith($"{Downloads}{Repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
                return $"A versão {version} ainda não tem um arquivo válido para baixar.";

            Status = $"Baixando a versão {version}...";
            Changed?.Invoke();
            byte[] zip = await http.GetByteArrayAsync(asset.Url);
            if (!Convert.ToHexString(SHA256.HashData(zip)).Equals(expected, StringComparison.OrdinalIgnoreCase))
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
            return e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? "Nenhuma versão publicada ainda."
                : $"Não consegui verificar agora: {e.Message}";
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
