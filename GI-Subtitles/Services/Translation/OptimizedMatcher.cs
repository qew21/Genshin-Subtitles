using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GI_Subtitles.Common;
using GI_Subtitles.Models;

namespace GI_Subtitles.Services.Translation
{
    /// <summary>
    /// Optimized text matcher for translation lookup
    /// </summary>
    public class OptimizedMatcher
    {
        private readonly Entry[] _entries;
        // Use long hash as key to avoid creating millions of string objects
        private readonly Dictionary<long, List<int>> _ngramIndex;
        private readonly int[] _shortKeysIndices;
        private readonly ILookup<int, int> _subtitlePrefixes;
        private readonly Dictionary<string, string> ContentDict;
        private const int MaxPrefixMatchLengthFactor = 2;

        public bool Loaded = false;
        public bool isEng = false;

        private readonly int _ngramSize;

        // FNV-1a hash constants for fast n-gram hashing
        private const ulong FNV_OFFSET_BASIS = 14695981039346656037UL;
        private const ulong FNV_PRIME = 1099511628211UL;

        internal struct Entry
        {
            public string NormalizedKey;
            public string OriginalKey;
            public string Value;
            public int Length;
        }

        internal static void ShareEqualText(ref Entry entry)
        {
            if (string.Equals(entry.NormalizedKey, entry.OriginalKey, StringComparison.Ordinal))
                entry.NormalizedKey = entry.OriginalKey;
            if (string.Equals(entry.Value, entry.OriginalKey, StringComparison.Ordinal))
                entry.Value = entry.OriginalKey;
            else if (string.Equals(entry.Value, entry.NormalizedKey, StringComparison.Ordinal))
                entry.Value = entry.NormalizedKey;
        }

        // Fast hash for n-gram to avoid Substring allocation
        private static long GetNgramHash(string s, int start, int length)
        {
            ulong hash = FNV_OFFSET_BASIS;
            for (int i = 0; i < length; i++)
            {
                hash ^= s[start + i];
                hash *= FNV_PRIME;
            }
            return (long)hash;
        }

        public OptimizedMatcher(Dictionary<string, string> voiceContentDict, string inputLanguage)
        {
            isEng = inputLanguage == "EN";
            ContentDict = voiceContentDict;

            // EN: 4-gram is crucial for performance (reduces candidates)
            // CN: 2-gram is sufficient
            _ngramSize = isEng ? 4 : 2;

            int count = voiceContentDict.Count;
            _entries = new Entry[count];
            _ngramIndex = new Dictionary<long, List<int>>(count * (isEng ? 4 : 2));
            var shortKeysList = new List<int>();

            int index = 0;
            var distinctHashes = new HashSet<long>();
            foreach (var kvp in voiceContentDict)
            {
                string normKey = NormalizeInput(kvp.Key, isEng);

                _entries[index] = new Entry
                {
                    NormalizedKey = normKey,
                    OriginalKey = kvp.Key,
                    Value = kvp.Value,
                    Length = normKey.Length
                };
                ShareEqualText(ref _entries[index]);

                if (normKey.Length < _ngramSize)
                {
                    shortKeysList.Add(index);
                }
                else
                {
                    // Use hash to deduplicate, avoid creating string objects
                    distinctHashes.Clear();
                    for (int i = 0; i <= normKey.Length - _ngramSize; i++)
                    {
                        long hash = GetNgramHash(normKey, i, _ngramSize);
                        if (distinctHashes.Add(hash))
                        {
                            if (!_ngramIndex.TryGetValue(hash, out var list))
                            {
                                list = new List<int>();
                                _ngramIndex[hash] = list;
                            }
                            list.Add(index);
                        }
                    }
                }
                index++;
            }
            // Release duplicate values and spare posting capacity after the immutable index is built.
            foreach (var entry in _entries) voiceContentDict[entry.OriginalKey] = entry.Value;
            foreach (var postings in _ngramIndex.Values) postings.TrimExcess();
            _ngramIndex = new Dictionary<long, List<int>>(_ngramIndex);
            _shortKeysIndices = shortKeysList.ToArray();
            _subtitlePrefixes = IndexSubtitlePrefixes();
            Loaded = true;
        }

