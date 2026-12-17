using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SimplicateTracker
{
    internal sealed class UpdateRelease
    {
        internal Version Version { get; private set; }
        internal Uri DownloadUrl { get; private set; }
        internal string FileName { get; private set; }
        internal string Sha256 { get; private set; }
        internal long Size { get; private set; }

        internal UpdateRelease(Version version, Uri downloadUrl, string fileName, string sha256, long size)
        {
            Version = version;
            DownloadUrl = downloadUrl;
            FileName = fileName;
            Sha256 = sha256;
            Size = size;
        }
    }

    internal sealed class GitHubUpdates : IDisposable
    {
        private const string Repository = "DjimSchaap/simplicate-tracker";
        private const string CdnHost = "release-assets.githubusercontent.com";
        private const string CdnPath = "/github-production-release-asset/";
        private const int MetadataLimit = 1024 * 1024;
        private const long InstallerLimit = 128L * 1024 * 1024;
        private const int BufferSize = 64 * 1024;
        private const int MaxRedirects = 3;
        private static readonly Uri LatestRelease = new Uri("https://api.github.com/repos/" + Repository + "/releases/latest");
        private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(2);
        private static readonly Regex StableTag = new Regex(@"\Av(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z");
        private static readonly Regex Sha256Hex = new Regex(@"\A[0-9a-fA-F]{64}\z");
        private readonly HttpClient client;

        internal GitHubUpdates(HttpMessageHandler handler = null)
        {
            client = new HttpClient(handler ?? new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseDefaultCredentials = false
            }) { Timeout = DownloadTimeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SimplicateTimeTracker-Updater/1.0");
        }

        internal Task<UpdateRelease> FindAsync(Version currentVersion, CancellationToken cancellationToken)
        {
            if (currentVersion == null)
            {
                throw new ArgumentNullException("currentVersion");
            }
            var installed = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
            return WithDeadlineAsync(token => FindReleaseAsync(installed, token), CheckTimeout, cancellationToken,
                "Could not reach GitHub to check for updates. Check your connection and try again.");
        }

        internal Task<string> DownloadInstallerAsync(UpdateRelease update, string directory, CancellationToken cancellationToken)
        {
            if (update == null || update.Version == null || update.Version.Build < 0 || update.DownloadUrl == null ||
                update.FileName != InstallerName(update.Version) || update.DownloadUrl.OriginalString != InstallerUrl(update.Version) ||
                update.Sha256 == null || !Sha256Hex.IsMatch(update.Sha256) || update.Size <= 0 || update.Size > InstallerLimit)
            {
                throw UnverifiedInstaller();
            }
            return WithDeadlineAsync(token => DownloadAsync(update, directory, token), DownloadTimeout, cancellationToken,
                "Could not download the update from GitHub. Check your connection and temporary folder, then try again.");
        }

        public void Dispose()
        {
            client.Dispose();
        }

        private async Task<UpdateRelease> FindReleaseAsync(Version installed, CancellationToken token)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease))
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
                using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        throw new InvalidOperationException("GitHub has no public tracker release available for the update check.");
                    }
                    RequireOk(response);
                    return ReadRelease(await ReadMetadataAsync(response, token).ConfigureAwait(false), installed);
                }
            }
        }

        private static async Task<string> ReadMetadataAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (response.Content == null || response.Content.Headers.ContentLength > MetadataLimit)
            {
                throw UnreadableRelease();
            }
            using (token.Register(response.Dispose))
            using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var data = new MemoryStream())
            {
                var buffer = new byte[8192];
                int count;
                while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                {
                    if (data.Length + count > MetadataLimit)
                    {
                        throw UnreadableRelease();
                    }
                    data.Write(buffer, 0, count);
                }
                return Encoding.UTF8.GetString(data.ToArray());
            }
        }

        private static UpdateRelease ReadRelease(string json, Version installed)
        {
            IDictionary<string, object> release;
            try
            {
                release = ApiJson.ParseObject(json, MetadataLimit, 32);
            }
            catch (JsonException)
            {
                throw UnreadableRelease();
            }

            string tag = Value(release, "tag_name") as string;
            Version version;
            if (!Equals(Value(release, "draft"), false) || !Equals(Value(release, "prerelease"), false) ||
                tag == null || !StableTag.IsMatch(tag) || !Version.TryParse(tag.Substring(1), out version))
            {
                throw UnreadableRelease();
            }
            if (version <= installed)
            {
                return null;
            }

            string name = InstallerName(version);
            string url = InstallerUrl(version);
            var assets = Value(release, "assets") as IList;
            var matches = assets == null ? new List<IDictionary<string, object>>() : assets.OfType<IDictionary<string, object>>()
                .Where(asset => Equals(Value(asset, "name"), name)).ToList();
            if (matches.Count != 1)
            {
                throw UnverifiedInstaller();
            }

            var match = matches[0];
            string digest = Value(match, "digest") as string;
            const string digestPrefix = "sha256:";
            object rawSize = Value(match, "size");
            long size = rawSize is long ? (long)rawSize : rawSize is int ? (int)rawSize : 0;
            if (!Equals(Value(match, "state"), "uploaded") || !Equals(Value(match, "browser_download_url"), url) ||
                digest == null || !digest.StartsWith(digestPrefix, StringComparison.Ordinal) ||
                !Sha256Hex.IsMatch(digest.Substring(digestPrefix.Length)) || size <= 0 || size > InstallerLimit)
            {
                throw UnverifiedInstaller();
            }
            return new UpdateRelease(version, new Uri(url), name, digest.Substring(digestPrefix.Length).ToLowerInvariant(), size);
        }

        private async Task<string> DownloadAsync(UpdateRelease update, string directory, CancellationToken token)
        {
            using (HttpResponseMessage response = await GetInstallerAsync(update.DownloadUrl, token).ConfigureAwait(false))
            {
                if (response.Content == null || (response.Content.Headers.ContentLength.HasValue &&
                    response.Content.Headers.ContentLength.Value != update.Size))
                {
                    throw UnverifiedInstaller();
                }

                directory = Path.GetFullPath(directory);
                Directory.CreateDirectory(directory);
                string destination = Path.Combine(directory, update.FileName);
                string partial = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".download");
                bool created = false;
                try
                {
                    using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true))
                    {
                        created = true;
                        await CopyVerifiedAsync(response, file, update, token).ConfigureAwait(false);
                        file.Flush(true);
                    }
                    token.ThrowIfCancellationRequested();
                    File.Move(partial, destination);
                    return destination;
                }
                finally
                {
                    if (created)
                    {
                        File.Delete(partial);
                    }
                }
            }
        }

        private async Task<HttpResponseMessage> GetInstallerAsync(Uri address, CancellationToken token)
        {
            for (int redirects = 0; ; redirects++)
            {
                HttpResponseMessage response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return response;
                }
                using (response)
                {
                    int status = (int)response.StatusCode;
                    if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308)
                    {
                        RequireOk(response);
                    }

                    Uri location = response.Headers.Location;
                    Uri next;
                    if (redirects >= MaxRedirects || location == null || !Uri.TryCreate(address, location, out next) ||
                        next.Scheme != Uri.UriSchemeHttps || next.Host != CdnHost || !next.IsDefaultPort ||
                        next.UserInfo.Length != 0 || next.Fragment.Length != 0 ||
                        !next.AbsolutePath.StartsWith(CdnPath, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("GitHub returned an unexpected installer download location.");
                    }
                    address = next;
                }
            }
        }

        private static async Task CopyVerifiedAsync(HttpResponseMessage response, Stream file, UpdateRelease update, CancellationToken token)
        {
            using (token.Register(response.Dispose))
            using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (SHA256 hash = SHA256.Create())
            {
                var buffer = new byte[BufferSize];
                long received = 0;
                int count;
                while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                {
                    if (count > update.Size - received)
                    {
                        throw UnverifiedInstaller();
                    }
                    hash.TransformBlock(buffer, 0, count, buffer, 0);
                    await file.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                    received += count;
                }
                hash.TransformFinalBlock(new byte[0], 0, 0);
                string actualDigest = BitConverter.ToString(hash.Hash).Replace("-", string.Empty);
                if (received != update.Size || !string.Equals(actualDigest, update.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw UnverifiedInstaller();
                }
            }
        }

        private static async Task<T> WithDeadlineAsync<T>(Func<CancellationToken, Task<T>> action, TimeSpan timeout,
            CancellationToken cancellationToken, string connectionError)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(timeout);
                try
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    return await action(deadline.Token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested || error is OperationCanceledException)
                    {
                        throw new TimeoutException("The GitHub update request timed out. Try again.");
                    }
                    if (error is HttpRequestException || error is WebException || error is IOException || error is UnauthorizedAccessException)
                    {
                        // Network errors may include a temporary download URL with a signed query string.
                        throw new InvalidOperationException(connectionError);
                    }
                    throw;
                }
            }
        }

        private static void RequireOk(HttpResponseMessage response)
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return;
            }
            if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            {
                throw new InvalidOperationException("GitHub temporarily denied access to the update. Try again later.");
            }
            throw new InvalidOperationException("GitHub could not provide the tracker update (HTTP " + (int)response.StatusCode + ").");
        }

        private static object Value(IDictionary<string, object> source, string key)
        {
            object value;
            return source != null && source.TryGetValue(key, out value) ? value : null;
        }

        private static string InstallerName(Version version)
        {
            if (OperatingSystem.IsMacOS())
            {
                // Prefer the native build even when the current tracker runs under Rosetta.
                string architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
                return "SimplicateTimeTracker-" + version.ToString(3) + "-osx-" + architecture + ".dmg";
            }
            return "SimplicateTimeTracker-Setup-" + version.ToString(3) + ".exe";
        }

        private static string InstallerUrl(Version version)
        {
            return "https://github.com/" + Repository + "/releases/download/v" + version.ToString(3) + "/" + InstallerName(version);
        }

        private static InvalidOperationException UnreadableRelease()
        {
            return new InvalidOperationException("GitHub did not provide readable metadata for a stable tracker release.");
        }

        private static InvalidOperationException UnverifiedInstaller()
        {
            return new InvalidOperationException("The GitHub installer was missing or could not be verified.");
        }
    }
}
