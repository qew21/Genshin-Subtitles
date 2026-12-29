using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel.Syndication;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;

namespace GI_Subtitles.Models
{
    // Session state for one game's repository. Both startup and the manual
    // check use this instance, even if the user switches tabs or games.
    internal sealed class LanguagePackRepository
    {
        private readonly string _url;
        private readonly string _type;

        internal DateTimeOffset? Modified { get; private set; }
        internal bool Checking { get; private set; }
        internal bool Failed { get; private set; }

        internal LanguagePackRepository(string url, string type)
        {
            _url = url;
            _type = type;
        }

        internal async Task CheckAsync(Func<string, Task<string>> fetch)
        {
            if (Checking) throw new InvalidOperationException("Repository check already in progress.");
            Checking = true;
            Failed = false;
            try
            {
                string response = await fetch(_url);
                Modified = await Task.Run(() => ReadTimestamp(_url, _type, response));
            }
            catch
            {
                // Keep the last successful time for display, explicitly marked as stale.
                Failed = true;
                throw;
            }
            finally
            {
                Checking = false;
            }
        }

        internal bool IsNewerThan(DateTimeOffset? oldestLocal) =>
            !Checking && !Failed && Modified > oldestLocal;

        internal static DateTimeOffset ReadTimestamp(string url, string type, string content)
        {
            // Older game configurations contain the URL only.
            if (string.IsNullOrWhiteSpace(type))
            {
                if (url.Contains("gitlab")) type = "GitLab";
                else if (url.EndsWith(".atom", StringComparison.OrdinalIgnoreCase)) type = "GitHubAtom";
                else if (url.Contains("git.mero.moe")) type = "ZenlessGitMero";
            }

            DateTimeOffset Parse(string value) =>
                DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

            switch (type)
            {
                case "GitLab":
                    // Preserve the original offset. Json.NET's implicit DateTime conversion
                    // and culture-dependent strings lose ordering across months/time zones.
                    using (var reader = new JsonTextReader(new StringReader(content))
                        { DateParseHandling = DateParseHandling.None })
                    {
                        var dates = JArray.Load(reader).Select(entry => (string)entry["commit"]?["committed_date"])
                            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(Parse).ToArray();
                        if (dates.Length > 0) return dates.Max();
                    }
                    break;
                case "GitHubAtom":
                    using (var reader = XmlReader.Create(new StringReader(content)))
                    {
                        var item = SyndicationFeed.Load(reader)?.Items.FirstOrDefault();
                        if (item == null) break;
                        if (item.LastUpdatedTime != default) return item.LastUpdatedTime;
                        if (item.PublishDate != default) return item.PublishDate;
                    }
                    break;
                case "ZenlessGitMero":
                    var match = Regex.Match(content, @"datetime=""([^""]+)""");
                    if (match.Success) return Parse(match.Groups[1].Value);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported language pack repository type '{type}'.");
            }
            throw new InvalidDataException($"The {type} response has no repository timestamp.");
        }
    }
}
