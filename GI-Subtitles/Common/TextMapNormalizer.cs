using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GI_Subtitles.Common
{
    /// <summary>
    /// Normalizes upstream TextMap formats to the string dictionary consumed by the app.
    /// </summary>
    public static class TextMapNormalizer
    {
        // Check the effective data as well as the file size. Normalization and
        // merging validate the complete format, but an empty {} or [] is valid
        // JSON and must never replace a working pack.
        internal static void RequireText(string path)
        {
            if (!TextIds(path).Any())
                throw new InvalidDataException($"No text records in downloaded language pack: {Path.GetFileName(path)}");
        }

        // The maps are normally in the same order. Stop on the first shared
        // non-blank entry instead of deserializing two complete packs.
        internal static bool HaveCommonText(string first, string second)
        {
            using var left = TextIds(first).GetEnumerator();
            using var right = TextIds(second).GetEnumerator();
            var leftIds = new HashSet<string>(StringComparer.Ordinal);
            var rightIds = new HashSet<string>(StringComparer.Ordinal);
            bool moreLeft, moreRight;
            do
            {
                moreLeft = left.MoveNext();
                if (moreLeft)
                {
                    if (rightIds.Contains(left.Current)) return true;
                    leftIds.Add(left.Current);
                }
                moreRight = right.MoveNext();
                if (moreRight)
                {
                    if (leftIds.Contains(right.Current)) return true;
                    rightIds.Add(right.Current);
                }
            } while (moreLeft || moreRight);
            return false;
        }

        private static IEnumerable<string> TextIds(string path)
        {
            using var stream = File.OpenText(path);
            using var reader = new JsonTextReader(stream) { DateParseHandling = DateParseHandling.None };
            if (reader.Read())
            {
                bool array = reader.TokenType == JsonToken.StartArray;
                if (array || reader.TokenType == JsonToken.StartObject)
                {
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonToken.Comment) continue;
                        if (array && reader.TokenType == JsonToken.StartObject)
                        {
                            var entry = JObject.Load(reader);
                            if (!string.IsNullOrWhiteSpace(entry["Content"]?.Value<string>()) &&
                                !string.IsNullOrWhiteSpace(entry["Id"]?.Value<string>()))
                                yield return entry["Id"].Value<string>();
                        }
                        else if (!array && reader.TokenType == JsonToken.PropertyName)
                        {
                            string id = (string)reader.Value;
                            while (reader.Read() && reader.TokenType == JsonToken.Comment) { }
                            if (reader.TokenType == JsonToken.String && !string.IsNullOrWhiteSpace((string)reader.Value)
                                && !string.IsNullOrWhiteSpace(id)) yield return id;
                        }
                        else break;
                    }
                }
            }
        }

        /// <summary>
        /// Converts an array of { Id, Content } objects to a JSON object in place.
        /// Existing JSON objects are left unchanged for compatibility with legacy and custom sources.
        /// </summary>
        public static bool NormalizeIdContentArrayFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                throw new ArgumentException("A TextMap file path is required.", nameof(filePath));
            }

            string normalizedPath = filePath + ".normalized";
            if (File.Exists(normalizedPath))
            {
                File.Delete(normalizedPath);
            }

            try
            {
                using (var inputStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var streamReader = new StreamReader(inputStream, Encoding.UTF8, true, 8192))
                using (var jsonReader = new JsonTextReader(streamReader) { DateParseHandling = DateParseHandling.None })
                {
                    if (!jsonReader.Read())
                    {
                        throw new InvalidDataException("The downloaded TextMap is empty.");
                    }

                    if (jsonReader.TokenType == JsonToken.StartObject)
                    {
                        var ids = new HashSet<string>(StringComparer.Ordinal);
                        ReadObjectRecords(jsonReader, (id, content) =>
                        {
                            if (!ids.Add(id))
                            {
                                throw new InvalidDataException($"Duplicate TextMap Id: {id}");
                            }
                        });
                        return false;
                    }

                    if (jsonReader.TokenType != JsonToken.StartArray)
                    {
                        throw new InvalidDataException(
                            $"Unsupported TextMap root token: {jsonReader.TokenType}.");
                    }

                    using (var outputStream = new FileStream(normalizedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var streamWriter = new StreamWriter(outputStream, new UTF8Encoding(false), 8192))
                    using (var jsonWriter = new JsonTextWriter(streamWriter) { Formatting = Formatting.None })
                    {
                        var ids = new HashSet<string>(StringComparer.Ordinal);
                        jsonWriter.WriteStartObject();

                        while (jsonReader.Read())
                        {
                            if (jsonReader.TokenType == JsonToken.EndArray)
                            {
                                break;
                            }

                            if (jsonReader.TokenType == JsonToken.Comment)
                            {
                                continue;
                            }

                            if (jsonReader.TokenType != JsonToken.StartObject)
                            {
                                throw new InvalidDataException(
                                    $"Expected a TextMap record but found {jsonReader.TokenType}.");
                            }

                            JObject record = JObject.Load(jsonReader);
                            JToken idToken = record["Id"];
                            JToken contentToken = record["Content"];
                            if (idToken?.Type != JTokenType.String ||
                                string.IsNullOrEmpty(idToken.Value<string>()))
                            {
                                throw new InvalidDataException("A TextMap record has a missing or invalid Id.");
                            }
                            if (contentToken?.Type != JTokenType.String)
                            {
                                throw new InvalidDataException(
                                    $"TextMap record '{idToken.Value<string>()}' has missing or invalid Content.");
                            }

                            string id = idToken.Value<string>();
                            if (!ids.Add(id))
                            {
                                throw new InvalidDataException($"Duplicate TextMap Id: {id}");
                            }

                            jsonWriter.WritePropertyName(id);
                            jsonWriter.WriteValue(contentToken.Value<string>());
                        }

                        if (jsonReader.TokenType != JsonToken.EndArray)
                        {
                            throw new InvalidDataException("The TextMap array is incomplete.");
                        }

                        ReadEndOfDocument(jsonReader);
                        jsonWriter.WriteEndObject();
                    }
                }

                File.Delete(filePath);
                File.Move(normalizedPath, filePath);
                return true;
            }
            finally
            {
                if (File.Exists(normalizedPath))
                {
                    File.Delete(normalizedPath);
                }
            }
        }

        /// <summary>
        /// Merges a primary TextMap and ordered overlay TextMaps into the primary file.
        /// Later files replace earlier values with the same Id, matching the upstream
        /// Wuthering repository's patch semantics.
        /// </summary>
        public static void MergeIdContentArrayFiles(
            string primaryFilePath,
            IEnumerable<string> overlayFilePaths) =>
            MergeIdContentArrayFiles(primaryFilePath, overlayFilePaths, allowEmptyPatches: false);

        internal static void MergeIdContentArrayFiles(
            string primaryFilePath,
            IEnumerable<string> overlayFilePaths,
            bool allowEmptyPatches,
            IReadOnlyList<int> expectedCounts = null)
        {
            if (string.IsNullOrEmpty(primaryFilePath))
            {
                throw new ArgumentException("A primary TextMap file path is required.", nameof(primaryFilePath));
            }

            string[] overlays = (overlayFilePaths ?? Enumerable.Empty<string>()).ToArray();
            if (expectedCounts != null && expectedCounts.Count != overlays.Length + 1)
                throw new InvalidDataException("The downloaded TextMap file set does not match its manifest.");

            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            // Endfield partitions a single ID space. Its counts include empty
            // strings, and repeated IDs across chunks would shrink the total.
            void ReadPart(string path, int index)
            {
                int start = merged.Count;
                ReadIntoDictionary(path, merged, overwriteExisting: index > 0 && expectedCounts == null,
                    requireText: index == 0 || !allowEmptyPatches);
                int actual = merged.Count - start;
                if (expectedCounts != null && actual != expectedCounts[index])
                    throw new InvalidDataException($"TextMap entry count mismatch in {Path.GetFileName(path)}: " +
                        $"expected {expectedCounts[index]}, received {actual}.");
            }
            ReadPart(primaryFilePath, 0);
            for (int i = 0; i < overlays.Length; i++) ReadPart(overlays[i], i + 1);

            string mergedPath = primaryFilePath + ".normalized";
            if (File.Exists(mergedPath)) File.Delete(mergedPath);
            try
            {
                using (var outputStream = new FileStream(
                    mergedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var streamWriter = new StreamWriter(
                    outputStream, new UTF8Encoding(false), 8192))
                using (var jsonWriter = new JsonTextWriter(streamWriter) { Formatting = Formatting.None })
                {
                    jsonWriter.WriteStartObject();
                    foreach (KeyValuePair<string, string> item in merged)
                    {
                        jsonWriter.WritePropertyName(item.Key);
                        jsonWriter.WriteValue(item.Value);
                    }
                    jsonWriter.WriteEndObject();
                }

                File.Delete(primaryFilePath);
                File.Move(mergedPath, primaryFilePath);
            }
            finally
            {
                if (File.Exists(mergedPath)) File.Delete(mergedPath);
            }
        }

        private static void ReadIntoDictionary(
            string filePath,
            IDictionary<string, string> destination,
            bool overwriteExisting,
            bool requireText)
        {
            // Count usable text in this file while parsing it. A later shard
            // may replace existing IDs without increasing the dictionary size.
            var ids = overwriteExisting ? new HashSet<string>(StringComparer.Ordinal) : null;
            bool hasText = false;
            void Store(string id, string content)
            {
                // Overlays may supersede an earlier file, never another record
                // from the same file. The primary map already tracks its IDs.
                if (ids != null ? !ids.Add(id) : destination.ContainsKey(id))
                    throw new InvalidDataException($"Duplicate TextMap Id in {Path.GetFileName(filePath)}: {id}");
                destination[id] = content;
                if (!hasText) hasText = !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(content);
            }

            using (var inputStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var streamReader = new StreamReader(inputStream, Encoding.UTF8, true, 8192))
            using (var jsonReader = new JsonTextReader(streamReader) { DateParseHandling = DateParseHandling.None })
            {
                if (!jsonReader.Read())
                {
                    throw new InvalidDataException($"The TextMap is empty: {filePath}");
                }

                if (jsonReader.TokenType == JsonToken.StartArray)
                {
                    while (jsonReader.Read() && jsonReader.TokenType != JsonToken.EndArray)
                    {
                        if (jsonReader.TokenType == JsonToken.Comment) continue;
                        if (jsonReader.TokenType != JsonToken.StartObject)
                        {
                            throw new InvalidDataException(
                                $"Expected a TextMap record but found {jsonReader.TokenType}.");
                        }

                        JObject record = JObject.Load(jsonReader);
                        string id = record["Id"]?.Value<string>();
                        var content = record["Content"];
                        ValidateRecord(id, content?.Type == JTokenType.String);
                        Store(id, content.Value<string>());
                    }

                    if (jsonReader.TokenType != JsonToken.EndArray)
                    {
                        throw new InvalidDataException("The TextMap array is incomplete.");
                    }
                    ReadEndOfDocument(jsonReader);
                }
                else if (jsonReader.TokenType == JsonToken.StartObject)
                {
                    ReadObjectRecords(jsonReader, Store);
                }
                else
                {
                    throw new InvalidDataException($"Unsupported TextMap root token: {jsonReader.TokenType}.");
                }
                if (!hasText && (requireText || ids?.Count > 0))
                    throw new InvalidDataException($"No usable text records in TextMap file: {Path.GetFileName(filePath)}");
            }
        }

        private static void ReadObjectRecords(JsonTextReader reader, Action<string, string> onRecord)
        {
            while (reader.Read() && reader.TokenType != JsonToken.EndObject)
            {
                if (reader.TokenType == JsonToken.Comment) continue;
                if (reader.TokenType != JsonToken.PropertyName)
                {
                    throw new InvalidDataException($"Expected a TextMap property but found {reader.TokenType}.");
                }

                string id = (string)reader.Value;
                do
                {
                    if (!reader.Read()) throw new InvalidDataException("The TextMap object is incomplete.");
                } while (reader.TokenType == JsonToken.Comment);

                ValidateRecord(id, reader.TokenType == JsonToken.String);
                onRecord(id, (string)reader.Value);
            }

            if (reader.TokenType != JsonToken.EndObject)
            {
                throw new InvalidDataException("The TextMap object is incomplete.");
            }
            ReadEndOfDocument(reader);
        }

        private static void ReadEndOfDocument(JsonTextReader reader)
        {
            while (reader.Read())
            {
                if (reader.TokenType != JsonToken.Comment)
                {
                    throw new InvalidDataException("Unexpected content after the TextMap.");
                }
            }
        }

        private static void ValidateRecord(string id, bool hasStringContent)
        {
            if (string.IsNullOrEmpty(id))
            {
                throw new InvalidDataException("A TextMap record has a missing or invalid Id.");
            }
            if (!hasStringContent)
            {
                throw new InvalidDataException($"TextMap record '{id}' has missing or invalid Content.");
            }
        }

    }
}
