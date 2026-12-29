using GI_Subtitles.Models;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Threading.Tasks;

namespace GI_Test
{
    [TestClass]
    public class TestLanguagePackRepository
    {
        private const string GitLabUrl = "https://gitlab.example/game";
        private const string GitLabResponse =
            "[{\"commit\":{\"committed_date\":\"2025-09-07T18:00:00Z\"}}," +
            "{\"commit\":{\"committed_date\":\"2025-12-31T22:30:00-03:00\"}}," +
            "{\"commit\":{\"committed_date\":\"2026-01-01T01:00:00+01:00\"}}]";
        private static readonly DateTimeOffset Latest = new DateTimeOffset(2026, 1, 1, 1, 30, 0, TimeSpan.Zero);

        [TestMethod]
        public void ComparesAbsoluteInstantsAndSupportsLegacyUrlOnlyConfigs()
        {
            Assert.AreEqual(Latest, LanguagePackRepository.ReadTimestamp(GitLabUrl, null, GitLabResponse));
            Assert.AreEqual(Latest, LanguagePackRepository.ReadTimestamp("https://git.mero.moe/game", "",
                @"<time datetime=""2026-01-01T09:30:00+08:00""></time>"));
            string feed = "<feed xmlns='http://www.w3.org/2005/Atom'><entry>" +
                "<published>2026-01-01T01:30:00Z</published></entry></feed>";
            Assert.AreEqual(Latest, LanguagePackRepository.ReadTimestamp("https://example/log.atom", null, feed));
            Assert.Throws<InvalidDataException>(() => LanguagePackRepository.ReadTimestamp(GitLabUrl, "GitLab", "[]"));
            Assert.Throws<InvalidDataException>(() => LanguagePackRepository.ReadTimestamp("test", "GitHubAtom",
                "<feed xmlns='http://www.w3.org/2005/Atom'><entry/></feed>"));
        }

        [TestMethod]
        public async Task ConcurrentGamesAndRetryKeepLastKnownDateSeparateFromNewAlerts()
        {
            var first = new LanguagePackRepository(GitLabUrl, "GitLab");
            var second = new LanguagePackRepository(GitLabUrl, "GitLab");
            var pending = new TaskCompletionSource<string>();
            var startup = first.CheckAsync(_ => pending.Task);
            Assert.IsTrue(first.Checking);
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.CheckAsync(_ => pending.Task));
            await second.CheckAsync(_ => Task.FromResult(GitLabResponse.Replace("2025-12-31", "2025-10-01")));
            Assert.IsNull(first.Modified);
            pending.SetResult(GitLabResponse);
            await startup;
            Assert.AreEqual(Latest, first.Modified.Value);
            Assert.IsTrue(first.IsNewerThan(second.Modified));
            Assert.IsFalse(second.IsNewerThan(first.Modified));
            await Assert.ThrowsAsync<InvalidDataException>(() => first.CheckAsync(_ => Task.FromResult("[]")));
            Assert.IsTrue(first.Failed);
            Assert.IsFalse(first.Checking);
            Assert.AreEqual(Latest, first.Modified.Value);
            Assert.IsFalse(first.IsNewerThan(second.Modified));
            await first.CheckAsync(_ => Task.FromResult(GitLabResponse));
            Assert.IsFalse(first.Failed);
            Assert.IsTrue(first.IsNewerThan(second.Modified));
        }

        [TestMethod]
        public async Task OnlyTheOldestSelectedSourceTriggersAnUpdateAndMissingFilesAreUnknown()
        {
            var repository = new LanguagePackRepository(GitLabUrl, "GitLab");
            await repository.CheckAsync(_ => Task.FromResult(GitLabResponse));
            var root = Path.Combine(Path.GetTempPath(), "pack-dates-" + Guid.NewGuid().ToString("N"));
            string folder = Directory.CreateDirectory(Path.Combine(root, "StarRail")).FullName;
            try
            {
                var single = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", null, root);
                var dual = new SettingsWindow.MatchSelection("StarRail", "CHS", "EN", "JP", root);
                void Install(string language, int hours)
                {
                    string file = Path.Combine(folder, $"TextMap{language}.json");
                    File.WriteAllText(file, "{}");
                    File.SetLastWriteTimeUtc(file, Latest.UtcDateTime.AddHours(hours));
                }

                Install("CHS", 1);
                Install("EN", -1);
                Assert.IsTrue(repository.IsNewerThan(single.OldestSourceTime()));
                Assert.IsNull(dual.OldestSourceTime());
                Assert.IsFalse(repository.IsNewerThan(dual.OldestSourceTime()));
                Install("EN", 0);
                Install("JP", -1);
                Assert.IsFalse(repository.IsNewerThan(single.OldestSourceTime()));
                Assert.IsTrue(repository.IsNewerThan(dual.OldestSourceTime()));
                Install("JP", 1);
                Assert.IsFalse(repository.IsNewerThan(dual.OldestSourceTime()));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
