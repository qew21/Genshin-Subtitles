using System.Collections.Generic;
using System.IO;
using GI_Subtitles.Services.Translation;
using GI_Subtitles.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestOptimizedMatcherMultilineFallback
    {
        [TestMethod]
        [DataRow("EN", "Yes", "No")]
        [DataRow("EN", "Exit", "No")]
        [DataRow("EN", "Start", "No")]
        [DataRow("EN", "Continue", "Contlnue")]
        [DataRow("CHS", "不好", "好")]
        [DataRow("CHS", "我不接受这个条件", "我接受这个条件。")]
        [DataRow("CHS", "不要把文件交给他", "要把文件交给他")]
        [DataRow("EN", "Take -1", "Take 1")]
        [DataRow("EN", "Take 1.5", "Take 15")]
        [DataRow("CHS", "选项", "好")]
        [DataRow("CHS", "同意这件事", "同意那件事")]
        [DataRow("JP", "はい", "いいえ")]
        [DataRow("CHT", "現在離開", "現在離開嗎")]
        [DataRow("EN", "Talk to the guard", "Talk to the guards")]
        [DataRow("CHS", "请交给我第2份文件", "请交给我第3份文件")]
        [DataRow("EN", "Take the next train to platform 12", "Take the next train to platform 1")]
        [DataRow("CHS", "……", "！？")]
        public void UnmatchedChoiceCannotSupplyTranslationOrVoiceKey(string language, string ocr, string source)
        {
            var matcher = new OptimizedMatcher(new Dictionary<string, string> { { source, "other" } }, language);
            Assert.AreEqual("", matcher.FindChoiceMatch(ocr, out string key));
            Assert.AreEqual("", key);
        }

        [TestMethod]
        [DataRow("EN", " Ｙｅｓ！", "Yes")]
        [DataRow("JP", "は い。", "はい")]
        [DataRow("CHS", "好", "好！")]
        [DataRow("CHT", "我還沒有\n買好車票", "我還沒有買好車票。")]
        [DataRow("CHS", "我门一起去车站吧", "我们一起去车站吧")]
        [DataRow("EN", "Go to platform ２", "Go to platform 2.")]
        [DataRow("EN", "Fallow the captain", "Follow the captain.")]
        [DataRow("EN", "Ｆａｌｌｏｗ ｔｈｅ ｃａｐｔａｉｎ", "Follow the captain.")]
        [DataRow("CHS", "……", "……")]
        public void WholeChoicePreservesOriginalVoiceKeyAndBothTranslations(string language, string ocr, string source)
        {
            const string translations = "first\nsecond";
            var matcher = new OptimizedMatcher(new Dictionary<string, string> { { source, translations } }, language);
            Assert.AreEqual(translations, matcher.FindChoiceMatch(ocr, out string key));
            Assert.AreEqual(source, key);
        }

        [TestMethod]
        public void ExactChoiceWinsButTiedAlternativesAreSilentIncludingAfterCacheLoad()
        {
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { "走吧！", "Go" }, { "走吧？", "Shall we go?" },
                { "我想选左边的那份", "Left" }, { "我想选右边的那份", "Right" }
            }, "CHS");
            void Check(OptimizedMatcher current)
            {
                Assert.AreEqual("Go", current.FindChoiceMatch("走吧！", out string key));
                Assert.AreEqual("Go", current.FindChoiceMatch("走 吧!", out key));
                Assert.AreEqual("走吧！", key);
                Assert.AreEqual("", current.FindChoiceMatch("走吧", out key));
                Assert.AreEqual("", key);
                Assert.AreEqual("", current.FindChoiceMatch("我想选这边的那份", out key));
                Assert.AreEqual("", key);
                Assert.AreEqual("Left", current.FindChoiceMatch("我想选左边的那份。", out key));
                Assert.AreEqual("我想选左边的那份", key);
            }
            Check(matcher);
            string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            try
            {
                OptimizedMatcherCache.Save(path, "choices", matcher);
                Assert.IsTrue(OptimizedMatcherCache.TryLoad(path, "choices", out var cached));
                Check(cached);
            }
            finally { File.Delete(path); }
        }

        [TestMethod]
        [DataRow("The traln is about to depart from the station")]
        [DataRow("Station attendant\nThe traln is about to\ndepart from the station")]
        [DataRow("The train is about to depart from the stationx")]
        [DataRow("The train is about to depart from the staton")]
        public void SettledNoisyPrefixStillNeedsADistinguishingWord(string ocr)
        {
            const string common = "The train is about to depart from the station";
            const string right = common + " so please step away from the doors.";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { common + " so please board at once.", "board" },
                { right, "step away" }
            }, "EN");
            matcher.FindMatchWithHeaderSeparated(ocr, out string key);
            Assert.IsFalse(string.IsNullOrEmpty(key));
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(ocr, key, matcher, true));
            string distinct = ocr + " so please step";
            matcher.FindMatchWithHeaderSeparated(distinct, out key);
            Assert.AreEqual(right, key);
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(distinct, key, matcher, true));
        }

        [TestMethod]
        public void DifferentCommaPositionsAndLongBranchesCannotBeCorrectedToAShorterChoice()
        {
            const string common = "请所有乘客注意下一班列车即将";
            const string shorter = common + "进站，请您注意安全。";
            const string longer = "请所有乘客注意，下一班列车即将离站，请您注意列车与您之间的安全距离并照顾好身边的小孩。";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { shorter, "arrive" }, { longer, "leave" }
            }, "CHS");
            foreach (string visible in new[] { common, common + "离站，请您" })
            {
                matcher.FindMatchWithHeaderSeparated(visible, out string key);
                Assert.AreEqual(shorter, key);
                Assert.IsFalse(MainWindow.CanApplySubtitleMatch(visible, key, matcher, true));
            }
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(longer, longer, matcher, true));
        }

        [TestMethod]
        public void MissingChinesePunctuationDoesNotHideUniqueContinuation()
        {
            const string key = "请所有乘客注意，下一班列车即将进站，请做好上车准备。";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { key, "board" },
                { "请所有乘客注意下一班列车即将离站。", "leave" }
            }, "CHS");
            const string partial = "请所有乘客注意下一班列车即将";
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(partial, key, matcher, true));
            const string unique = partial + "进站，请做好上车准";
            matcher.FindMatchWithHeaderSeparated(unique, out string matched);
            Assert.AreEqual(key, matched);
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(unique, matched, matcher, true));
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(unique, matched, matcher, false));
        }

        [TestMethod]
        public void PrefixCheckIncludesLongerContinuationsEvenWhenShorterKeyIsExact()
        {
            const string shortKey = "Please mind the gap.";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { shortKey, "注意间隙。" },
                { "PLEASE MIND THE GAP between the train and the platform when leaving.", "下车时请注意间隙。" }
            }, "EN");
            const string ocr = "Please mind the gap";
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(ocr, shortKey, matcher, false));
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(ocr, shortKey, matcher, true));
        }

        [TestMethod]
        public void WrappedChineseBodyUsesOnlyMatchingPrefixesAndExcludesSpeaker()
        {
            const string common = "请所有乘客注意，下一班列车即将";
            const string arriving = common + "进站。";
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { arriving, "arriving" },
                { common + "离站。", "leaving" },
                { "广播说：" + arriving, "quotation" }
            }, "CHS");
            const string wrapped = "列车员\r\n请所有乘客注意，\n下一班列车即将";
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(wrapped, arriving, matcher, false));
            Assert.IsTrue(MainWindow.CanApplySubtitleMatch(wrapped + "进", arriving, matcher, false));
            Assert.IsFalse(MainWindow.CanApplySubtitleMatch(wrapped + "离", arriving, matcher, false));
        }

        [TestMethod]
        [DataRow("运输局列车员\n这事您就是找我，我也无能为力。呃，要不您找购入的商店退货试试看呗？\nTransport Bureau Conductor", "这事您就是找我，我也无能为力。呃，要不您找购入的商店退货试试看呗？", "Transport Bureau Conductor")]
        [DataRow("啊？你这是什么态度？\nC\nTransport Bureau Conductor", "啊？你这是什么态度？", "")]
        [DataRow("运输局列车员\n第一行，\n第二行。\nTransport Bureau Conductor", "第一行，第二行。", "Transport Bureau Conductor")]
        public void EnglishOverlayTail_DoesNotPreventExactDialogueMatch(string ocrText, string expectedKey, string expectedHeader)
        {
            var matcher = new OptimizedMatcher(new Dictionary<string, string>
            {
                { "运输局列车员", "Transport Bureau Conductor" },
                { expectedKey, "expected dialogue translation" }
            }, "CHS");

            var result = matcher.FindMatchWithHeaderSeparated(ocrText, out string key);

            Assert.AreEqual("expected dialogue translation", result.Content);
            Assert.AreEqual(expectedKey, key);
            Assert.AreEqual(expectedHeader, result.Header);
        }

        [TestMethod]
        public void FindMatchWithHeaderSeparated_FallsBackToWholeOcrBlock()
        {
            const string ocrText = "称呼文字\n正文甲乙丙X";
            const string expectedKey = "称呼文字正文甲乙丙丁";
            const string expectedContent = "whole subtitle translation";
            var matcher = new OptimizedMatcher(
                new Dictionary<string, string> { { expectedKey, expectedContent } },
                "CHS");

            var result = matcher.FindMatchWithHeaderSeparated(ocrText, out string matchedKey);

            Assert.AreEqual(expectedContent, result.Content);
            Assert.AreEqual(expectedKey, matchedKey);
            Assert.AreEqual("", result.Header);
        }

        [TestMethod]
        public void ReportedOcrText_MatchesWholeSentenceCandidate()
        {
            const string ocrText = "您同样是\n位出色的冒险家，我所走过的旅程\n定可以在您这里得到回响:";
            const string expectedKey = "您同样是一位出色的冒险家，我所走过的旅程，一定可以在您这里得到回响。";
            const string expectedContent = "expected translation";
            var matcher = new OptimizedMatcher(
                new Dictionary<string, string> { { expectedKey, expectedContent } },
                "CHS");

            var result = matcher.FindMatchWithHeaderSeparated(ocrText, out string matchedKey);

            Assert.AreEqual(expectedContent, result.Content);
            Assert.AreEqual(expectedKey, matchedKey);
        }
    }
}
