using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CodexToolsHost.Updates
{
    internal sealed class R02ReleaseAsset
    {
        internal const string Name = "CodexToolsHost-R02.exe";
        internal readonly Uri Url;
        internal readonly string Sha256;
        internal readonly long Size;

        private R02ReleaseAsset(Uri url, string sha256, long size)
        {
            Url = url;
            Sha256 = sha256;
            Size = size;
        }

        internal static R02ReleaseAsset FromRelease(IDictionary<string, object> release, Uri page, string tag)
        {
            object field;
            if (!release.TryGetValue("assets", out field)) return null;
            var list = field as object[];
            if (list == null) return null;
            string repository = page.AbsolutePath.Substring(0, page.AbsolutePath.IndexOf("/releases/", StringComparison.OrdinalIgnoreCase));
            string path = repository + "/releases/download/" + tag + "/" + Name;
            R02ReleaseAsset match = null;
            foreach (var item in list)
            {
                var asset = item as IDictionary<string, object>;
                object name, url, digest, size;
                if (asset == null || !asset.TryGetValue("name", out name) || (name as string) != Name) continue;
                if (match != null || !asset.TryGetValue("browser_download_url", out url) ||
                    !asset.TryGetValue("digest", out digest) || !asset.TryGetValue("size", out size))
                    return null;
                Uri candidate;
                string hash = digest as string;
                long count = size is int ? (int)size : size is long ? (long)size : 0;
                if (hash == null || !Regex.IsMatch(hash, @"\Asha256:[0-9a-fA-F]{64}\z") ||
                    count <= 0 || count > 64L * 1024 * 1024 ||
                    !Uri.TryCreate(url as string, UriKind.Absolute, out candidate) ||
                    !Allowed(candidate) || candidate.Host != "github.com" || candidate.Query.Length != 0 ||
                    !string.Equals(Uri.UnescapeDataString(candidate.AbsolutePath), path, StringComparison.Ordinal))
                    return null;
                match = new R02ReleaseAsset(candidate, hash.Substring(7), count);
            }
            return match;
        }

        internal static bool Allowed(Uri uri)
        {
            return uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                uri.Fragment.Length == 0 && (uri.Host == "github.com" || uri.Host == "release-assets.githubusercontent.com");
        }
    }

    internal sealed class R02ReleaseDownload
    {
        private readonly string _directory;
        internal R02ReleaseDownload(string cache) { _directory = Path.Combine(cache, "downloads"); }

        public async Task<string> DownloadAsync(R02ReleaseAsset asset, string tag, CancellationToken token)
        {
            Directory.CreateDirectory(_directory);
            string destination = Path.Combine(_directory, "CodexToolsHost-R02-" + tag + ".exe");
            if (File.Exists(destination) && HasExpectedDigest(destination, asset)) return destination;
            var request = (HttpWebRequest)WebRequest.Create(asset.Url);
            request.UserAgent = "CodeXToolsHost-R02";
            request.MaximumAutomaticRedirections = 4;
            request.UseDefaultCredentials = false;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (deadline.Token.Register(request.Abort))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(2));
                using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                {
                    if (response.StatusCode != HttpStatusCode.OK || !R02ReleaseAsset.Allowed(response.ResponseUri))
                        throw new InvalidDataException("Unexpected download destination.");
                    using (Stream body = response.GetResponseStream())
                        await SaveVerifiedAsync(body, destination, asset, deadline.Token).ConfigureAwait(false);
                }
            }
            return destination;
        }

        internal static async Task SaveVerifiedAsync(Stream download, string destination,
            R02ReleaseAsset asset, CancellationToken token)
        {
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[64 * 1024];
                    long written = 0;
                    int count;
                    while ((count = await download.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                    {
                        written += count;
                        if (written > asset.Size) throw new InvalidDataException("Release asset exceeded advertised size.");
                        await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                    }
                }
                if (!HasExpectedDigest(temporary, asset)) throw new InvalidDataException("Release asset digest mismatch.");
                token.ThrowIfCancellationRequested();
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private static bool HasExpectedDigest(string path, R02ReleaseAsset asset)
        {
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return file.Length == asset.Size && string.Equals(asset.Sha256,
                    BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""), StringComparison.OrdinalIgnoreCase);
        }
    }
}
