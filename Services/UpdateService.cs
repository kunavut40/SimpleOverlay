using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace SimpleOverlay.Services;

public sealed class UpdateCheckResult
{
    public bool Success { get; init; }
    public bool UpdateAvailable { get; init; }
    public string CurrentVersion { get; init; } = "";
    public string LatestVersion { get; init; } = "";
    public string ReleaseUrl { get; init; } = "";
    public string DownloadZipUrl { get; init; } = "";
    public string ReleaseNotes { get; init; } = "";
    public string ErrorMessage { get; init; } = "";
}

/// <summary>
/// Checks and applies updates directly from GitHub Releases (kunavut40/SimpleOverlay).
/// Preserves user settings (simpleoverlay_settings.json) and elevation level across restarts.
/// </summary>
public static class UpdateService
{
    public const string RepoOwner = "kunavut40";
    public const string RepoName = "SimpleOverlay";
    public static string RepoPageUrl => $"https://github.com/{RepoOwner}/{RepoName}";
    private static string LatestReleaseApiUrl => $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"SimpleOverlay/{GetCurrentVersionString()}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null) return new Version(1, 1, 0);
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"v{v.Major}.{v.Minor}.{v.Build}";
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string currentStr = GetCurrentVersionString();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    CurrentVersion = currentStr,
                    ErrorMessage = $"GitHub API ตอบกลับ HTTP {(int)resp.StatusCode}"
                };
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? RepoPageUrl) : RepoPageUrl;
            string body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";

            string zipUrl = "";
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string dl = asset.TryGetProperty("browser_download_url", out var dlEl) ? (dlEl.GetString() ?? "") : "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                    {
                        zipUrl = dl;
                        break;
                    }
                }
            }

            Version currentVer = GetCurrentVersion();
            Version latestVer = ParseTagVersion(tagName);
            bool hasNewer = latestVer > currentVer;

            return new UpdateCheckResult
            {
                Success = true,
                UpdateAvailable = hasNewer,
                CurrentVersion = currentStr,
                LatestVersion = string.IsNullOrWhiteSpace(tagName) ? currentStr : tagName,
                ReleaseUrl = htmlUrl,
                DownloadZipUrl = zipUrl,
                ReleaseNotes = body
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                CurrentVersion = currentStr,
                ErrorMessage = ex.Message
            };
        }
    }

    public static async Task<(bool Ok, string Message)> DownloadAndApplyUpdateAsync(
        UpdateCheckResult release,
        bool isElevated,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.DownloadZipUrl))
        {
            return (false, "ไม่พบไฟล์ .zip ใน GitHub Release ล่าสุด");
        }

        string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string tempRoot = Path.Combine(Path.GetTempPath(), "SimpleOverlay_Update_" + Guid.NewGuid().ToString("N")[..8]);
        string zipPath = Path.Combine(tempRoot, "update.zip");
        string extractDir = Path.Combine(tempRoot, "extracted");

        try
        {
            Directory.CreateDirectory(tempRoot);
            statusProgress?.Report($"กำลังดาวน์โหลด {release.LatestVersion}...");

            using (var dlResp = await Http.GetAsync(release.DownloadZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                dlResp.EnsureSuccessStatusCode();
                await using var netStream = await dlResp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = File.Create(zipPath);
                await netStream.CopyToAsync(fileStream, ct);
            }

            statusProgress?.Report("กำลังแตกไฟล์อัปเดต...");
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            // Handle ZIP that may contain a single nested folder or direct files
            string sourceDir = extractDir;
            if (!File.Exists(Path.Combine(sourceDir, "SimpleOverlay.exe")))
            {
                var subDirs = Directory.GetDirectories(extractDir);
                if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], "SimpleOverlay.exe")))
                {
                    sourceDir = subDirs[0];
                }
            }

            if (!File.Exists(Path.Combine(sourceDir, "SimpleOverlay.exe")))
            {
                return (false, "ไฟล์อัปเดตไม่ถูกต้อง (ไม่พบ SimpleOverlay.exe)");
            }

            // Write detached updater script that waits for exit, copies new files, preserves settings, and relaunches
            string scriptPath = Path.Combine(tempRoot, "apply_update.ps1");
            int currentPid = Environment.ProcessId;
            string relaunchLine = isElevated
                ? $"Start-Process -FilePath '{Path.Combine(appDir, "SimpleOverlay.exe").Replace("'", "''")}'"
                : $"Start-Process -FilePath '{Path.Combine(appDir, "SimpleOverlay.exe").Replace("'", "''")}'";

            string psScript = $@"
