using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ModerBox.Common {
    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(UpdateManifest))]
    internal partial class UpdateJsonContext : JsonSerializerContext {
    }

    internal sealed class UpdateManifest {
        [JsonPropertyName("Version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("FileName")]
        public string FileName { get; set; } = string.Empty;

        [JsonPropertyName("Sha256")]
        public string Sha256 { get; set; } = string.Empty;

        [JsonPropertyName("Size")]
        public long Size { get; set; }
    }

    public static class UpdateService {
        public const string DefaultChannel = "nightly";
        internal const string MirrorDomain = "moderbox.miaostay.com";
        internal const string ReleasesApiUrl = "https://api.github.com/repos/ModerRAS/ModerBox/releases?per_page=30";
        private static readonly Regex ReleaseTagRegex = new(@"^v(?<version>\d+\.\d+\.\d+)-(?<channel>nightly|nativeaot)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HttpClient Http = CreateHttpClient();

        public static Task UpdateFromGitHubAsync(Action<string> logging, string channel = DefaultChannel) {
            ArgumentNullException.ThrowIfNull(logging);
            return UpdateFromGitHubCoreAsync(logging, NormalizeChannel(channel));
        }

        public static Task UpdateFromMirrorAsync(Action<string> logging, string channel = DefaultChannel) {
            ArgumentNullException.ThrowIfNull(logging);
            return UpdateFromMirrorCoreAsync(logging, NormalizeChannel(channel));
        }

        private static HttpClient CreateHttpClient() {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ModerBox-Updater/1.0");
            return client;
        }

        private static async Task UpdateFromGitHubCoreAsync(Action<string> logging, string channel) {
            logging("检查中");
            var manifestUrl = await FindGitHubManifestUrlAsync(channel).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(manifestUrl)) {
                logging("暂无更新");
                return;
            }

            var manifest = await FetchManifestAsync(manifestUrl).ConfigureAwait(false)
                ?? throw new InvalidDataException("更新清单格式无效");
            if (!IsNewerVersion(manifest.Version, GetCurrentVersion())) {
                logging("暂无更新");
                return;
            }

            if (!IsSafeFileName(manifest.FileName)) {
                throw new InvalidDataException("更新文件名无效");
            }

            logging("正在更新");
            var setupUrl = ReplaceFileNameInUrl(manifestUrl, manifest.FileName);
            await DownloadAndApplyUpdateAsync(manifest, setupUrl).ConfigureAwait(false);
        }

        private static async Task UpdateFromMirrorCoreAsync(Action<string> logging, string channel) {
            logging("检查中");
            var records = DnsHelper.GetTxtRecords(MirrorDomain);
            if (!records.TryGetValue("mirror", out var serverUrl) || string.IsNullOrWhiteSpace(serverUrl)) {
                logging("暂无更新");
                return;
            }

            var baseUrl = Util.NormalizeUpdateSourceBaseUrl(serverUrl);
            var manifestUrl = $"{baseUrl}/{GetManifestFileName(channel)}";
            UpdateManifest? manifest;
            using (var response = await Http.GetAsync(manifestUrl).ConfigureAwait(false)) {
                if (response.StatusCode == HttpStatusCode.NotFound) {
                    logging("暂无更新");
                    return;
                }

                response.EnsureSuccessStatusCode();
                manifest = ParseManifest(await response.Content.ReadAsStringAsync().ConfigureAwait(false))
                    ?? throw new InvalidDataException("更新清单格式无效");
            }

            if (!IsNewerVersion(manifest.Version, GetCurrentVersion())) {
                logging("暂无更新");
                return;
            }

            if (!IsSafeFileName(manifest.FileName)) {
                throw new InvalidDataException("更新文件名无效");
            }

            logging("正在更新");
            var setupUrl = $"{baseUrl}/{Uri.EscapeDataString(manifest.FileName)}";
            await DownloadAndApplyUpdateAsync(manifest, setupUrl).ConfigureAwait(false);
        }

        private static async Task<string?> FindGitHubManifestUrlAsync(string channel) {
            var manifestName = GetManifestFileName(channel);
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApiUrl);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (document.RootElement.ValueKind != JsonValueKind.Array) {
                return null;
            }

            var currentVersion = GetCurrentVersion();
            Version? bestVersion = null;
            string? bestUrl = null;
            foreach (var release in document.RootElement.EnumerateArray()) {
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) {
                    continue;
                }

                if (!release.TryGetProperty("tag_name", out var tagProperty)) {
                    continue;
                }

                var tag = tagProperty.GetString();
                if (tag is null) {
                    continue;
                }

                var match = ReleaseTagRegex.Match(tag);
                if (!match.Success ||
                    !string.Equals(match.Groups["channel"].Value, channel, StringComparison.OrdinalIgnoreCase) ||
                    !TryParseVersion(match.Groups["version"].Value, out var releaseVersion)) {
                    continue;
                }

                if (CompareVersions(releaseVersion, currentVersion) <= 0) {
                    continue;
                }

                if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) {
                    continue;
                }

                string? manifestUrl = null;
                foreach (var asset in assets.EnumerateArray()) {
                    if (!asset.TryGetProperty("name", out var nameProperty) ||
                        !string.Equals(nameProperty.GetString(), manifestName, StringComparison.OrdinalIgnoreCase) ||
                        !asset.TryGetProperty("browser_download_url", out var urlProperty)) {
                        continue;
                    }

                    manifestUrl = urlProperty.GetString();
                    if (!string.IsNullOrWhiteSpace(manifestUrl)) {
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(manifestUrl)) {
                    continue;
                }

                if (bestVersion is null || CompareVersions(releaseVersion, bestVersion) > 0) {
                    bestVersion = releaseVersion;
                    bestUrl = manifestUrl;
                }
            }

            return bestUrl;
        }

        private static async Task<UpdateManifest?> FetchManifestAsync(string manifestUrl) {
            using var response = await Http.GetAsync(manifestUrl).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return ParseManifest(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        }

        private static async Task DownloadAndApplyUpdateAsync(UpdateManifest manifest, string setupUrl) {
            var versionDirectory = NormalizeVersionForPath(manifest.Version);
            var updateDirectory = Path.Combine(Path.GetTempPath(), "ModerBoxUpdate", versionDirectory);
            Directory.CreateDirectory(updateDirectory);
            var setupPath = Path.Combine(updateDirectory, manifest.FileName);

            using (var response = await Http.GetAsync(setupUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false)) {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var target = new FileStream(setupPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                await source.CopyToAsync(target).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(manifest.Sha256)) {
                await using var stream = File.OpenRead(setupPath);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
                if (!string.Equals(hash, manifest.Sha256.Trim(), StringComparison.OrdinalIgnoreCase)) {
                    File.Delete(setupPath);
                    throw new InvalidDataException("更新包校验失败");
                }
            }

            var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前程序路径");
            var installDir = Path.GetDirectoryName(processPath) ?? throw new InvalidOperationException("无法确定当前程序目录");
            var scriptPath = Path.Combine(updateDirectory, "apply-update.cmd");
            File.WriteAllText(scriptPath, BuildApplyUpdateScript(setupPath, installDir, processPath), new UTF8Encoding(false));
            var startInfo = new ProcessStartInfo {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{scriptPath}\"\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process.Start(startInfo);
            Environment.Exit(0);
        }

        internal static string BuildApplyUpdateScript(string setupPath, string installDir, string exePath) {
            return string.Join("\r\n", new[] {
                "@echo off",
                "ping -n 2 127.0.0.1 >nul",
                $"\"{setupPath}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /DIR=\"{installDir}\"",
                $"start \"\" \"{exePath}\"",
                ""
            });
        }

        private static string NormalizeVersionForPath(string versionText) {
            return TryParseVersion(versionText, out var version) ? version.ToString() : "unknown";
        }

        internal static string GetManifestFileName(string channel) => $"releases.{NormalizeChannel(channel)}-win-x64.json";

        internal static string NormalizeChannel(string? channel) {
            if (string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase)) {
                return "nightly";
            }

            if (string.Equals(channel, "nativeaot", StringComparison.OrdinalIgnoreCase)) {
                return "nativeaot";
            }

            throw new ArgumentException($"不支持的更新通道: {channel}", nameof(channel));
        }

        internal static bool IsSafeFileName(string? fileName) {
            return !string.IsNullOrWhiteSpace(fileName) &&
                fileName.IndexOfAny(new[] { '/', '\\' }) < 0 &&
                string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal) &&
                fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ReplaceFileNameInUrl(string url, string fileName) {
            var slashIndex = url.LastIndexOf('/');
            if (slashIndex < 0) {
                throw new InvalidDataException("更新地址无效");
            }

            return url.Substring(0, slashIndex + 1) + Uri.EscapeDataString(fileName);
        }

        internal static UpdateManifest? ParseManifest(string? json) {
            if (string.IsNullOrWhiteSpace(json)) {
                return null;
            }

            try {
                var manifest = JsonSerializer.Deserialize(json, UpdateJsonContext.Default.UpdateManifest);
                if (manifest is null ||
                    string.IsNullOrWhiteSpace(manifest.Version) ||
                    string.IsNullOrWhiteSpace(manifest.FileName)) {
                    return null;
                }

                return manifest;
            } catch (JsonException) {
                return null;
            }
        }

        internal static bool IsNewerVersion(string remoteVersion, Version? currentVersion) {
            if (!TryParseVersion(remoteVersion, out var remote)) {
                return false;
            }

            var current = NormalizeVersion(currentVersion ?? GetCurrentVersion());
            return CompareVersions(remote, current) > 0;
        }

        internal static Version GetCurrentVersion() {
            var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            return NormalizeVersion(assembly.GetName().Version);
        }

        internal static bool TryParseVersion(string? text, out Version version) {
            version = new Version(0, 0, 0, 0);
            if (string.IsNullOrWhiteSpace(text)) {
                return false;
            }

            var normalizedText = text.Trim().TrimStart('v', 'V');
            if (!Version.TryParse(normalizedText, out var parsed)) {
                return false;
            }

            version = NormalizeVersion(parsed);
            return true;
        }

        internal static Version NormalizeVersion(Version? version) {
            if (version is null) {
                return new Version(0, 0, 0, 0);
            }

            return new Version(
                Math.Max(version.Major, 0),
                Math.Max(version.Minor, 0),
                Math.Max(version.Build, 0),
                Math.Max(version.Revision, 0));
        }

        private static int CompareVersions(Version left, Version right) {
            return NormalizeVersion(left).CompareTo(NormalizeVersion(right));
        }
    }
}
