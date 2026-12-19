using System;
using System.Drawing;
using System.Runtime.InteropServices;
using GI_Subtitles.Core.Screen;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestDwmWindowCapture
    {
        [TestMethod]
        public void SharedExecutable_RequiresMatchingGameTitle()
        {
            Assert.IsFalse(GameWindowLocator.MatchesCaptureIdentity("Wuthering", "Client-Win64-Shipping", "Other Game"));
            Assert.IsTrue(GameWindowLocator.MatchesCaptureIdentity("Wuthering", "Client-Win64-Shipping", "Wuthering Waves"));
            Assert.IsTrue(GameWindowLocator.MatchesCaptureIdentity("Genshin", "YuanShen", ""));
            Assert.IsFalse(GameWindowLocator.MatchesCaptureIdentity("Genshin", "browser", "Genshin Impact"));
        }

        [TestMethod]
        public void StoryGames_RecognizeGameProcessesWithoutRelyingOnTitle()
        {
            Assert.IsTrue(GameWindowLocator.MatchesCaptureIdentity("SilverPalace", "SilverPalaceClient-Win64-Shipping", ""));
            Assert.IsTrue(GameWindowLocator.MatchesCaptureIdentity("AzurPromilia", "AzurPromilia", ""));
            Assert.IsFalse(GameWindowLocator.MatchesCaptureIdentity("SilverPalace", "browser", "白银之城"));
        }

        [TestMethod]
        [DataRow(0, 20, 20)]
        [DataRow(1, 28, 58)]
        [DataRow(2, 20, 50)]
        public void Mapping_HandlesClientOuterAndExtendedWindowTextures(int kind, int x, int y)
        {
            var client = new Rectangle(100, 130, 800, 600);
            var outer = new Rectangle(92, 92, 816, 638);
            var extended = new Rectangle(100, 100, 800, 630);
            Size texture = kind == 0 ? client.Size : kind == 1 ? outer.Size : extended.Size;
            Assert.IsTrue(DwmWindowCapture.TryMap(new Rectangle(120, 150, 60, 40), client, outer, extended, texture, out Rectangle source, out Rectangle destination));
            Assert.AreEqual(new Rectangle(x, y, 60, 40), source);
            Assert.AreEqual(new Rectangle(0, 0, 60, 40), destination);
        }

        [TestMethod]
        public void Mapping_HandlesNegativeMonitorAndPartialOverlap_RejectsUnknownGeometry()
        {
            var client = new Rectangle(-800, 130, 800, 600);
            Assert.IsTrue(DwmWindowCapture.TryMap(new Rectangle(-820, 120, 40, 50), client, client, client, client.Size, out Rectangle source, out Rectangle destination));
            Assert.AreEqual(new Rectangle(0, 0, 20, 40), source);
            Assert.AreEqual(new Rectangle(20, 10, 20, 40), destination);
            Assert.IsFalse(DwmWindowCapture.TryMap(new Rectangle(50, 50, 10, 10), client, client, client, client.Size, out _, out _));
            Assert.IsFalse(DwmWindowCapture.TryMap(client, client, client, client, new Size(777, 333), out _, out _));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void PixelCopy_RespectsRowPitchAndBgraRgbaOrder(bool rgba)
        {
            byte[] bytes = new byte[32];
            byte[][] pixels = rgba ? new[] { new byte[] { 255, 0, 0, 255 }, new byte[] { 0, 255, 0, 255 }, new byte[] { 0, 0, 255, 255 }, new byte[] { 255, 255, 255, 255 } }
                : new[] { new byte[] { 0, 0, 255, 255 }, new byte[] { 0, 255, 0, 255 }, new byte[] { 255, 0, 0, 255 }, new byte[] { 255, 255, 255, 255 } };
            for (int i = 0; i < 4; i++) Array.Copy(pixels[i], 0, bytes, (i / 2) * 16 + (i % 2) * 4, 4);
            IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, buffer, bytes.Length);
                using (Bitmap image = DwmWindowCapture.CopyPixels(buffer, 16, 2, 2, rgba))
                {
                    Assert.AreEqual(Color.Red.ToArgb(), image.GetPixel(0, 0).ToArgb());
                    Assert.AreEqual(Color.Lime.ToArgb(), image.GetPixel(1, 0).ToArgb());
                    Assert.AreEqual(Color.Blue.ToArgb(), image.GetPixel(0, 1).ToArgb());
                    Assert.AreEqual(Color.White.ToArgb(), image.GetPixel(1, 1).ToArgb());
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        [TestMethod]
        public void MissingGame_IsAnExplicitFailure_WithoutDesktopCapture()
        {
            using (var capture = new DwmWindowCapture())
            {
                Assert.ThrowsExactly<InvalidOperationException>(() => capture.Capture("__missing_game_profile__", new Rectangle(0, 0, 80, 80)));
                Assert.IsFalse(string.IsNullOrEmpty(capture.LastError));
                capture.Reset();
                Assert.IsNull(capture.LastError);
            }
        }
    }
}