        internal OptimizedMatcher(
            Dictionary<string, string> contentDict,
            Entry[] entries,
            Dictionary<long, List<int>> ngramIndex,
            int[] shortKeysIndices,
            bool isEnglish,
            int ngramSize)
        {
            ContentDict = contentDict ?? throw new ArgumentNullException(nameof(contentDict));
            _entries = entries ?? throw new ArgumentNullException(nameof(entries));
            _ngramIndex = ngramIndex ?? throw new ArgumentNullException(nameof(ngramIndex));
            _shortKeysIndices = shortKeysIndices ?? throw new ArgumentNullException(nameof(shortKeysIndices));
            isEng = isEnglish;
            _ngramSize = ngramSize;
            _subtitlePrefixes = IndexSubtitlePrefixes();
            Loaded = true;
        }

        internal Entry[] Entries => _entries;
        internal Dictionary<long, List<int>> NgramIndex => _ngramIndex;
        internal int[] ShortKeysIndices => _shortKeysIndices;
        internal Dictionary<string, string> ContentDictionary => ContentDict;
        internal int NgramSize => _ngramSize;

        internal static string SubtitleLetters(string text)
        {
            var letters = new StringBuilder(text.Length);
            foreach (char c in text.Normalize(NormalizationForm.FormKC))
                if (char.IsLetterOrDigit(c)) letters.Append(char.ToUpperInvariant(c));
            return letters.ToString();
        }

        // Given a settled, imperfect OCR line, align its end to the source
        // before testing uniqueness. An inserted glyph must not count as
        // evidence for the first unseen character of a branching sentence.
        internal static int AlignSubtitlePrefix(string visible, string source, out int distance)
        {
            int common = 0;
            while (common < visible.Length && common < source.Length && visible[common] == source[common])
                common++;
            int remaining = visible.Length - common;
            int[] edits = new int[remaining + 1];
            for (int i = 0; i <= remaining; i++) edits[i] = i;
            distance = remaining;
            int best = common;
            for (int j = common; j < source.Length && j - visible.Length < distance; j++)
            {
                int diagonal = edits[0]++;
                for (int i = 1; i <= remaining; i++)
                {
                    int old = edits[i];
                    edits[i] = Math.Min(Math.Min(old, edits[i - 1]) + 1,
                        diagonal + (visible[common + i - 1] == source[j] ? 0 : 1));
                    diagonal = old;
                }
                if (edits[remaining] < distance)
                {
                    distance = edits[remaining];
                    best = j + 1;
                }
            }
            return best;
        }

        // The ordinary search index keeps Chinese punctuation. A gram spanning
        // a missing comma could therefore hide the other branch. Index just
        // the first significant letters of each line, also on cache loads.
        private ILookup<int, int> IndexSubtitlePrefixes() =>
            Enumerable.Range(0, _entries.Length).ToLookup(i =>
                SubtitleBucket(_entries[i].OriginalKey.Normalize(NormalizationForm.FormKC)));

        private int SubtitleBucket(string normalized)
        {
            int hash = 0, count = 0;
            foreach (char c in normalized)
            {
                if (!char.IsLetterOrDigit(c)) continue;
                hash = unchecked(hash * 397 + char.ToUpperInvariant(c));
                if (++count == _ngramSize) break;
            }
            return hash & 0x3fff; // Bound bucket count, then verify the complete prefix below.
        }

        internal bool HasUniqueSubtitlePrefix(string prefix, string matchedKey)
        {
            if (prefix.Length < _ngramSize) return false;
            foreach (int id in _subtitlePrefixes[SubtitleBucket(prefix)])
            {
                string candidate = _entries[id].OriginalKey;
                if (string.Equals(candidate, matchedKey, StringComparison.Ordinal)) continue;
                int index = 0;
                foreach (char c in candidate.Normalize(NormalizationForm.FormKC))
                {
                    if (!char.IsLetterOrDigit(c)) continue;
                    if (char.ToUpperInvariant(c) != prefix[index]) break;
                    if (++index == prefix.Length) return false;
                }
            }
            return true;
        }

