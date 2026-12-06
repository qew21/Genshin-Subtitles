using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace GI_Subtitles.Common
{
    /// <summary>
    /// Discovers Zenless main and overwrite TextMaps from the selected language
    /// instead of assuming that the primary filename is the complete language pack.
    /// </summary>
    public static class ZenlessTextMapSource
    {
        private const int PageSize = 50;
        private static readonly Regex TextMapFilePattern = new Regex(
            @"^TextMap(?<language>_[A-Za-z]{2,3})?(?<layer>Overwrite)?(?:_(?<part>\d+))?TemplateTb\.json$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed class Candidate
        {
            public string Name { get; set; }
            public string Path { get; set; }
            public int? PartIndex { get; set; }
            public Uri Uri { get; set; }
        }

        public static async Task<TextMapDownloadPlan> DiscoverAsync(
            HttpClient client,
            Uri fileListUri,
            string fileUrlTemplate,
            string mappedLanguage,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (fileListUri == null) throw new ArgumentNullException(nameof(fileListUri));
            if (string.IsNullOrWhiteSpace(fileUrlTemplate) ||
                !fileUrlTemplate.Contains("{Path}"))
            {
                throw new ArgumentException("A raw file URL template containing {Path} is required.",
                    nameof(fileUrlTemplate));
            }

            string languageSuffix = NormalizeLanguageSuffix(mappedLanguage);
            string language = languageSuffix.Length == 0 ? "CHS" : languageSuffix.Substring(1);
            List<JObject> entries = await ReadDirectoryEntriesAsync(
                client, fileListUri, cancellationToken).ConfigureAwait(false);
            var main = new List<Candidate>();
            var overwrite = new List<Candidate>();

            foreach (JObject entry in entries)
            {
                if (!string.Equals(entry.Value<string>("type"), "file", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string name = entry.Value<string>("name");
                string path = entry.Value<string>("path");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path) ||
                    !IsTextMapPath(path, name))
                {
                    continue;
                }

                Match match = TextMapFilePattern.Match(name);
                if (!match.Success)
                {
                    continue;
                }

                string fileLanguage = match.Groups["language"].Value;
                if (!string.Equals(fileLanguage, languageSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int? partIndex = null;
                if (match.Groups["part"].Success)
                {
                    if (!int.TryParse(match.Groups["part"].Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int parsedIndex) || parsedIndex < 0)
                    {
                        throw new InvalidOperationException(
                            $"The Zenless TextMap part index is invalid: {name}.");
                    }
                    partIndex = parsedIndex;
                }

                string escapedPath = string.Join("/", path
                    .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(Uri.EscapeDataString));
                string url = fileUrlTemplate.Replace("{Path}", escapedPath);
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
                {
                    throw new InvalidOperationException(
                        $"The URL for Zenless TextMap file '{name}' is invalid.");
                }

                var candidate = new Candidate
                {
                    Name = name,
                    Path = path,
                    PartIndex = partIndex,
                    Uri = uri
                };
                if (match.Groups["layer"].Success)
                {
                    overwrite.Add(candidate);
                }
                else
                {
                    main.Add(candidate);
                }
            }

            IReadOnlyList<Uri> mainFiles = SelectFiles(main, "main TextMap", language);
            // Overwrite maps are part of the current Zenless catalog contract. If one
            // disappears, stop the update visibly instead of silently shrinking coverage.
            IReadOnlyList<Uri> overwriteFiles = SelectFiles(overwrite, "overwrite TextMap", language);
            return new TextMapDownloadPlan
            {
                MainFiles = mainFiles,
                OverlayFiles = overwriteFiles,
                MediumFiles = Array.Empty<Uri>()
            };
        }

        private static async Task<List<JObject>> ReadDirectoryEntriesAsync(
            HttpClient client,
            Uri fileListUri,
            CancellationToken cancellationToken)
        {
            var result = new List<JObject>();
            var requestedPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var requestedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int page = 1; ; page++)
            {
                Uri pageUri = AddPage(fileListUri, page);
                if (!requestedPages.Add(pageUri.AbsoluteUri))
                {
                    throw new InvalidOperationException("The Zenless repository returned a repeated page.");
                }

                using (var request = new HttpRequestMessage(HttpMethod.Get, pageUri))
                using (HttpResponseMessage response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    JArray entries = JArray.Parse(json);
                    List<JObject> pageEntries = entries.OfType<JObject>().ToList();
                    foreach (JObject entry in pageEntries)
                    {
                        string path = entry.Value<string>("path");
                        if (!string.IsNullOrWhiteSpace(path) && !requestedPaths.Add(path))
                        {
                            throw new InvalidOperationException(
                                $"The Zenless repository returned a duplicate TextMap path: {path}.");
                        }
                    }
                    result.AddRange(pageEntries);
                    if (pageEntries.Count < PageSize)
                    {
                        break;
                    }
                }
            }

            return result;
        }

        private static Uri AddPage(Uri baseUri, int page)
        {
            var builder = new UriBuilder(baseUri);
            List<string> parameters = builder.Query
                .TrimStart('?')
                .Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(parameter =>
                    !parameter.StartsWith("page=", StringComparison.OrdinalIgnoreCase) &&
                    !parameter.StartsWith("limit=", StringComparison.OrdinalIgnoreCase))
                .ToList();
            parameters.Add("limit=" + PageSize.ToString(CultureInfo.InvariantCulture));
            parameters.Add("page=" + page.ToString(CultureInfo.InvariantCulture));
            builder.Query = string.Join("&", parameters);
            return builder.Uri;
        }

        private static bool IsTextMapPath(string path, string name)
        {
            string[] segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            return segments.Length == 2 &&
                   string.Equals(segments[0], "TextMap", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(segments[1], name, StringComparison.OrdinalIgnoreCase) &&
                   segments.All(segment => segment != "." && segment != "..");
        }

        private static string NormalizeLanguageSuffix(string mappedLanguage)
        {
            string suffix = (mappedLanguage ?? string.Empty).Trim();
            if (string.Equals(suffix, "CHS", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(suffix, "CN", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            if (suffix.EndsWith("Overwrite", StringComparison.OrdinalIgnoreCase))
            {
                suffix = suffix.Substring(0, suffix.Length - "Overwrite".Length);
            }
            if (suffix.Length == 0)
            {
                return string.Empty;
            }
            if (suffix[0] != '_')
            {
                suffix = "_" + suffix;
            }
            if (!Regex.IsMatch(suffix, @"^_[A-Za-z]{2,3}$", RegexOptions.CultureInvariant))
            {
                throw new ArgumentException(
                    $"The mapped Zenless language suffix is invalid: {mappedLanguage}", nameof(mappedLanguage));
            }
            return suffix;
        }

        private static IReadOnlyList<Uri> SelectFiles(
            IEnumerable<Candidate> candidates,
            string resourceName,
            string language)
        {
            return TextMapFileSetSelector.SelectCompleteFileSet(
                    candidates, candidate => candidate.PartIndex, resourceName, language)
                .Select(candidate => candidate.Uri)
                .ToList()
                .AsReadOnly();
        }
    }
}