$ErrorActionPreference = 'SilentlyContinue'
$pidToWait = {currentPid}
for ($i = 0; $i -lt 40; $i++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 250
}}
Start-Sleep -Milliseconds 350

$src = '{sourceDir.Replace("'", "''")}'
$dst = '{appDir.Replace("'", "''")}'

# Remove obsolete DLLs/folders from previous multi-file versions while keeping user files
$isSourceRepo = (Test-Path (Join-Path $dst '.git')) -or (Test-Path (Join-Path $dst 'SimpleOverlay.csproj'))
if (-not $isSourceRepo) {{
    Get-ChildItem -Path $dst -Force | ForEach-Object {{
        if ($_.Name -ieq 'simpleoverlay_settings.json' -or
            $_.Name -like 'Run-SimpleOverlay*.bat' -or
            $_.Name -ieq 'simpleoverlay_error.log' -or
            $_.Name -ieq 'simpleoverlay_diag.txt') {{ return }}
        Remove-Item -Path $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }}
}}

Get-ChildItem -Path $src -Force | ForEach-Object {{
    if ($_.Name -ieq 'simpleoverlay_settings.json') {{ return }}
    Copy-Item -Path $_.FullName -Destination $dst -Recurse -Force
}}

{relaunchLine}
Start-Sleep -Seconds 2
Remove-Item -Path '{tempRoot.Replace("'", "''")}' -Recurse -Force
";
            await File.WriteAllTextAsync(scriptPath, psScript, ct);

            statusProgress?.Report("กำลังติดตั้งและรีสตาร์ท SimpleOverlay...");

            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);

            return (true, "กำลังอัปเดตและรีสตาร์ท...");
        }
        catch (Exception ex)
        {
            return (false, $"อัปเดตไม่สำเร็จ: {ex.Message}");
        }
    }

    /// <summary>
    /// Removes obsolete multi-file .NET runtime DLLs and locale folders left over from older versions
    /// when running as a single-file bundle. Safely skips source code directories.
    /// </summary>
    public static void CleanupLegacyRuntimeFiles()
    {
        try
        {
            string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(appDir) || !Directory.Exists(appDir)) return;

            // Never touch a source repo or root folder containing .git / .csproj
            if (Directory.Exists(Path.Combine(appDir, ".git")) ||
                File.Exists(Path.Combine(appDir, "SimpleOverlay.csproj")))
            {
                return;
            }

            // Only run cleanup when executing as a single-file bundle (Assembly.Location is empty)
            if (!string.IsNullOrEmpty(Assembly.GetExecutingAssembly().Location))
            {
                return;
            }

            var preserveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "SimpleOverlay.exe",
                "simpleoverlay_settings.json",
                "simpleoverlay_error.log",
                "simpleoverlay_diag.txt",
                "Run-SimpleOverlay.bat",
                "Run-SimpleOverlay-Admin.bat"
            };

            var legacyDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "amd64", "x86", "x64", "arm64", "runtimes",
                "cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant"
            };

            foreach (string file in Directory.GetFiles(appDir))
            {
                string name = Path.GetFileName(file);
                if (preserveNames.Contains(name)) continue;

                string ext = Path.GetExtension(name);
                if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("createdump.exe", StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(file); } catch { }
                }
            }

            foreach (string dir in Directory.GetDirectories(appDir))
            {
                string name = Path.GetFileName(dir);
                if (legacyDirs.Contains(name))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }
        }
        catch
        {
            // never block startup
        }
    }

    private static Version ParseTagVersion(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return new Version(0, 0, 0);
        string clean = tag.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash >= 0) clean = clean[..dash];
        if (Version.TryParse(clean, out var v))
        {
            return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }
        return new Version(0, 0, 0);
    }
}