        private static string ChoiceText(string normalized, bool keepPunctuation = false)
        {
            var text = new StringBuilder(normalized.Length);
            for (int i = 0; i < normalized.Length; i++)
            {
                char c = normalized[i];
                if (char.IsWhiteSpace(c)) continue;
                // Do not collapse signed values, percentages or decimals into
                // a different answer when dropping sentence punctuation.
                if (!keepPunctuation && char.IsPunctuation(c) && c != '-' && c != '%' &&
                    (i + 1 == normalized.Length || !char.IsDigit(normalized[i + 1]))) continue;
                text.Append(char.ToUpperInvariant(c));
            }
            return text.ToString();
        }

        // A button is a complete choice. The progressive subtitle matcher may
        // accept a prefix or even substitute a different short answer.
        internal string FindChoiceMatch(string input, out string key)
        {
            key = string.Empty;
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            if (ContentDict.TryGetValue(input, out string exact))
            {
                if (string.IsNullOrWhiteSpace(exact)) return string.Empty;
                key = input;
                return exact;
            }

            string normalized = input.Normalize(NormalizationForm.FormKC);
            string text = ChoiceText(normalized);
            if (text.Length == 0) return string.Empty;
            string full = ChoiceText(normalized, true);
            int shortLimit = isEng ? 8 : 5;
            int budget = text.Length <= shortLimit ? 0 : Math.Min(3, Math.Max(1, text.Length / 10));
            int bestId = -1, bestDistance = int.MaxValue;
            bool ambiguous = false;

            void Consider(int id)
            {
                if (id == bestId) return;
                var entry = _entries[id];
                string source = entry.OriginalKey.Normalize(NormalizationForm.FormKC);
                if (source.Length < text.Length) return;
                string candidate = ChoiceText(source);
                if (candidate.Length != text.Length) return;
                int distance = 0;
                // Only tolerate isolated substitutions in longer answers.
                // Insertions or deletions can flip the meaning of a choice.
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == candidate[i]) continue;
                    if (++distance > budget || distance > bestDistance ||
                        !char.IsLetter(text[i]) || !char.IsLetter(candidate[i])) return;
                }
                if (distance == 0 && ChoiceText(source, true) == full) distance = -1;
                if (distance < bestDistance)
                {
                    bestId = id;
                    bestDistance = distance;
                    ambiguous = false;
                }
                else if (distance == bestDistance) ambiguous = true;
            }

            // The prefix bucket covers punctuation, spacing and very short
            // choices. Use the existing postings for errors in the first word.
            foreach (int id in _subtitlePrefixes[SubtitleBucket(normalized)]) Consider(id);
            if (bestDistance > 0 && budget > 0)
                foreach (int id in FindDialogueCandidates(NormalizeInput(normalized, isEng))) Consider(id);

