using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace GI_Subtitles.Common
{
    public static class EndfieldTextMapSource
    {
        public static bool TryCreateManifestUri(Uri firstChunkUri, out Uri manifestUri)
        {
            manifestUri = null;
            if (!TryParseSourceUri(firstChunkUri, out Uri sourceRoot, out _))
            {
                return false;
            }

            manifestUri = new Uri(sourceRoot, "manifest.json");
            return true;
        }

        public static IReadOnlyList<Uri> ParseChunkUris(Uri firstChunkUri, string manifestJson) =>
            ParseChunkUris(firstChunkUri, manifestJson, out _);

        internal static IReadOnlyList<Uri> ParseChunkUris(
            Uri firstChunkUri, string manifestJson, out IReadOnlyList<int> expectedCounts)
        {
            if (!TryParseSourceUri(firstChunkUri, out Uri sourceRoot, out string locale))
            {
                throw new InvalidOperationException("The Endfield TextMap URL has an unexpected format.");
            }
            if (string.IsNullOrWhiteSpace(manifestJson))
            {
                throw new ArgumentException("The Endfield manifest is empty.", nameof(manifestJson));
            }

            JObject manifest = JObject.Parse(manifestJson);
            JObject localeManifest = manifest["locales"]?[locale] as JObject;
            JArray chunks = localeManifest?["chunks"] as JArray;
            if (chunks == null || chunks.Count == 0)
            {
                throw new InvalidOperationException(
                    $"The Endfield manifest does not contain chunks for locale '{locale}'.");
            }

            if (localeManifest["entryCount"] != null && localeManifest["entryCount"].Type != JTokenType.Integer)
                throw new InvalidOperationException("The Endfield manifest contains an invalid entry count.");
            int? expectedEntries = localeManifest.Value<int?>("entryCount");
            long listedEntries = 0;
            var chunkUris = new List<Uri>();
            var counts = new List<int>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken item in chunks)
            {
                if (!(item is JObject chunk) || chunk["count"]?.Type != JTokenType.Integer)
                    throw new InvalidOperationException("The Endfield manifest contains an invalid chunk.");
                string relativePath = chunk.Value<string>("file");
                int count = chunk.Value<int>("count");
                if (string.IsNullOrWhiteSpace(relativePath) || count <= 0)
                {
                    throw new InvalidOperationException("The Endfield manifest contains an invalid chunk.");
                }

                string[] relativeSegments = relativePath
                    .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (relativeSegments.Length != 2 ||
                    !string.Equals(relativeSegments[0], locale, StringComparison.Ordinal) ||
                    relativeSegments.Any(segment => segment == "." || segment == "..") ||
                    !relativeSegments[1].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"The Endfield manifest contains an unsafe chunk path: {relativePath}");
                }

                if (!paths.Add(relativeSegments[1]))
                    throw new InvalidOperationException($"Duplicate Endfield chunk: {relativePath}");
                listedEntries += count;
                counts.Add(count);
                chunkUris.Add(new Uri(sourceRoot, string.Join(
                    "/", relativeSegments.Select(Uri.EscapeDataString))));
            }

            if (expectedEntries.HasValue && listedEntries != expectedEntries.Value)
            {
                throw new InvalidOperationException(
                    $"Endfield manifest entry count mismatch for '{locale}': " +
                    $"expected {expectedEntries}, listed {listedEntries}.");
            }
            if (!chunkUris.Any(uri => string.Equals(
                uri.AbsoluteUri, firstChunkUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "The Endfield manifest does not contain the configured first chunk.");
            }

            expectedCounts = counts;
            return chunkUris;
        }

        private static bool TryParseSourceUri(
            Uri sourceUri,
            out Uri sourceRoot,
            out string locale)
        {
            sourceRoot = null;
            locale = null;
            if (sourceUri == null || !sourceUri.IsAbsoluteUri ||
                sourceUri.Scheme != Uri.UriSchemeHttps || !sourceUri.IsDefaultPort ||
                !string.IsNullOrEmpty(sourceUri.UserInfo) ||
                !string.IsNullOrEmpty(sourceUri.Query) || !string.IsNullOrEmpty(sourceUri.Fragment) ||
                !string.Equals(sourceUri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var segments = sourceUri.AbsolutePath
                .Split(new[] { '/' }, StringSplitOptions.None);
            if (segments.Length < 6 ||
                !string.Equals(segments[1], "cmyyx", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(segments[segments.Length - 1], "000.json", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Keep recognizing the former layout without rewriting any custom URL.
            bool isLegacyLayout = segments.Length == 8 &&
                string.Equals(segments[2], "cep", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segments[4], "public", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segments[5], "game-i18n", StringComparison.OrdinalIgnoreCase);
            bool isAssetsLayout = segments.Length == 6 &&
                string.Equals(segments[2], "cep-assets", StringComparison.OrdinalIgnoreCase);
            if (!isLegacyLayout && !isAssetsLayout)
            {
                return false;
            }

            locale = Uri.UnescapeDataString(segments[segments.Length - 2]);
            if (string.IsNullOrEmpty(segments[3]) || string.IsNullOrEmpty(locale))
            {
                return false;
            }

            sourceRoot = new Uri(sourceUri, "../");
            return true;
        }
    }
}
