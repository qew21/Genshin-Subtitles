using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GI_Subtitles.Core.Overlay;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestSubtitleTextLayout
    {
        private static TextBlock Block(string text) => new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Microsoft YaHei"),
            FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, Padding = new Thickness(8, 4, 8, 4)
        };

        [TestMethod]
        public void ShortText_PreservesPreferredSize_AndNeverEnlargesSmallUserSize() => Sta(() =>
        {
            Assert.AreEqual(28d, SubtitleTextLayout.Apply(Block("Short text"), 600, 120, 28).FontSize);
            Assert.AreEqual(12d, SubtitleTextLayout.Apply(Block("Short text"), 600, 120, 12).FontSize);
        });

        [TestMethod]
        public void LongText_ShrinksToLargestFittingSize_AndUsesWpfWrapping() => Sta(() =>
        {
            var block = Block("If we leave before sunrise, we should reach the old observatory by nightfall. Watch your step.");
            var result = SubtitleTextLayout.Apply(block, 340, 128, 40);
            Assert.IsTrue(result.Fits);
            Assert.IsTrue(result.FontSize >= 18 && result.FontSize < 40);
            block.Measure(new Size(340, double.PositiveInfinity));
            Assert.IsTrue(block.DesiredSize.Height <= 128.25);
            block.FontSize = result.FontSize + 1;
            block.Measure(new Size(340, double.PositiveInfinity));
            Assert.IsTrue(block.DesiredSize.Height > 128);
        });

        [TestMethod]
        public void ImpossibleMultiline_ReportsOverflowAtMinimum_PreservesFullText() => Sta(() =>
        {
            const string text = "第一行\n第二行\n第三行\n第四行\n第五行";
            var block = Block(text);
            var result = SubtitleTextLayout.Apply(block, 100, 30, 28);
            Assert.IsFalse(result.Fits);
            Assert.AreEqual(18d, result.FontSize);
            Assert.AreEqual(text, block.Text);
        });

        [TestMethod]
        public void Cache_ReusesStableResult_AndReflowsAfterGeometryOrTextChange() => Sta(() =>
        {
            var block = Block("Several lines of subtitle text that need careful wrapping over the game screen.");
            var first = SubtitleTextLayout.Apply(block, 240, 85, 32);
            Assert.AreSame(first, SubtitleTextLayout.Apply(block, 240, 85, 32));
            var expanded = SubtitleTextLayout.Apply(block, 800, 200, 32);
            Assert.AreNotSame(first, expanded);
            Assert.AreEqual(32d, expanded.FontSize);
            block.Text = "Short";
            Assert.AreEqual(32d, SubtitleTextLayout.Apply(block, 240, 85, 32).FontSize);
        });

        [TestMethod]
        public void DpiConvertedBoxes_UseSameLayoutAsLiveAndPreview() => Sta(() =>
        {
            foreach (double scale in new[] { 1d, 1.25, 1.5, 2d })
            {
                var live = Block("第一行字幕\nA second line of translated dialogue.");
                var preview = Block(live.Text);
                var a = SubtitleTextLayout.Apply(live, 680 / scale, 140 / scale, 28);
                var b = SubtitleTextLayout.Apply(preview, 680 / scale, 140 / scale, 28);
                Assert.AreEqual(a.FontSize, b.FontSize);
                Assert.AreEqual(a.Fits, b.Fits);
            }
        });

        [TestMethod]
        public void InvalidGeometry_IsAnExplicitError() => Sta(() =>
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => SubtitleTextLayout.Apply(Block("x"), 0, 80, 20));
        });

        private static void Sta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new AssertFailedException(failure.ToString(), failure);
        }
    }
}