            if (bestId < 0 || ambiguous || string.IsNullOrWhiteSpace(_entries[bestId].Value))
                return string.Empty;
            key = _entries[bestId].OriginalKey;
            return _entries[bestId].Value;
        }

        public string FindClosestMatch(string input, out string Key)
        {
            string normInput = NormalizeInput(input, isEng);

            if (string.IsNullOrEmpty(normInput))
            {
                Key = "";
                return "";
            }

            int inputLen = normInput.Length;
            // Use HashSet to avoid processing same ID twice
            HashSet<int> candidates = new HashSet<int>();

            // --- Stage 1: Candidate Selection (Smart Pruning) ---

            if (inputLen < _ngramSize)
            {
                foreach (var id in _shortKeysIndices) candidates.Add(id);
            }
            else
            {
                // PRUNING STRATEGY:
                // If a gram maps to > 1000 IDs, it's a "stop word" (e.g. "the", "ing").
                // We skip these to avoid flooding the candidate list.
                // We rely on "rare" grams (e.g. "Hanu", "synopsis") to find the specific entry.

                int maxCandidatesPerGram = 2000; // Safe threshold
                bool foundRareGram = false;

                // For very long inputs, we can step to save hash lookups, but safely.
                int step = inputLen > 50 ? 2 : 1;

                for (int i = 0; i <= inputLen - _ngramSize; i += step)
                {
                    long hash = GetNgramHash(normInput, i, _ngramSize);
                    if (_ngramIndex.TryGetValue(hash, out var ids))
                    {
                        // Pruning: Skip very common grams
                        if (ids.Count > maxCandidatesPerGram) continue;

                        foundRareGram = true;
                        foreach (var id in ids)
                        {
                            candidates.Add(id);
                        }
                    }
                }

                // Fallback: If ALL grams were "common" (very rare case), we must search everything found
                if (!foundRareGram)
                {
                    for (int i = 0; i <= inputLen - _ngramSize; i += step)
                    {
                        long hash = GetNgramHash(normInput, i, _ngramSize);
                        if (_ngramIndex.TryGetValue(hash, out var ids))
                        {
                            foreach (var id in ids) candidates.Add(id);
                        }
                    }
                }

                // Always check short keys if input is short-ish, but for long inputs they are irrelevant
                if (inputLen < 10)
                {
                    foreach (var id in _shortKeysIndices) candidates.Add(id);
                }
            }

            if (candidates.Count == 0)
            {
                Key = "";
                return "";
            }

            // --- Stage 2: Exact Calculation ---

            int globalBestDistance = int.MaxValue;
            int bestIndex = -1;

            foreach (int id in candidates)
            {
                ref readonly var entry = ref _entries[id];
                int keyLen = entry.Length;

                int currentDistance;

                // Optimized Logic for Subtitles (Prefix Matching)
                if (keyLen >= inputLen)
                {
                    // OCR often sees only the first few characters while text is
                    // being typed, but a tiny fragment must not match an entire
                    // unrelated sentence just because it is a prefix.
                    if (keyLen > inputLen * MaxPrefixMatchLengthFactor)
                    {
                        continue;
                    }

                    // 1. FAST PATH: String StartsWith check
                    // If the Key starts EXACTLY with the Input (after normalization), distance is 0.
                    // This is O(1) compared to Levenshtein and covers 80% of perfect OCR cases.
                    if (entry.NormalizedKey.StartsWith(normInput, StringComparison.Ordinal))
                    {
                        currentDistance = 0;
                    }
                    else if (!isEng && inputLen > 10 && entry.NormalizedKey.Contains(normInput))
                    {
                        currentDistance = 0;
                    }
                    else
                    {
                        // 2. Fallback: Levenshtein on Prefix
                        // Only compare the relevant slice after the length guard above.
                        ReadOnlySpan<char> keySpan = entry.NormalizedKey.AsSpan().Slice(0, inputLen);
                        currentDistance = CalculateLevenshteinDistance(normInput.AsSpan(), keySpan, globalBestDistance);
                    }
                }
                else
                {
                    // Key is shorter than Input (Reverse containment)
                    // Pruning is safe here: if length diff > best so far, skip
                    if ((inputLen - keyLen) > globalBestDistance) continue;

                    if (normInput.StartsWith(entry.NormalizedKey, StringComparison.Ordinal))
                    {
                        currentDistance = inputLen - keyLen;
                    }
                    else
                    {
                        currentDistance = CalculateLevenshteinDistance(normInput.AsSpan(), entry.NormalizedKey.AsSpan(), globalBestDistance);
                    }
                }

                bool betterDistance = currentDistance < globalBestDistance;
                bool equallyGoodButShorter = currentDistance == globalBestDistance &&
                    (bestIndex < 0 || keyLen < _entries[bestIndex].Length);
                if (betterDistance || equallyGoodButShorter)
                {
                    globalBestDistance = currentDistance;
                    bestIndex = id;
                    // An exact normalized key is the shortest possible perfect
                    // match, so no later prefix candidate can be more specific.
                    if (currentDistance == 0 && keyLen == inputLen) break;
                }
            }

            // --- Stage 3: Verification ---

            if (bestIndex != -1)
            {
                // Dynamic Threshold: English needs more tolerance due to OCR noise
                double threshold = isEng ? Math.Max(5, inputLen * 0.4) : Math.Max(2, inputLen * 0.4);

                if (globalBestDistance <= threshold)
                {
                    Key = _entries[bestIndex].OriginalKey;
                    return _entries[bestIndex].Value;
                }
            }

            Key = "";
            return "";
        }

        /// <summary>
        /// Finds complete text-map lines containing the query. This is intended for
        /// user text search, where returning a short subtitle/OCR fragment is misleading.
        /// </summary>
        public List<KeyValuePair<string, string>> FindDialogueMatches(
            string input,
            int maxResults,
            out bool hasMore)
        {
            hasMore = false;
            if (string.IsNullOrWhiteSpace(input) || maxResults <= 0)
            {
                return new List<KeyValuePair<string, string>>();
            }

            string normalizedInput = NormalizeInput(input, isEng);
            if (normalizedInput.Length == 0)
            {
                return new List<KeyValuePair<string, string>>();
            }

            // Queries shorter than an indexed gram still need substring lookup.
            // Enumerate entries directly instead of allocating a full candidate set.
            IEnumerable<int> candidates = normalizedInput.Length < _ngramSize
                ? Enumerable.Range(0, _entries.Length)
                : FindDialogueCandidates(normalizedInput);
            int minimumDialogueLength = isEng ? 12 : 6;
            var comparer = Comparer<int>.Create((left, right) =>
            {
                ref readonly Entry leftEntry = ref _entries[left];
                ref readonly Entry rightEntry = ref _entries[right];
                bool leftExact = string.Equals(leftEntry.NormalizedKey, normalizedInput, StringComparison.Ordinal);
                bool rightExact = string.Equals(rightEntry.NormalizedKey, normalizedInput, StringComparison.Ordinal);

                if (leftExact != rightExact) return leftExact ? -1 : 1;
                int lengthOrder = leftEntry.Length.CompareTo(rightEntry.Length);
                return lengthOrder != 0
                    ? lengthOrder
                    : StringComparer.Ordinal.Compare(leftEntry.OriginalKey, rightEntry.OriginalKey);
            });
            var matches = new SortedSet<int>(comparer);
            foreach (int id in candidates)
            {
                ref readonly Entry entry = ref _entries[id];
                if (entry.NormalizedKey.IndexOf(normalizedInput, StringComparison.Ordinal) < 0 ||
                    (entry.Length < minimumDialogueLength && !HasSentencePunctuation(entry.OriginalKey)))
                {
                    continue;
                }

                // Keep only the best results, even when a short query matches a
                // large part of the map. Exact matches retain their first position.
                if (matches.Count == maxResults)
                {
                    hasMore = true;
                    if (comparer.Compare(id, matches.Max) >= 0) continue;
                    matches.Remove(matches.Max);
                }
                matches.Add(id);
            }

            var results = new List<KeyValuePair<string, string>>(matches.Count);
            foreach (int id in matches)
            {
                Entry entry = _entries[id];
                results.Add(new KeyValuePair<string, string>(entry.OriginalKey, entry.Value));
            }
            return results;
        }

        private HashSet<int> FindDialogueCandidates(string normalizedInput)
        {
            var candidates = new HashSet<int>();
            const int maxCandidatesPerGram = 2000;
            bool foundRareGram = false;
            int step = normalizedInput.Length > 50 ? 2 : 1;

            for (int i = 0; i <= normalizedInput.Length - _ngramSize; i += step)
            {
                long hash = GetNgramHash(normalizedInput, i, _ngramSize);
                if (!_ngramIndex.TryGetValue(hash, out List<int> ids) || ids.Count > maxCandidatesPerGram)
                {
                    continue;
                }

                foundRareGram = true;
                foreach (int id in ids)
                {
                    candidates.Add(id);
                }
            }

            if (!foundRareGram)
            {
                for (int i = 0; i <= normalizedInput.Length - _ngramSize; i += step)
                {
                    long hash = GetNgramHash(normalizedInput, i, _ngramSize);
                    if (_ngramIndex.TryGetValue(hash, out List<int> ids))
                    {
                        foreach (int id in ids)
                        {
                            candidates.Add(id);
                        }
                    }
                }
            }

            return candidates;
        }

        private static bool HasSentencePunctuation(string text)
        {
            return text.IndexOfAny(new[] { '.', '!', '?', '。', '！', '？', '…', '｡', '؟' }) >= 0;
        }

        private static int CalculateLevenshteinDistance(ReadOnlySpan<char> source, ReadOnlySpan<char> target, int threshold)
        {
            int sourceLen = source.Length;
            int targetLen = target.Length;

            // Basic checks
            if (sourceLen == 0) return targetLen;
            if (targetLen == 0) return sourceLen;
            if (Math.Abs(sourceLen - targetLen) > threshold) return threshold + 1;

            if (sourceLen > targetLen)
            {
                var temp = source; source = target; target = temp;
                var tempLen = sourceLen; sourceLen = targetLen; targetLen = tempLen;
            }

            // Stack allocation for speed (up to 512 chars)
            Span<int> prev = sourceLen < 512 ? stackalloc int[sourceLen + 1] : new int[sourceLen + 1];
            Span<int> curr = sourceLen < 512 ? stackalloc int[sourceLen + 1] : new int[sourceLen + 1];

            for (int i = 0; i <= sourceLen; i++) prev[i] = i;

            for (int j = 1; j <= targetLen; j++)
            {
                curr[0] = j;
                int minInRow = j;
                char targetChar = target[j - 1];

                for (int i = 1; i <= sourceLen; i++)
                {
                    int cost = (source[i - 1] == targetChar) ? 0 : 1;
                    int d1 = curr[i - 1] + 1;
                    int d2 = prev[i] + 1;
                    int d3 = prev[i - 1] + cost;

                    int dist = (d1 < d2) ? d1 : d2;
                    if (d3 < dist) dist = d3;

                    curr[i] = dist;
                    if (dist < minInRow) minInRow = dist;
                }

                if (minInRow > threshold) return threshold + 1;
                var tempRow = prev; prev = curr; curr = tempRow;
            }

            return prev[sourceLen];
        }

        private static string NormalizeInput(string input, bool isEng)
        {
            if (string.IsNullOrEmpty(input)) return "";

            if (!isEng)
            {
                // CN: Remove whitespace only
                int len = input.Length;
                char[] result = new char[len];
                int idx = 0;
                for (int i = 0; i < len; i++)
                {
                    if (!char.IsWhiteSpace(input[i])) result[idx++] = input[i];
                }
                return new string(result, 0, idx);
            }
            else
            {
                // EN: Aggressive Normalization (Letters & Digits only, Lowercase)
                // Removes punctuation logic which causes mismatches
                int len = input.Length;
                char[] result = new char[len];
                int idx = 0;
                for (int i = 0; i < len; i++)
                {
                    char c = input[i];
                    if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                    {
                        result[idx++] = c;
                    }
                    else if (c >= 'A' && c <= 'Z')
                    {
                        result[idx++] = (char)(c + 32);
                    }
                }
                return new string(result, 0, idx);
            }
        }

        public MatchResult FindMatchWithHeaderSeparated(string ocrText, out string key)
        {
            key = "";
            var result = new MatchResult
            {
                Header = "",
                Content = "",
                MatchedHeader = "",
                MatchedContent = ""
            };

            if (string.IsNullOrEmpty(ocrText)) return result;

            string[] lines = ocrText.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (!isEng && TryMatchBeforeEnglishTail(lines, out MatchResult cleanMatch, out key))
            {
                return cleanMatch;
            }

            if (lines.Length == 1)
            {
                result.Content = FindClosestMatch(lines[0], out key);
                result.MatchedContent = key;
                return result;
            }

            int maxLength = 0;
            int maxIndex = 0;
            if (!isEng)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Length > maxLength * 1.3)
                    {
                        maxLength = lines[i].Length;
                        maxIndex = i;
                    }
                }
                if (IsTitleCase(lines[maxIndex]) && IsEnglishLine(lines[maxIndex]) && maxIndex < lines.Length - 1)
                {
                    maxIndex++;
                }
            }
            else
            {
                if (lines[1].Length > lines[0].Length * 2)
                {
                    maxIndex = 1;
                }
            }
            List<string> headers = new List<string>();
            for (int i = 0; i < maxIndex; i++) headers.Add(lines[i]);

            string bodyText = string.Join(" ", lines.Skip(maxIndex));

            string headerMatch = "";
            var matchedHeaders = new List<string>();
            foreach (string header in headers)
            {
                if (ContentDict.ContainsKey(header) && !ContentDict[header].Contains("test"))
                {
                    if (!string.IsNullOrEmpty(headerMatch)) headerMatch += " ";
                    headerMatch += ContentDict[header];
                    matchedHeaders.Add(header);
                }
            }
            string bodyMatch = FindClosestMatch(bodyText, out string bodyKey);
            if (string.IsNullOrEmpty(bodyMatch))
            {
                var bodyLines = lines.Skip(maxIndex).ToArray();
                if (bodyLines.Length > 1)
                {
                    Array.Reverse(bodyLines);
                    bodyMatch = FindClosestMatch(string.Join(" ", bodyLines), out bodyKey);
                }
            }
            if (string.IsNullOrEmpty(bodyMatch))
            {
                if (maxIndex != 1 && lines.Length > 1)
                {
                    bodyMatch = FindClosestMatch(string.Join(" ", lines.Skip(1)), out bodyKey);
                    if (ContentDict.TryGetValue(lines[0], out headerMatch))
                    {
                        matchedHeaders.Clear();
                        matchedHeaders.Add(lines[0]);
                    }
                }
            }

            if (string.IsNullOrEmpty(bodyMatch))
            {
                bodyMatch = FindClosestMatch(string.Join(" ", lines), out bodyKey);
                if (!string.IsNullOrEmpty(bodyMatch))
                {
                    // The whole OCR block matched one subtitle, so it should not also
                    // be displayed as a separately matched speaker/header.
                    headerMatch = "";
                    matchedHeaders.Clear();
                }
            }

            key = bodyKey;
            result.Content = bodyMatch;
            result.Header = headerMatch;
            result.MatchedHeader = string.Join("\n", matchedHeaders);
            result.MatchedContent = bodyKey;
            return result;
        }

        private bool TryMatchBeforeEnglishTail(string[] lines, out MatchResult result, out string key)
        {
            result = default;
            key = "";
            int end = lines.Length;
            while (end > 0 && IsEnglishLine(lines[end - 1]))
            {
                end--;
            }

            if (end == 0 || end == lines.Length)
            {
                return false;
            }

            var headers = new List<string>();
            var translatedHeaders = new List<string>();
            for (int start = 0; start < end; start++)
            {
                // Preserve genuine mixed-language dialogue when it has an exact match.
                string fullBody = string.Join(" ", lines.Skip(start)).Trim();
                string cleanBody = NormalizeInput(string.Concat(lines.Skip(start).Take(end - start)), false);
                if (!ContentDict.ContainsKey(fullBody))
                {
                    fullBody = NormalizeInput(fullBody, false);
                }
                if (ContentDict.ContainsKey(fullBody))
                {
                    cleanBody = fullBody;
                }
                else if (start == 0 && end == 1 && !lines[0].Any(char.IsPunctuation))
                {
                    // A lone name followed by its translation is not a dialogue body.
                    return false;
                }

                if (ContentDict.TryGetValue(cleanBody, out string body) && !string.IsNullOrWhiteSpace(body))
                {
                    key = cleanBody;
                    result = new MatchResult
                    {
                        Header = string.Join(" ", translatedHeaders),
                        Content = body,
                        MatchedHeader = string.Join("\n", headers),
                        MatchedContent = key
                    };
                    return true;
                }

                string header = lines[start].Trim();
                if (!ContentDict.TryGetValue(header, out string translation) || translation.Contains("test"))
                {
                    break;
                }
                headers.Add(header);
                translatedHeaders.Add(translation);
            }

            return false;
        }

        private static bool IsTitleCase(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (char.IsLetter(text[0]) && !char.IsUpper(text[0])) return false;
            return true;
        }

        private static bool IsEnglishLine(string text)
        {
            int engCount = 0;
            int len = 0;
            foreach (char c in text)
            {
                if (char.IsLetter(c))
                {
                    len++;
                    if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) engCount++;
                }
            }
            return len > 0 && ((double)engCount / len) > 0.8;
        }
    }
}

