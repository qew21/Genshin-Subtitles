using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Principal;
using GI_Subtitles.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GI_Test
{
    [TestClass]
    public class TestDialoguePointerInput
    {
        [TestMethod]
        [DataRow(1, false, true, false)]
        [DataRow(2, false, false, true)]
        [DataRow(3, false, true, true)]
        [DataRow(12, false, false, false)]
        [DataRow(4, true, true, false)]
        [DataRow(8, true, false, true)]
        [DataRow(12, true, true, true)]
        [DataRow(3, true, false, false)]
        [DataRow(0x0400, false, false, false)]
        [DataRow(0, false, false, false)]
        public void PrimaryButtonTransitions(int flags, bool swapped, bool expectedDown, bool expectedUp)
        {
            bool primary = DialoguePointerInput.DecodePrimaryButton(
                (ushort)flags, swapped, out bool down, out bool up);
            Assert.AreEqual(expectedDown || expectedUp, primary);
            Assert.AreEqual(expectedDown, down);
            Assert.AreEqual(expectedUp, up);
        }

        [TestMethod]
        public void QueuedCoordinatesPreserveSignedMonitorOffsets()
        {
            Assert.AreEqual(new Point(-1, -2), DialoguePointerInput.DecodePosition(0xFFFEFFFF));
            Assert.AreEqual(new Point(1920, -1080), DialoguePointerInput.DecodePosition(0xFBC80780));
        }

        [TestMethod]
        [DoNotParallelize]
        public void NonElevatedMouseRegistrationIsExclusiveAndReleased()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    Assert.Inconclusive("Run this registration check from a non-elevated test process.");
            }

            // A message-only system window with no message pump or input callback.
            // This exercises registration only. No mouse packets are read or sent.
            var hwndMessage = new IntPtr(-3);
            IntPtr hwnd = CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0,
                hwndMessage, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Assert.AreNotEqual(IntPtr.Zero, hwnd, $"CreateWindowEx failed, error={Marshal.GetLastWin32Error()}");
            var first = new DialoguePointerInput();
            var second = new DialoguePointerInput();
            try
            {
                Assert.IsTrue(first.Start(hwnd));
                Assert.IsTrue(first.Start(hwnd));
                Assert.IsTrue(first.IsActive);
                Assert.IsFalse(second.Start(hwnd), "A second receiver must not take over the mouse.");
                second.Stop();
                Assert.IsFalse(second.Start(hwnd), "Stopping a non-owner must leave the registration intact.");
                first.Stop();
                first.Stop();
                Assert.IsFalse(first.IsActive);
                Assert.IsTrue(second.Start(hwnd), "The next receiver must be able to register after Stop.");
            }
            finally
            {
                first.Stop();
                second.Stop();
                DestroyWindow(hwnd);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string name,
            uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);
    }
}
