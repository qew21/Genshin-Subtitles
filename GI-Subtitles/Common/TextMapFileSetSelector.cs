using System;
using System.Collections.Generic;
using System.Linq;

namespace GI_Subtitles.Common
{
    /// <summary>
    /// Selects a single resource or a complete zero-based set of numbered parts.
    /// Numbered parts take precedence over a stale unsplit file in the same catalog.
    /// </summary>
    public static class TextMapFileSetSelector
    {
        public static IReadOnlyList<T> SelectCompleteFileSet<T>(
            IEnumerable<T> candidates,
            Func<T, int?> getPartIndex,
            string resourceName,
            string language,
            bool required = true)
        {
            if (candidates == null) throw new ArgumentNullException(nameof(candidates));
            if (getPartIndex == null) throw new ArgumentNullException(nameof(getPartIndex));
            if (string.IsNullOrWhiteSpace(resourceName))
            {
                throw new ArgumentException("A TextMap resource name is required.", nameof(resourceName));
            }
            if (string.IsNullOrWhiteSpace(language))
            {
                throw new ArgumentException("A language code is required.", nameof(language));
            }

            var indexed = candidates
                .Select(candidate => new { Candidate = candidate, PartIndex = getPartIndex(candidate) })
                .ToList();
            List<T> parts = indexed
                .Where(item => item.PartIndex.HasValue)
                .OrderBy(item => item.PartIndex.Value)
                .Select(item => item.Candidate)
                .ToList();

            if (parts.Count > 0)
            {
                for (int index = 0; index < parts.Count; index++)
                {
                    if (getPartIndex(parts[index]).Value != index)
                    {
                        throw new InvalidOperationException(
                            $"The {resourceName} parts for {language} are incomplete or duplicated.");
                    }
                }

                return parts.AsReadOnly();
            }

            List<T> singleFiles = indexed
                .Where(item => !item.PartIndex.HasValue)
                .Select(item => item.Candidate)
                .ToList();
            if (singleFiles.Count == 1)
            {
                return singleFiles.AsReadOnly();
            }
            if (singleFiles.Count > 1)
            {
                throw new InvalidOperationException(
                    $"The {resourceName} files for {language} are ambiguous.");
            }
            if (!required)
            {
                return Array.Empty<T>();
            }

            throw new InvalidOperationException(
                $"No {resourceName} files were found for {language}.");
        }
    }
}
